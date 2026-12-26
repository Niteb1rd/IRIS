using System.Diagnostics;
using System.Globalization;
using Iris.Core.Overlay;
using OpenCvSharp;

namespace Iris.Core.Pipeline;

public sealed partial class ScanWorker : IDisposable
{
    private sealed record PendingTick(long Tag, bool Paused = false, PixelRect? Scan = null, PixelRect? Mining = null, bool Window = false);

    private PipelineSettings _settings;
    private readonly PipelineStats? _stats;
    private readonly IUpdateSink _sink;
    private readonly IMonotonicClock _clock;
    private readonly ILog _log;

    public ILog? FaultLog { get; set; }

    private ILog Faults => FaultLog ?? _log;
    private readonly IClock _wall;
    private readonly Dictionary<int, int> _fails = new();
    private readonly Dictionary<int, int> _lost = new();
    private readonly HashSet<int> _seenConfirmed = new();
    private PendingTick? _pending;
    private double _shrinkUntilMs = double.NegativeInfinity;
    private long _tick;
    private int _epoch = int.MinValue;
    private long _frameSeq;
    private PipelineSettings _predict;
    private long _pixelCheckTicks, _pixelChecksTicks;
    private int? _checkBackground;

    public void UseRates(PipelineSettings settings) => _settings = settings;

    public ScanWorker(PipelineSettings settings, IUpdateSink sink, IMonotonicClock clock, PipelineStats? stats = null, ILog? log = null, IClock? wallClock = null)
    {
        _settings = settings;
        _predict = settings;
        _sink = sink;
        _clock = clock;
        _stats = stats;
        _log = log ?? NullLog.Instance;
        _wall = wallClock ?? SystemClock.Instance;
    }

    public ITraceSink? Trace { get; set; }

    public bool HasPending => _pending is not null;

    public bool NamesEnabled { get; set; } = true;

    public AssayInbox? Assay { get; set; }

    public bool AssayEnabled { get; set; }

    private int _windowMisses;
    private double _windowWaitMs;
    private double _windowRetryMs = double.NegativeInfinity;
    private bool _windowFaultLogged;

    private void WindowMissed(double nowMs)
    {
        if (++_windowMisses < _settings.AssayWindowMisses)
            return;
        _windowWaitMs = _windowWaitMs <= 0 ? _settings.AssayWindowFirstRetryMs : Math.Min(2.0 * _windowWaitMs, _settings.AssayWindowRetryMs);
        _windowRetryMs = nowMs + _windowWaitMs;
        if (_windowFaultLogged || _windowWaitMs < _settings.AssayWindowRetryMs)
            return;
        _windowFaultLogged = true;
        Faults.Write(_wall.UtcNow, string.Create(CultureInfo.InvariantCulture,
            $"Scan panel: IRIS gets no picture of the whole game window; it asks for one every {_settings.AssayWindowRetryMs / 1000.0:0} s, and the name scan goes on with its own area meanwhile"));
    }

    public bool Accepts(CapturedFrame frame)
    {
        if (_pending is not { } pending)
            return false;
        foreach (var region in frame.Regions)
            if (region.Requester == PipelineGroup.Scan && region.Tag == pending.Tag && region.OneTime)
                return true;
        return false;
    }

