
using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Threading;
using System.Windows.Threading;
using Iris.Core;
using Iris.Core.Config;
using Iris.Core.Lookup;
using Iris.Core.Detection;
using Iris.Core.Pipeline;
using Iris.Core.Overlay;
using Iris.Core.Telemetry;
using OpenCvSharp;

namespace Iris.App.Services;

public sealed partial class LiveDetectionService
{
    private void CaptureLoop()
    {
        RegisterCpu(PipelineGroup.Capture);
        var running = false;
        var measured = false;
        var released = true;
        var idleSinceMs = 0.0;
        _wanted = _index.Subscribe(IndexTrigger.PictureWanted);

        try
        {
            while (!_stop.IsCancellationRequested)
            {
                _wake.Reset();
                var gate = _gate;
                var now = _clock.NowMs;

                var costRun = _overlay.CostRunParts;
                var wanted = costRun is { } parts ? parts.HasFlag(CostParts.Capture) : _need.Runs(PictureNeeded, now);
                var over = running && measured != (costRun is not null);
                if (!gate.Active || !wanted || over)
                {
                    if (!gate.Active || costRun is not null)
                        _need.Forget();
                    if (running)
                    {
                        running = false;
                        StopRun(now, !gate.Active ? "the game is not in front and borderless, or the overlay is disabled" : over || costRun is not null ? "for the cost run" : "nothing reads the game's picture now");
                        idleSinceMs = now;
                        released = false;
                    }
                    if (!released && (costRun is not null || now - idleSinceMs >= _live.IdleReleaseMs))
                    {
                        _source?.Release();
                        released = true;
                    }
                    if (_services.IsOverlayDisabled)
                        _trace?.Close();

                    _wake.Wait(gate.Active ? LiveSettings.CaptureIdlePollMs : 500);
                    continue;
                }

                if (!running)
                {
                    StartRun(gate, now);
                    running = true;
                    measured = costRun is not null;
                    released = false;
                }

                var pause = 0;
                try
                {
                    pause = Step(gate);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    _source?.ReleaseHeldFrame();
                    var text = ex.GetType().Name + ": " + ex.Message;
                    if (text != _lastCaptureProblem)
                    {
                        _lastCaptureProblem = text;
                        Log("Live detection: a capture step failed (" + text + "); it is tried again at the next one");
                    }

                    pause = LiveSettings.WorkerErrorPauseMs;
                }

                if (pause > 0)
                    _wake.Wait(pause);

                var after = _clock.NowMs;
                if (_stats is { } stats && stats.IsDue(after, _live.SummaryEveryMs))
                {
                    Log(TakeSummary(stats, after));
                    LogMemory();
                    LogRenderSummary();
                }
            }
        }
        catch (Exception ex)
        {
            Log("Live detection stopped because of an unexpected error: " + ex);
        }
        finally
        {
            _running = false;
            _environment = null;
            DropCopies();
            _frames.Clear();
            _source?.Dispose();
            _pollWait.Dispose();
            _wanted.Dispose();
            _source = null;
        }
    }

    private void StartRun(CaptureGate gate, double now)
    {
        EnsureSource();
        _frames.Clear();
        _queue.Submit(new IndexUpdate[] { new ResetUpdate(PipelineGroup.Capture, now, _index.Current.Epoch) });
        CollectCpu();
        _stats?.Restart(now);
        _lateFrames.Restart(now);
        _lateNote.Reset();
        _blankNote.Reset();
        _blankLogged = false;
        _counters.Take();
        _intervals.Reset();
        _lastFrameMs = now;
        _letGo = 0;
        _lastCaptureProblem = null;
        _tooSmallLogged = false;
        _windowCopyRefusedLogged = false;
        _environment = null;
        _runStartMs = now;
        _anyFrameThisRun = false;
        _lastAskMs = double.NaN;
        _pacingNoted = false;
        _running = true;
        var bounds = gate.Bounds;
        _notedCpuUsage = _services.Settings.CpuUsage;
        var colourSpace = DisplayHdr.ColourSpaceOf(gate.Handle);
        TraceRunStart(bounds, colourSpace);
        if (!AppVersion.Diagnostics)
        {
            Log("Live detection started (HDR " + DisplayHdr.Text(colourSpace) + ")");
            return;
        }

        Log(string.Format(
            CultureInfo.InvariantCulture,
            "Live detection started (game window {0:0}x{1:0}; CPU Usage {2}: {3}, at most {4} plate reads per tick, markers tracked on every new frame of the game{7}, brackets drawn at monitor refresh; HDR {5}, DXGI colour space {6})",
            bounds.Width, bounds.Height, AppSettingsToml.CpuUsageText(_services.Settings.CpuUsage), PipelineRates.Of(Rated(_services.Settings.CpuUsage)).Describe(), _pipe.MaxReadsPerTick,
            DisplayHdr.Text(colourSpace), colourSpace, OnDemand ? "" : ", every frame of the game captured (capture on demand is off)"));
    }

