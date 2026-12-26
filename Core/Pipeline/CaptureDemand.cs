namespace Iris.Core.Pipeline;

public enum PictureWish
{
    None,

    AtRate,

    Next,

    Every,
}

public sealed class CaptureDemand
{
    private readonly TrackingSchedule _stopped = new();
    private readonly TrackingSchedule _mining = new();
    private double _stoppedHz;
    private double _miningHz;
    private double _gameFrameMs;
    private bool _rested;
    private double _delayMs;

    public PictureWish Wish { get; private set; } = PictureWish.Every;

    public int Stretch { get; private set; }

    public PictureWish Look(IndexSnapshot snapshot, FrameIntervals intervals, double nowMs, long newestSeenRequestId, double stoppedHz, double miningHz)
    {
        bool followed = false, stopped = false;
        foreach (var marker in snapshot.Markers)
        {
            if (marker.Status == PlateStatus.Stopped)
                stopped = true;
            else
                followed = true;
        }

        _stoppedHz = stopped ? stoppedHz : 0.0;
        _miningHz = snapshot.Mining is null ? 0.0 : miningHz;
        if (_stoppedHz <= 0.0)
            _stopped.Reset();
        if (_miningHz <= 0.0)
            _mining.Reset();
        var atRate = _stoppedHz > 0.0 || _miningHz > 0.0;
        if (followed || !intervals.IsMeasured || (atRate && !intervals.IsFresh(nowMs)))
            Wish = PictureWish.Every;
        else if (CaptureRule.HasUnseen(snapshot.Requests, nowMs, newestSeenRequestId))
            Wish = PictureWish.Next;
        else
            Wish = atRate ? PictureWish.AtRate : PictureWish.None;
        if (Wish == PictureWish.AtRate)
            _gameFrameMs = intervals.MedianMs;
        if (Wish < PictureWish.Next)
            Stretch++;
        _rested |= Wish == PictureWish.None;
        return Wish;
    }

    public bool Takes(double frameMs, double arrivedAtMs)
    {
        var delayMs = arrivedAtMs - frameMs;
        var keptBack = _rested && delayMs > _delayMs + LiveSettings.LateFrameThresholdMs;
        _delayMs = delayMs;
        _rested = Wish == PictureWish.None;
        return !keptBack && Wish switch
        {
            PictureWish.None => false,
            PictureWish.AtRate => (_stoppedHz > 0.0 && _stopped.Due(frameMs, _stoppedHz)) || (_miningHz > 0.0 && _mining.Due(frameMs, _miningHz)),
            _ => true,
        };
    }

    public void Took(double frameMs)
    {
        if (_stoppedHz > 0.0)
            _stopped.Offer(frameMs, _stoppedHz);
        if (_miningHz > 0.0)
            _mining.Offer(frameMs, _miningHz);
    }

    public double WaitMs(double nowMs) => Wish switch
    {
        PictureWish.None => double.PositiveInfinity,
        PictureWish.AtRate => Math.Min(
            _stoppedHz > 0.0 ? _stopped.WaitMs(nowMs - _gameFrameMs, _stoppedHz) : double.PositiveInfinity,
            _miningHz > 0.0 ? _mining.WaitMs(nowMs - _gameFrameMs, _miningHz) : double.PositiveInfinity),
        _ => 0.0,
    };

    public double IntervalMs
    {
        get
        {
            if (Wish != PictureWish.AtRate)
                return Wish == PictureWish.None ? LiveSettings.CaptureHoldMs : LiveSettings.CaptureMinUpdateMs;
            var periodMs = 1000.0 / Math.Max(_stoppedHz, _miningHz);
            var frames = Math.Floor(periodMs * (1.0 + LiveSettings.CaptureRateSlack) / _gameFrameMs);
            return frames < 2.0 ? LiveSettings.CaptureMinUpdateMs : (frames - 0.5) * _gameFrameMs;
        }
    }
}
