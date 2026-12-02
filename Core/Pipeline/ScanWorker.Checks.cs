
using System.Diagnostics;
using System.Globalization;
using Iris.Core.Detection;
using Iris.Core.Overlay;
using OpenCvSharp;

namespace Iris.Core.Pipeline;

public sealed partial class ScanWorker
{
    private PixelCheck _pixelCheck;
    private PlateCheck _plateCheck;
    private bool _checkSkipped;
    private bool _pixelPass;
    private bool _checkPathFailed;

    public PixelReadPath? CheckPath { get; set; }

    private void RunCheck(MarkerRecord marker, FrameRegion region, double frameMs, int epoch, IndexSnapshot snapshot, List<PixelRect> claimed, List<IndexUpdate> updates)
    {
        _checkBackground = _stats is not null || Trace is { Enabled: true }
            ? PlateBackground.Measure(region.Image, marker.Line.X - region.Region.X, marker.Line.Y - region.Region.Y, marker.Line.Width, marker.Line.Height)
            : null;
        _pixelCheck = default;
        _plateCheck = default;
        _checkSkipped = false;
        _pixelPass = false;
        _pixelCheckTicks = 0;
        var fresh = marker.LineMs >= frameMs;
        var (ppx, ppy, predictedMargin, _) = marker.Predict(frameMs, _predict);
        var px = fresh ? marker.X : ppx;
        var py = fresh ? marker.Y : ppy;
        var margin = fresh
            ? Math.Max(_settings.SearchBaseLines, _settings.CheckMarginLines) * marker.Height
            : Math.Max(predictedMargin, _settings.CheckMarginLines * marker.Height);
        var crop = new CropImage(region.Image, region.Region, false);
        if (marker.Status == PlateStatus.Confirmed)
        {
            if (SkipsCheck(marker, px, py, frameMs, snapshot))
                return;
            CheckConfirmed(marker, crop, px, py, margin, frameMs, epoch, snapshot, updates);
            return;
        }

        if (PlateCheckOf(marker, crop, new PixelRect(px, py, marker.Width, marker.Height), snapshot) is { } plate)
        {
            var at = plate.Box ?? new PixelRect(px, py, marker.Width, marker.Height);
            if (plate.Pass && !claimed.Any(c => BoxMath.Overlap(at, c) > _settings.ClaimedOverlapCheck))
            {
                claimed.Add(at);
                _fails[marker.Id] = 0;
                TraceCheck(marker, frameMs, px, py, margin, at, null, false, true, 0, 0);
                return;
            }
        }

        var fails = _fails.GetValueOrDefault(marker.Id) + 1;
        _fails[marker.Id] = fails;
        TraceCheck(marker, frameMs, px, py, margin, null, null, false, true, fails, 0);
        if (fails >= _settings.UnconfirmedCheckFails)
        {
            End(marker.Id, frameMs, epoch, updates, unconfirmedOnly: true);
            _stats?.AddEndUnconfirmed();
        }
    }

    private void CheckConfirmed(
        MarkerRecord marker, CropImage crop, double px, double py, double margin, double frameMs, int epoch, IndexSnapshot snapshot, List<IndexUpdate> updates)
    {
        var expected = new PixelRect(px, py, marker.Width, marker.Height);
        var pixelPass = PixelCheckOf(marker, crop, expected, snapshot);
        var distanceRead = false;
        PixelRect? read = null;
        if (_pixelCheck.Ran)
        {
            var otherName = _pixelCheck.Text is not null && !_pixelCheck.OwnName && _pixelCheck.Margin >= _settings.PixelNameMinMarginNats;
            distanceRead = _pixelCheck.Found && _pixelCheck.Distance.Pass && _pixelCheck.Box is not null && !otherName;
            read = distanceRead ? _pixelCheck.Box : null;
            _stats?.AddPixelCheck(_pixelCheck.Found, pixelPass, distanceRead, _pixelCheck.FinderMs + _pixelCheck.ReaderMs + _pixelCheck.Distance.Ms);
        }

        var tracked = frameMs - marker.LastFoundMs <= IndexModel.FreshnessLimitMs(snapshot, _settings);
        PixelRect? anchor = null;
        if (!tracked && pixelPass && read is { } found)
        {
            var line = new PixelRect(found.X, found.Y, marker.Width, marker.Height);
            if (!ReanchorTakesAnotherPlate(marker, line, frameMs, snapshot))
            {
                anchor = line;
                updates.Add(new PositionUpdate(PipelineGroup.Scan, frameMs, epoch, marker.Id, line, PartialLine.StoredWidth(marker)));
            }
        }

        var fails = distanceRead || pixelPass ? 0 : _fails.GetValueOrDefault(marker.Id) + 1;
        var lost = tracked ? 0 : _lost.GetValueOrDefault(marker.Id) + 1;
        _fails[marker.Id] = fails;
        _lost[marker.Id] = lost;
        TraceCheck(marker, frameMs, px, py, margin, read, anchor, tracked, true, fails, lost);
        if (fails >= _settings.ConfirmedCheckFails || lost >= _settings.ConfirmedNoTrackChecks)
        {
            End(marker.Id, frameMs, epoch, updates);
            if (fails >= _settings.ConfirmedCheckFails)
                _stats?.AddEndConfirmedReads();
            else
                _stats?.AddEndConfirmedNoTracking();
        }
    }

