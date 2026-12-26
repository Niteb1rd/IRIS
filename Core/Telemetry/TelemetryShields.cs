namespace Iris.Core.Telemetry;

public static class TelemetryShields
{
    private const float LeastMissing = 0.02f;

    public static (float[] Sides, bool MayHoldMore) Raise(float whole, float[] sent)
    {
        var missing = whole * sent.Length - sent.Sum();
        if (sent.Length < 2 || missing < LeastMissing)
            return (sent, false);
        var full = Enumerable.Range(0, sent.Length).Where(side => sent[side] == 1f).ToArray();
        if (full.Length != 1)
            return (sent, full.Length > 1);
        var sides = (float[])sent.Clone();
        sides[full[0]] += missing;
        return (sides, false);
    }
}
