
using Iris.Core.Overlay;
using OpenCvSharp;

namespace Iris.Core.Pipeline;

public sealed partial class StoppedWorker
{
    private sealed record StoppedBox(Mat Grey, double OffX, double OffY, double CutMs);

    private readonly Dictionary<int, StoppedBox> _boxes = new();

    public void Dispose() => ClearBoxes();

    private void ClearBoxes()
    {
        foreach (var b in _boxes.Values)
            b.Grey.Dispose();
        _boxes.Clear();
    }

    private void ForgetBoxes(List<MarkerRecord> stopped)
    {
        if (_boxes.Count == 0)
            return;
        var keep = stopped.Select(m => m.Id).ToHashSet();
        foreach (var id in _boxes.Keys.Where(id => !keep.Contains(id)).ToList())
            Drop(id);
    }

    private void Drop(int id)
    {
        if (_boxes.Remove(id, out var old))
            old.Grey.Dispose();
    }

    private PixelRect? Follow(MarkerRecord marker, FrameRegion region, double px, double py, double frameMs, double interval, List<PixelRect> claimed, TraceLine? trace)
    {
        if (!_boxes.TryGetValue(marker.Id, out var box))
        {
            Cut(marker, region, px, py, frameMs);
            trace?.Str("follow", _boxes.ContainsKey(marker.Id) ? "cut" : "flat");
            return null;
        }

        var speed = RegionPlanner.Speed(marker, _settings);
        var m = marker.Height * _settings.FollowMarginLines + speed * (double.IsFinite(interval) && interval > 0 ? interval : 0.0);
        var tx = px + box.OffX;
        var ty = py + box.OffY;
        var rr = region.Region;
        var x0 = Math.Max(rr.X, (int)Math.Floor(tx - m));
        var y0 = Math.Max(rr.Y, (int)Math.Floor(ty - m));
        var x1 = Math.Min(rr.X + rr.Width, (int)Math.Ceiling(tx + box.Grey.Cols + m));
        var y1 = Math.Min(rr.Y + rr.Height, (int)Math.Ceiling(ty + box.Grey.Rows + m));
        if (x1 - x0 < box.Grey.Cols + 2 || y1 - y0 < box.Grey.Rows + 2)
        {
            trace?.Str("follow", "edge");
            return null;
        }

        double score;
        Point loc;
        double sx = 0, sy = 0;
        using (var view = new Mat(region.Image, new Rect(x0 - rr.X, y0 - rr.Y, x1 - x0, y1 - y0)))
        using (var grey = new Mat())
        using (var res = new Mat())
        {
            ToGrey(view, grey);
            Cv2.MatchTemplate(grey, box.Grey, res, TemplateMatchModes.CCoeffNormed);
            Cv2.MinMaxLoc(res, out _, out score, out _, out loc);
            if (loc.X > 0 && loc.X < res.Cols - 1)
                sx = Vertex(res.At<float>(loc.Y, loc.X - 1), score, res.At<float>(loc.Y, loc.X + 1));
            if (loc.Y > 0 && loc.Y < res.Rows - 1)
                sy = Vertex(res.At<float>(loc.Y - 1, loc.X), score, res.At<float>(loc.Y + 1, loc.X));
        }

        trace?.Num("zncc", score, 3);
        if (!double.IsFinite(score) || score < _settings.FollowMinScore)
        {
            trace?.Str("follow", "low");
            return null;
        }

        var line = new PixelRect(x0 + loc.X + sx - box.OffX, y0 + loc.Y + sy - box.OffY, marker.Width, marker.Height);
        foreach (var other in claimed)
            if (BoxMath.Overlap(line, other) > _settings.ClaimedOverlap)
            {
                trace?.Str("follow", "claimed");
                return null;
            }

        var jx = line.X - px;
        var jy = line.Y - py;
        if (frameMs - box.CutMs > _settings.FollowMaxAgeMs && score >= _settings.StoppedRecutMinScore
            && Math.Sqrt(jx * jx + jy * jy) <= _settings.FollowJumpLines * marker.Height)
            Cut(marker, region, line.X, line.Y, frameMs);
        trace?.Str("follow", "hit");
        return line;

        static double Vertex(double a, double b, double c)
        {
            var d = a - 2.0 * b + c;
            return d < 0 ? Math.Clamp(0.5 * (a - c) / d, -0.5, 0.5) : 0.0;
        }
    }

    private void Cut(MarkerRecord marker, FrameRegion region, double x, double top, double frameMs)
    {
        Drop(marker.Id);
        if (region.Image.Empty())
            return;
        var lh = Math.Max(1.0, marker.Height);
        var left = x - _settings.StoppedFollowPadLines * lh;
        var right = x + marker.Width + _settings.StoppedFollowPadLines * lh;
        var upper = top - _settings.StoppedFollowAboveLines * lh;
        var lower = top + marker.Height;
        var rr = region.Region;
        var x0 = Math.Max(rr.X, (int)Math.Round(left));
        var y0 = Math.Max(rr.Y, (int)Math.Round(upper));
        var x1 = Math.Min(rr.X + rr.Width, (int)Math.Round(right));
        var y1 = Math.Min(rr.Y + rr.Height, (int)Math.Round(lower));
        if (x1 - x0 < _settings.FollowCutMinWidthPx || y1 - y0 < _settings.FollowCutMinHeightPx
            || (x1 - x0) * (double)(y1 - y0) < _settings.FollowCutMinShare * (right - left) * (lower - upper))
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

        _boxes[marker.Id] = new StoppedBox(grey, x0 - x, y0 - top, frameMs);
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
}
