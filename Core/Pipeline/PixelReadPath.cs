using System.Diagnostics;
using System.Text;
using Iris.Core.Detection;
using Iris.Core.Overlay;
using OpenCvSharp;

namespace Iris.Core.Pipeline;

public readonly record struct PixelReadTrace(double Score, int Rows, PixelRect? FinderRow, string? Text, double LogP, double Margin, double FinderMs, double ReaderMs)
{
    public static PixelReadTrace None => new(double.NaN, -1, null, null, double.NaN, double.NaN, 0, 0);

    public PixelDistance Distance { get; init; }
}

public readonly record struct PixelDistance(bool Ran, bool Pass, string? Text, double Margin, bool Format, double Ms)
{
    public string Verdict => !Ran ? "none" : Pass ? "pass" : string.IsNullOrEmpty(Text) ? "noread" : !Format ? "format" : "margin";
}

public readonly record struct PlateCheck(bool Ran, bool Found, PixelRect? Box, double Score, int Rows, PixelDistance Distance, double FinderMs, bool Stopped)
{
    public bool Pass => Ran && Found && Distance.Pass && (Stopped || Rows >= 1);
}

public readonly record struct PixelCheck(bool Ran, bool Found, PixelRect? Box, double Score, int Rows, string? Text, double Margin, bool OwnName, double FinderMs, double ReaderMs)
{
    public PixelDistance Distance { get; init; }
}

public sealed class PixelReadPath : IDisposable
{
    public const string NoRows = "nothing";
    public const string MultiRow = "multirow";
    public const string LowMargin = "lowmargin";
    public const string NoRead = "noread";
    public const string MultiWord = "multiword";

    public const string NotOneName = "notonename";

    public const string NoPixelDistance = "nopxdist";

    public const string NoFit = "nofit";
    public const string Failed = "pxfail";

    private readonly IFinderPass _finder;
    private readonly IPixelRowReader _reader;
    private readonly bool _owns;

    public PixelReadPath(IFinderPass finder, IPixelRowReader reader, string readerName, bool owns = true)
    {
        _finder = finder;
        _reader = reader;
        _owns = owns;
        ReaderName = readerName;
    }

    public string ReaderName { get; }

    public string FinderName => _finder.Name;

    public string Arithmetic => _finder.Arithmetic + "/" + _reader.Arithmetic;

    public static (int Width, int Height) WindowSize(int windowHeight, PipelineSettings settings)
    {
        var unit = PixelReader.LineUnit(windowHeight);
        static int Even(double v) => Math.Max(2, 2 * (int)Math.Round(v / 2.0));
        return (Even(settings.PixelWindowWidthLines * unit), Even((settings.PixelWindowAboveLines + settings.PixelWindowBelowLines) * unit));
    }