    private void StopRun(double now, string why)
    {
        _running = false;
        _source?.ReleaseHeldFrame();
        DropCopies();
        if (_stats is { } stats)
        {
            Log(TakeSummary(stats, now));
            LogMemory();
            LogRenderSummary();
        }
        _environment = null;
        _frames.Clear();
        _lateNote.Reset();
        _blankNote.Reset();
        if (Trace("cap", "run_stop") is { } stopLine)
            Emit(stopLine.Bool("overlayDisabled", _services.IsOverlayDisabled));
        if (_services.IsOverlayDisabled)
            _trace?.Close();
        _queue.Submit(new IndexUpdate[] { new ResetUpdate(PipelineGroup.Capture, now, _index.Current.Epoch) });
        Log(AppVersion.Diagnostics ? "Live detection stopped (" + why + ")" : "Live detection stopped");
    }

    private int Step(CaptureGate gate)
    {
        var bounds = gate.Bounds;
        var width = (int)Math.Round(bounds.Width);
        var height = (int)Math.Round(bounds.Height);
        if (!EnsureEnvironment(width, height))
        {
            if (_source is { } waiting)
                CollectReadbacks(waiting);
            UpdateLateNote(_clock.NowMs, false);
            return LiveSettings.TooSmallPauseMs;
        }

        NoteTraceMode();
        NoteCpuUsage();
        var source = EnsureSource();
        var now = _clock.NowMs;
        var onDemand = OnDemand;
        var wish = onDemand ? LookAtDemand(now) : PictureWish.Every;
        var comparing = false;
        if (source is WgcFrameSource wgc)
        {
            wgc.WantedIntervalMs = onDemand ? _demand.IntervalMs : LiveSettings.CaptureMinUpdateMs;
            wgc.HideBorder = _services.Settings.HideCaptureBorder;
            wgc.UseCopyQueue = _services.Settings.CaptureCopyQueue;
            wgc.EveryFrame = _services.Settings.CaptureEveryFrame;
            wgc.MarkCheck = AppVersion.Diagnostics && _services.Settings.CaptureMarkCheck;
            wgc.EarlyCopies = _services.Settings.CaptureEarlyCopies;
            comparing = wgc.TendComparisons();
        }
        CollectReadbacks(source);
        var busy = CopiesOnTheirWay || comparing;
        var open = wish >= PictureWish.Next || (wish == PictureWish.AtRate && source.ArrivalHandle is null && _demand.WaitMs(now) <= 0.0);
        if (!open && source.Rests)
        {
            UpdateLateNote(now, false);
            _lastAskMs = double.NaN;
            WaitForWish(source, busy);
            return 0;
        }

        var arrival = source.AcquireNextFrame(gate.Handle, busy || !open ? 0 : LiveSettings.CaptureAcquireTimeoutMs);
        var arrivedAt = _clock.NowMs;
        NoteAsked(arrivedAt);
        switch (arrival.Status)
        {
            case FrameWait.NewFrame:
            {
                _anyFrameThisRun = true;
                _sourceDelivered = true;
                Interlocked.Increment(ref _picturesTaken);
                var frameMs = Math.Max(arrival.FrameMs, _lastFrameMs);
                if (onDemand && !_demand.Takes(frameMs, arrivedAt))
                {
                    source.LetGo();
                    _letGo++;
                    UpdateLateNote(arrivedAt, false);
                    return 0;
                }

                _lastFrameMs = frameMs;
                _stats?.AddGameFrame(frameMs);
                _stats?.AddCaptureDelay(Math.Max(0.0, arrivedAt - frameMs));
                if (arrivedAt - frameMs > LiveSettings.LateFrameThresholdMs)
                    _stats?.AddLateFrame(arrivedAt - frameMs);
                if (_lateFrames.OnFrame(frameMs, arrivedAt) is { } lateLine)
                    Log(lateLine);
                UpdateLateNote(arrivedAt, LateFrameWindow.IsLate(arrivedAt - frameMs));
                NotePacing(source);
                if (Trace("cap", "frame") is { } frameLine)
                {
                    frameLine.Num("fms", frameMs).Num("raw", arrival.FrameMs).Num("delay", arrivedAt - frameMs).Str("wish", WishText(wish)).Int("stretch", _demand.Stretch);
                    if (_letGo > 0)
                        frameLine.Int("letGo", _letGo);
                    if (source is DuplicationFrameSource duplication)
                        frameLine.Num("share", duplication.LastUpdatedShare, 3).Int("skipped", duplication.TakeSkippedUpdates());
                    Emit(frameLine);
                }
                _letGo = 0;
                IssueFrame(frameMs, arrivedAt, width, height);
                return 0;
            }

            case FrameWait.Unchanged:
                UpdateLateNote(arrivedAt, false);
                NoteNoFrameYet(arrivedAt);
                if (SwitchDue())
                {
                    SwitchMethod();
                    return 0;
                }

                if (!open)
                    WaitForWish(source, busy);
                else if (busy)
                    WaitForPictureOrCopies(source);
                return 0;

            default:
                UpdateLateNote(arrivedAt, false);
                _stats?.AddUnavailable();
                if (Trace("cap", "unavailable") is { } unavailableLine)
                    Emit(unavailableLine.Str("why", arrival.Message));
                if (arrival.Message is { } message && message != _lastCaptureProblem)
                {
                    _lastCaptureProblem = message;
                    Log("Live detection: " + source.Name + " unavailable (" + message + ")");
                    _services.Milestones.CaptureFailed(message);
                }
                NoteNoFrameYet(arrivedAt);
                if (SwitchDue())
                {
                    SwitchMethod();
                    return 0;
                }

                return LiveSettings.CaptureUnavailablePauseMs;
        }
    }

