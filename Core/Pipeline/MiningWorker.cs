using System.Diagnostics;
using Iris.Core.Mining;
using Iris.Core.Overlay;
using OpenCvSharp;

namespace Iris.Core.Pipeline;

public sealed class MiningWorker : IDisposable
{

    private readonly MiningSettings _settings;
    private readonly MiningSignalReader _reader;
    private readonly MiningTableSource? _tables;
    private readonly IUpdateSink _sink;
    private readonly IMonotonicClock _clock;
    private readonly PipelineStats? _stats;
    private MiningLabelState? _state;
    private LabelColours? _colours;
    private (BoxCorners Corners, double FrameMs)? _last, _before;
    private readonly BoxPoseFilter _pose;
    private readonly LabelPlace _place;
    private readonly HudFov _fov;
    private readonly BoxInk _ink;
    private readonly LabelFreeze _freeze;
    private Point2d? _inkCentre;
    private double _sentDigitHeight;
    private MiningState? _published;
    private int _looks, _reads;
    private double _finderMs, _readMs;
    private double _stateLockedMs = double.NaN;
    private double? _requestLockedMs;
    private double _lastFrameMs = double.NegativeInfinity;
    private long _tick;
    private int _epoch = int.MinValue;
    private readonly TrackingSchedule _schedule = new();
    private readonly TrackingSchedule _readSchedule = new();

    public MiningWorker(
        MiningSettings settings, MiningSignalReader reader, MiningTableSource? tables, IUpdateSink sink, IMonotonicClock clock, PipelineStats? stats = null)
    {
        _settings = settings;
        _crops = new MiningCropRule(settings);
        _reader = reader;
        _tables = tables;
        _sink = sink;
        _clock = clock;
        _stats = stats;
        _pose = new BoxPoseFilter(settings);
        _place = new LabelPlace(settings);
        _fov = new HudFov(settings);
        _ink = new BoxInk(settings);
        _freeze = new LabelFreeze(settings);
    }

    public double GameFovDegrees { get; set; } = double.NaN;

    public double TrackMaxHz { get; set; } = MiningSettings.Default.TrackNormalHz;

    public double ReadHz { get; set; } = MiningSettings.Default.ReadNormalHz;

    public ITraceSink? Trace { get; set; }

    public Action<SignalRead, MiningState?>? Changed { get; set; }

    public Action<Mat, Rect, int, int, SignalRead, string>? KeepCrop { get; set; }

    private readonly MiningCropRule _crops;


    public Action<LossGroup>? KeepLoss
    {
        get => _loss?.Emit;
        set
        {
            _loss?.Dispose();
            _loss = value is null ? null : new MiningLossCapture(_settings) { Emit = value };
        }
    }

    private MiningLossCapture? _loss;

    public bool HasPending => _requestLockedMs is not null;

    public bool Accepts(CapturedFrame frame) => _requestLockedMs is not null && frame.FrameMs > _lastFrameMs && Window(frame) is not null;

    private static FrameRegion? Window(CapturedFrame frame)
    {
        foreach (var region in frame.Regions)
            if (region.Requester == PipelineGroup.Mining && region.Kind == RequestKind.MiningCrop && !region.Image.Empty())
                return region;
        return null;
    }

    public void Prepare(IndexSnapshot snapshot, PipelineEnvironment env, double nowMs, bool enabled)
    {
        SyncEpoch(snapshot);
        if (snapshot.Mining is not { } locked)
        {
            _requestLockedMs = null;
            return;
        }

        if (!enabled)
        {
            _requestLockedMs = null;
            Send(new List<IndexUpdate> { new MiningUpdate(PipelineGroup.Mining, Math.Max(snapshot.NewFrameMs, locked.LockedMs), snapshot.Epoch, null) }, nowMs);
            return;
        }

        _tick++;
        var area = MiningSignalReader.TrackWindow(Predict(locked, snapshot, env.WindowHeight), env.WindowWidth, env.WindowHeight, _settings);
        if (area.IsEmpty)
            return;
        var madeFrom = snapshot.NewFrameMs;
        var spec = new RequestSpec(PipelineGroup.Mining, RequestKind.MiningCrop, area, _tick, madeFrom, nowMs, nowMs + _settings.TrackRequestMs, false);
        _requestLockedMs = locked.LockedMs;
        Send(new List<IndexUpdate> { new RequestUpdate(PipelineGroup.Mining, madeFrom, snapshot.Epoch, 0, spec) }, nowMs);
    }

