namespace Iris.Core.Mining;

public sealed class HeldValue(double glideMs)
{
    private double _from;
    private double _startMs = double.NaN;

    public double Target { get; private set; } = double.NaN;

    public bool HasValue => double.IsFinite(Target);

    public void Reset()
    {
        Target = double.NaN;
        _startMs = double.NaN;
    }

    public void Set(double value)
    {
        Target = value;
        _from = value;
        _startMs = double.NaN;
    }

    public void Retarget(double value, double ms)
    {
        if (!HasValue)
        {
            Set(value);
            return;
        }

        _from = Shown(ms);
        Target = value;
        _startMs = ms;
    }

    public double Shown(double ms)
    {
        if (!double.IsFinite(_startMs) || !(glideMs > 0.0))
            return Target;
        var t = Math.Clamp((ms - _startMs) / glideMs, 0.0, 1.0);
        var eased = t * t * (3.0 - 2.0 * t);
        return _from + (Target - _from) * eased;
    }
}

public sealed class LabelSizeHold(MiningSettings settings)
{
    private readonly HeldValue _held = new(settings.LabelGlideMs);
    private readonly List<double> _recent = new();
    private readonly List<double> _settle = new();
    private int _beyond;

    public bool HasValue => _held.HasValue;

    public double Target => _held.Target;

    public double Shown(double ms) => _held.Shown(ms);

    public bool Settling => _settle.Count > 0;

    public void Reset()
    {
        _held.Reset();
        _recent.Clear();
        _settle.Clear();
        _beyond = 0;
    }

    public void Add(double height, double ms)
    {
        if (!(height > 0.0) || !double.IsFinite(height))
            return;
        _recent.Add(height);
        var looks = Math.Max(1, settings.LabelSizeMedianLooks);
        while (_recent.Count > looks)
            _recent.RemoveAt(0);
        if (!_held.HasValue)
        {
            _settle.Clear();
            _settle.Add(height);
            _held.Set(height);
            return;
        }

        if (_settle.Count > 0 && _settle.Count < settings.LabelSizeSettleLooks)
        {
            _settle.Add(height);
            _held.Retarget(Median(_settle), ms);
            if (_settle.Count >= settings.LabelSizeSettleLooks)
                _settle.Clear();
            return;
        }

        if (_recent.Count < looks)
            return;
        if (Math.Abs(Median(_recent) / _held.Target - 1.0) < settings.LabelSizeHoldShare)
        {
            _beyond = 0;
            return;
        }

        if (++_beyond < Math.Max(1, settings.LabelSizeBeyondLooks))
            return;
        _beyond = 0;
        _settle.Clear();
        _settle.AddRange(_recent);
        _held.Retarget(Median(_settle), ms);
    }

    private static double Median(List<double> values)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        return sorted.Length % 2 == 1 ? sorted[sorted.Length / 2] : (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]) / 2.0;
    }
}