    private (double X, double Y) PlaceOf(MarkerRecord other, double frameMs)
    {
        if (other.LineMs < frameMs)
        {
            var (ppx, ppy, _, _) = other.Predict(frameMs, _predict);
            return (ppx, ppy);
        }

        return (other.X, other.Y);
    }

    private bool ReanchorTakesAnotherPlate(MarkerRecord marker, PixelRect line, double frameMs, IndexSnapshot snapshot)
    {
        foreach (var other in snapshot.Markers)
        {
            if (other.Id == marker.Id)
                continue;
            var (x, y) = PlaceOf(other, frameMs);
            if (BoxMath.Overlap(line, new PixelRect(x, y, other.Width, other.Height)) > _settings.ClaimedOverlap)
                return true;
        }

        return marker.NameRel is { } rel && OverlapsOtherPlate(marker.Id, NameBoxAt(rel, line.X + marker.Width / 2.0, line.Y), frameMs, snapshot);
    }

    private bool OverlapsOtherPlate(int id, PixelRect matched, double frameMs, IndexSnapshot snapshot)
    {
        foreach (var other in snapshot.Markers)
        {
            if (other.Id == id)
                continue;
            var (x, y) = PlaceOf(other, frameMs);
            var area = other.Status == PlateStatus.Confirmed && other.NameRel is { } otherRel
                ? NameBoxAt(otherRel, x + other.Width / 2.0, y)
                : new PixelRect(x, y, other.Width, other.Height);
            if (BoxMath.Overlap(matched, area) > _settings.ClaimedOverlapCheck)
                return true;
        }

        return false;
    }

    private bool SkipsCheck(MarkerRecord marker, double px, double py, double frameMs, IndexSnapshot snapshot)
    {
        if (!_settings.ReadBacked || frameMs - marker.AgreedMs > _settings.CheckSkipAgreedMs
            || frameMs - marker.LastFoundMs > IndexModel.FreshnessLimitMs(snapshot, _settings))
            return false;
        _checkSkipped = true;
        _fails[marker.Id] = 0;
        _lost[marker.Id] = 0;
        _stats?.AddCheckSkipped();
        TraceCheck(marker, frameMs, px, py, 0, null, null, true, true, 0, 0);
        return true;
    }

    private PlateCheck? PlateCheckOf(MarkerRecord marker, CropImage crop, PixelRect expected, IndexSnapshot snapshot)
    {
        if (CheckPath is not { } path || snapshot.WindowHeight <= 0)
            return null;
        var started = Stopwatch.GetTimestamp();
        try
        {
            _plateCheck = path.CheckPlate(crop, expected, marker.Height, marker.Status == PlateStatus.Stopped, snapshot.WindowHeight, _settings);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _plateCheck = default;
            if (!_checkPathFailed)
            {
                _checkPathFailed = true;
                Faults.Write(_wall.UtcNow, "Pixel checks: a check failed (" + ex.GetType().Name + ": " + ex.Message + ")");
            }
        }
        finally
        {
            _pixelCheckTicks = Stopwatch.GetTimestamp() - started;
        }

        if (!_plateCheck.Ran)
            return null;
        _stats?.AddPlateCheck(marker.Status, _plateCheck.Pass, _plateCheck.FinderMs + _plateCheck.Distance.Ms);
        return _plateCheck;
    }