    public ReadResult Read(ReadItem item, int windowHeight, PipelineSettings settings, out PixelReadTrace trace)
    {
        trace = PixelReadTrace.None;
        var image = item.Crop.Image;
        var (width, height) = WindowSize(windowHeight, settings);
        if (image.Empty() || !_finder.Fits(width, height, windowHeight))
            return new ReadResult(ObservationClass.Unclear, NoFit);

        var unit = PixelReader.LineUnit(windowHeight);
        var origin = item.Crop.Origin;
        var expected = item.Expected;
        var expectedCentre = expected.X + expected.Width / 2.0;
        var left = (int)Math.Round(expectedCentre - origin.X - width / 2.0);
        var top = (int)Math.Round(expected.Y - origin.Y - settings.PixelWindowAboveLines * unit);
        var started = Stopwatch.GetTimestamp();
        IReadOnlyList<FinderCandidate> found;
        using (var window = Cut(image, left, top, width, height))
            found = _finder.Run(window, windowHeight);
        var finderMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        double dx = left + origin.X, dy = top + origin.Y;

        var taken = OnLine(found, dx, dy, expected, item.LineHeight, unit, settings);
        trace = trace with { FinderMs = finderMs };
        if (taken is not { } plate)
            return new ReadResult(ObservationClass.Unclear, ReadResult.NoDistanceLine);
        trace = trace with { Score = plate.Score, Rows = plate.Rows };
        if (plate.Rows < 1 || plate.RowEdges is not { Length: > 0 } edges || !(edges[0].Right > edges[0].Left) || !double.IsFinite(edges[0].Cap))
            return new ReadResult(ObservationClass.Unclear, NoRows);
        var lowest = edges[0];
        var distanceRight = double.IsFinite(plate.DistRight) && plate.DistRight > plate.X ? plate.DistRight : plate.X + plate.W;
        trace = trace with { FinderRow = RowBox(lowest, unit) };

        var distance = DistanceAt(image, origin, new PixelRect(plate.X, plate.Y, distanceRight - plate.X, plate.H), unit, settings);
        trace = trace with { Distance = distance };
        if (!distance.Pass)
            return new ReadResult(ObservationClass.Unclear, NoPixelDistance);
        var anchor = new PixelRect(plate.X, plate.Y, plate.W, plate.H);
        var cut = settings.PixelNameMinMarginNats;
        var read = ReadRows(image, origin, unit, plate, cut, out var readerMs);
        var sign = SignOf(read, plate.Rows, settings);
        trace = trace with { ReaderMs = readerMs, Text = TextOf(read), LogP = read[0].Letters?.LogP ?? double.NaN, Margin = MarginOf(read) };
        if (sign == LabelSign.Rows)
            return new ReadResult(ObservationClass.Unclear, MultiWord, Anchor: anchor) { Label = sign };
        foreach (var row in read)
        {
            if (row.Sure(cut))
                continue;
            var why = row.Edge is null ? MultiRow : row.Letters is { Text.Length: > 0 } ? LowMargin : NoRead;
            return new ReadResult(ObservationClass.Unclear, why, Anchor: anchor) { Label = sign };
        }

        if (sign == LabelSign.RowAbove)
            return new ReadResult(ObservationClass.Unclear, NotOneName, Anchor: anchor) { Label = sign };

        var joined = new StringBuilder();
        var o0 = new List<O0Glyph>();
        var margins = new List<double>();
        var rows = new List<PixelRect>();
        for (var k = read.Count - 1; k >= 0; k--)
        {
            var letters = read[k].Letters!;
            foreach (var glyph in letters.O0)
                o0.Add(glyph with { Index = glyph.Index + joined.Length });
            joined.Append(letters.Text);
            margins.AddRange(letters.Margins);
            rows.Add(RowBox(read[k].Edge!.Value, unit));
        }

        var text = joined.ToString();
        trace = trace with { Text = text };
        var names = NameplateDetectorSettings.Default;
        if (NameRules.Pixel(text, names.MinNameLength, names.MaxNameLength) is { } shape)
        {
            return read.Count > 1 && shape.Class == ObservationClass.Stop
                ? new ReadResult(ObservationClass.Unclear, NotOneName, Anchor: anchor) { Label = LabelSign.RowAbove }
                : shape with { Anchor = anchor, Label = sign };
        }

        var colour = RowColour.Classify(image, CropBox(lowest, origin, unit), item.LineHeight) ?? PlateColor.White;
        return new ReadResult(ObservationClass.Name, string.Empty, text, o0, anchor, rows, colour, margins.Min(), margins);
    }

    private readonly record struct RowRead(FinderRow? Edge, PixelLetters? Letters)
    {
        public bool Sure(double cut) => Letters is { Text.Length: > 0 } letters && letters.MinMargin >= cut;

        public bool TwoWords(double cut)
        {
            if (Letters is not { } letters || DistanceFormat.IsDistancePart(letters.Text))
                return false;
            for (var i = 1; i < letters.Text.Length - 1 && i < letters.Margins.Count; i++)
            {
                if (letters.Text[i] == ' ' && letters.Margins[i] >= cut)
                    return true;
            }

            return false;
        }
    }

    private IReadOnlyList<RowRead> ReadRows(Mat image, Rect origin, double unit, FinderCandidate plate, double cut, out double readerMs)
    {
        var started = Stopwatch.GetTimestamp();
        var edges = plate.RowEdges ?? Array.Empty<FinderRow>();
        var rows = new List<RowRead>(plate.Rows);
        for (var k = 0; k < plate.Rows; k++)
        {
            FinderRow? edge = k < edges.Length && edges[k].Right > edges[k].Left && double.IsFinite(edges[k].Cap) ? edges[k] : null;
            var letters = edge is { } e ? _reader.ReadLetters(image, e.Left - origin.X, e.Right - origin.X, e.Cap - origin.Y, unit) : null;
            rows.Add(new RowRead(edge, letters));
            if (plate.Rows > 1 && rows[k].TwoWords(cut))
                break;
        }

        readerMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        return rows;
    }

