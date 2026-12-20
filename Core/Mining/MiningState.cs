using Iris.Core.Overlay;

namespace Iris.Core.Mining;

public sealed record MiningState(
    double LockedMs, BoxCorners Corners, PixelRect SignalBox, double DigitHeight, Bgr TextColour, Bgr BackColour, int? Value, string? Label,
    double CornersMs = double.NaN, double VelocityX = 0.0, double VelocityY = 0.0, double PlaceX = double.NaN, double PlaceY = double.NaN)
{
    public bool Placed => double.IsFinite(PlaceX) && double.IsFinite(PlaceY) && double.IsFinite(CornersMs);

    public static MiningState FromLock(SignalRead read, double frameMs, MiningTable table)
    {
        var label = read.Value is { } value ? table.Lookup(value) : null;
        var back = LabelColours.Readable(read.TextColour, read.BackColour, MiningSettings.Default.MinContrast);
        return new MiningState(frameMs, read.Corners, read.Box, read.DigitHeight, read.TextColour, back, label is null ? null : read.Value, label, frameMs);
    }
}

public sealed class MiningLabelState
{
    private readonly MiningSettings _settings;
    private double _lastNumberMs;
    private double _lastValueMs;
    private int? _pending;
    private int _pendingCount;

    public MiningLabelState(MiningSettings settings, double lockedMs, int? value, string? label)
    {
        _settings = settings;
        _lastNumberMs = lockedMs;
        _lastValueMs = lockedMs;
        Value = value;
        Label = label;
    }

    public int? Value { get; private set; }

    public string? Label { get; private set; }

    public bool Ended { get; private set; }

    public double LastNumberMs => _lastNumberMs;

    public static bool IsNumber(SignalRead read, MiningTable table) =>
        read.State == SignalState.Signal && read.Value is { } value && table.MinSignal > 0 && value >= table.MinSignal;

    public bool Apply(SignalRead read, double frameMs, MiningTable table)
    {
        if (Ended)
            return false;
        var changed = false;
        switch (read.State)
        {
            case SignalState.Signal when read.Value is { } value:
                if (IsNumber(read, table))
                    _lastNumberMs = Math.Max(_lastNumberMs, frameMs);
                if (value == Value)
                {
                    _lastValueMs = Math.Max(_lastValueMs, frameMs);
                    _pending = null;
                    break;
                }

                var label = table.Lookup(value);
                var needed = label is not null ? 1 : Value is not null ? _settings.ChangeReads : _settings.OffTableReads;
                if (_pending == value)
                    _pendingCount++;
                else
                {
                    _pending = value;
                    _pendingCount = 1;
                }

                if (_pendingCount >= needed)
                {
                    _pending = null;
                    _lastValueMs = frameMs;
                    changed = Show(value, label ?? table.AboveLimitLabel(value));
                }

                break;

            case SignalState.None:
                _pending = null;
                break;
        }

        if (frameMs - _lastNumberMs >= _settings.HoldMs)
        {
            Ended = true;
            Value = null;
            Label = null;
            return true;
        }

        if (Value is not null && frameMs - _lastValueMs >= _settings.HoldMs)
            changed |= Show(null, null);
        return changed;
    }

    private bool Show(int? value, string? label)
    {
        var changed = value != Value || label != Label;
        Value = value;
        Label = label;
        return changed;
    }
}
