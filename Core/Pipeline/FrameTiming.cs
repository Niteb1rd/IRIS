namespace Iris.Core.Pipeline;

public sealed class TrackingSchedule
{
    private double _nextAllowed = double.NaN;

    public void Reset() => _nextAllowed = double.NaN;

    public bool Offer(double frameMs, double capHz)
    {
        if (!Due(frameMs, capHz))
            return false;
        Take(frameMs, capHz);
        return true;
    }

    public bool Due(double frameMs, double capHz) =>
        double.IsNaN(_nextAllowed) || frameMs >= _nextAllowed - PipelineSettings.SlackMs(1000.0 / capHz);

    public double WaitMs(double nowMs, double capHz) =>
        double.IsNaN(_nextAllowed) ? 0.0 : Math.Max(0.0, _nextAllowed - PipelineSettings.SlackMs(1000.0 / capHz) - nowMs);

    public void Take(double frameMs, double capHz)
    {
        var period = 1000.0 / capHz;
        _nextAllowed = double.IsNaN(_nextAllowed) ? frameMs + period : Math.Max(_nextAllowed + period, frameMs - period);
    }
}

public static class FrameClock
{
    public static double QpcToMs(long qpcTicks, long originTicks, long frequency)
    {
        if (frequency <= 0)
            return double.NaN;
        return (double)(qpcTicks - originTicks) * 1000.0 / frequency;
    }

    public static double FrameMs(long lastPresentQpc, long originTicks, long frequency, double acquiredAtMs)
    {
        if (lastPresentQpc == 0)
            return acquiredAtMs;
        var ms = QpcToMs(lastPresentQpc, originTicks, frequency);
        if (double.IsNaN(ms) || ms > acquiredAtMs + LiveSettings.FrameMaxAheadMs || ms < acquiredAtMs - LiveSettings.FrameMaxBehindMs)
            return acquiredAtMs;
        return ms;
    }
}
