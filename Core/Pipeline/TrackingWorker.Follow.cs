
using Iris.Core.Overlay;
using OpenCvSharp;

namespace Iris.Core.Pipeline;

public sealed partial class TrackingWorker
{
    private sealed record FollowTemplate(Mat Grey, double OffX, double OffY, double CutMs);

    private readonly Dictionary<int, FollowTemplate> _follows = new();
    private readonly Dictionary<int, int> _followRun = new();
    private readonly Dictionary<int, double> _followLast = new();
    private sealed record FollowHit(MarkerRecord Marker, double PredictedX, double PredictedY, double Margin, PixelRect Window, bool Lost, PixelRect Box, double CentreX, double Top, double Score);

    private readonly List<FollowHit> _followHits = new();
    private readonly Dictionary<int, string> _followWhy = new();
    private int _followEligible;
    private readonly Dictionary<int, (PixelRect Window, double CentreX, double Top, double Score)?> _followMatched = new();

    public void Dispose()
    {
        ClearFollows();
        Finder?.Dispose();
        Finder = null;
    }

    private void ClearFollows()
    {
        foreach (var t in _follows.Values)
            t.Grey.Dispose();
        _follows.Clear();
        _followRun.Clear();
        _followLast.Clear();
    }

    private void ForgetFollows(IndexSnapshot snapshot, HashSet<int> ended)
    {
        static bool Keeps(MarkerRecord? m) => m is not null && m.Status != PlateStatus.Stopped;
        foreach (var id in _follows.Keys.Where(id => !Keeps(snapshot.Find(id)) || ended.Contains(id)).ToList())
            DropFollow(id);
        foreach (var id in _followRun.Keys.Where(id => snapshot.Find(id) is null || ended.Contains(id)).ToList())
            _followRun.Remove(id);
    }

    private static PixelRect PredictedLine(MarkerRecord marker, double frameMs, PipelineSettings settings)
    {
        var (x, y, _, _) = marker.Predict(frameMs, settings);
        return new PixelRect(x, y, marker.Width, marker.Height);
    }

    private (PixelRect Window, PixelRect Box, double CentreX, double Top, double Score)? TryFollow(
        MarkerRecord marker, FrameRegion region, double px, double py, double margin, bool lost, double frameMs, double interval, PipelineSettings settings,
        List<(int Id, PixelRect Box)> predicted)
    {
        if (lost)
            return null;
        _followEligible++;
        string? why = null;
        if (!_follows.TryGetValue(marker.Id, out var t))
            why = "none";
        else if (_followRun.GetValueOrDefault(marker.Id) >= settings.FollowEvery - 1)
            why = "every";
        else if (!_matched.GetValueOrDefault(marker.Id, true))
            why = "miss";
        else if (frameMs - t.CutMs > settings.FollowMaxAgeMs)
            why = "age";
        else if (NearAnother(marker, px, py, margin, predicted, settings))
        {
            why = "near";
        }

        if (why is not null)
            return Refuse(why);

        var match = MatchFollow(marker, t!, region, px, py, interval, settings);
        _followMatched[marker.Id] = match;
        if (match is not { } found)
            return Refuse("edge");
        var (window, centreX, top, score) = found;
        if (!double.IsFinite(score) || score < settings.FollowMinScore)
            return Refuse("low");
        if (_followLast.TryGetValue(marker.Id, out var last) && score < last - settings.FollowMaxDrop)
            return Refuse("drop");
        var jx = centreX - (px + marker.Width / 2.0);
        var jy = top - py;
        if (Math.Sqrt(jx * jx + jy * jy) > settings.FollowJumpLines * marker.Height)
            return Refuse("jump");
        _followLast[marker.Id] = score;
        _followRun[marker.Id] = _followRun.GetValueOrDefault(marker.Id) + 1;
        return (window, new PixelRect(centreX - marker.Width / 2.0, top, marker.Width, marker.Height), centreX, top, score);

        (PixelRect, PixelRect, double, double, double)? Refuse(string reason)
        {
            _followWhy[marker.Id] = reason;
            return null;
        }
    }