    private bool OnDemand => _overlay.CostRunParts is { } cost ? cost.HasFlag(CostParts.OnDemand) : _services.Settings.CaptureOnlyOnDemand;

    private PictureWish LookAtDemand(double now)
    {
        var usage = _services.Settings.CpuUsage;
        var wish = _demand.Look(_index.Current, _intervals, now, _newestSeenRequestId, Rated(usage).StoppedTrackHz, _mining.TrackMaxHz(usage));
        _stats?.AddWish(wish, now);
        if (wish < PictureWish.Next)
            _lateFrames.SkipGap();
        return wish;
    }

    private static string WishText(PictureWish wish) => wish switch
    {
        PictureWish.Every => "every",
        PictureWish.Next => "next",
        PictureWish.AtRate => "rate",
        _ => "none",
    };

    private IFrameSource EnsureSource()
    {
        var choice = CaptureChoice.Of(_services.Settings, CapturePacing.IsSupported);
        if (choice != _choice)
        {
            _choice = choice;
            _inUse = choice;
        }

        if (_source is not null && (_source is WgcFrameSource) == (_inUse.Method == CaptureMethod.WindowCapture))
            return _source;
        DropCopies();
        _source?.Dispose();
        var wgc = _inUse.Method == CaptureMethod.WindowCapture;
        _source = wgc ? new WgcFrameSource { Log = Log } : new DuplicationFrameSource { Log = Log };
        _sourceDelivered = false;
        _noPictureMs = 0;
        _lastAskMs = double.NaN;
        _lastCaptureProblem = null;
        if (_stats is { } stats)
            stats.CaptureMethodText = wgc ? "window (WGC)" : "desktop duplication";
        if (wgc && _inUse.Reason == CaptureReason.Switched && _services.Settings.HideCaptureBorder)
            CaptureBorder.RequestAccess(Log);
        Log("Live detection: capturing with " + CaptureChoice.MethodName(_inUse.Method) + " (" + _inUse.Why + ")");
        if (_running && Trace("cap", "method") is { } line)
            Emit(line.Str("capture", AppSettingsToml.CaptureMethodText(_inUse.Method)).Str("captureWhy", _inUse.ReasonText));
        return _source;
    }

