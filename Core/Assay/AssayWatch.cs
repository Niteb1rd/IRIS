namespace Iris.Core.Assay;

public sealed record AssayState(double ScanMs, int Quality, double ConfirmedMs);

public readonly record struct AssayRowNumber(double Down, int Number);

public readonly record struct AssaySighting(bool Panel, int? Quality, IReadOnlyList<AssayRowNumber> Rows, bool FieldsRead, string Why, AssayPanelRead? Read);

public sealed class AssayWatch
{
    private sealed class Row(double down, int number, double ms)
    {
        public readonly double Down = down;
        public int? Known;
        public int? Other = number;
        public double OtherMs = ms;
        public bool Read = true;
        public bool Waited;
    }

    private readonly AssaySettings _settings;
    private readonly List<Row> _rows = new();
    private double _scanMs = double.NaN;
    private double _seenMs = double.NegativeInfinity;
    private double _lookedMs = double.NegativeInfinity;
    private bool _fieldsRead;
    private double _fieldsReadMs = double.NegativeInfinity;
    private double _quickUntilMs = double.NegativeInfinity;
    private int? _highest;
    private double _highestMs;
    private AssayState? _counted;
    private bool _higherWaits;
    private bool _rowWaits;

    public AssayWatch(AssaySettings? settings = null) => _settings = settings ?? AssaySettings.Default;

    public AssayState? Counted => _counted;

    public bool Wants(double frameMs) => frameMs >= NextLookMs;

    public double NextLookMs =>
        !_fieldsRead || (_lookedMs < _quickUntilMs && (_counted is null || _higherWaits || _rowWaits)) ? double.NegativeInfinity : _lookedMs + _settings.RereadMs;

    public AssayState? Look(double frameMs, in AssaySighting sight)
    {
        _lookedMs = frameMs;
        _fieldsRead = sight.FieldsRead;
        if (_fieldsRead)
        {
            if (frameMs - _fieldsReadMs >= _settings.SameScanMs)
                _quickUntilMs = frameMs + _settings.FirstLooksMs;
            _fieldsReadMs = frameMs;
        }

        var away = frameMs - _seenMs >= _settings.SameScanMs;
        if (!sight.Panel)
        {
            _highest = null;
            (_higherWaits, _rowWaits) = (false, false);
            foreach (var row in _rows)
                (row.Other, row.Waited) = (null, false);
            if (away)
                Begin(double.NaN);
            return null;
        }

        if (double.IsNaN(_scanMs) || away)
        {
            Begin(frameMs);
            _highest = null;
            _rows.Clear();
            _quickUntilMs = frameMs + _settings.FirstLooksMs;
        }

        _seenMs = frameMs;
        if (OtherRock(frameMs, sight.Rows) is { } since)
        {
            Begin(since);
            CutRows();
            _highestMs = Math.Max(_highestMs, since);
            _quickUntilMs = Math.Max(_quickUntilMs, frameMs + _settings.FirstLooksMs);
        }

        AssayState? reading = null;
        if (sight.Quality is { } quality)
        {
            if (_highest != quality)
            {
                _highest = quality;
                _highestMs = frameMs;
            }

            if (frameMs - _highestMs >= _settings.ConfirmSpanMs && (_counted is null || quality > _counted.Quality))
            {
                reading = _counted = new AssayState(_scanMs, quality, frameMs);
                CutRows();
            }
        }

        var higher = _counted is not null && _highest > _counted.Quality;
        var begins = higher && !_higherWaits;
        _rowWaits = false;
        foreach (var row in _rows)
        {
            var waits = row.Known is not null && row.Other is not null;
            begins |= waits && !row.Waited;
            row.Waited = waits;
            _rowWaits |= waits;
        }

        if (begins)
            _quickUntilMs = Math.Max(_quickUntilMs, frameMs + _settings.RereadMs);
        _higherWaits = higher;
        return reading;
    }

    private void Begin(double scanMs)
    {
        _scanMs = scanMs;
        _counted = null;
        if (double.IsNaN(scanMs))
            _rows.Clear();
    }