    private static (PixelRect Window, double CentreX, double Top, double Score)? MatchFollow(
        MarkerRecord marker, FollowTemplate t, FrameRegion region, double px, double py, double interval, PipelineSettings settings)
    {
        var speed = RegionPlanner.Speed(marker, settings);
        var m = marker.Height * settings.FollowMarginLines + speed * (double.IsFinite(interval) && interval > 0 ? interval : 0.0);
        var tx = px + marker.Width / 2.0 + t.OffX;
        var ty = py + t.OffY;
        var rr = region.Region;
        var x0 = Math.Max(rr.X, (int)Math.Floor(tx - m));
        var y0 = Math.Max(rr.Y, (int)Math.Floor(ty - m));
        var x1 = Math.Min(rr.X + rr.Width, (int)Math.Ceiling(tx + t.Grey.Cols + m));
        var y1 = Math.Min(rr.Y + rr.Height, (int)Math.Ceiling(ty + t.Grey.Rows + m));
        if (x1 - x0 < t.Grey.Cols + 2 || y1 - y0 < t.Grey.Rows + 2)
            return null;

        double score;
        Point loc;
        double sx = 0, sy = 0;
        using (var view = new Mat(region.Image, new Rect(x0 - rr.X, y0 - rr.Y, x1 - x0, y1 - y0)))
        using (var grey = new Mat())
        using (var res = new Mat())
        {
            ToGrey(view, grey);
            Cv2.MatchTemplate(grey, t.Grey, res, TemplateMatchModes.CCoeffNormed);
            Cv2.MinMaxLoc(res, out _, out score, out _, out loc);
            if (loc.X > 0 && loc.X < res.Cols - 1)
                sx = Vertex(res.At<float>(loc.Y, loc.X - 1), score, res.At<float>(loc.Y, loc.X + 1));
            if (loc.Y > 0 && loc.Y < res.Rows - 1)
                sy = Vertex(res.At<float>(loc.Y - 1, loc.X), score, res.At<float>(loc.Y + 1, loc.X));
        }

        var centreX = x0 + loc.X + sx - t.OffX;
        var top = y0 + loc.Y + sy - t.OffY;
        return (new PixelRect(x0, y0, x1 - x0, y1 - y0), centreX, top, score);

        static double Vertex(double a, double b, double c)
        {
            var d = a - 2.0 * b + c;
            return d < 0 ? Math.Clamp(0.5 * (a - c) / d, -0.5, 0.5) : 0.0;
        }
    }

    private (double CentreX, double Top)? CarriedPlace(MarkerRecord marker, FrameRegion region, double px, double py, double finderCx, double finderTop, double frameMs,
        double interval, bool near, PipelineSettings settings)
    {
        if (!(settings.FollowCarryLines > 0) || settings.FollowEvery <= 1 || near || !_follows.TryGetValue(marker.Id, out var t) || frameMs - t.CutMs > settings.FollowMaxAgeMs)
            return null;
        var match = _followMatched.TryGetValue(marker.Id, out var ran) ? ran : MatchFollow(marker, t, region, px, py, interval, settings);
        if (match is not { } found || !double.IsFinite(found.Score) || found.Score < settings.FollowMinScore
            || !Carries(found.CentreX, found.Top, finderCx, finderTop, marker.Height, settings))
            return null;
        var k = settings.FollowCarryPull;
        return (found.CentreX + k * (finderCx - found.CentreX), found.Top + k * (finderTop - found.Top));
    }

    public static bool Carries(double followCx, double followTop, double finderCx, double finderTop, double lineHeight, PipelineSettings settings)
    {
        var dx = followCx - finderCx;
        var dy = followTop - finderTop;
        return settings.FollowCarryLines > 0 && Math.Sqrt(dx * dx + dy * dy) <= settings.FollowCarryLines * Math.Max(1.0, lineHeight);
    }