    public void Prepare(IndexSnapshot snapshot, PipelineEnvironment env, double nowMs)
    {
        var workStartMs = _clock.NowMs;
        SyncEpoch(snapshot);
        _predict = _settings.Adapt(snapshot.NominalFrameIntervalMs);
        if (_pending is not null)
            _stats?.AddSkipped(PipelineGroup.Scan);
        if (_pending is { Window: true })
            WindowMissed(nowMs);
        _tick++;
        var width = env.WindowWidth;
        var height = env.WindowHeight;
        var madeFrom = snapshot.NewFrameMs;
        var target = snapshot.NextFrameMs(nowMs);
        var expires = nowMs + RegionPlanner.OneTimeExpiryMs(_settings.ScanRequestMs, snapshot.NominalFrameIntervalMs, _settings);
        var epoch = snapshot.Epoch;
        var updates = new List<IndexUpdate>();
        var stamp = double.IsFinite(madeFrom) ? madeFrom : nowMs;

        var area = new PixelRect(env.Geometry.Capture.X, env.Geometry.Capture.Y, env.Geometry.Capture.Width, env.Geometry.Capture.Height);
        var paused = Undecided(snapshot, stamp) >= _settings.BirthPauseUndecided;
        if (paused)
            _stats?.AddScanPaused();
        var scanArea = paused || !NamesEnabled ? (PixelRect?)null : area;
        var miningArea = MiningSearchArea(snapshot, env);
        var window = AssayEnabled && Assay is not null && width > 0 && height > 0 && (_windowMisses < _settings.AssayWindowMisses || nowMs >= _windowRetryMs);
        if ((window ? new PixelRect(0, 0, width, height) : Union(scanArea, miningArea)) is { } copied)
            updates.Add(new RequestUpdate(
                PipelineGroup.Scan, madeFrom, epoch, 0, new RequestSpec(PipelineGroup.Scan, RequestKind.ScanArea, copied, _tick, madeFrom, nowMs, expires, true)));
        foreach (var marker in snapshot.Markers)
        {
            if (!NamesEnabled)
            {
                updates.Add(new EndUpdate(PipelineGroup.Scan, stamp, epoch, marker.Id, EndReason.NameTrackingOff));
                continue;
            }

            if ((RegionPlanner.Crop(marker, target, marker.Height * _settings.CheckMarginLines, width, height, _settings)
                 ?? RegionPlanner.Crop(AtLastLine(marker, target), target, marker.Height * _settings.CheckMarginLines, width, height, _settings)) is not { } crop)
                continue;
            updates.Add(new RequestUpdate(
                PipelineGroup.Scan, madeFrom, epoch, marker.Id,
                new RequestSpec(PipelineGroup.Scan, RequestKind.CheckCrop, RegionPlanner.ToPixelRect(crop), _tick, madeFrom, nowMs, expires, true)));
        }

        _pending = updates.OfType<RequestUpdate>().Any() ? new PendingTick(_tick, paused, scanArea, miningArea, window) : null;
        UpdateTiming.Send(_sink, updates, _clock, workStartMs, snapshot.NewFrameMs);
    }

    private static PixelRect? Union(PixelRect? a, PixelRect? b)
    {
        if (a is not { } first)
            return b;
        if (b is not { } second)
            return first;
        var left = Math.Min(first.X, second.X);
        var top = Math.Min(first.Y, second.Y);
        return new PixelRect(left, top, Math.Max(first.Right, second.Right) - left, Math.Max(first.Bottom, second.Bottom) - top);
    }

    private int Undecided(IndexSnapshot snapshot, double atMs)
    {
        var count = 0;
        foreach (var marker in snapshot.Markers)
            if (marker.Status == PlateStatus.Unconfirmed && atMs - marker.BornMs < _settings.BirthDecideMs)
                count++;
        return count;
    }

    private bool ScanShrunk(IndexSnapshot snapshot, double frameMs)
    {
        if (FinderArea.Busy(snapshot, frameMs, IndexModel.FreshnessLimitMs(snapshot, _settings)))
            _shrinkUntilMs = Math.Max(_shrinkUntilMs, frameMs + LiveSettings.ScanShrinkHoldMs);
        return frameMs < _shrinkUntilMs;
    }

    private bool PastPlateLimit(PixelRect line, IndexSnapshot snapshot, PipelineEnvironment env)
    {
        var confirmed = 0;
        var farthest = 0.0;
        double cx = env.WindowWidth / 2.0, cy = env.WindowHeight / 2.0;
        foreach (var marker in snapshot.Markers)
        {
            if (marker.Status != PlateStatus.Confirmed)
                continue;
            confirmed++;
            farthest = Math.Max(farthest, MarkerIndex.CentreDistance(marker.CentreX, marker.Top + marker.Height / 2.0, env.WindowWidth, env.WindowHeight));
        }

        if (confirmed < _settings.MaxConfirmedPlates)
            return false;
        double dx = line.X + line.Width / 2.0 - cx, dy = line.Y + line.Height / 2.0 - cy;
        return Math.Sqrt(dx * dx + dy * dy) >= farthest - _settings.ConfirmedCapMarginLines * line.Height;
    }

    private static MarkerRecord AtLastLine(MarkerRecord marker, double targetMs) =>
        marker with { LineMs = targetMs, Hist0 = null, Hist1 = null, Recent = Array.Empty<TrackSample>() };

