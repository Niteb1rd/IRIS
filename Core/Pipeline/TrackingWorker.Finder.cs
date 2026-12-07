
using System.Diagnostics;
using Iris.Core.Detection;
using Iris.Core.Overlay;
using OpenCvSharp;

namespace Iris.Core.Pipeline;

public sealed partial class TrackingWorker
{
    private sealed record FinderStep(MarkerRecord Marker, FrameRegion Region, double PredictedX, double PredictedY, double Margin, bool Lost, bool Near, double FrameMs, bool Look);

    private readonly List<FinderStep> _finderSteps = new();
    private readonly List<(FinderStep Step, FinderCandidate Candidate)> _finderHits = new();
    private readonly Dictionary<int, (int Rows, double Width, double AgreedMs)> _finderShape = new();
    private readonly Dictionary<int, double> _finderLostLook = new();
    private int _finderLostSkipped;
    private double _finderMs;
    private bool _finderBroken;
    private double _intervalMs = double.NaN;

    public Action<string>? FinderFailed { get; set; }

    public IFinderPass? Finder { get; set; }

    private bool FinderOn(int windowHeight, PipelineSettings settings)
    {
        if (Finder is not { } finder || _finderBroken)
            return false;
        var (width, height) = PixelReadPath.WindowSize(windowHeight, settings);
        return finder.Fits(width, height, windowHeight);
    }

    private bool FinderSkipsLost(MarkerRecord marker, bool lost, double frameMs, PipelineSettings settings) =>
        lost && !marker.MovedUnseen && frameMs - _finderLostLook.GetValueOrDefault(marker.Id, double.NegativeInfinity) < settings.FinderLostLookMs;

