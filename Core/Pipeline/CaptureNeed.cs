namespace Iris.Core.Pipeline;

public sealed class CaptureNeed
{
    private double _lastMs = double.NaN;

    public bool Runs(bool needed, double nowMs)
    {
        if (needed)
            _lastMs = nowMs;
        return nowMs - _lastMs < LiveSettings.CaptureLingerMs;
    }

    public void Forget() => _lastMs = double.NaN;
}