    private static LabelSign SignOf(IReadOnlyList<RowRead> rows, int counted, PipelineSettings settings)
    {
        var cut = settings.PixelNameMinMarginNats;
        if (counted == 1)
            return rows[0].Sure(cut) && rows[0].TwoWords(cut) ? LabelSign.OneRow : LabelSign.None;
        if (rows.Any(row => row.TwoWords(cut)))
            return LabelSign.Rows;
        return rows.Skip(1).Any(row => !row.Sure(cut) || row.Letters!.Text.Length < settings.WrappedRowLetters) ? LabelSign.RowAbove : LabelSign.None;
    }

    private static string? TextOf(IReadOnlyList<RowRead> rows)
    {
        static string? Text(RowRead row) => row.Letters is { Text.Length: > 0 } letters ? letters.Text : null;
        return rows.Count == 1 ? Text(rows[0]) : string.Join("/", rows.Reverse().Select(row => Text(row) ?? "?"));
    }

    private static double MarginOf(IReadOnlyList<RowRead> rows) =>
        rows.Where(row => row.Letters is { Margins.Count: > 0 }).Select(row => row.Letters!.MinMargin).DefaultIfEmpty(double.NaN).Min();

    private static PixelRect RowBox(FinderRow row, double unit) => new(row.Left, row.Cap, row.Right - row.Left + 1, unit);

    private static Rect CropBox(FinderRow row, Rect origin, double unit) =>
        new((int)Math.Round(row.Left - origin.X), (int)Math.Round(row.Cap - origin.Y), (int)Math.Round(row.Right - row.Left + 1), Math.Max(1, (int)Math.Round(unit)));

    public PixelCheck Check(CropImage crop, PixelRect expected, double lineHeight, string name, int minRowLength, int windowHeight, PipelineSettings settings)
    {
        var image = crop.Image;
        var (width, height) = WindowSize(windowHeight, settings);
        if (image.Empty() || !_finder.Fits(width, height, windowHeight))
            return default;
        var unit = PixelReader.LineUnit(windowHeight);
        var origin = crop.Origin;
        var left = (int)Math.Round(expected.X + expected.Width / 2.0 - origin.X - width / 2.0);
        var top = (int)Math.Round(expected.Y - origin.Y - settings.PixelWindowAboveLines * unit);
        var started = Stopwatch.GetTimestamp();
        IReadOnlyList<FinderCandidate> found;
        using (var window = Cut(image, left, top, width, height))
            found = _finder.Run(window, windowHeight);
        var finderMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        if (OnLine(found, left + origin.X, top + origin.Y, expected, lineHeight, unit, settings) is not { } plate)
            return new PixelCheck(true, false, null, double.NaN, -1, null, double.NaN, false, finderMs, 0);
        var box = new PixelRect(plate.X, plate.Y, plate.W, plate.H);
        var right = double.IsFinite(plate.DistRight) && plate.DistRight > plate.X ? plate.DistRight : plate.X + plate.W;
        var distance = DistanceAt(image, origin, new PixelRect(plate.X, plate.Y, right - plate.X, plate.H), unit, settings);
        if (plate.Rows < 1 || plate.RowEdges is not { Length: > 0 } edges || !(edges[0].Right > edges[0].Left) || !double.IsFinite(edges[0].Cap))
            return new PixelCheck(true, true, box, plate.Score, plate.Rows, null, double.NaN, false, finderMs, 0) { Distance = distance };
        var lowest = edges[0];
        started = Stopwatch.GetTimestamp();
        var letters = _reader.ReadLetters(image, lowest.Left - origin.X, lowest.Right - origin.X, lowest.Cap - origin.Y, unit);
        var readerMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        var text = letters?.Text;
        var own = text is { Length: > 0 } && OwnName(name, text, plate.Rows, minRowLength);
        return new PixelCheck(true, true, box, plate.Score, plate.Rows, text, letters?.MinMargin ?? double.NaN, own, finderMs, readerMs) { Distance = distance };
    }

