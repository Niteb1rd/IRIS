
using System.Diagnostics;
using Iris.Core.Mining;
using Iris.Core.Overlay;

namespace Iris.Core.Pipeline;

public sealed partial class ScanWorker
{
    public MiningSignalReader? Mining { get; set; }

    public MiningTableSource? MiningTables { get; set; }

    public bool MiningEnabled { get; set; }

    public (int TopPx, int BottomPx, int WidthPx)? MiningBoundary { get; set; }

    public Action<SignalRead, string?>? MiningLocked { get; set; }

    private PixelRect? MiningSearchArea(IndexSnapshot snapshot, PipelineEnvironment env)
    {
        if (!MiningEnabled || Mining is null || snapshot.Mining is not null)
            return null;
        var area = MiningBoundary is { } boundary
            ? MiningSignalReader.BoundaryArea(env.WindowWidth, env.WindowHeight, boundary.TopPx, boundary.BottomPx, boundary.WidthPx)
            : MiningSignalReader.SearchArea(env.WindowWidth, env.WindowHeight, Mining.Settings);
        return area.IsEmpty ? null : area;
    }

    private void SearchMining(IndexSnapshot snapshot, FrameRegion region, CapturedFrame frame, List<IndexUpdate> updates)
    {
        if (Mining is null || snapshot.Mining is not null || region.Image.Empty())
            return;
        var started = Stopwatch.GetTimestamp();
        var read = Mining.Search(region.Image, region.Region, frame.WindowHeight);
        var ms = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
        var (finderMs, readMs) = Mining.LastMs;
        _stats?.AddMiningSearch(ms);
        if (Trace.Line(_clock.NowMs, "scn", "mining") is { } traced)
            Trace!.Write(traced.Int("seq", frame.Sequence).Num("fms", frame.FrameMs).Num("ms", ms, 2).Num("fndMs", finderMs, 2).Num("rdMs", readMs, 2)
                .Str("state", read.State.ToString()).Str("text", read.Text).Num("score", read.Score, 3).Num("margin", read.MinMargin, 2)
                .Num("x", read.Found ? read.Corners.Centre.X : double.NaN, 1).Num("y", read.Found ? read.Corners.Centre.Y : double.NaN, 1)
                .Num("dh", read.DigitHeight, 1).Text());
        if (!read.Found)
            return;
        var table = MiningTables?.Current(_clock.NowMs) ?? MiningTable.Embedded;
        var state = MiningState.FromLock(read, frame.FrameMs, table);
        updates.Add(new MiningUpdate(PipelineGroup.Scan, frame.FrameMs, snapshot.Epoch, state));
        _stats?.AddMiningLock();
        MiningLocked?.Invoke(read, state.Label);
    }
}
