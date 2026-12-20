namespace Iris.Core.Mining;

public sealed class MiningCropRule(MiningSettings settings)
{
    private readonly HashSet<string> _sureValues = new(StringComparer.Ordinal);
    private readonly List<double> _heights = new();
    private string? _keptText;
    private double _foundMs = double.NegativeInfinity;
    private double _unsureMs = double.NegativeInfinity;
    private double _steadyMs = double.NegativeInfinity;
    private double _sizeMs = double.NegativeInfinity;
    private double _missMs = double.NegativeInfinity;

    public void Reset()
    {
        _sureValues.Clear();
        _heights.Clear();
        _keptText = null;
        _foundMs = _unsureMs = _steadyMs = _sizeMs = _missMs = double.NegativeInfinity;
    }

    public string? Take(SignalRead read, double frameMs)
    {
        if (!read.Found)
        {
            if (frameMs - _foundMs > settings.CropMissWithinMs || frameMs - _missMs < settings.CropHardGapMs)
                return null;
            _missMs = frameMs;
            return "miss";
        }

        _foundMs = frameMs;
        var size = false;
        if (read.DigitHeight > 0.0 && double.IsFinite(read.DigitHeight))
        {
            size = _heights.Count >= settings.CropSizeLooks && frameMs - _sizeMs >= settings.CropHardGapMs
                && Math.Abs(read.DigitHeight / Median(_heights) - 1.0) >= settings.CropSizeShare;
            _heights.Add(read.DigitHeight);
            while (_heights.Count > settings.CropSizeLooks)
                _heights.RemoveAt(0);
        }

        var sure = read.Read && read.State == SignalState.Signal;
        string? reason = null;
        if (sure && _sureValues.Add(read.Text))
        {
            reason = "new";
            _steadyMs = frameMs;
        }
        else if (size)
        {
            reason = "size";
            _sizeMs = frameMs;
        }
        else if (read.Read && !sure && read.Text != _keptText && frameMs - _unsureMs >= settings.CropUnsureGapMs)
        {
            reason = "unsure";
            _unsureMs = frameMs;
        }
        else if (sure && frameMs - _steadyMs >= settings.CropSteadyGapMs)
        {
            reason = "steady";
            _steadyMs = frameMs;
        }

        if (reason is not null && read.Read)
            _keptText = read.Text;
        return reason;
    }

    private static double Median(List<double> values)
    {
        var sorted = values.OrderBy(v => v).ToArray();
        return sorted.Length % 2 == 1 ? sorted[sorted.Length / 2] : (sorted[sorted.Length / 2 - 1] + sorted[sorted.Length / 2]) / 2.0;
    }
}
