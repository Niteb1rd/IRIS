
using System.Diagnostics;
using Iris.Core.Mining;
using Iris.Core.Overlay;
using OpenCvSharp;

namespace Iris.Core.Pipeline;

public sealed partial class ScanWorker
{
    public MiningSignalReader? Mining { get; set; }

    public MiningTableSource? MiningTables { get; set; }

    public bool MiningEnabled { get; set; }

    public double GameFovDegrees { get; set; } = double.NaN;

    public (int TopPx, int BottomPx, int WidthPx)? MiningBoundary { get; set; }

    public Action<SignalRead, string?>? MiningLocked { get; set; }

    public Action<Mat, Rect, int, int, SignalRead, string>? KeepLockCrop { get; set; }

    public (int TopPx, int BottomPx, int WidthPx)? LockCropBoundary { get; set; }

    private PixelRect? MiningSearchArea(IndexSnapshot snapshot, PipelineEnvironment env)
    {
        if (!MiningEnabled || Mining is null || snapshot.Mining is not null)
            return null;
        var area = MiningBoundary is { } boundary
            ? MiningSignalReader.BoundaryArea(env.WindowWidth, env.WindowHeight, boundary.TopPx, boundary.BottomPx, boundary.WidthPx)
            : MiningSignalReader.SearchArea(env.WindowWidth, env.WindowHeight, Mining.Settings);
        return area.IsEmpty ? null : area;
    }

    private void SearchMining(IndexSnapshot snapshot, FrameRegion region, FrameRegion whole, CapturedFrame frame, List<IndexUpdate> updates)
    {
        if (Mining is null || snapshot.Mining is not null || region.Image.Empty())
            return;
        var top = Mining.Settings.SearchReads(MiningSignalReader.AreaShare(region.Region, frame.WindowWidth, frame.WindowHeight));
        MiningTable? table = null;
        var started = Stopwatch.GetTimestamp();
        Mining.GameFovDegrees = GameFovDegrees;
        var search = Mining.Search(region.Image, region.Region, frame.WindowWidth, frame.WindowHeight, top,
            found => MiningLabelState.IsNumber(found, table ??= MiningTables?.Current(_clock.NowMs) ?? MiningTable.Embedded));
        var ms = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
        var (finderMs, readMs) = Mining.LastMs;
        _stats?.AddMiningSearch(ms);
        var read = search.Read;
        var locks = search.Locked;
        var kept = locks ? KeepLockFrame(read, whole, frame) : null;
        if (Trace.Line(_clock.NowMs, "scn", "mining") is { } traced)
        {
            traced.Int("seq", frame.Sequence).Num("fms", frame.FrameMs).Num("ms", ms, 2).Num("fndMs", finderMs, 2).Num("rdMs", readMs, 2)
                .Str("state", read.State.ToString()).Str("text", read.Text).Num("score", read.Score, 3).Num("margin", read.MinMargin, 2)
                .Num("x", read.Found ? read.Corners.Centre.X : double.NaN, 1).Num("y", read.Found ? read.Corners.Centre.Y : double.NaN, 1)
                .Num("dh", read.DigitHeight, 1).Num("pw", read.Found ? read.Pin.Width : double.NaN, 1).Num("ph", read.Found ? read.Pin.Height : double.NaN, 1)
                .Num("hn", read.HasNumber, 2).Str("end", read.End).Bool("lock", locks).Int("top", top);
            if (kept is not null)
                traced.Str("kept", kept);
            search.AddTo(traced);
            Trace!.Write(traced.Text());
        }

        if (!read.Found)
            return;
        if (!locks || table is null)
        {
            _stats?.AddMiningFindWithoutNumber();
            return;
        }

        var state = MiningState.FromLock(read, frame.FrameMs, table);
        updates.Add(new MiningUpdate(PipelineGroup.Scan, frame.FrameMs, snapshot.Epoch, state));
        _stats?.AddMiningLock(search.Rank);
        MiningLocked?.Invoke(read, state.Label);
    }

    private string? KeepLockFrame(SignalRead read, FrameRegion whole, CapturedFrame frame)
    {
        if (KeepLockCrop is null || LockCropBoundary is not { } boundary || Mining is null)
            return null;
        if (LockCropPart(read, whole, frame.WindowWidth, frame.WindowHeight, boundary, Mining.Settings) is not { } cut)
            return null;
        var reason = cut.Whole ? "lock" : "lockpart";
        try
        {
            KeepLockCrop(cut.Part.Image, cut.Part.Region, frame.WindowWidth, frame.WindowHeight, read, reason);
            return reason;
        }
        catch (Exception ex) when (ex is OpenCVException or ArgumentException or InvalidOperationException)
        {
            return "error";
        }
        finally
        {
            if (!ReferenceEquals(cut.Part, whole))
                cut.Part.Image.Dispose();
        }
    }

    public static (FrameRegion Part, bool Whole)? LockCropPart(
        SignalRead read, FrameRegion whole, int windowWidth, int windowHeight, (int TopPx, int BottomPx, int WidthPx) boundary, MiningSettings settings)
    {
        if (MiningSignalReader.LockCropWindow(read, windowWidth, windowHeight, boundary, settings) is not { } window)
            return null;
        var rect = RegionPlanner.ToWindowRect(window, windowWidth, windowHeight);
        return whole.Part(rect) is { } part ? (part, part.Region == rect) : null;
    }
}