    private bool SwitchDue() => _inUse.MaySwitch && !_sourceDelivered && _noPictureMs >= LiveSettings.CaptureSwitchAfterMs;

    private void NoteAsked(double now)
    {
        if (!double.IsNaN(_lastAskMs))
            _noPictureMs += Math.Min(now - _lastAskMs, LiveSettings.CaptureAcquireTimeoutMs + LiveSettings.CaptureUnavailablePauseMs);
        _lastAskMs = now;
    }

    private void SwitchMethod()
    {
        var failed = _inUse.Method;
        _inUse = _inUse.Switched();
        Log($"Live detection: {CaptureChoice.MethodName(failed)} gave no picture within {LiveSettings.CaptureSwitchAfterMs / 1000} s; switching to {CaptureChoice.MethodName(_inUse.Method)} until IRIS starts again, or the overlay option or capture_method_override changes");
        EnsureSource();
    }

    private void NoteNoFrameYet(double now)
    {
        if (!_anyFrameThisRun && now - _runStartMs > LiveSettings.FirstFrameTimeoutMs)
            _services.Milestones.CaptureFailed($"no picture from the game window within {LiveSettings.FirstFrameTimeoutMs / 1000} s");
    }

    private void UpdateLateNote(double now, bool late)
    {
        if (_lateNote.Update(now, late))
            _queue.Submit(new IndexUpdate[] { new LateNoteUpdate(PipelineGroup.Capture, now, _index.Current.Epoch, _lateNote.Active) });
    }

    private bool EnsureEnvironment(int width, int height)
    {
        var boundary = TrackingBoundary.From(_services.Settings);
        var current = _environment;
        if (current is not null && current.Geometry.Matches(width, height, boundary))
            return true;
        if (!ScanGeometry.TryCreate(width, height, NameplateDetectorSettings.Default, boundary, out var created))
        {
            if (!_tooSmallLogged)
            {
                _tooSmallLogged = true;
                Log($"Live detection: the game window ({width}x{height}) is too small to scan");
            }

            return false;
        }

        var now = _clock.NowMs;
        var updates = new List<IndexUpdate>(2);
        if (current is not null && !current.Geometry.Matches(width, height))
        {
            DropCopies();
            updates.Add(new ResetUpdate(PipelineGroup.Capture, now, _index.Current.Epoch));
            if (_lateNote.Active)
                updates.Add(new LateNoteUpdate(PipelineGroup.Capture, now, _index.Current.Epoch, true));
            if (_blankNote.Active)
                updates.Add(new BlankNoteUpdate(PipelineGroup.Capture, now, _index.Current.Epoch, true));
        }

        updates.Add(new SettingsUpdate(PipelineGroup.Capture, now, _index.Current.Epoch, boundary, width, height));
        _queue.Submit(updates);
        _environment = new PipelineEnvironment(created, boundary);
        _tooSmallLogged = false;
        return true;
    }

    private TraceLine RatesLine(TraceLine line, CpuUsage usage)
    {
        var rates = PipelineRates.Of(Rated(usage));
        return line.Str("cpuUsage", AppSettingsToml.CpuUsageText(usage))
            .Num("scanHz", rates.ScanHz).Num("plateHz", rates.PlateHz).Num("confirmedReadHz", rates.ConfirmedReadHz).Num("disputedReadHz", rates.DisputedReadHz)
            .Num("stoppedHz", rates.StoppedTrackHz).Num("confirmSpanMs", rates.ConfirmSpanMs)
            .Num("unnamedReadHz", rates.UnnamedReadHz).Int("finderBirthsPerPass", rates.FinderBirthsPerPass);
    }

    private void NoteTraceMode()
    {
        if (_trace is null)
            return;
        var mode = _overlay.CostRunParts is null ? _services.Settings.DeveloperTrace : TraceMode.Off;
        if (mode == _trace.Mode)
            return;
        if (_trace.IsOpen)
        {
            _trace.Write(TraceLine.Begin(_clock.NowMs, "cap", "trace").Str("mode", AppSettingsToml.TraceModeText(mode)).Text());
            if (mode == TraceMode.Off)
                _trace.Close();
        }

        _trace.Mode = mode;
    }