    private (Point2d Centre, double DigitHeight, double Reach) Expected(MiningState locked, double frameMs, int windowHeight)
    {
        double Reach(double digit, double sinceMs) =>
            _settings.TrackGateLines * digit + _settings.TrackGateGrowPxPerMs * windowHeight / 1440.0 * Math.Max(0.0, sinceMs);
        if (_stateLockedMs != locked.LockedMs || _last is not { } last)
            return (locked.Corners.Centre, locked.DigitHeight, Reach(locked.DigitHeight, frameMs - locked.LockedMs));
        var centre = last.Corners.Centre;
        var digit = last.Corners.Height * MiningBoxReader.CapShare;
        var reach = Reach(digit, frameMs - last.FrameMs);
        if (_before is not { } before || !(last.FrameMs > before.FrameMs))
            return (centre, digit, reach);
        var span = last.FrameMs - before.FrameMs;
        var ahead = Math.Max(0.0, frameMs - last.FrameMs);
        var limit = _settings.TrackHeight / 4.0 * windowHeight / 1440.0;
        var dx = Math.Clamp((centre.X - before.Corners.Centre.X) / span * ahead, -limit, limit);
        var dy = Math.Clamp((centre.Y - before.Corners.Centre.Y) / span * ahead, -limit, limit);
        return (new Point2d(centre.X + dx, centre.Y + dy), digit, reach);
    }

    private Point2d Predict(MiningState locked, IndexSnapshot snapshot, int windowHeight)
    {
        if (_stateLockedMs != locked.LockedMs || _last is not { } last)
            return locked.Corners.Centre;
        var centre = last.Corners.Centre;
        if (_before is not { } before || !(last.FrameMs > before.FrameMs))
            return centre;
        var ahead = Math.Max(0.0, snapshot.NewFrameMs - last.FrameMs) + snapshot.NominalFrameIntervalMs;
        var span = last.FrameMs - before.FrameMs;
        var limit = _settings.TrackHeight / 4.0 * windowHeight / 1440.0;
        var dx = Math.Clamp((centre.X - before.Corners.Centre.X) / span * ahead, -limit, limit);
        var dy = Math.Clamp((centre.Y - before.Corners.Centre.Y) / span * ahead, -limit, limit);
        return new Point2d(centre.X + dx, centre.Y + dy);
    }