    private List<PassMarker> PassMarkers(IndexSnapshot snapshot, double frameMs)
    {
        var markers = new List<PassMarker>(snapshot.Markers.Count);
        foreach (var marker in snapshot.Markers)
        {
            if (marker.NameRel is not { } rel)
            {
                markers.Add(new PassMarker(marker.Id, marker.Line, marker.Status, marker.LineMs));
                continue;
            }

            double centreX = marker.CentreX, top = marker.Top, atMs = marker.LineMs;
            foreach (var sample in marker.Recent)
            {
                if (Math.Abs(sample.Ms - frameMs) < Math.Abs(atMs - frameMs))
                    (centreX, top, atMs) = (sample.X, sample.Y, sample.Ms);
            }

            markers.Add(new PassMarker(marker.Id, marker.Line, marker.Status, marker.LineMs, marker.Name, NameBoxAt(rel, centreX, top), atMs));
        }

        return markers;
    }

    public void Process(IndexSnapshot snapshot, CapturedFrame frame, PipelineEnvironment env)
    {
        var workStartMs = _clock.NowMs;
        DropBirthOut();
        SyncEpoch(snapshot);
        if (_pending is not { } pending)
            return;
        _pending = null;
        _predict = _settings.Adapt(snapshot.NominalFrameIntervalMs);
        Forget(snapshot);
        foreach (var marker in snapshot.Markers)
        {
            if ((marker.MarkedConfirmed && _seenConfirmed.Add(marker.Id)) || (!marker.MarkedConfirmed && _seenConfirmed.Remove(marker.Id)))
            {
                _fails[marker.Id] = 0;
                _lost[marker.Id] = 0;
            }
        }

        var frameMs = frame.FrameMs;
        var epoch = snapshot.Epoch;
        var updates = new List<IndexUpdate>();
        _frameSeq = frame.Sequence;

        FrameRegion? copied = null;
        var checks = new List<FrameRegion>();
        foreach (var region in frame.Regions)
        {
            if (region.Requester != PipelineGroup.Scan || region.Tag != pending.Tag || !region.OneTime)
                continue;
            if (region.Kind == RequestKind.ScanArea)
                copied = region;
            else if (region.Kind == RequestKind.CheckCrop)
                checks.Add(region);
        }

        if (copied is not null && !frame.WaitForScan(_settings.ScanReadWaitMs))
        {
            _stats?.AddScanUnavailable();
            copied = null;
        }

        if (pending.Window)
        {
            if (copied is null)
                WindowMissed(_clock.NowMs);
            else
                (_windowMisses, _windowWaitMs) = (0, 0);
        }

        if (copied is not null && pending.Window && Assay is { } inbox && AssayEnabled
            && copied.Region == new OpenCvSharp.Rect(0, 0, env.WindowWidth, env.WindowHeight) && inbox.Wants(frameMs) && !inbox.Offer(frame, copied, epoch))
            _stats?.AddAssayPassedOver();

        var scan = copied is null || pending.Scan is not { } scanArea ? null
            : pending.Mining is null && !pending.Window ? copied : copied.Part(RegionPlanner.ToWindowRect(scanArea, env.WindowWidth, env.WindowHeight));
        var mining = copied is null || pending.Mining is not { } miningArea ? null
            : pending.Scan is null && !pending.Window ? copied : copied.Part(RegionPlanner.ToWindowRect(miningArea, env.WindowWidth, env.WindowHeight));
        double busyFromMs;
        try
        {
            if (mining is not null)
                SearchMining(snapshot, mining, copied!, frame, updates);

            busyFromMs = _clock.NowMs;
            var shrunk = scan is not null && ScanShrunk(snapshot, frameMs);
            if (scan is not null)
                ScanByFinder(snapshot, frame, scan, env, pending.Tag, shrunk, updates);
            else if (Trace.Line(_clock.NowMs, "scn", "scan") is { } none)
                Trace!.Write(none.Int("seq", frame.Sequence).Num("fms", frameMs).Int("tick", pending.Tag).Bool("noScanArea", true).Bool("paused", pending.Paused).Text());
        }
        finally
        {
            if (scan is not null && !ReferenceEquals(scan, copied))
                scan.Image.Dispose();
            if (mining is not null && !ReferenceEquals(mining, copied))
                mining.Image.Dispose();
        }

        var claimed = new List<PixelRect>();
        var checksStarted = Stopwatch.GetTimestamp();
        var checkCount = 0;
        var eachMs = new List<double>();
        _pixelChecksTicks = 0;
        foreach (var region in checks.OrderBy(r => r.MarkerId))
        {
            if (snapshot.Find(region.MarkerId) is not { } marker || region.Image.Empty())
                continue;
            var checkStarted = Stopwatch.GetTimestamp();
            RunCheck(marker, region, frameMs, epoch, snapshot, claimed, updates);
            eachMs.Add(Ms(Stopwatch.GetTimestamp() - checkStarted - _pixelCheckTicks));
            _pixelChecksTicks += _pixelCheckTicks;
            checkCount++;
        }

        if (checkCount > 0)
        {
            var checksMs = Ms(Stopwatch.GetTimestamp() - checksStarted - _pixelChecksTicks);
            _stats?.AddScanChecks(checksMs, eachMs);
            if (Trace.Line(_clock.NowMs, "scn", "checks") is { } line)
                Trace!.Write(line.Int("seq", frame.Sequence).Num("fms", frameMs).Int("tick", pending.Tag).Int("checks", checkCount).Num("ms", checksMs, 2)
                    .Num("eachMaxMs", eachMs.Max(), 2).Text());
        }

        UpdateTiming.Send(_sink, updates, _clock, workStartMs, snapshot.NewFrameMs);
        SendBirthCrops();
        if (_clock.NowMs - busyFromMs > LiveSettings.ScanShrinkTickMs)
            _shrinkUntilMs = Math.Max(_shrinkUntilMs, frameMs + LiveSettings.ScanShrinkHoldMs);
    }