    private double? OtherRock(double frameMs, IReadOnlyList<AssayRowNumber> reads)
    {
        foreach (var row in _rows)
            row.Read = false;
        double? since = null;
        foreach (var read in reads)
        {
            Row? row = null;
            var apart = double.PositiveInfinity;
            foreach (var other in _rows)
            {
                var distance = Math.Abs(other.Down - read.Down) / AssayRules.PitchShare;
                if (distance < apart)
                    (row, apart) = (other, distance);
            }

            if (row is null || apart >= _settings.RowApart)
            {
                _rows.Add(new Row(read.Down, read.Number, frameMs));
                continue;
            }

            if (apart > _settings.RowSame)
                continue;
            row.Read = true;
            if (row.Known == read.Number)
            {
                row.Other = null;
            }
            else if (row.Other != read.Number)
            {
                row.Other = read.Number;
                row.OtherMs = frameMs;
            }
            else if (frameMs - row.OtherMs >= _settings.ConfirmSpanMs)
            {
                if (row.Known is not null)
                    since = Math.Min(since ?? row.OtherMs, row.OtherMs);
                row.Known = read.Number;
                row.Other = null;
            }
        }

        return since;
    }

    private void CutRows()
    {
        _rows.RemoveAll(row => !row.Read);
        foreach (var row in _rows)
        {
            if (row.Other is not null)
                row.Known = null;
        }
    }

    public static AssaySighting Sight(IReadOnlyList<AssayPanelRead> reads, int windowWidth, int windowHeight, AssaySettings settings)
    {
        var fieldsRead = false;
        foreach (var read in reads)
            fieldsRead |= read.Fields.Count > 0;
        AssaySighting? first = null;
        foreach (var read in reads)
        {
            string why;
            (bool Found, double Below) headings = default;
            if (read.Panel is not { } panel)
                why = "points";
            else if (!(panel.Bar >= settings.LeastBarPx))
                why = "small";
            else if (!(headings = AssayRules.Headings(read.Fields)).Found)
                why = "headings";
            else if (!QualitiesInside(read, panel, headings.Below, windowWidth, windowHeight))
                return new AssaySighting(true, null, [], fieldsRead, "edge", read);
            else
                return AssayRules.HighestQuality(read.Fields, settings.AlarmCutNats) is { } quality
                    ? new AssaySighting(true, quality, RowsOf(read, panel, headings.Below, settings), fieldsRead, "read", read)
                    : new AssaySighting(true, null, [], fieldsRead, "unsure", read);
            first ??= new AssaySighting(false, null, [], fieldsRead, why, read);
        }

        return first ?? new AssaySighting(false, null, [], false, "none", null);
    }

    public static IReadOnlyList<AssayRowNumber> RowsOf(AssayPanelRead read, AssayPanel panel, double below, AssaySettings settings)
    {
        var rows = new List<AssayRowNumber>();
        foreach (var field in read.Fields)
        {
            if (field.Box.Class == AssayDecode.Quality && field.Box.CentreY > below && field.Text is { } text && field.Margin >= settings.RowCutNats
                && AssayRules.Number(text) is { } number && (number == 0 || number >= settings.LeastRowNumber))
                rows.Add(new AssayRowNumber(field.Box.CentreY / panel.Scale, number));
        }

        return rows;
    }

    public static bool QualitiesInside(AssayPanelRead read, AssayPanel panel, double below, int windowWidth, int windowHeight)
    {
        foreach (var field in read.Fields)
        {
            if (field.Box.Class != AssayDecode.Quality || !(field.Box.CentreY > below))
                continue;
            double halfWidth = field.Box.Width / 2.0, halfHeight = field.Box.Height / 2.0;
            for (var corner = 0; corner < 4; corner++)
            {
                var at = panel.Screen(field.Box.CentreX + (corner is 0 or 3 ? -halfWidth : halfWidth), field.Box.CentreY + (corner < 2 ? -halfHeight : halfHeight));
                if (!(at.X >= 0 && at.Y >= 0 && at.X <= windowWidth - 1 && at.Y <= windowHeight - 1))
                    return false;
            }
        }

        return true;
    }
}