    public void Process(IndexSnapshot snapshot, CapturedFrame frame)
    {
        SyncEpoch(snapshot);
        if (_requestLockedMs is not { } requestFor || frame.FrameMs <= _lastFrameMs || Window(frame) is not { } region)
            return;
        _lastFrameMs = frame.FrameMs;
        if (snapshot.Mining is not { } locked || locked.LockedMs != requestFor)
            return;
        if (TrackMaxHz > 0.0 && !_schedule.Offer(frame.FrameMs, TrackMaxHz))
            return;

        if (_state is null || _stateLockedMs != locked.LockedMs)
        {
            ForgetLock();
            _state = new MiningLabelState(_settings, locked.LockedMs, locked.Value, locked.Label);
            _colours = new LabelColours(_settings, locked.TextColour, locked.BackColour);
            _stateLockedMs = locked.LockedMs;
            _crops.Reset();
            _sentDigitHeight = locked.DigitHeight;
            _pose.Reset();
            _pose.Add(locked.Corners, locked.LockedMs);
            _place.Reset();
            _place.Add(locked.Corners.Centre, locked.LockedMs, frame.WindowHeight, _sentDigitHeight);
            _freeze.Start(locked.LockedMs);
        }

        _fov.SetGameFov(GameFovDegrees, frame.FrameMs);
        _reader.GameFovDegrees = GameFovDegrees;
        var readDue = ReadHz > 0.0 && _readSchedule.Due(frame.FrameMs, ReadHz);
        var started = Stopwatch.GetTimestamp();
        var read = _reader.Track(region.Image, region.Region, frame.WindowWidth, frame.WindowHeight, readDue, Expected(locked, frame.FrameMs, frame.WindowHeight));
        var ms = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
        var (finderMs, readMs) = _reader.LastMs;
        _stats?.AddMiningRead(ms);
        _looks++;
        if (!double.IsNaN(finderMs))
            _finderMs += finderMs;
        if (read.Read)
        {
            _readSchedule.Take(frame.FrameMs, ReadHz);
            _reads++;
            _readMs += readMs;
        }

        string? kept = null;
        if (KeepCrop is not null && _crops.Take(read, frame.FrameMs) is { } reason)
        {
            kept = reason;
            try
            {
                KeepCrop(region.Image, region.Region, frame.WindowWidth, frame.WindowHeight, read, reason);
            }
            catch (Exception ex) when (ex is OpenCVException or ArgumentException or InvalidOperationException)
            {
                kept = "error";
            }
        }

        var table = _tables?.Current(_clock.NowMs) ?? MiningTable.Embedded;
        if (read.Read || !read.Found)
            _loss?.Add(read, region, frame, table);
        var labelBefore = _state.Label;
        var changed = _state.Apply(read, frame.FrameMs, table);
        var sure = !_state.Ended && read.State == SignalState.Signal;
        var recoloured = sure && _colours!.Add(read.TextColour, read.BackColour, _clock.NowMs);
        var frozen = _freeze.Look(frame.FrameMs, read.Found, MiningLabelState.IsNumber(read, table), _state.LastNumberMs);
        var moved = false;
        var stopped = false;
        _inkCentre = null;
        if (read.Found && !frozen && !_state.Ended)
        {
            _before = _last;
            _last = (read.Corners, frame.FrameMs);
            moved = Follow(read, region, frame.FrameMs, frame.WindowHeight);
        }
        else if (!_state.Ended && _published is { Placed: true } shown && (shown.VelocityX != 0.0 || shown.VelocityY != 0.0))
        {
            var (x, y) = IndexModel.MiningPlaceAt(shown, _clock.NowMs);
            _place.Stop(new Point2d(x, y));
            stopped = true;
        }

        if (Trace.Line(_clock.NowMs, "mng", "read") is { } traced)
        {
            traced.Int("seq", frame.Sequence).Num("fms", frame.FrameMs).Num("ms", ms, 2).Num("fndMs", finderMs, 2).Num("rdMs", readMs, 2)
                .Str("state", read.State.ToString()).Str("text", read.Text).Num("score", read.Score, 3).Num("margin", read.MinMargin, 2)
                .Num("x", read.Found ? read.Corners.Centre.X : double.NaN, 1).Num("y", read.Found ? read.Corners.Centre.Y : double.NaN, 1)
                .Num("dh", read.DigitHeight, 1).Num("pw", read.Found ? read.Pin.Width : double.NaN, 1).Num("ph", read.Found ? read.Pin.Height : double.NaN, 1)
                .Num("hn", read.HasNumber, 2).Str("end", read.End)
                .Num("rx", _inkCentre?.X ?? double.NaN, 1).Num("ry", _inkCentre?.Y ?? double.NaN, 1).Num("fov", _fov.Shown(frame.FrameMs), 2).Bool("read", read.Read).Bool("moved", moved).Str("label", _state.Label).Bool("ended", _state.Ended)
                .Str("stage", _place.Stage.ToString()).Bool("frozen", frozen).Bool("stopped", stopped);
            if (read.Found)
                traced.Numbers("corners", read.Corners.Coordinates());
            if (kept is not null)
                traced.Str("kept", kept);
            Trace!.Write(traced.Text());
        }
        if (changed || recoloured || moved || stopped)
            Publish(snapshot, frame, locked, read, labelBefore, moved, stopped);
    }