    private void NoteCpuUsage()
    {
        var usage = _services.Settings.CpuUsage;
        if (usage == _notedCpuUsage)
            return;
        _notedCpuUsage = usage;
        if (!_running)
            return;
        if (Trace("cap", "rates") is { } line)
            Emit(RatesLine(line, usage));
        if (AppVersion.Diagnostics)
            Log("Live detection: CPU Usage " + AppSettingsToml.CpuUsageText(usage) + ": " + PipelineRates.Of(Rated(usage)).Describe());
    }

    private void NotePacing(IFrameSource source)
    {
        var asked = source is WgcFrameSource wgc ? wgc.MinUpdateMs : double.NaN;
        if (_pacingNoted && asked.Equals(_notedMinUpdateMs))
            return;
        _pacingNoted = true;
        _notedMinUpdateMs = asked;
        if (Trace("cap", "pacing") is { } line)
            Emit(line.Num("minUpdateMs", asked));
    }

    private void TraceRunStart(PixelRect bounds, int colourSpace)
    {
        if (_trace is null)
            return;
        NoteTraceMode();
        if (!_trace.IsOpen && _trace.Mode != TraceMode.Off)
        {
            var header = RatesLine(TraceLine.Begin(_clock.NowMs, "cap", "session"), _services.Settings.CpuUsage)
                .Str("wall", DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture))
                .Str("version", AppVersion.Text)
                .Box("window", bounds)
                .Str("capture", AppSettingsToml.CaptureMethodText(_inUse.Method)).Str("captureWhy", _inUse.ReasonText)
                .Str("trace", AppSettingsToml.TraceModeText(_trace.Mode)).Bool("onDemand", OnDemand)
                .Num("lostAfterMs", _pipe.LostAfterMs).Num("maxLookAheadMs", _pipe.MaxLookAheadMs).Num("missCost", _pipe.MissCost)
                .Str("hdr", DisplayHdr.Text(colourSpace)).Int("colourSpace", colourSpace)
                .Text();
            _trace.Open(DateTime.Now, header);
        }

        if (Trace("cap", "run_start") is { } line)
            Emit(RatesLine(line.Box("window", bounds), _services.Settings.CpuUsage).Str("capture", AppSettingsToml.CaptureMethodText(_inUse.Method)).Str("captureWhy", _inUse.ReasonText).Str("trace", AppSettingsToml.TraceModeText(_trace.Mode)).Bool("onDemand", OnDemand).Str("wall", DateTimeOffset.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture))
                .Str("hdr", DisplayHdr.Text(colourSpace)).Int("colourSpace", colourSpace));
    }

    private void ClearBlankNoteWithoutNames()
    {
        if (!_services.Settings.NameTrackingDisabled || !_blankNote.Active)
            return;
        _blankNote.Reset();
        _queue.Submit(new IndexUpdate[] { new BlankNoteUpdate(PipelineGroup.Capture, _clock.NowMs, _index.Current.Epoch, false) });
    }

    private void CheckBlankPicture(CapturedFrame frame)
    {
        var now = _clock.NowMs;
        var first = !_services.Milestones.FrameSeen;
        if (!first && !_blankNote.Due(now))
            return;
        var brightest = BrightestColourValue(frame.ScanBuffer);
        if (first)
            _services.Milestones.FrameReceived(frame.WindowWidth, frame.WindowHeight, brightest);
        if (_services.Settings.NameTrackingDisabled)
            return;
        if (_blankNote.Update(now, brightest))
        {
            _queue.Submit(new IndexUpdate[] { new BlankNoteUpdate(PipelineGroup.Capture, now, _index.Current.Epoch, _blankNote.Active) });
            if (_blankNote.Active && !_blankLogged)
            {
                _blankLogged = true;
                Log("Live detection: the captured picture has been black for " + (LiveSettings.BlankNoteAfterMs / 1000) + " s; no names can be read");
            }
        }
    }

    private static double BrightestColourValue(Mat image)
    {
        var max = 0.0;
        using var channel = new Mat();
        for (var i = 0; i < Math.Min(3, image.Channels()); i++)
        {
            Cv2.ExtractChannel(image, channel, i);
            Cv2.MinMaxLoc(channel, out double _, out double value);
            max = Math.Max(max, value);
        }
        return max;
    }

}