    public PlateCheck CheckPlate(CropImage crop, PixelRect expected, double lineHeight, bool stopped, int windowHeight, PipelineSettings settings)
    {
        var image = crop.Image;
        var unit = PixelReader.LineUnit(windowHeight);
        var origin = crop.Origin;
        if (image.Empty())
            return default;
        var (width, height) = WindowSize(windowHeight, settings);
        if (!_finder.Fits(width, height, windowHeight))
            return default;
        var left = (int)Math.Round(expected.X + expected.Width / 2.0 - origin.X - width / 2.0);
        var top = (int)Math.Round(expected.Y - origin.Y - settings.PixelWindowAboveLines * unit);
        var started = Stopwatch.GetTimestamp();
        IReadOnlyList<FinderCandidate> found;
        using (var window = Cut(image, left, top, width, height))
            found = _finder.Run(window, windowHeight);
        var finderMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        if (OnLine(found, left + origin.X, top + origin.Y, expected, lineHeight, unit, settings) is not { } plate)
            return new PlateCheck(true, false, null, double.NaN, -1, default, finderMs, stopped);
        var right = double.IsFinite(plate.DistRight) && plate.DistRight > plate.X ? plate.DistRight : plate.X + plate.W;
        var box = new PixelRect(plate.X, plate.Y, plate.W, plate.H);
        var distance = stopped || plate.Rows >= 1 ? DistanceAt(image, origin, new PixelRect(plate.X, plate.Y, right - plate.X, plate.H), unit, settings) : default;
        return new PlateCheck(true, true, box, plate.Score, plate.Rows, distance, finderMs, stopped);
    }

    public ReadResult ReadIdentityByFinder(ReadItem item, MarkerRecord marker, int minRowLength, int nameRows, int windowHeight, PipelineSettings settings, out PixelReadTrace trace)
    {
        trace = PixelReadTrace.None;
        var image = item.Crop.Image;
        var (width, height) = WindowSize(windowHeight, settings);
        if (marker.Name is not { } name || image.Empty())
            return new ReadResult(ObservationClass.Unclear, NoRead);
        if (!_finder.Fits(width, height, windowHeight))
            return new ReadResult(ObservationClass.Unclear, NoFit);
        var unit = PixelReader.LineUnit(windowHeight);
        var origin = item.Crop.Origin;
        var expected = item.Expected;
        var left = (int)Math.Round(expected.X + expected.Width / 2.0 - origin.X - width / 2.0);
        var top = (int)Math.Round(expected.Y - origin.Y - settings.PixelWindowAboveLines * unit);
        var started = Stopwatch.GetTimestamp();
        IReadOnlyList<FinderCandidate> found;
        using (var window = Cut(image, left, top, width, height))
            found = _finder.Run(window, windowHeight);
        trace = trace with { FinderMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds };
        if (OnLine(found, left + origin.X, top + origin.Y, expected, item.LineHeight, unit, settings) is not { } plate)
            return new ReadResult(ObservationClass.Unclear, ReadResult.NoDistanceLine);
        trace = trace with { Score = plate.Score, Rows = plate.Rows };
        if (plate.Rows < 1 || plate.RowEdges is not { Length: > 0 } edges || !(edges[0].Right > edges[0].Left) || !double.IsFinite(edges[0].Cap))
            return new ReadResult(ObservationClass.Unclear, NoRows);
        var anchor = new PixelRect(plate.X, plate.Y, plate.W, plate.H);
        var cut = settings.PixelNameMinMarginNats;
        var read = ReadRows(image, origin, unit, plate, cut, out var readerMs);
        var sign = SignOf(read, plate.Rows, settings);
        trace = trace with { FinderRow = RowBox(edges[0], unit), ReaderMs = readerMs, Text = TextOf(read), LogP = read[0].Letters?.LogP ?? double.NaN, Margin = MarginOf(read) };
        if (sign == LabelSign.Rows)
            return new ReadResult(ObservationClass.Unclear, MultiWord, Anchor: anchor) { Label = sign };
        if (read[0].Letters is not { Text.Length: > 0 } letters)
            return new ReadResult(ObservationClass.Unclear, NoRead, Anchor: anchor) { Label = sign };
        var rows = read.TakeWhile(row => row.Edge is not null).Select(row => RowBox(row.Edge!.Value, unit)).Reverse().ToList();
        var expectedRows = nameRows > 0 ? nameRows : rows.Count;
        IReadOnlyList<PixelRect>? kept = rows.Count == expectedRows ? rows : null;
        if (expectedRows > 1)
        {
            if (!OwnName(name, letters.Text, expectedRows, minRowLength))
                return new ReadResult(ObservationClass.Unclear, MultiRow, Name: letters.Text, Anchor: anchor, MinLetterMargin: letters.MinMargin) { Label = sign };
            return new ReadResult(ObservationClass.Name, string.Empty, name, Anchor: anchor, Rows: kept, MinLetterMargin: letters.MinMargin) { Label = sign };
        }

        return new ReadResult(ObservationClass.Name, string.Empty, letters.Text, letters.O0, anchor, kept, MinLetterMargin: letters.MinMargin, LetterMargins: letters.Margins) { Label = sign };
    }

