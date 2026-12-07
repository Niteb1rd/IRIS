using Iris.Core.Overlay;

namespace Iris.Core.Mining;

public sealed class HudFov(MiningSettings settings)
{
    private readonly HeldValue _held = new(settings.FovGlideMs);

    public double Shown(double ms) => _held.HasValue ? _held.Shown(ms) : settings.DefaultFovDegrees;

    public void SetGameFov(double? degrees, double ms)
    {
        if (degrees is not { } d || d is not (>= StarCitizenDisplaySettings.MinFovDegrees and <= StarCitizenDisplaySettings.MaxFovDegrees))
            return;
        if (!_held.HasValue)
            _held.Set(d);
        else if (d != _held.Target)
            _held.Retarget(d, ms);
    }
}