    private void CutFollow(MarkerRecord record, FrameRegion region, double frameMs, PixelRect? box = null)
    {
        if (_settings.FollowEvery <= 1 || (box is null && record.PlateRel is null) || region.Image.Empty())
            return;
        var pb = box ?? record.PlateBox;
        var rr = region.Region;
        var x0 = Math.Max(rr.X, (int)Math.Round(pb.X));
        var y0 = Math.Max(rr.Y, (int)Math.Round(pb.Y));
        var x1 = Math.Min(rr.X + rr.Width, (int)Math.Round(pb.Right));
        var y1 = Math.Min(rr.Y + rr.Height, (int)Math.Round(pb.Bottom));
        DropFollow(record.Id);
        if (x1 - x0 < _settings.FollowCutMinWidthPx || y1 - y0 < _settings.FollowCutMinHeightPx || (x1 - x0) * (double)(y1 - y0) < _settings.FollowCutMinShare * pb.Width * pb.Height)
            return;
        var grey = new Mat();
        try
        {
            using (var view = new Mat(region.Image, new Rect(x0 - rr.X, y0 - rr.Y, x1 - x0, y1 - y0)))
                ToGrey(view, grey);
            Cv2.MeanStdDev(grey, out _, out var sd);
            if (sd.Val0 < _settings.MinTemplateSpread)
            {
                grey.Dispose();
                return;
            }
        }
        catch
        {
            grey.Dispose();
            throw;
        }

        _follows[record.Id] = new FollowTemplate(grey, x0 - record.CentreX, y0 - record.Top, frameMs);
    }

    private void DropFollow(int id)
    {
        if (_follows.Remove(id, out var old))
            old.Grey.Dispose();
        _followLast.Remove(id);
    }

    private static void ToGrey(Mat src, Mat dst)
    {
        if (src.Channels() == 4)
            Cv2.CvtColor(src, dst, ColorConversionCodes.BGRA2GRAY);
        else if (src.Channels() == 3)
            Cv2.CvtColor(src, dst, ColorConversionCodes.BGR2GRAY);
        else
            src.CopyTo(dst);
    }

    private void TraceFollow(CapturedFrame frame, FollowHit input, RequestKind regionKind, int? background)
    {
        if (Trace.Line(_clock.NowMs, "trk", "mk") is not { } t)
            return;
        var (box, cx, top, score) = (input.Box, input.CentreX, input.Top, input.Score);
        var m = input.Marker;
        var (vx, vy) = m.TrackingVelocity(0.0, m.MaxSpeedPxPerMs(_settings));
        var lh = Math.Max(1.0, m.Height);
        var dx = cx - (input.PredictedX + m.Width / 2.0);
        var dy = top - input.PredictedY;
        t.Int("seq", frame.Sequence).Num("fms", frame.FrameMs).Int("mid", m.Id).Str("st", m.Status.ToString()).Str("name", m.Name)
            .Bool("lost", input.Lost).Str("region", regionKind.ToString())
            .Box("line", m.Line).Num("lineMs", m.LineMs).Num("lastFound", m.LastFoundMs)
            .Num("px", input.PredictedX).Num("py", input.PredictedY).Num("margin", input.Margin).Num("vx", vx, 4).Num("vy", vy, 4)
            .Box("patch", input.Window).Num("err", m.PredictionErrorPx, 1).Int("missed", m.MissedFrames)
            .Str("nameEv", "Follow").Num("bg", background ?? double.NaN, 0).Num("zncc", score, 3);
        t.Array("cands").EndArray();
        t.Box("hit", box).Num("hitCx", cx).Num("hitTop", top).Num("hitW", m.Width)
            .Num("jump", Math.Sqrt((cx - m.CentreX) * (cx - m.CentreX) + (top - m.Top) * (top - m.Top)), 1)
            .Num("lostMs", frame.FrameMs - m.LastFoundMs, 1).Num("distLh", Math.Sqrt(dx * dx + dy * dy) / lh, 2).Num("marginLh", input.Margin / lh, 2);
        Trace!.Write(t.Text());
    }
}
