using Iris.Core.Overlay;

namespace Iris.Core.Pipeline;

public sealed partial class StoppedWorker : IDisposable
{
    private PipelineSettings _settings;
    private readonly IUpdateSink _sink;
    private readonly IMonotonicClock _clock;
    private readonly TrackingSchedule _schedule = new();
    private int _epoch = int.MinValue;

    public ITraceSink? Trace { get; set; }

    public StoppedWorker(PipelineSettings settings, IUpdateSink sink, IMonotonicClock clock)
    {
        _settings = settings;
        _sink = sink;
        _clock = clock;
    }

    public void UseRates(PipelineSettings settings) => _settings = settings;

    public bool Offer(double frameMs) => _schedule.Offer(frameMs, (int)Math.Round(_settings.StoppedTrackHz));

    public void Process(IndexSnapshot snapshot, CapturedFrame frame, PipelineEnvironment env)
    {
        if (snapshot.Epoch != _epoch)
        {
            _epoch = snapshot.Epoch;
            _schedule.Reset();
            ClearBoxes();
        }

        var stopped = snapshot.Markers.Where(m => m.Status == PlateStatus.Stopped).ToList();
        ForgetBoxes(stopped);
        if (stopped.Count == 0)
            return;

        var workStartMs = _clock.NowMs;
        var frameMs = frame.FrameMs;
        var width = env.WindowWidth;
        var height = env.WindowHeight;
        var epoch = snapshot.Epoch;
        var interval = snapshot.NominalFrameIntervalMs;
        var regions = new Dictionary<int, FrameRegion>();
        foreach (var region in frame.Regions)
            if (region.Kind == RequestKind.StoppedRegion && region.MarkerId > 0)
                regions[region.MarkerId] = region;

        var claimed = new List<PixelRect>();
        foreach (var marker in snapshot.Markers)
            if (marker.Status != PlateStatus.Stopped)
                claimed.Add(marker.Line);

        var updates = new List<IndexUpdate>();
        var current = new Dictionary<int, MarkerRecord>();
        foreach (var marker in stopped)
        {
            var record = marker;
            var traceLine = Trace.Line(_clock.NowMs, "stp", "mk");
            traceLine?.Int("seq", frame.Sequence).Num("fms", frameMs).Int("mid", marker.Id).Box("line", marker.Line).Bool("patch", regions.ContainsKey(marker.Id));
            if (regions.TryGetValue(marker.Id, out var region) && !region.Image.Empty())
            {
                var (px, py, _, _) = marker.Predict(frameMs, _settings);
                if (Follow(marker, region, px, py, frameMs, interval, claimed, traceLine) is { } hit)
                {
                    claimed.Add(hit);
                    var cx = hit.X + marker.Width / 2.0;
                    record = marker.AfterHit(frameMs, cx, hit.Y, marker.Width, marker.DistanceWidth);
                    updates.Add(new TrackingHitUpdate(PipelineGroup.Stopped, frameMs, epoch, marker.Id, cx, hit.Y, marker.Width, marker.DistanceWidth, NameChecked: false));
                    traceLine?.Box("hit", hit).Num("hitCx", cx).Num("hitW", marker.Width).Bool("partial", false);
                }
            }

            if (traceLine is not null)
                Trace!.Write(traceLine.Text());

            current[marker.Id] = record;
        }

        var ended = new HashSet<int>();
        if (env.Boundary is { } area)
        {
            var limit = TrackingBoundary.DropDistancePx(height);
            foreach (var (id, record) in current)
            {
                if (area.DistanceOutside(record.PlateBox, width, height) <= limit)
                    continue;
                ended.Add(id);
                updates.Add(new EndUpdate(PipelineGroup.Stopped, frameMs, epoch, id, EndReason.Boundary));
                if (Trace.Line(_clock.NowMs, "stp", "end") is { } endLine)
                    Trace!.Write(endLine.Int("mid", id).Num("fms", frameMs).Str("why", "boundary").Text());
            }
        }

        var nowMs = _clock.NowMs;
        foreach (var (id, record) in current.OrderBy(kv => kv.Key))
        {
            if (ended.Contains(id))
                continue;
            if (RegionPlanner.TrackingPatch(record, frameMs, interval, width, height, _settings, out var expiryMs) is not { } rect)
                continue;
            var expires = frameMs + expiryMs;
            var spec = new RequestSpec(PipelineGroup.Stopped, RequestKind.StoppedRegion, RegionPlanner.ToPixelRect(rect), 0, frameMs, nowMs, expires, false);
            updates.Add(new RequestUpdate(PipelineGroup.Stopped, frameMs, epoch, id, spec));
        }

        UpdateTiming.Send(_sink, updates, _clock, workStartMs, snapshot.NewFrameMs);
    }
}