    public static bool Agrees(MarkerRecord marker, ReadResult read) =>
        marker.Name is { } name && read.Class == ObservationClass.Name && read.Name is { Length: > 0 } text && LookAlikes.FoldIdentity(name) == LookAlikes.FoldIdentity(text);

    public static bool Contradicts(MarkerRecord marker, ReadResult read)
    {
        if (marker.Name is not { } name || read.Class != ObservationClass.Name || read.Name is not { Length: > 0 } text)
            return false;
        var own = LookAlikes.FoldIdentity(name);
        var other = LookAlikes.FoldIdentity(text);
        return other.Length >= own.Length && other != own;
    }

    public PixelDistance DistanceAt(Mat image, Rect origin, PixelRect box, double unit, PipelineSettings settings)
    {
        var started = Stopwatch.GetTimestamp();
        var read = _reader.ReadDistance(image, box.X - origin.X, box.X + box.Width - 1 - origin.X, box.Y - origin.Y, unit);
        var ms = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
        if (read is null || read.Text.Length == 0)
            return new PixelDistance(true, false, read?.Text, double.NaN, false, ms);
        var length = DistanceFormat.DistancePartLength(read.Text);
        var format = DistanceFormat.IsDistancePart(read.Text);
        var margin = length == 0 || read.Margins.Count < length ? double.NaN : read.Margins.Take(length).Min();
        return new PixelDistance(true, format && margin >= settings.PixelDistanceMinMarginNats, read.Text, margin, format, ms);
    }

    private static bool OwnName(string name, string text, int rows, int minRowLength)
    {
        var whole = LookAlikes.FoldIdentity(name);
        var row = LookAlikes.FoldIdentity(text);
        return rows > 1 ? row.Length >= minRowLength && whole.EndsWith(row, StringComparison.Ordinal) : whole == row;
    }

    private static FinderCandidate? OnLine(IReadOnlyList<FinderCandidate> found, double dx, double dy, PixelRect expected, double lineHeight, double unit, PipelineSettings settings)
    {
        var expectedCentre = expected.X + expected.Width / 2.0;
        FinderCandidate? taken = null;
        var best = double.PositiveInfinity;
        foreach (var raw in found)
        {
            var c = raw.Offset(dx, dy);
            double off = Math.Min(Math.Abs(c.X - expected.X), Math.Abs(c.X + c.W / 2.0 - expectedCentre)), rise = Math.Abs(c.Y - expected.Y);
            if (off > settings.PixelMatchCentreLines * unit || rise > settings.PixelMatchTopLines * unit || Math.Abs(c.H - lineHeight) > settings.PixelMatchHeightShare * lineHeight)
                continue;
            if (off + rise < best)
            {
                best = off + rise;
                taken = c;
            }
        }

        return taken;
    }

    internal static Mat Cut(Mat image, int left, int top, int width, int height)
    {
        int x0 = Math.Clamp(left, 0, image.Cols - 1), y0 = Math.Clamp(top, 0, image.Rows - 1);
        int x1 = Math.Clamp(left + width, x0 + 1, image.Cols), y1 = Math.Clamp(top + height, y0 + 1, image.Rows);
        x1 = Math.Min(x1, x0 + width);
        y1 = Math.Min(y1, y0 + height);
        int padLeft = Math.Clamp(x0 - left, 0, width - (x1 - x0)), padTop = Math.Clamp(y0 - top, 0, height - (y1 - y0));
        using var inside = new Mat(image, new Rect(x0, y0, x1 - x0, y1 - y0));
        var window = new Mat();
        Cv2.CopyMakeBorder(inside, window, padTop, height - (y1 - y0) - padTop, padLeft, width - (x1 - x0) - padLeft, BorderTypes.Replicate);
        return window;
    }

    public void Dispose()
    {
        if (_owns)
            _finder.Dispose();
        if (_owns && _reader is IDisposable reader)
            reader.Dispose();
    }
}
