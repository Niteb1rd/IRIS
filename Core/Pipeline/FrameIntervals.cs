namespace Iris.Core.Pipeline;

public sealed class FrameIntervals
{
    public const int Kept = 8;

    private readonly Queue<(double FrameMs, double GapMs)> _gaps = new(Kept);
    private double _last = double.NaN;
    private int _stretch;

    public void Reset()
    {
        _gaps.Clear();
        _last = double.NaN;
    }

    public void Add(double frameMs, int stretch = 0)
    {
        if (stretch == _stretch && frameMs > _last)
        {
            if (_gaps.Count == Kept)
                _gaps.Dequeue();
            _gaps.Enqueue((frameMs, frameMs - _last));
        }

        _last = frameMs;
        _stretch = stretch;
    }

    public bool IsMeasured => _gaps.Count == Kept;

    public bool IsFresh(double nowMs) => IsMeasured && nowMs - _gaps.Peek().FrameMs <= LiveSettings.FrameIntervalFreshMs;

    public double MedianMs
    {
        get
        {
            if (_gaps.Count == 0)
                return double.NaN;
            var sorted = _gaps.Select(g => g.GapMs).OrderBy(v => v).ToList();
            return sorted[sorted.Count / 2];
        }
    }
}
