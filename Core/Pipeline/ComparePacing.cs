namespace Iris.Core.Pipeline;

public sealed class ComparePacing
{
    private double _nextMs = double.NegativeInfinity;
    private int _tests;

    public bool Due(double nowMs) => nowMs >= _nextMs;

    public void Issued(double nowMs) =>
        _nextMs = nowMs + (_tests < LiveSettings.ReadbackEarlyProofTests ? LiveSettings.ReadbackEarlyCompareMs : LiveSettings.ReadbackEarlyCompareLaterMs);

    public void MarkEnded(double nowMs, double issuedMs, double lookedMs)
    {
        var waitedMs = Math.Min(nowMs, lookedMs + LiveSettings.CaptureAcquireTimeoutMs) - issuedMs;
        if (waitedMs > LiveSettings.ReadbackEarlySlowMarkMs)
            _nextMs = Math.Max(_nextMs, nowMs + waitedMs * LiveSettings.ReadbackEarlySlowMarkWait);
    }

    public void Passed() => _tests++;
}
