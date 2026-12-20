namespace Iris.Core.Mining;

public sealed class LabelFreeze(MiningSettings settings)
{
    private double _lastFoundMs = double.NaN;

    public bool Frozen { get; private set; }

    public void Start(double lockedMs)
    {
        _lastFoundMs = lockedMs;
        Frozen = false;
    }

    public bool Look(double frameMs, bool found, bool number, double lastNumberMs)
    {
        if (found)
            _lastFoundMs = double.IsNaN(_lastFoundMs) ? frameMs : Math.Max(_lastFoundMs, frameMs);
        if (number)
            Frozen = false;
        else if (!Frozen && (frameMs - lastNumberMs >= settings.LabelNumberLostMs
                             || (!found && frameMs - _lastFoundMs >= settings.LabelBoxLostMs)))
            Frozen = true;
        return Frozen;
    }
}
