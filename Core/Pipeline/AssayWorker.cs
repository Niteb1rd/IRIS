using System.Diagnostics;
using Iris.Core.Assay;
using OpenCvSharp;

namespace Iris.Core.Pipeline;

public sealed class AssayWorker : IDisposable
{
    private readonly Func<IAssayPictures, IReadOnlyList<AssayPanelRead>> _look;
    private readonly AssaySettings _settings;
    private readonly AssayInbox _inbox;
    private readonly IUpdateSink _sink;
    private readonly IMonotonicClock _clock;
    private readonly PipelineStats? _stats;
    private readonly AssayMatPictures _pictures = new();
    private readonly AssayWatch _watch;
    private AssayState? _sent;
    private int _sentEpoch;
    private double _lastFrameMs = double.NegativeInfinity;

    public AssayWorker(AssayChain chain, AssayInbox inbox, IUpdateSink sink, IMonotonicClock clock, PipelineStats? stats = null)
        : this(pictures => chain.Look(pictures, AssayReads.Alarm, chain.Settings.LeastBarPx), chain.Settings, inbox, sink, clock, stats)
    {
    }

    public AssayWorker(
        Func<IAssayPictures, IReadOnlyList<AssayPanelRead>> look, AssaySettings settings, AssayInbox inbox, IUpdateSink sink, IMonotonicClock clock,
        PipelineStats? stats = null)
    {
        _look = look;
        _settings = settings;
        _inbox = inbox;
        _sink = sink;
        _clock = clock;
        _stats = stats;
        _watch = new AssayWatch(settings);
    }

    public ITraceSink? Trace { get; set; }

    public Action<AssayState>? Counted { get; set; }

    public Action<Mat, AssayState, string>? KeepPanel { get; set; }

    public bool Step(int waitMs)
    {
        if (!_inbox.TryTake(waitMs, out var frame, out var window, out var epoch))
            return false;
        try
        {
            Look(frame, window, epoch);
        }
        finally
        {
            _inbox.Done(frame, _watch.NextLookMs);
        }

        return true;
    }

    public void Rest() => _inbox.Clear();

    public void Idle(int epoch)
    {
        _inbox.Clear();
        var sent = _sent;
        _sent = null;
        if (sent is null || epoch != _sentEpoch)
            return;
        var nowMs = _clock.NowMs;
        UpdateTiming.Send(_sink, [new AssayUpdate(PipelineGroup.Assay, _lastFrameMs, _sentEpoch, null)], _clock, nowMs, _lastFrameMs);
    }

    private void Look(CapturedFrame frame, FrameRegion window, int epoch)
    {
        var workStartMs = _clock.NowMs;
        var started = Stopwatch.GetTimestamp();
        var frameMs = frame.FrameMs;
        _lastFrameMs = Math.Max(_lastFrameMs, frameMs);
        var image = window.Image;
        _pictures.Use(image);
        var reads = _look(_pictures);
        var sight = AssayWatch.Sight(reads, image.Cols, image.Rows, _settings);
        var state = _watch.Look(frameMs, sight);
        var ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        _stats?.AddAssayLook(ms, sight.Panel, sight.Quality is not null);
        if (Trace.Line(_clock.NowMs, "asy", "look") is { } t)
        {
            t.Int("seq", frame.Sequence).Num("fms", frameMs).Num("ms", ms).Int("finds", reads.Count).Str("why", sight.Why).Bool("panel", sight.Panel);
            if (sight.Read is { } read)
            {
                t.Num("score", read.Find.Score, 3).Num("points", read.PointScore, 3).Num("cx", read.Find.CentreX, 1).Num("cy", read.Find.CentreY, 1);
                if (read.Panel is { } panel)
                    t.Num("bar", panel.Bar, 1).Num("residual", read.Residual, 4).Int("fields", read.Fields.Count);
            }

            if (sight.Quality is { } quality)
                t.Int("quality", quality).Int("rows", sight.Rows.Count);
            Trace!.Write(t.Text());
        }

        var counted = _watch.Counted;
        if (counted != _sent || (counted is not null && epoch != _sentEpoch))
        {
            _sent = counted;
            _sentEpoch = epoch;
            UpdateTiming.Send(_sink, [new AssayUpdate(PipelineGroup.Assay, frameMs, epoch, counted)], _clock, workStartMs, frameMs);
        }

        if (state is null)
            return;
        _stats?.AddAssayCounted();
        if (Trace.Line(_clock.NowMs, "asy", "count") is { } c)
            Trace!.Write(c.Int("seq", frame.Sequence).Num("fms", frameMs).Num("scanMs", state.ScanMs).Int("quality", state.Quality).Text());
        Counted?.Invoke(state);
        if (KeepPanel is { } keep && sight.Read is { Panel: { } straight } kept)
        {
            keep(_pictures.WarpedMat(straight.ToScreen, straight.Width, straight.Height), state, AssaySidecar.Json(state, kept, image.Cols, image.Rows));
        }
    }

    public void Dispose() => _pictures.Dispose();
}
