
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Threading;
using Iris.Core;
using Iris.Core.Assay;
using Iris.Core.Config;
using Iris.Core.Lookup;
using Iris.Core.Detection;
using Iris.Core.Mining;
using Iris.Core.Pipeline;
using Iris.Core.Overlay;
using Iris.Core.Telemetry;
using OpenCvSharp;

namespace Iris.App.Services;

public sealed partial class LiveDetectionService
{
    private void IndexLoop()
    {
        RegisterCpu(PipelineGroup.Index);
        string? lastProblem = null;
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                _queue.Wait(LiveSettings.WorkerIdleWaitMs);
                var snapshot = _queue.Pump();
                if (snapshot is null)
                    continue;
                foreach (var text in _counters.TakeTexts())
                    Log("Live detection: an update was rejected as older than the stored value: " + text);
                Notify(snapshot);
                if (!_services.Milestones.PipelineDone)
                    NoteMilestones(snapshot);
                lastProblem = null;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                var text = ex.GetType().Name + ": " + ex.Message;
                if (text != lastProblem)
                {
                    lastProblem = text;
                    Log($"Live detection: the index thread failed ({text}); it is tried again at the next update");
                }
            }
        }
    }

    private void NoteMilestones(IndexSnapshot snapshot)
    {
        if (snapshot.Markers.Count == 0)
            return;
        _services.Milestones.PlateFound();
        foreach (var marker in snapshot.Markers)
        {
            if (marker.Status == PlateStatus.Confirmed)
            {
                _services.Milestones.NameConfirmed();
                return;
            }
        }
    }

    private void Notify(IndexSnapshot snapshot)
    {
        var at = _clock.NowMs;
        var settings = _services.Settings;
        var model = IndexModel.ModelAt(snapshot, at, _pipe, _live, _lastShown, settings.TrackingLossDisplaySeconds * 1000.0,
            diagnostic: _services.IsDiagnosticViewOn, brackets: !settings.NameBracketsDisabled, panel: !settings.InfoPanelDisabled);
        _services.Notifications.Feed(model.Brackets, snapshot.Mining, snapshot.Assay, at);
        var stalled = at - _lastIndexPublishMs > IndexModel.FreshnessLimitMs(snapshot, _pipe) && (model.Brackets.Count > 0 || model.Mining is not null);
        _lastIndexPublishMs = at;
        var last = _lastShown;
        _lastShown = model;
        if (!stalled && (model.Brackets.Count > 0) == _overlay.BracketsShown && ReferenceEquals(model.Panel, last.Panel) && model.Note == last.Note
            && Equals(model.Mining, last.Mining))
            return;
        if (Interlocked.Exchange(ref _notifyPending, 1) == 0)
            _dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(DeliverChange));
    }

    private void DeliverChange()
    {
        Interlocked.Exchange(ref _notifyPending, 0);
        if (!_disposed)
            _overlay.LiveChanged();
    }

    private void RunWorker(string name, PipelineGroup group, Action step)
    {
        RegisterCpu(group);
        string? lastProblem = null;
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                step();
                lastProblem = null;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                var text = ex.GetType().Name + ": " + ex.Message;
                if (text != lastProblem)
                {
                    lastProblem = text;
                    Log($"Live detection: the {name} worker failed ({text}); it is tried again at the next step");
                }

                _stop.Token.WaitHandle.WaitOne(LiveSettings.WorkerErrorPauseMs);
            }
        }
    }

    private bool Ready(out PipelineEnvironment environment)
    {
        environment = _environment!;
        return _running && _environment is not null;
    }

    private void TrackingLoop()
    {
        using var subscription = _index.Subscribe(IndexTrigger.NewFrame);
        TrackingWorker? worker = null;
        var height = 0;
        var usage = CpuUsage.Normal;
        long lastSequence = 0;
        try
        {
            RunWorker("tracking", PipelineGroup.Tracking, () =>
            {
                subscription.Wait(LiveSettings.WorkerIdleWaitMs);
                if (!Ready(out var env))
                    return;
                if (worker is null || height != env.WindowHeight)
                {
                    worker?.Dispose();
                    usage = _services.Settings.CpuUsage;
                    worker = new TrackingWorker(Rated(usage), _queue, _clock, _stats)
                    {
                        Trace = _trace,
                        Finder = _liveFinder is { } live ? new FinderPass(live.File, live.Name, live.Calibration) : null,
                        FinderFailed = text => Log("Finder tracking failed, no plate is tracked from now on: " + text),
                    };
                    height = env.WindowHeight;
                }
                else if (_services.Settings.CpuUsage != usage)
                {
                    usage = _services.Settings.CpuUsage;
                    worker.UseRates(Rated(usage));
                }

                var frame = _frames.TakeNewest();
                if (frame is null)
                    return;
                try
                {
                    if (frame.Sequence == lastSequence)
                        return;
                    lastSequence = frame.Sequence;
                    worker.Process(_index.Current, frame, env);
                }
                finally
                {
                    frame.Release();
                }
            });
        }
        finally
        {
            worker?.Dispose();
        }
    }

    private void StoppedLoop()
    {
        using var subscription = _index.Subscribe(IndexTrigger.NewFrame);
        StoppedWorker? worker = null;
        var height = 0;
        var usage = CpuUsage.Normal;
        long lastSequence = 0;
        try
        {
            RunWorker("stopped", PipelineGroup.Stopped, () =>
            {
                subscription.Wait(LiveSettings.WorkerIdleWaitMs);
                if (!Ready(out var env))
                    return;
                if (worker is null || height != env.WindowHeight)
                {
                    worker?.Dispose();
                    usage = _services.Settings.CpuUsage;
                    worker = new StoppedWorker(Rated(usage), _queue, _clock) { Trace = _trace };
                    height = env.WindowHeight;
                }
                else if (_services.Settings.CpuUsage != usage)
                {
                    usage = _services.Settings.CpuUsage;
                    worker.UseRates(Rated(usage));
                }

                var frame = _frames.TakeNewest();
                if (frame is null)
                    return;
                try
                {
                    if (frame.Sequence == lastSequence)
                        return;
                    lastSequence = frame.Sequence;
                    if (worker.Offer(frame.FrameMs))
                        worker.Process(_index.Current, frame, env);
                }
                finally
                {
                    frame.Release();
                }
            });
        }
        finally
        {
            worker?.Dispose();
        }
    }

    private static int WaitMs(RateClock clock, double now) =>
        double.IsNegativeInfinity(clock.NextDueMs) ? LiveSettings.WorkerIdleWaitMs : (int)Math.Clamp(Math.Ceiling(clock.NextDueMs - now), 1.0, LiveSettings.WorkerMaxWaitMs);

    private void ReadsLoop()
    {
        using var subscription = _index.Subscribe(IndexTrigger.NewFrame);
        var usage = _services.Settings.CpuUsage;
        var rate = new RateClock(Rated(usage).PlateHz);
        ReadsWorker? worker = null;
        PixelReadPath? pixel = null;
        var engineRetryAtMs = 0.0;
        var engineFailures = 0;
        string? lastEngineProblem = null;
        var readsOwed = false;
        try
        {
            RunWorker("reads", PipelineGroup.Reads, () =>
            {
                if (!Ready(out var env))
                {
                    rate.Reset();
                    subscription.Wait(LiveSettings.WorkerIdleWaitMs);
                    return;
                }

                if (worker is null)
                {
                    if (_clock.NowMs < engineRetryAtMs)
                    {
                        subscription.Wait(LiveSettings.WorkerIdleWaitMs);
                        return;
                    }

                    try
                    {
                        worker = StartReads(Rated(usage));
                        pixel ??= LoadPixelPath();
                        worker.Pixel = pixel;
                        worker.BirthCrops = _birthCrops;
                        engineFailures = 0;
                        lastEngineProblem = null;
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        var retryMs = LiveSettings.EngineRetryBackoffMs[Math.Min(engineFailures, LiveSettings.EngineRetryBackoffMs.Count - 1)];
                        engineFailures++;
                        var problem = ex.GetType().Name + ": " + ex.Message;
                        if (problem != lastEngineProblem)
                        {
                            lastEngineProblem = problem;
                            Log("Live detection could not start (" + problem + "); trying again in " + retryMs / 1000 + " s, then less often while it keeps failing");
                        }

                        engineRetryAtMs = _clock.NowMs + retryMs;
                        return;
                    }
                }

                worker.PublishProgress = _services.IsDiagnosticViewOn;
                if (_services.Settings.CpuUsage != usage)
                {
                    usage = _services.Settings.CpuUsage;
                    worker.UseRates(Rated(usage));
                    rate = new RateClock(Rated(usage).PlateHz);
                }

                var config = _services.CurrentConfig;
                var before = _index.Current;
                if (worker.HasPending && _frames.TakeNewestWith(PipelineGroup.Reads) is { } frame)
                {
                    try
                    {
                        if (worker.Accepts(frame))
                            worker.Process(_index.Current, frame, env, config);
                    }
                    finally
                    {
                        frame.Release();
                    }
                }

                var now = _clock.NowMs;
                if (_index.Current.Epoch == before.Epoch && (rate.TryTick(now, out _) || (readsOwed && !worker.HasPending)))
                    readsOwed = !worker.Prepare(before, env, now, config);

                subscription.Wait(WaitMs(rate, _clock.NowMs));
            });
        }
        finally
        {
            worker?.DropAllKept();
            worker?.DropBirthCrops();
            _birthCrops.Clear();
            pixel?.Dispose();
        }
    }

    private PixelReadPath? LoadPixelPath(bool forChecks = false)
    {
        if (_liveFinder is not { } finder)
            return null;
        PixelReader reader;
        try
        {
            reader = ShippedModels.LoadReader();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log((forChecks ? "Pixel checks" : "Pixel read path") + ": off (" + ex.GetType().Name + ": " + ex.Message + ")");
            return null;
        }

        var path = new PixelReadPath(new FinderPass(finder.File, finder.Name, finder.Calibration), reader, ShippedModels.ReaderName);
        if (forChecks)
        {
            Log("Pixel checks: " + ShippedModels.ReaderName + " on finder " + finder.Name + " windows at every marker's check: the finder's plate on its line with its distance box read as a distance by the reader passes, for an unconfirmed or unclear marker only with a name row (a confirmed plate's own name read there passes too)");
            return path;
        }

        Log("Pixel read path: " + ShippedModels.ReaderName + " (" + reader.Arithmetic + ") reads unconfirmed plates on finder " + finder.Name
            + " windows, its distance reads decide the distance line, and it reads confirmed plates' identity on finder windows (their name offsets follow the agreeing reads)");
        return path;
    }

    private void CacheLoop()
    {
        using var subscription = _index.Subscribe(IndexTrigger.NameConfirmed | IndexTrigger.SettingsChanged);
        var cts = CancellationTokenSource.CreateLinkedTokenSource(_services.ShutdownToken, _stop.Token);
        var worker = new CacheWorker(
            new RefresherNameSource(_services.Database, _services.Refresher, _services.Clock), _sessionNames, _queue, _live, DiagnosticLog, _services.Clock) { Trace = _trace };
        try
        {
            var handles = new[] { subscription.Handle, worker.Signal, _stop.Token.WaitHandle };
            RunWorker("cache", PipelineGroup.Cache, () =>
            {
                if (_running)
                    worker.Step(_index.Current, _services.CurrentConfig, _clock.NowMs, cts.Token);
                WaitHandle.WaitAny(handles, LiveSettings.WorkerIdleWaitMs);
            });
        }
        finally
        {
            try
            {
                cts.Cancel();
                worker.Running?.Wait(TimeSpan.FromSeconds(2));
            }
            catch (Exception ex) when (ex is AggregateException or ObjectDisposedException)
            {
            }

            worker.Dispose();
            cts.Dispose();
        }
    }

    private void ScanLoop()
    {
        using var subscription = _index.Subscribe(IndexTrigger.NewFrame);
        var usage = _services.Settings.CpuUsage;
        var rate = new RateClock(Rated(usage).ScanHz);
        ScanWorker? worker = null;
        MiningSignalReader? miningReader = null;
        var finder = _liveFinder is { } live ? new FinderPass(live.File, live.Name, live.Calibration) : null;
        PixelReadPath? checkPath = null;
        var checkPathTried = false;
        try
        {
            RunWorker("scan", PipelineGroup.Scan, () =>
            {
                if (!Ready(out var env))
                {
                    rate.Reset();
                    _tracedSeatMode = null;
                    subscription.Wait(LiveSettings.WorkerIdleWaitMs);
                    return;
                }

                if (worker is null)
                {
                    miningReader ??= NewMiningReader("scan");
                    worker = new ScanWorker(Rated(usage), _queue, _clock, _stats, DiagnosticLog, _services.Clock)
                    {
                        Trace = _trace, Mining = miningReader, MiningTables = _miningTables, MiningLocked = OnMiningLocked,
                        Finder = finder, BirthCrops = finder is null ? null : _birthCrops, FaultLog = _services.Log, Assay = _assayInbox,
                    };
                    if (AppVersion.Diagnostics)
                    {
                        worker.KeepLockCrop = KeepMiningCrop;
                        worker.LockCropBoundary = DefaultMiningBoundary();
                    }

                    if (!checkPathTried)
                    {
                        checkPathTried = true;
                        try
                        {
                            checkPath = LoadPixelPath(forChecks: true);
                        }
                        catch (Exception ex) when (ex is not OutOfMemoryException)
                        {
                            Log("Pixel checks: off (" + ex.GetType().Name + ": " + ex.Message + ")");
                        }

                        if (checkPath is null)
                            Log("Pixel checks: none: every marker fails its checks and ends");
                        worker.CheckPath = checkPath;
                    }
                }

                if (_services.Settings.CpuUsage != usage)
                {
                    usage = _services.Settings.CpuUsage;
                    worker.UseRates(Rated(usage));
                    rate = new RateClock(Rated(usage).ScanHz);
                }

                var now = _clock.NowMs;
                var settings = _services.Settings;
                worker.MiningEnabled = SignalEnabled;
                worker.AssayEnabled = AssayEnabled;
                TraceSeatMode(worker.MiningEnabled, worker.AssayEnabled);
                worker.GameFovDegrees = _overlay.GameFovDegrees;
                worker.NamesEnabled = !settings.NameTrackingDisabled;
                worker.MiningBoundary = (settings.MiningBoundaryTopPx, settings.MiningBoundaryBottomPx, settings.MiningBoundaryWidthPx);
                if (rate.TryTick(now, out _))
                    worker.Prepare(_index.Current, env, now);
                if (worker.HasPending && _frames.TakeNewestWith(PipelineGroup.Scan) is { } frame)
                {
                    try
                    {
                        if (worker.Accepts(frame))
                            worker.Process(_index.Current, frame, env);
                    }
                    finally
                    {
                        frame.Release();
                    }
                }

                subscription.Wait(WaitMs(rate, _clock.NowMs));
            });
        }
        finally
        {
            worker?.Dispose();
            miningReader?.Dispose();
            finder?.Dispose();
            checkPath?.Dispose();
        }
    }

    private bool MiningEnabled => !_services.IsOverlayDisabled && !_services.Settings.MiningDisabled;

    private bool SignalEnabled => MiningEnabled && MiningGate.Signal(_services.LatestTelemetry());

    private bool AssayEnabled =>
        MiningEnabled && !_assayFailed && _services.SoundSettings.HearsQualityRule(_services.Settings.SoundVolumePercent) && MiningGate.ScanPanel(_services.LatestTelemetry());

    private bool PictureNeeded => !_services.Settings.NameTrackingDisabled || SignalEnabled || AssayEnabled;

    private (OperatorMode? Mode, bool Signal, bool Panel)? _tracedSeatMode;

    private void TraceSeatMode(bool signal, bool panel)
    {
        (OperatorMode? Mode, bool Signal, bool Panel) now = (_services.LatestTelemetry()?.OperatorMode, signal, panel);
        if (_tracedSeatMode == now || Trace("scn", "mode") is not { } line)
            return;
        _tracedSeatMode = now;
        Emit(line.Str("seat", now.Mode?.ToString()).Bool("signal", signal).Bool("panel", panel));
    }

    private volatile bool _assayFailed;

    private void AssayLoop()
    {
        AssayWorker? worker = null;
        try
        {
            RunWorker("assay", PipelineGroup.Assay, () =>
            {
                var running = Ready(out _);
                if (!running || !AssayEnabled)
                {
                    if (worker is null)
                        _assayInbox.Clear();
                    else if (running)
                        worker.Idle(_index.Current.Epoch);
                    else
                        worker.Rest();
                    _stop.Token.WaitHandle.WaitOne(LiveSettings.WorkerIdleWaitMs);
                    return;
                }

                if (worker is null)
                {
                    try
                    {
                        worker = new AssayWorker(ShippedModels.LoadAssayChain(), _assayInbox, _queue, _clock, _stats) { Trace = _trace, Counted = OnAssayCounted };
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        _assayFailed = true;
                        Log("Scan panel: off, its networks could not be loaded (" + ex.GetType().Name + ": " + ex.Message + ")");
                        return;
                    }

                    if (AppVersion.Diagnostics)
                        worker.KeepPanel = KeepAssayPanel;
                }

                worker.Step(LiveSettings.WorkerIdleWaitMs);
            });
        }
        finally
        {
            worker?.Dispose();
        }
    }

    private void OnAssayCounted(AssayState state)
    {
        _services.Milestones.ScanPanelRead(state.Quality);
        DiagnosticLog?.Write(_services.Clock.UtcNow, string.Create(CultureInfo.InvariantCulture, $"Scan panel: highest quality {state.Quality}"));
    }

    private static (int TopPx, int BottomPx, int WidthPx) DefaultMiningBoundary()
    {
        var defaults = AppSettings.Defaults;
        return (defaults.MiningBoundaryTopPx, defaults.MiningBoundaryBottomPx, defaults.MiningBoundaryWidthPx);
    }

    private void MiningLoop()
    {
        using var subscription = _index.Subscribe(IndexTrigger.NewFrame);
        var rateHz = _mining.LockHz;
        var rate = new RateClock(rateHz);
        MiningSignalReader? reader = null;
        MiningWorker? worker = null;
        ThreadCpuMeter? cpu = null;
        var cpuSinceMs = double.NaN;
        try
        {
            RunWorker("mining", PipelineGroup.Mining, () =>
            {
                var env = _environment;
                if (!_running || env is null)
                {
                    rate.Reset();
                    subscription.Wait(LiveSettings.WorkerIdleWaitMs);
                    return;
                }

                reader ??= NewMiningReader("mining");
                worker ??= new MiningWorker(_mining, reader, _miningTables, _queue, _clock, _stats)
                {
                    Trace = _trace, Changed = OnMiningChanged, KeepCrop = AppVersion.Diagnostics ? KeepMiningCrop : null,
                    KeepLoss = AppVersion.Diagnostics ? KeepLossGroup : null,
                };
                worker.TrackMaxHz = _mining.TrackMaxHz(_services.Settings.CpuUsage);
                worker.ReadHz = _mining.ReadMaxHz(_services.Settings.CpuUsage);
                var wantedHz = Math.Min(MiningLockHz(_index.Current), Math.Max(_mining.LockHz, worker.TrackMaxHz));
                if (Math.Abs(wantedHz - rateHz) >= _mining.LockRateStepHz)
                {
                    rateHz = wantedHz;
                    rate = new RateClock(rateHz);
                }

                worker.GameFovDegrees = _overlay.GameFovDegrees;
                var now = _clock.NowMs;
                if (rate.TryTick(now, out _))
                    worker.Prepare(_index.Current, env, now, SignalEnabled);
                if (worker.HasPending && _frames.TakeNewest() is { } frame)
                {
                    try
                    {
                        if (worker.Accepts(frame))
                            worker.Process(_index.Current, frame);
                    }
                    finally
                    {
                        frame.Release();
                    }
                }

                cpuSinceMs = TraceMiningCpu(worker, ref cpu, cpuSinceMs);
                subscription.Wait(WaitMs(rate, _clock.NowMs));
            });
        }
        finally
        {
            cpu?.Dispose();
            worker?.Dispose();
            reader?.Dispose();
        }
    }

    private MiningSignalReader NewMiningReader(string thread)
    {
        (FinderFile File, QuantCalibration Calibration)? finder = null;
        MiningBoxReader? reader = null;
        try
        {
            finder = ShippedModels.LoadMiningFinder();
            reader = ShippedModels.LoadMiningReader();
            DiagnosticLog?.Write(_services.Clock.UtcNow,
                $"Mining: finder {ShippedModels.MiningFinderName} and reader {ShippedModels.MiningReaderName} loaded on the {thread} thread (reader {reader.Arithmetic})");
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or IOException or FormatException or System.Text.Json.JsonException)
        {
            _services.Log.Write(_services.Clock.UtcNow,
                $"Mining: {(finder is null ? ShippedModels.MiningFinderName : ShippedModels.MiningReaderName)} not loaded on the {thread} thread, no mining labels: {ex.Message}");
        }

        return new MiningSignalReader(_mining, finder, reader) { Failed = part => OnMiningPartFailed(thread, part) };
    }

    private void OnMiningPartFailed(string thread, string part) =>
        _services.Log.Write(_services.Clock.UtcNow,
            $"Mining: {(part == "finder" ? ShippedModels.MiningFinderName : ShippedModels.MiningReaderName)} failed on the {thread} thread and was turned off, no mining labels");

    private double TraceMiningCpu(MiningWorker worker, ref ThreadCpuMeter? cpu, double sinceMs)
    {
        if (_trace is not { Enabled: true } trace || !trace.Takes("mng", "cpu"))
            return double.NaN;
        var now = _clock.NowMs;
        if (double.IsNaN(sinceMs))
        {
            cpu ??= ThreadCpuMeter.ForCurrentThread();
            cpu?.TakeDeltaMs();
            worker.TakeWork();
            return now;
        }

        if (now - sinceMs < _mining.CpuTraceMs)
            return sinceMs;
        var cpuMs = cpu?.TakeDeltaMs() ?? double.NaN;
        var (looks, reads, finderMs, readMs) = worker.TakeWork();
        if (looks > 0 && trace.Line(now, "mng", "cpu") is { } line)
            trace.Write(line.Num("spanMs", now - sinceMs, 0).Num("cpuMs", cpuMs, 1).Num("share", cpuMs / (now - sinceMs) * 100.0, 2).Int("looks", looks)
                .Int("reads", reads).Num("fndMs", finderMs / looks, 2).Num("rdMs", reads > 0 ? readMs / reads : double.NaN, 2).Text());
        return now;
    }

    private double MiningLockHz(IndexSnapshot snapshot) => Math.Max(_mining.LockHz, 1000.0 / snapshot.NominalFrameIntervalMs);

    private void OnMiningLocked(SignalRead read, string? label)
    {
        var text = read.Text.Length == 0 ? "?" : read.Text;
        _services.Milestones.MiningSignalFound(text);
        DiagnosticLog?.Write(_services.Clock.UtcNow, $"Mining: signal found: {text} ({read.State}) -> {label ?? "no label"}");
    }

    private void OnMiningChanged(SignalRead read, MiningState? state)
    {
        if (DiagnosticLog is not { } log)
            return;
        log.Write(_services.Clock.UtcNow, state is null
            ? "Mining: signal gone, lock ended"
            : $"Mining: label {(state.Label is null ? "cleared" : "\"" + state.Label + "\"")} (read {read.Text}, {read.State})");
    }

    private ReadsWorker StartReads(PipelineSettings rated)
    {
        var judge = new PlateNameJudge(
            _services.Exclusions, _sessionExclusions, LookupCachedOrgs, (sid, handle) => _services.Database.IsOrgMember(sid, handle), _live);
        return new ReadsWorker(rated, judge, _sessionExclusions, _queue, _clock, _sessionNames, _stats, DiagnosticLog, _services.Clock)
        {
            Trace = _trace, KeepCrop = AppVersion.Diagnostics ? KeepReadCrop : null, KeepVerifiedCrop = AppVersion.Diagnostics ? KeepVerifiedReadCrop : null,
            FaultLog = _services.Log,
        };
    }

    private IReadOnlyList<OrgMembership>? LookupCachedOrgs(string handle) => _services.Database.GetPlayer(handle)?.Orgs;
}