    private bool PixelCheckOf(MarkerRecord marker, CropImage crop, PixelRect expected, IndexSnapshot snapshot)
    {
        _pixelCheck = default;
        if (CheckPath is not { } path || marker.Name is not { } name || snapshot.WindowHeight <= 0)
            return false;
        var started = Stopwatch.GetTimestamp();
        try
        {
            _pixelCheck = path.Check(crop, expected, marker.Height, name, NameplateDetectorSettings.Default.MinNameLength, snapshot.WindowHeight, _settings);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _pixelCheck = default;
            if (!_checkPathFailed)
            {
                _checkPathFailed = true;
                Faults.Write(_wall.UtcNow, "Pixel checks: a check failed (" + ex.GetType().Name + ": " + ex.Message + ")");
            }
        }

        _pixelCheckTicks = Stopwatch.GetTimestamp() - started;
        _pixelPass = _pixelCheck.OwnName && _pixelCheck.Margin >= _settings.PixelNameMinMarginNats;
        return _pixelPass;
    }

    private void TraceCheck(
        MarkerRecord marker, double frameMs, double px, double py, double margin, PixelRect? read, PixelRect? moved, bool tracked, bool verified, int fails, int lost)
    {
        if (_checkBackground is { } bg)
            _stats?.AddBandCheck(PlateBackground.BandOf(bg), fails == 0);
        if (Trace.Line(_clock.NowMs, "scn", "check") is not { } t)
            return;
        t.Int("seq", _frameSeq).Num("fms", frameMs).Int("mid", marker.Id).Str("st", marker.Status.ToString()).Box("line", marker.Line).Num("lastFound", marker.LastFoundMs)
            .Num("px", px).Num("py", py).Num("margin", margin).Bool("tracked", tracked).Bool("read", read is not null).Bool("verified", verified)
            .Num("bg", _checkBackground ?? double.NaN, 0).Int("fails", fails).Int("noTrack", lost);
        if (_checkSkipped)
            t.Bool("skipped", true);
        if (marker.Status != PlateStatus.Confirmed && _plateCheck.Ran)
        {
            t.Bool("pxFound", _plateCheck.Found).Num("pxScore", _plateCheck.Score, 3).Int("pxRows", _plateCheck.Rows).Bool("pxStopped", _plateCheck.Stopped)
                .Str("pxDist", _plateCheck.Distance.Verdict).Str("pxDistText", _plateCheck.Distance.Text).Num("pxDistMargin", _plateCheck.Distance.Margin, 2)
                .Bool("pxPass", _plateCheck.Pass).Num("pxMs", _plateCheck.FinderMs + _plateCheck.Distance.Ms, 2);
            if (_plateCheck.Box is { } box)
                t.Box("pxBox", box);
        }

        if (marker.Status == PlateStatus.Confirmed && _pixelCheck.Ran)
        {
            t.Str("pxDist", _pixelCheck.Distance.Verdict).Str("pxDistText", _pixelCheck.Distance.Text).Num("pxDistMargin", _pixelCheck.Distance.Margin, 2);
            t.Bool("pxFound", _pixelCheck.Found).Num("pxScore", _pixelCheck.Score, 3).Int("pxRows", _pixelCheck.Rows).Str("pxText", _pixelCheck.Text).Num("pxMargin", _pixelCheck.Margin, 2)
                .Bool("pxOwn", _pixelCheck.OwnName).Bool("pxPass", _pixelPass)
                .Num("pxMs", _pixelCheck.FinderMs + _pixelCheck.ReaderMs + _pixelCheck.Distance.Ms, 2);
            if (_pixelCheck.Box is { } pb)
                t.Box("pxBox", pb);
        }

        if (read is { } r)
            t.Box("readBox", r);
        if (moved is { } m)
            t.Box("moveTo", m).Num("moveDist", Math.Sqrt((m.X - marker.X) * (m.X - marker.X) + (m.Y - marker.Y) * (m.Y - marker.Y)), 1);
        Trace!.Write(t.Text());
    }

    private static PixelRect NameBoxAt(PixelRect rel, double centreX, double top) => new(centreX + rel.X, top + rel.Y, rel.Width, rel.Height);
}
