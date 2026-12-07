using System.Diagnostics;
using Iris.Core.Overlay;

namespace Iris.Core.Pipeline;

public sealed partial class TrackingWorker : IDisposable
{
    private PipelineSettings _settings;
    private readonly PipelineStats? _stats;
    private readonly IUpdateSink _sink;
    private readonly IMonotonicClock _clock;
    private readonly Dictionary<int, bool> _matched = new();
    private readonly HashSet<int> _newbornEnded = new();
    private readonly List<double> _durations = new();
    private int _epoch = int.MinValue;
    private double _lastFrameMs = double.NegativeInfinity;

    public ITraceSink? Trace { get; set; }

    public TrackingWorker(PipelineSettings settings, IUpdateSink sink, IMonotonicClock clock, PipelineStats? stats = null)
    {
        _settings = settings;
        _sink = sink;
        _clock = clock;
        _stats = stats;
    }

    public void UseRates(PipelineSettings settings) => _settings = settings;

    public bool Process(IndexSnapshot snapshot, CapturedFrame frame, PipelineEnvironment env)
    {
        if (snapshot.Epoch != _epoch)
        {
            _epoch = snapshot.Epoch;
            _matched.Clear();
            _lastFrameMs = double.NegativeInfinity;
            _durations.Clear();
            ClearFollows();
            _finderShape.Clear();
            _finderLostLook.Clear();
            _newbornEnded.Clear();
        }

        if (!(frame.FrameMs > _lastFrameMs))
            return false;
        _lastFrameMs = frame.FrameMs;

        var started = Stopwatch.GetTimestamp();
        var workStartMs = _clock.NowMs;
        var frameMs = frame.FrameMs;
        var width = env.WindowWidth;
        var height = env.WindowHeight;
        var interval = snapshot.NominalFrameIntervalMs;
        var settings = _settings.Adapt(interval);
        _intervalMs = interval;
        var epoch = snapshot.Epoch;

        var tracked = snapshot.Markers.Where(m => m.Status != PlateStatus.Stopped).ToList();
        var regions = new Dictionary<int, FrameRegion>();
        foreach (var region in frame.Regions)
        {
            if (region.MarkerId <= 0 || !IsTrackingRegion(region))
                continue;
            if (!regions.ContainsKey(region.MarkerId) || region.Kind == RequestKind.TrackingRegion)
                regions[region.MarkerId] = region;
        }

        var claimed = new List<PixelRect>();
        foreach (var marker in tracked)
            if (!regions.ContainsKey(marker.Id) && _matched.GetValueOrDefault(marker.Id, true))
                claimed.Add(marker.Line);

        var updates = new List<IndexUpdate>();
        var current = new Dictionary<int, MarkerRecord>();
        var handled = new Dictionary<int, FrameRegion>();
        long findTicks = 0;
        _followHits.Clear();
        _followWhy.Clear();
        _followMatched.Clear();
        _followEligible = 0;
        _finderSteps.Clear();
        _finderHits.Clear();
        _finderLostSkipped = 0;
        _finderMs = 0.0;
        var newborns = new HashSet<int>();
        var predicted = tracked.Select(m => (m.Id, Box: PredictedLine(m, frameMs, settings))).ToList();
        var neighbours = snapshot.Markers.Select(m => (m.Id, Box: PredictedLine(m, frameMs, settings))).ToList();
        var finderOn = FinderOn(height, settings);
        foreach (var marker in tracked.OrderBy(m => m.Id))
        {
            if (_newbornEnded.Contains(marker.Id))
                continue;
            current[marker.Id] = marker;
            if (!finderOn)
                continue;
            var lost = marker.IsLost(frameMs, settings);
            if (FinderSkipsLost(marker, lost, frameMs, settings))
            {
                _finderLostSkipped++;
                continue;
            }

            if (!regions.TryGetValue(marker.Id, out var region) || region.Image.Empty())
                continue;

            var (px, py, margin, _) = marker.Predict(frameMs, settings);
            if (settings.NewbornMissEnds && marker.Hist1 is null && !_matched.ContainsKey(marker.Id) && marker.Status != PlateStatus.Confirmed)
            {
                newborns.Add(marker.Id);
                margin *= settings.NewbornGateScale;
            }

            handled[marker.Id] = region;
            var findStarted = Stopwatch.GetTimestamp();
            if (settings.FollowEvery > 1 && TryFollow(marker, region, px, py, margin, lost, frameMs, interval, settings, predicted) is { } follow)
            {
                findTicks += Stopwatch.GetTimestamp() - findStarted;
                _followHits.Add(new FollowHit(marker, px, py, margin, follow.Window, lost, follow.Box, follow.CentreX, follow.Top, follow.Score));
                claimed.Add(follow.Box);
                continue;
            }

            _followRun[marker.Id] = 0;
            var look = lost && !marker.MovedUnseen;
            var reach = look ? marker.Predict(frameMs, settings, lostGrowth: false).Margin * (newborns.Contains(marker.Id) ? settings.NewbornGateScale : 1.0) : margin;
            _finderSteps.Add(new FinderStep(marker, region, px, py, reach, lost, NearAnother(marker, px, py, reach, neighbours, settings), frameMs, look));
            findTicks += Stopwatch.GetTimestamp() - findStarted;
        }

        var finderStarted = Stopwatch.GetTimestamp();
        RunFinderSteps(claimed, height, settings);
        findTicks += Stopwatch.GetTimestamp() - finderStarted;

        var tracing = Trace is { Enabled: true } trace && trace.Takes("trk", "mk");
        var missed = new List<int>();

        foreach (var hit in _followHits)
        {
            var marker = hit.Marker;
            var background = tracing ? Background(marker, handled[marker.Id]) : null;
            current[marker.Id] = marker.AfterHit(frameMs, hit.CentreX, hit.Top, marker.Width, marker.DistanceWidth);
            var predictedCentre = hit.PredictedX + marker.Width / 2.0;
            var error = Math.Sqrt((hit.CentreX - predictedCentre) * (hit.CentreX - predictedCentre) + (hit.Top - hit.PredictedY) * (hit.Top - hit.PredictedY));
            updates.Add(new TrackingHitUpdate(PipelineGroup.Tracking, frameMs, epoch, marker.Id, hit.CentreX, hit.Top, marker.Width, marker.DistanceWidth, error));
            _matched[marker.Id] = true;
            if (tracing)
                TraceFollow(frame, hit, handled[marker.Id].Kind, background);
        }

        var (confirmedAttempts, confirmedFound, attempts, found) = _finderSteps.Count > 0 || _finderLostSkipped > 0
            ? SendFinderResults(frame, snapshot, current, updates, missed, height, settings, tracing)
            : (0, 0, 0, 0);
        _stats?.AddFollows(_followHits.Count, _followEligible);

        var ended = new HashSet<int>();
        if (env.Boundary is { } area)
        {
            var limit = TrackingBoundary.DropDistancePx(height);
            foreach (var (id, record) in current)
            {
                if (area.DistanceOutside(record.PlateBox, width, height) <= limit)
                    continue;
                ended.Add(id);
                updates.Add(new EndUpdate(PipelineGroup.Tracking, frameMs, epoch, id, EndReason.Boundary));
                _stats?.AddBoundaryEnd();
            }
        }

        foreach (var id in missed)
        {
            if (!newborns.Contains(id) || !ended.Add(id))
                continue;
            _newbornEnded.Add(id);
            updates.Add(new EndUpdate(PipelineGroup.Tracking, frameMs, epoch, id, EndReason.NewbornMissed, UnconfirmedOnly: true));
            _stats?.AddNewbornMissed();
        }

        var nowMs = _clock.NowMs;
        var plans = finderOn
            ? RegionPlanner.PlanTick(current.Where(kv => !ended.Contains(kv.Key)).Select(kv => kv.Value), frameMs, interval, width, height, settings)
            : new Dictionary<int, PlannedPatch>();
        foreach (var (id, _) in current.OrderBy(kv => kv.Key))
        {
            if (ended.Contains(id))
            {
                _matched.Remove(id);
                continue;
            }

            if (!plans.TryGetValue(id, out var planned))
                continue;
            var record = current[id];
            var nextMs = frameMs + (double.IsFinite(interval) && interval > 0 ? interval : 0.0);
            if (FinderSkipsLost(record, record.IsLost(nextMs, settings), nextMs, settings))
                continue;
            var region = WithFinderWindow(planned.Region, record, frameMs, interval, width, height, settings);
            var spec = new RequestSpec(
                PipelineGroup.Tracking, RequestKind.TrackingRegion, RegionPlanner.ToPixelRect(region), 0, frameMs, nowMs, frameMs + planned.ExpiryMs, false);
            updates.Add(new RequestUpdate(PipelineGroup.Tracking, frameMs, epoch, id, spec));
        }

        foreach (var id in _matched.Keys.Where(id => snapshot.Find(id) is null).ToList())
            _matched.Remove(id);
        ForgetFollows(snapshot, ended);
        ForgetFinderShapes(snapshot, ended);
        _newbornEnded.RemoveWhere(id => snapshot.Find(id) is null);

        var elapsedMs = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
        var findMs = findTicks * 1000.0 / Stopwatch.Frequency;
        var restMs = Math.Max(0.0, elapsedMs - findMs);
        _durations.Add(elapsedMs);
        while (_durations.Count > settings.TrackingTimesKept)
            _durations.RemoveAt(0);
        updates.Add(new FrameTrackedUpdate(PipelineGroup.Tracking, frameMs, epoch, frame.ArrivalMs, LiveStats.Percentile95(_durations), frame.PublishedMs, missed));
        UpdateTiming.Send(_sink, updates, _clock, workStartMs, snapshot.NewFrameMs);

        if (tracing && Trace.Line(nowMs, "trk", "tick") is { } tick)
        {
            tick.Int("seq", frame.Sequence).Num("fms", frameMs).Int("tracked", tracked.Count).Int("claimed", claimed.Count)
                .Int("found", found).Num("ms", elapsedMs, 3).Num("findMs", findMs, 3).Num("restMs", restMs, 3).Num("published", frame.PublishedMs)
                .Int("follows", _followHits.Count).Int("finderSteps", _finderSteps.Count).Int("finderHits", _finderHits.Count).Int("finderLostSkipped", _finderLostSkipped)
                .Num("finderMs", _finderMs, 3).Array("noPatch");
            foreach (var marker in tracked)
                if (!handled.ContainsKey(marker.Id))
                    tick.Item().Int("mid", marker.Id).Bool("matchedLast", _matched.GetValueOrDefault(marker.Id, true));
            tick.EndArray().Array("ended");
            foreach (var id in ended)
                tick.Item().Int("mid", id);
            Trace!.Write(tick.EndArray().Text());
        }

        _stats?.AddMarkers(current.Count - ended.Count);
        _stats?.AddTrackedFrame();
        if (attempts > 0 || _followHits.Count > 0 || _finderSteps.Count > 0)
        {
            _stats?.AddTrackTick(elapsedMs, attempts, found, confirmedAttempts, confirmedFound);
            _stats?.AddTrackParts(findMs, restMs);
        }

        return true;
    }

    private static bool NearAnother(MarkerRecord marker, double px, double py, double margin, List<(int Id, PixelRect Box)> others, PipelineSettings settings)
    {
        var r = margin + settings.MatchSlackPx;
        var cx = px + marker.Width / 2.0;
        var cy = py + marker.Height / 2.0;
        foreach (var (id, o) in others)
        {
            if (id != marker.Id && Math.Abs(o.X + o.Width / 2.0 - cx) <= r + (marker.Width + o.Width) / 2.0
                && Math.Abs(o.Y + o.Height / 2.0 - cy) <= r + (marker.Height + o.Height) / 2.0)
                return true;
        }

        return false;
    }

    private static int? Background(MarkerRecord marker, FrameRegion region) =>
        PlateBackground.Measure(region.Image, marker.Line.X - region.Region.X, marker.Line.Y - region.Region.Y, marker.Line.Width, marker.Line.Height);

    private static bool IsTrackingRegion(FrameRegion region) => region.Kind == RequestKind.TrackingRegion || region.Kind == RequestKind.FirstRegion;
}