    private bool Follow(SignalRead read, FrameRegion region, double frameMs, int windowHeight)
    {
        try
        {
            _inkCentre = _ink.Refine(region.Image, region.Region, read.Corners, _state?.Value);
        }
        catch (Exception ex) when (ex is OpenCVException or InvalidOperationException or IndexOutOfRangeException or ArgumentException or OverflowException)
        {
            _inkCentre = null;
        }

        var corners = _inkCentre is { } c ? read.Corners.Offset(c.X - read.Corners.Centre.X, c.Y - read.Corners.Centre.Y) : read.Corners;
        _pose.Add(corners, frameMs);
        _place.Add(corners.Centre, frameMs, windowHeight, _sentDigitHeight);
        if (double.IsFinite(_pose.HeldHeight) && !_pose.SizeSettling)
            _sentDigitHeight = _pose.HeldHeight * MiningBoxReader.CapShare;
        return true;
    }

    private void Publish(IndexSnapshot snapshot, CapturedFrame frame, MiningState locked, SignalRead read, string? labelBefore, bool moved, bool stopped)
    {
        var state = _state!;
        var next = state.Ended ? null : locked with { Value = state.Value, Label = state.Label, TextColour = _colours!.Text, BackColour = _colours.Back };
        if (next is not null && moved && _pose.HasPose)
        {
            var corners = _pose.Corners(frame.WindowWidth, frame.WindowHeight, _fov.Shown(frame.FrameMs), frame.FrameMs);
            var (vx, vy) = _place.Velocity;
            var place = double.IsFinite(_place.Place.X) ? _place.Place : corners.Centre;
            next = next with
            {
                Corners = corners, SignalBox = corners.Bounds, DigitHeight = _sentDigitHeight, CornersMs = frame.FrameMs, VelocityX = vx, VelocityY = vy,
                PlaceX = place.X, PlaceY = place.Y,
            };
        }
        else if (next is not null && stopped && double.IsFinite(_place.Place.X))
            next = next with { PlaceX = _place.Place.X, PlaceY = _place.Place.Y, VelocityX = 0.0, VelocityY = 0.0, CornersMs = frame.FrameMs };

        _published = next;
        Send(new List<IndexUpdate> { new MiningUpdate(PipelineGroup.Mining, frame.FrameMs, snapshot.Epoch, next) }, _clock.NowMs);
        if (next is null || next.Label != labelBefore)
            Changed?.Invoke(read, next);
        if (state.Ended)
        {
            _requestLockedMs = null;
            ForgetLock();
        }
    }

    public (int Looks, int Reads, double FinderMs, double ReadMs) TakeWork()
    {
        var work = (_looks, _reads, _finderMs, _readMs);
        _looks = _reads = 0;
        _finderMs = _readMs = 0.0;
        return work;
    }

    public void Dispose()
    {
        _loss?.Dispose();
        _ink.Dispose();
    }

    private void Send(List<IndexUpdate> updates, double workStartMs) => UpdateTiming.Send(_sink, updates, _clock, workStartMs, double.NaN);

    private void SyncEpoch(IndexSnapshot snapshot)
    {
        if (snapshot.Epoch == _epoch)
            return;
        _epoch = snapshot.Epoch;
        _requestLockedMs = null;
        _lastFrameMs = double.NegativeInfinity;
        _schedule.Reset();
        ForgetLock();
    }

    private void ForgetLock()
    {
        _loss?.Clear();
        _state = null;
        _stateLockedMs = double.NaN;
        _last = _before = null;
        _readSchedule.Reset();
        _published = null;
        _pose.Reset();
        _place.Reset();
        _ink.Reset();
        _inkCentre = null;
    }
}
