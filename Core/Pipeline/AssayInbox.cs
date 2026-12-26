namespace Iris.Core.Pipeline;

public sealed class AssayInbox : IDisposable
{
    private readonly Lock _gate = new();
    private readonly AutoResetEvent _ready = new(false);
    private CapturedFrame? _frame;
    private FrameRegion? _window;
    private int _waitingEpoch;
    private int _busy;
    private double _fromMs = double.NegativeInfinity;
    private bool _disposed;

    public bool Wants(double frameMs) => frameMs >= Volatile.Read(ref _fromMs);

    public bool Offer(CapturedFrame frame, FrameRegion window, int epoch)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            return false;
        var taken = false;
        lock (_gate)
        {
            if (!_disposed && frame.TryRetain())
            {
                _frame = frame;
                _window = window;
                _waitingEpoch = epoch;
                _ready.Set();
                taken = true;
            }
        }

        if (!taken)
            Volatile.Write(ref _busy, 0);
        return taken;
    }

    public bool TryTake(int waitMs, out CapturedFrame frame, out FrameRegion window, out int epoch)
    {
        if (!TakeWaiting(out frame, out window, out epoch))
        {
            _ready.WaitOne(waitMs);
            if (!TakeWaiting(out frame, out window, out epoch))
                return false;
        }

        return true;
    }

    public void Done(CapturedFrame frame, double nextFromMs)
    {
        frame.Release();
        Volatile.Write(ref _fromMs, nextFromMs);
        Volatile.Write(ref _busy, 0);
    }

    public void Clear()
    {
        if (TakeWaiting(out var frame, out _, out _))
            Done(frame, double.NegativeInfinity);
        else if (Volatile.Read(ref _busy) == 0)
            Volatile.Write(ref _fromMs, double.NegativeInfinity);
    }

    public void Dispose()
    {
        CapturedFrame? frame;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            frame = _frame;
            _frame = null;
            _window = null;
        }

        frame?.Release();
        _ready.Dispose();
    }

    private bool TakeWaiting(out CapturedFrame frame, out FrameRegion window, out int epoch)
    {
        lock (_gate)
        {
            frame = _frame!;
            window = _window!;
            epoch = _waitingEpoch;
            _frame = null;
            _window = null;
            return frame is not null;
        }
    }
}
