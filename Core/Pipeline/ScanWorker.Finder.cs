
using System.Diagnostics;
using Iris.Core.Detection;
using Iris.Core.Overlay;

namespace Iris.Core.Pipeline;

public sealed partial class ScanWorker
{
    private readonly FinderPlaces _finderPlaces = new();
    private bool _finderBroken;
    private bool _finderMisfitLogged;
    private int _finderFullPasses = LiveSettings.FinderStillPasses;
    private string? _finderArithmeticLogged;

    private void ResetFinder()
    {
        _finderPlaces.Clear();
        _finderFullPasses = LiveSettings.FinderStillPasses;
    }

    public IFinderPass? Finder { get; set; }

    public BirthCrops? BirthCrops { get; set; }

    private readonly List<BirthCrop> _birthOut = new();

    public bool UsesFinder => Finder is not null && !_finderBroken;

    private void ScanByFinder(IndexSnapshot snapshot, CapturedFrame frame, FrameRegion scan, PipelineEnvironment env, long tag, bool shrunk, List<IndexUpdate> updates)
    {
        if (Finder is not { } finder || _finderBroken)
            return;
        var image = scan.Image;
        var frameMs = frame.FrameMs;
        var area = FinderArea.Of(image.Cols, image.Rows, shrunk);
        if (!finder.Fits(area.Width, area.Height, env.WindowHeight))
        {
            if (!_finderMisfitLogged)
            {
                _finderMisfitLogged = true;
                Faults.Write(_wall.UtcNow, "Live detection: the finder does not read a window this small (" + env.WindowWidth + "x" + env.WindowHeight + ")"
                    + "; no markers are born");
            }

            return;
        }

        var nowMs = _clock.NowMs;
        IReadOnlyList<FinderCandidate> found;
        var started = Stopwatch.GetTimestamp();
        try
        {
            using var part = image.SubMat(new OpenCvSharp.Rect(area.X, area.Y, area.Width, area.Height));
            found = finder.Run(part, env.WindowHeight);
            if (area.X != 0 || area.Y != 0)
                found = found.Select(c => c.Offset(area.X, area.Y)).ToList();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _finderBroken = true;
            Faults.Write(_wall.UtcNow, "Live detection: the finder failed (" + ex.GetType().Name + ": " + ex.Message + ")"
                + "; no markers are born for the rest of this run");
            return;
        }

        var ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        if (finder.Arithmetic != _finderArithmeticLogged)
        {
            _finderArithmeticLogged = finder.Arithmetic;
            Faults.Write(_wall.UtcNow, "Live detection: the finder runs in " + finder.Arithmetic);
        }

        var regrowing = !shrunk && _finderFullPasses < LiveSettings.FinderStillPasses;
        var centre = FinderArea.Of(image.Cols, image.Rows, shrunk: true);
        _finderFullPasses = shrunk ? 0 : Math.Min(LiveSettings.FinderStillPasses, _finderFullPasses + 1);
        _stats?.AddScan(ms);
        double originX = scan.Region.X, originY = scan.Region.Y;
        var boxes = new PixelRect[found.Count];
        for (var i = 0; i < found.Count; i++)
            boxes[i] = new PixelRect(found[i].X + originX, found[i].Y + originY, found[i].W, found[i].H);

        _finderPlaces.UseWindowHeight(env.WindowHeight);
        var places = new List<(int X, int Y)>(found.Count);
        var still = new int[found.Count];
        int born = 0, onMarker = 0, noRows = 0, low = 0, fixedPlace = 0, capped = 0, outside = 0, regrow = 0, plateLimit = 0;
        var eligible = new List<int>();
        var geometry = env.Geometry;
        var region = geometry.DetectorSettings;
        double left = geometry.Capture.X + region.RegionLeft * geometry.Capture.Width, right = geometry.Capture.X + region.RegionRight * geometry.Capture.Width;
        double top = geometry.Capture.Y + region.RegionTop * geometry.Capture.Height, bottom = geometry.Capture.Y + region.RegionBottom * geometry.Capture.Height;
        var traced = Trace.Line(nowMs, "scn", "scan");
        traced?.Int("seq", frame.Sequence).Num("fms", frameMs).Int("tick", tag).Str("by", "finder").Str("finder", finder.Name).Str("arith", finder.Arithmetic).Bool("shrunk", shrunk)
            .Box("area", new PixelRect(originX + area.X, originY + area.Y, area.Width, area.Height)).Num("ms", ms, 1).Int("cands", found.Count).Array("new");
        for (var i = 0; i < found.Count; i++)
        {
            var c = found[i];
            var box = boxes[i];
            var place = FinderPlaces.PlaceOf(box, env.WindowHeight);
            still[i] = _finderPlaces.Still(place);
            var on = OnMarker(box, snapshot, frameMs);
            if (on != PlateStatus.Confirmed)
                places.Add(place);
            if (on is not null)
            {
                onMarker++;
                continue;
            }

            var centreX = box.X + box.Width / 2.0;
            var centreY = box.Y + box.Height / 2.0;
            if (centreX < left || centreX > right || centreY < top || centreY > bottom)
            {
                outside++;
                continue;
            }

            if (c.Rows < 1)
            {
                noRows++;
                continue;
            }

            if (c.Score < LiveSettings.FinderBirthScoreMin)
            {
                low++;
                continue;
            }

            if (still[i] >= LiveSettings.FinderStillPasses)
            {
                fixedPlace++;
                continue;
            }

            if (regrowing && !InArea(c, centre))
            {
                regrow++;
                continue;
            }

            if (PastPlateLimit(box, snapshot, env))
            {
                plateLimit++;
                continue;
            }

            eligible.Add(i);
        }

        var (scanCentreX, scanCentreY) = RegionPlanner.ScanCentre(env.Geometry, env.Boundary, _settings);
        double CentreDistance(int i)
        {
            double dx = boxes[i].X + boxes[i].Width / 2.0 - scanCentreX, dy = boxes[i].Y + boxes[i].Height / 2.0 - scanCentreY;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        foreach (var i in eligible.OrderByDescending(i => Math.Floor(found[i].Score / LiveSettings.FinderBirthScoreBand + 1e-6)).ThenBy(CentreDistance).ThenBy(i => i))
        {
            if (born >= _settings.FinderBirthsPerPass)
            {
                capped++;
                continue;
            }

            born++;
            var c = found[i];
            var box = boxes[i];
            updates.Add(new NewMarkerUpdate(PipelineGroup.Scan, frameMs, snapshot.Epoch, box, FirstRequest(box, frameMs, snapshot, env, nowMs), c.SpeedGroup, Unseen: true));
            HandOverBirthCrop(scan, box, frame, snapshot.Epoch, env);
            traced?.Item().Box("b", box).Num("s", c.Score, 3).Int("rows", c.Rows);
        }

        _finderPlaces.Add(places);
        if (traced is not null)
            Trace!.Write(traced.EndArray().Int("onMarker", onMarker).Int("outside", outside).Int("noRows", noRows).Int("low", low).Int("still", fixedPlace).Int("regrow", regrow).Int("cap", capped).Int("plateLimit", plateLimit).Text());
        if (Trace is { Enabled: true } sink && sink.Takes("scn", "find") && finder.File is { } file)
            FinderReport.Write(sink, nowMs, image, scan.Region, frame.Sequence, frameMs, env.WindowHeight, finder.Name, file.Tau, file.LineAt1440, found, boxes, still, ms, PassMarkers(snapshot, frameMs));
    }

    private void HandOverBirthCrop(FrameRegion scan, PixelRect box, CapturedFrame frame, int epoch, PipelineEnvironment env)
    {
        if (BirthCrops is null || scan.Image.Empty())
            return;
        var scale = env.WindowHeight / 1440.0;
        if (RegionPlanner.CropAt(box, _settings.ReadMarginPx * scale, null, env.WindowWidth, env.WindowHeight, _settings) is not { } crop)
            return;
        if (crop.Intersect(scan.Region) != crop)
            return;
        var image = new OpenCvSharp.Mat();
        try
        {
            using var part = new OpenCvSharp.Mat(scan.Image, new OpenCvSharp.Rect(crop.X - scan.Region.X, crop.Y - scan.Region.Y, crop.Width, crop.Height));
            if (part.Channels() == 4)
                OpenCvSharp.Cv2.CvtColor(part, image, OpenCvSharp.ColorConversionCodes.BGRA2BGR);
            else
                part.CopyTo(image);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            image.Dispose();
            return;
        }

        _birthOut.Add(new BirthCrop(image, crop, box, frame.FrameMs, frame.Sequence, epoch, frame.WindowWidth, frame.WindowHeight, double.NaN));
    }

    private void SendBirthCrops()
    {
        if (_birthOut.Count == 0)
            return;
        if (BirthCrops is not { } crops)
        {
            DropBirthOut();
            return;
        }

        var handedMs = _clock.NowMs;
        foreach (var crop in _birthOut)
            if (!crops.Offer(crop with { HandedMs = handedMs }))
                _stats?.AddBirthCropDropped();

        _birthOut.Clear();
    }

    private void DropBirthOut()
    {
        foreach (var crop in _birthOut)
            crop.Image.Dispose();
        _birthOut.Clear();
    }

    private PlateStatus? OnMarker(PixelRect box, IndexSnapshot snapshot, double frameMs)
    {
        PlateStatus? found = null;
        foreach (var marker in snapshot.Markers)
        {
            var (px, py, _, _) = marker.Predict(frameMs, _predict);
            var on = OnLine(box, marker.Line, marker.Height) || OnLine(box, new PixelRect(px, py, marker.Width, marker.Height), marker.Height) || SharesLine(box, marker.Line);
            if (!on)
                continue;
            if (marker.Status == PlateStatus.Confirmed)
                return PlateStatus.Confirmed;
            found ??= marker.Status;
        }

        return found;
    }

    private static bool InArea(FinderCandidate c, (int X, int Y, int Width, int Height) area)
    {
        double x = c.X + c.W / 2.0, y = c.Y + c.H / 2.0;
        return x >= area.X && x < area.X + area.Width && y >= area.Y && y < area.Y + area.Height;
    }

    private static bool SharesLine(PixelRect box, PixelRect line)
    {
        var sharedRows = Math.Min(line.Y + line.Height, box.Y + box.Height) - Math.Max(line.Y, box.Y);
        var sharedColumns = Math.Min(line.X + line.Width, box.X + box.Width) - Math.Max(line.X, box.X);
        return sharedRows >= 0.5 * Math.Min(line.Height, box.Height) && sharedColumns > 0.0;
    }

    private bool OnLine(PixelRect line, PixelRect other, double lineHeight)
    {
        if (BoxMath.Overlap(line, other) > _settings.TrackedLineOverlap)
            return true;
        var half = _settings.TrackedLineOffsetLines * lineHeight;
        return Math.Abs(line.X + line.Width / 2.0 - (other.X + other.Width / 2.0)) <= half && Math.Abs(line.Y - other.Y) <= half;
    }
}