    private static double Ms(long stopwatchTicks) => stopwatchTicks * 1000.0 / Stopwatch.Frequency;

    private RequestSpec FirstRequest(PixelRect line, double frameMs, IndexSnapshot snapshot, PipelineEnvironment env, double nowMs)
    {
        var born = MarkerRecord.Born(0, line, frameMs);
        var region = RegionPlanner.Patch(born, frameMs + snapshot.NominalFrameIntervalMs, 0.0, line.Height * _settings.FirstRegionMarginLines, env.WindowWidth, env.WindowHeight, _settings, out _);
        if (region is { } planned)
            region = TrackingWorker.WithFinderWindow(planned, born, frameMs, snapshot.NominalFrameIntervalMs, env.WindowWidth, env.WindowHeight, _settings);
        var rect = region is { } r ? RegionPlanner.ToPixelRect(r) : line;
        return new RequestSpec(PipelineGroup.Scan, RequestKind.FirstRegion, rect, _tick, frameMs, nowMs, frameMs + RegionPlanner.OneTimeExpiryMs(_settings.FirstRequestMs, snapshot.NominalFrameIntervalMs, _settings), false);
    }

    private void End(int id, double frameMs, int epoch, List<IndexUpdate> updates, bool unconfirmedOnly = false)
    {
        updates.Add(new EndUpdate(PipelineGroup.Scan, frameMs, epoch, id, EndReason.MarkerCheck, unconfirmedOnly));
        if (Trace.Line(_clock.NowMs, "scn", "end") is { } traced)
            Trace!.Write(traced.Int("seq", _frameSeq).Num("fms", frameMs).Int("mid", id).Int("fails", _fails.GetValueOrDefault(id)).Int("noTrack", _lost.GetValueOrDefault(id)).Text());
    }

    private void SyncEpoch(IndexSnapshot snapshot)
    {
        if (snapshot.Epoch == _epoch)
            return;
        _epoch = snapshot.Epoch;
        _pending = null;
        (_windowMisses, _windowWaitMs) = (0, 0);
        _windowRetryMs = double.NegativeInfinity;
        _fails.Clear();
        _lost.Clear();
        _seenConfirmed.Clear();
        _shrinkUntilMs = double.NegativeInfinity;
        ResetFinder();
    }

    private void Forget(IndexSnapshot snapshot)
    {
        var alive = snapshot.Markers.Select(m => m.Id).ToHashSet();
        foreach (var id in _fails.Keys.Where(id => !alive.Contains(id)).ToList())
            _fails.Remove(id);
        foreach (var id in _lost.Keys.Where(id => !alive.Contains(id)).ToList())
            _lost.Remove(id);
        _seenConfirmed.RemoveWhere(id => !alive.Contains(id));
    }

    public void Dispose()
    {
        DropBirthOut();
    }
}