    private void RunFinderSteps(List<PixelRect> claimed, int windowHeight, PipelineSettings settings)
    {
        _finderHits.Clear();
        if (_finderSteps.Count == 0 || Finder is not { } finder)
            return;
        var started = Stopwatch.GetTimestamp();
        var (width, height) = PixelReadPath.WindowSize(windowHeight, settings);
        var unit = PixelReader.LineUnit(windowHeight);
        var candidates = new List<FinderCandidate>();
        try
        {
            foreach (var step in _finderSteps)
            {
                if (step.Lost)
                    _finderLostLook[step.Marker.Id] = step.FrameMs;
                var rr = step.Region.Region;
                var left = (int)Math.Round(step.PredictedX + step.Marker.Width / 2.0 - width / 2.0);
                var top = (int)Math.Round(step.PredictedY - settings.PixelWindowAboveLines * unit);
                IReadOnlyList<FinderCandidate> found;
                using (var window = PixelReadPath.Cut(step.Region.Image, left - rr.X, top - rr.Y, width, height))
                    found = finder.Run(window, windowHeight);
                foreach (var c in found)
                    Merge(candidates, c.Offset(left, top));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _finderBroken = true;
            candidates.Clear();
            FinderFailed?.Invoke(ex.GetType().Name + ": " + ex.Message);
        }

        _finderMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        if (candidates.Count == 0)
            return;
        const double never = 1e9;
        var rows = _finderSteps.Count;
        var cols = candidates.Count + rows;
        var cost = new double[rows, cols];
        for (var i = 0; i < rows; i++)
        {
            var step = _finderSteps[i];
            var m = step.Marker;
            var lh = Math.Max(1.0, m.Height);
            var cx = step.PredictedX + m.Width / 2.0;
            for (var j = 0; j < candidates.Count; j++)
            {
                var c = candidates[j];
                var box = LineOf(c);
                var d = Math.Sqrt(Math.Pow(box.X + box.Width / 2.0 - cx, 2) + Math.Pow(box.Y - step.PredictedY, 2));
                cost[i, j] = d > step.Margin + settings.MatchSlackPx || claimed.Any(k => BoxMath.Overlap(box, k) > settings.ClaimedOverlap)
                    || (step.Look && !FitsShape(m.Id, c, unit, settings))
                    ? never
                    : Math.Min(1.0, d / Math.Max(1.0, step.Margin)) + 0.5 * Math.Abs(box.Width - m.Width) / lh;
            }

            for (var j = candidates.Count; j < cols; j++)
                cost[i, j] = j - candidates.Count == i ? settings.MissCost : never;
        }

        var chosen = Hungarian.Solve(cost);
        for (var i = 0; i < rows; i++)
        {
            if (chosen[i] < candidates.Count && cost[i, chosen[i]] < settings.MissCost)
                _finderHits.Add((_finderSteps[i], candidates[chosen[i]]));
        }

        foreach (var (_, c) in _finderHits)
            claimed.Add(LineOf(c));

        static void Merge(List<FinderCandidate> list, FinderCandidate c)
        {
            var box = LineOf(c);
            for (var k = 0; k < list.Count; k++)
            {
                if (BoxMath.Overlap(LineOf(list[k]), box) <= 0.5)
                    continue;
                if (c.Score > list[k].Score)
                    list[k] = c;
                return;
            }

            list.Add(c);
        }
    }

    private bool FitsShape(int id, FinderCandidate c, double unit, PipelineSettings settings) =>
        _finderShape.TryGetValue(id, out var stored) && c.Rows == stored.Rows && Math.Abs(LowestRowWidth(c) - stored.Width) <= settings.VoteWiderLines * unit;

    private static PixelRect PlateBoxOf(FinderCandidate c)
    {
        double left = c.X, right = c.X + c.W, top = c.Y, bottom = c.Y + c.H;
        if (c.RowEdges is { } edges)
        {
            for (var k = 0; k < Math.Min(c.Rows, edges.Length); k++)
            {
                if (!(edges[k].Right > edges[k].Left) || !double.IsFinite(edges[k].Cap))
                    continue;
                left = Math.Min(left, edges[k].Left);
                right = Math.Max(right, edges[k].Right + 1);
                top = Math.Min(top, edges[k].Cap);
            }
        }

        return new PixelRect(left, top, right - left, bottom - top);
    }

    private static PixelRect LineOf(FinderCandidate c) => new(c.X, c.Y, c.W, c.H);

    private static double DistanceWidthOf(FinderCandidate c) => double.IsFinite(c.DistRight) && c.DistRight > c.X ? c.DistRight - c.X : c.W;

    private static double LowestRowWidth(FinderCandidate c) =>
        c.Rows >= 1 && c.RowEdges is { Length: > 0 } edges && edges[0].Right > edges[0].Left ? edges[0].Right - edges[0].Left : double.NaN;

    private (int ConfirmedSteps, int ConfirmedHits, int Steps, int Hits) SendFinderResults(CapturedFrame frame, IndexSnapshot snapshot, Dictionary<int, MarkerRecord> current, List<IndexUpdate> updates, List<int> missed,
        int windowHeight, PipelineSettings settings, bool tracing)
    {
        var unit = PixelReader.LineUnit(windowHeight);
        var frameMs = frame.FrameMs;
        var hitIds = new HashSet<int>();
        foreach (var (step, c) in _finderHits)
        {
            var marker = step.Marker;
            hitIds.Add(marker.Id);
            _finderLostLook.Remove(marker.Id);
            var line = LineOf(c);
            var cx = line.X + line.Width / 2.0;
            var top = line.Y;
            (double CentreX, double Top)? carried = step.Lost ? null
                : CarriedPlace(marker, step.Region, step.PredictedX, step.PredictedY, cx, top, frameMs, _intervalMs, step.Near, settings);
            if (carried is { } kept)
                (cx, top) = kept;
            var distanceWidth = DistanceWidthOf(c);
            current[marker.Id] = marker.AfterHit(frameMs, cx, top, line.Width, distanceWidth);
            var predictedCentre = step.PredictedX + marker.Width / 2.0;
            var error = Math.Sqrt((cx - predictedCentre) * (cx - predictedCentre) + (top - step.PredictedY) * (top - step.PredictedY));
            updates.Add(new TrackingHitUpdate(PipelineGroup.Tracking, frameMs, snapshot.Epoch, marker.Id, cx, top, line.Width, distanceWidth, error));
            _matched[marker.Id] = true;

            var rowWidth = LowestRowWidth(c);
            string shape = "none";
            if (marker.Status != PlateStatus.Confirmed)
            {
                shape = "plate";
                CutFollow(current[marker.Id], step.Region, frameMs, PlateBoxOf(c));
            }
            else if (!step.Near && double.IsFinite(rowWidth))
            {
                if (!_finderShape.TryGetValue(marker.Id, out var stored) || marker.AgreedMs > stored.AgreedMs)
                {
                    _finderShape[marker.Id] = (c.Rows, rowWidth, marker.AgreedMs);
                    shape = "stored";
                    CutFollow(current[marker.Id], step.Region, frameMs);
                }
                else if (c.Rows > stored.Rows || rowWidth > stored.Width + settings.VoteWiderLines * unit)
                {
                    shape = "wider";
                    if (settings.FinderVotes && settings.VoteShape > 0)
                    {
                        updates.Add(new VoteUpdate(PipelineGroup.Tracking, frameMs, snapshot.Epoch, marker.Id, settings.VoteShape, "shape"));
                        _stats?.AddVoteEvidence("shape");
                    }
                }
                else if (c.Rows == stored.Rows && Math.Abs(rowWidth - stored.Width) <= settings.VoteWiderLines * unit)
                {
                    shape = "clean";
                    CutFollow(current[marker.Id], step.Region, frameMs);
                }
            }

            if (tracing)
                TraceFinder(frame, step, c, line, shape, carried);
        }

        foreach (var step in _finderSteps)
        {
            if (hitIds.Contains(step.Marker.Id))
                continue;
            _matched[step.Marker.Id] = false;
            missed.Add(step.Marker.Id);
            if (tracing)
                TraceFinder(frame, step, null, null, "miss");
        }

        if (_stats is not null)
        {
            foreach (var step in _finderSteps)
            {
                if (step.Marker.Status == PlateStatus.Confirmed && Background(step.Marker, step.Region) is { } bg)
                    _stats.AddBandTrack(PlateBackground.BandOf(bg), hitIds.Contains(step.Marker.Id));
            }
        }

        _stats?.AddFinderTrack(_finderSteps.Count, _finderHits.Count, _finderLostSkipped, _finderMs);
        return (_finderSteps.Count(f => f.Marker.Status == PlateStatus.Confirmed), _finderHits.Count(h => h.Step.Marker.Status == PlateStatus.Confirmed),
            _finderSteps.Count, _finderHits.Count);
    }

    private void ForgetFinderShapes(IndexSnapshot snapshot, HashSet<int> ended)
    {
        foreach (var id in _finderShape.Keys.Where(id => snapshot.Find(id) is not { Status: PlateStatus.Confirmed } || ended.Contains(id)).ToList())
            _finderShape.Remove(id);
        foreach (var id in _finderLostLook.Keys.Where(id => snapshot.Find(id) is null || ended.Contains(id)).ToList())
            _finderLostLook.Remove(id);
    }

    private void TraceFinder(CapturedFrame frame, FinderStep step, FinderCandidate? c, PixelRect? line, string shape, (double CentreX, double Top)? carried = null)
    {
        if (Trace.Line(_clock.NowMs, "trk", "mk") is not { } t)
            return;
        var m = step.Marker;
        var (vx, vy) = m.TrackingVelocity(0.0, m.MaxSpeedPxPerMs(_settings));
        t.Int("seq", frame.Sequence).Num("fms", frame.FrameMs).Int("mid", m.Id).Str("st", m.Status.ToString()).Str("name", m.Name)
            .Bool("lost", step.Lost).Str("region", step.Region.Kind.ToString())
            .Box("line", m.Line).Num("lineMs", m.LineMs).Num("lastFound", m.LastFoundMs)
            .Num("px", step.PredictedX).Num("py", step.PredictedY).Num("margin", step.Margin).Num("vx", vx, 4).Num("vy", vy, 4)
            .Box("patch", RegionPlanner.ToPixelRect(step.Region.Region)).Num("err", m.PredictionErrorPx, 1).Int("missed", m.MissedFrames)
            .Str("nameEv", "Finder").Str("follow", _followWhy.GetValueOrDefault(m.Id, "")).Bool("near", step.Near).Str("shape", shape).Bool("voteHidden", m.VoteHidden).Num("finderMs", _finderMs, 2);
        if (c is { } cand && line is { } box)
        {
            var lh = Math.Max(1.0, m.Height);
            var dx = box.X + box.Width / 2.0 - (step.PredictedX + m.Width / 2.0);
            var dy = box.Y - step.PredictedY;
            t.Box("hit", box).Num("score", cand.Score, 3).Int("rows", cand.Rows).Num("rowW", LowestRowWidth(cand), 1)
                .Num("hitCx", box.X + box.Width / 2.0).Num("hitTop", box.Y).Num("hitW", box.Width)
                .Num("lostMs", frame.FrameMs - m.LastFoundMs, 1).Num("distLh", Math.Sqrt(dx * dx + dy * dy) / lh, 2).Num("marginLh", step.Margin / lh, 2);
            if (carried is { } kept)
                t.Bool("carried", true).Num("keptCx", kept.CentreX).Num("keptTop", kept.Top);
        }
        else
        {
            t.Bool("miss", true);
        }

        Trace!.Write(t.Text());
    }

    internal static Rect WithFinderWindow(Rect planned, MarkerRecord record, double frameMs, double intervalMs, int windowWidth, int windowHeight, PipelineSettings settings)
    {
        var (width, height) = PixelReadPath.WindowSize(windowHeight, settings);
        var unit = PixelReader.LineUnit(windowHeight);
        var (px, py, _, _) = record.Predict(frameMs + (double.IsFinite(intervalMs) && intervalMs > 0 ? intervalMs : 0.0), settings);
        var left = (int)Math.Floor(px + record.Width / 2.0 - width / 2.0);
        var top = (int)Math.Floor(py - settings.PixelWindowAboveLines * unit);
        var x0 = Math.Clamp(Math.Min(planned.X, left), 0, windowWidth - 1);
        var y0 = Math.Clamp(Math.Min(planned.Y, top), 0, windowHeight - 1);
        var x1 = Math.Clamp(Math.Max(planned.X + planned.Width, left + width), x0 + 1, windowWidth);
        var y1 = Math.Clamp(Math.Max(planned.Y + planned.Height, top + height), y0 + 1, windowHeight);
        return new Rect(x0, y0, x1 - x0, y1 - y0);
    }
}
