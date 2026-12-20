using Iris.Core.Detection;
using Iris.Core.Overlay;
using OpenCvSharp;

namespace Iris.Core.Mining;

public enum SignalState
{
    None,
    Unreadable,
    Signal,
}

public readonly record struct Bgr(byte B, byte G, byte R);

public sealed record SignalRead(
    SignalState State, string Text, int? Value, BoxCorners Corners, PixelRect Box, double DigitHeight, Bgr TextColour, Bgr BackColour, double Score,
    double MinMargin, bool Read, MiningPin Pin = default, double HasNumber = double.NaN, string End = "", PixelRect ReadArea = default)
{
    public static readonly SignalRead Nothing = new(SignalState.None, string.Empty, null, default, default, 0.0, default, default, double.NaN, double.NaN, false);

    public bool Found => State is SignalState.Signal or SignalState.Unreadable;
}

public sealed record MiningSearch(SignalRead Read, bool Locked, int Rank, int Candidates, IReadOnlyList<(int Rank, SignalRead Read)> Others)
{
    public static readonly MiningSearch Nothing = new(SignalRead.Nothing, false, 0, 0, Array.Empty<(int, SignalRead)>());

    public int Reads => (Read.Read ? 1 : 0) + Others.Count(o => o.Read.Read);

    public TraceLine AddTo(TraceLine line)
    {
        line.Int("cands", Candidates).Int("rank", Rank).Int("reads", Reads);
        if (Others.Count == 0)
            return line;
        line.Array("others");
        foreach (var (rank, read) in Others)
            line.Item().Int("rank", rank).Str("state", read.State.ToString()).Str("text", read.Text).Num("score", read.Score, 3).Num("margin", read.MinMargin, 2)
                .Num("x", read.Corners.Centre.X, 1).Num("y", read.Corners.Centre.Y, 1).Num("dh", read.DigitHeight, 1).Num("hn", read.HasNumber, 2).Str("end", read.End);
        return line.EndArray();
    }
}

public sealed class MiningSignalReader : IDisposable
{
    private const int MaxFinders = 4;

    private readonly MiningSettings _settings;
    private readonly Dictionary<(int Width, int Height, int Halvings, int Pad), MiningFinder> _finders = new();
    private (FinderFile File, QuantCalibration Calibration)? _finder;
    private MiningBoxReader? _reader;

    public MiningSignalReader(MiningSettings? settings, (FinderFile File, QuantCalibration Calibration)? finder, MiningBoxReader? reader)
    {
        _settings = settings ?? MiningSettings.Default;
        _finder = finder;
        _reader = reader;
    }

    public MiningSettings Settings => _settings;

    public double GameFovDegrees { get; set; } = double.NaN;

    public Action<string>? Failed { get; set; }

    public (double FinderMs, double ReadMs) LastMs { get; private set; } = (double.NaN, double.NaN);

    public static double AreaShare(Rect area, int windowWidth, int windowHeight) =>
        windowWidth > 0 && windowHeight > 0 ? Math.Clamp((double)area.Width * area.Height / ((double)windowWidth * windowHeight), 0.0, 1.0) : 0.0;

    public static PixelRect SearchArea(int windowWidth, int windowHeight, MiningSettings settings)
    {
        var left = Math.Round(settings.SearchLeft * windowWidth);
        var top = Math.Round(settings.SearchTop * windowHeight);
        return new PixelRect(left, top, Math.Round(settings.SearchRight * windowWidth) - left, Math.Round(settings.SearchBottom * windowHeight) - top);
    }

    public static PixelRect BoundaryArea(int windowWidth, int windowHeight, int topPx, int bottomPx, int widthPx)
    {
        var scale = windowHeight / 1440.0;
        var half = widthPx * scale / 2.0;
        var left = Math.Max(0.0, Math.Round(windowWidth / 2.0 - half));
        var right = Math.Min(windowWidth, Math.Round(windowWidth / 2.0 + half));
        var top = Math.Clamp(Math.Round(topPx * scale), 0.0, windowHeight);
        var bottom = Math.Clamp(Math.Round(bottomPx * scale), top, windowHeight);
        return new PixelRect(left, top, Math.Max(0.0, right - left), bottom - top);
    }

    public static PixelRect TrackWindow(Point2d centre, int windowWidth, int windowHeight, MiningSettings settings)
    {
        var scale = windowHeight / 1440.0;
        var width = Math.Min(windowWidth, Math.Round(settings.TrackWidth * scale));
        var height = Math.Min(windowHeight, Math.Round(settings.TrackHeight * scale));
        var left = Math.Clamp(Math.Round(centre.X - width / 2.0), 0, windowWidth - width);
        var top = Math.Clamp(Math.Round(centre.Y - height / 2.0), 0, windowHeight - height);
        return new PixelRect(left, top, width, height);
    }

    public static PixelRect? LockCropWindow(
        SignalRead read, int windowWidth, int windowHeight, (int TopPx, int BottomPx, int WidthPx) boundary, MiningSettings settings)
    {
        if (!read.Found)
            return null;
        var area = BoundaryArea(windowWidth, windowHeight, boundary.TopPx, boundary.BottomPx, boundary.WidthPx);
        var centre = read.Corners.Centre;
        if (area.IsEmpty || centre.X < area.X || centre.X > area.Right || centre.Y < area.Y || centre.Y > area.Bottom)
            return null;
        return TrackWindow(centre, windowWidth, windowHeight, settings);
    }

    public MiningSearch Search(Mat image, Rect region, int windowWidth, int windowHeight, int top, Func<SignalRead, bool> locks)
    {
        LastMs = (double.NaN, double.NaN);
        if (image.Empty())
            return MiningSearch.Nothing;
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        if (Candidates(image, windowHeight, SearchPad(image.Rows, windowHeight, _settings)) is not { } find)
            return MiningSearch.Nothing;
        var finderMs = Ms(started);
        var readMs = double.NaN;
        var search = Pick(find.Candidates, _settings, MinDigit(windowHeight), top, candidate =>
        {
            var (found, ms) = ReadBox(image, region, windowWidth, windowHeight, find, candidate, read: true);
            if (!double.IsNaN(ms))
                readMs = double.IsNaN(readMs) ? ms : readMs + ms;
            return found;
        }, locks);
        LastMs = (finderMs, readMs);
        return search;
    }

    public static MiningCandidate? Choose(IReadOnlyList<MiningCandidate> candidates, MiningSettings settings, double minDigit, Point2d origin,
        (Point2d Centre, double DigitHeight, double Reach)? expected)
    {
        foreach (var candidate in candidates)
        {
            var digit = PinBox.DigitHeight(candidate.Pin, settings);
            if (candidate.Kind != SignalKind.Pin || candidate.Score < settings.TrackMinScore || digit < minDigit)
                continue;
            if (expected is { } e && e.DigitHeight > 0.0)
            {
                var centre = PinBox.Box(candidate.Pin, settings).Centre;
                var dx = centre.X + origin.X - e.Centre.X;
                var dy = centre.Y + origin.Y - e.Centre.Y;
                var ratio = digit / e.DigitHeight;
                if (Math.Sqrt(dx * dx + dy * dy) > e.Reach || ratio > settings.TrackSizeRatio || ratio < 1.0 / settings.TrackSizeRatio)
                    continue;
            }

            return candidate;
        }

        return null;
    }

    public static MiningSearch Pick(IReadOnlyList<MiningCandidate> candidates, MiningSettings settings, double minDigit, int top,
        Func<MiningCandidate, SignalRead> look, Func<SignalRead, bool> locks)
    {
        var sized = new List<MiningCandidate>(candidates.Count);
        foreach (var candidate in candidates)
        {
            if (candidate.Kind == SignalKind.Pin && candidate.HasNumber >= settings.HasNumberTau && PinBox.DigitHeight(candidate.Pin, settings) >= minDigit)
                sized.Add(candidate);
        }

        if (sized.Count == 0)
            return MiningSearch.Nothing;
        var looked = new List<(int Rank, SignalRead Read)>();
        for (var i = 0; i < Math.Min(Math.Max(1, top), sized.Count); i++)
        {
            var read = look(sized[i]);
            if (locks(read))
                return new MiningSearch(read, true, i + 1, sized.Count, looked);
            looked.Add((i + 1, read));
        }

        return new MiningSearch(looked[0].Read, false, 1, sized.Count, looked.GetRange(1, looked.Count - 1));
    }

    public SignalRead Track(
        Mat image, Rect region, int windowWidth, int windowHeight, bool read, (Point2d Centre, double DigitHeight, double Reach)? expected = null) =>
        Look(image, region, windowWidth, windowHeight, read, expected);

    private SignalRead Look(Mat image, Rect region, int windowWidth, int windowHeight, bool read, (Point2d Centre, double DigitHeight, double Reach)? expected)
    {
        LastMs = (double.NaN, double.NaN);
        if (image.Empty())
            return SignalRead.Nothing;
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        if (Candidates(image, windowHeight, pad: 0) is not { } find)
            return SignalRead.Nothing;
        var finderMs = Ms(started);

        if (Choose(find.Candidates, _settings, MinDigit(windowHeight), new Point2d(region.X, region.Y), expected) is not { } best)
        {
            LastMs = (finderMs, double.NaN);
            return SignalRead.Nothing;
        }

        var (found, readMs) = ReadBox(image, region, windowWidth, windowHeight, find, best, read);
        LastMs = (finderMs, readMs);
        return found;
    }

    private MiningFind? Candidates(Mat image, int windowHeight, int pad)
    {
        try
        {
            if (Finder(image.Cols, image.Rows, windowHeight, pad) is not { } finder)
                return null;
            return finder.Find(image, _settings.FinderTau, Math.Min(_settings.EndTau, _settings.EndSecondTau));
        }
        catch (Exception ex) when (ex is OpenCVException or InvalidOperationException or IndexOutOfRangeException or ArgumentException or OverflowException)
        {
            TurnOffFinder();
            return null;
        }
    }

    private double MinDigit(int windowHeight) => _settings.MinDigitPx * windowHeight / 1440.0;

    public static int SearchPad(int rows, int windowHeight, MiningSettings settings) =>
        Math.Min((rows >> Math.Min(30, MiningFinder.Halvings(windowHeight, settings.HalveFromHeight))) / 2, settings.FinderPadMaxPx);

    private (SignalRead Read, double Ms) ReadBox(Mat image, Rect region, int windowWidth, int windowHeight, MiningFind find, MiningCandidate best, bool read)
    {
        var box = PinBox.Box(best.Pin, _settings);
        var corners = box.Offset(region.X, region.Y);
        var found = SignalRead.Nothing with
        {
            State = SignalState.Unreadable, Corners = corners, Box = corners.Bounds, DigitHeight = PinBox.DigitHeight(best.Pin, _settings), Score = best.Score,
            Pin = best.Pin.Offset(region.X, region.Y), HasNumber = best.HasNumber,
        };
        if (!read || _reader is null || !(best.HasNumber >= _settings.HasNumberTau))
            return (found, double.NaN);

        var fov = double.IsFinite(GameFovDegrees) ? GameFovDegrees : _settings.DefaultFovDegrees;
        var origin = new Point2d(region.X, region.Y);
        var place = new Point2d(region.X + best.Pin.Centre.X, region.Y + best.Pin.Centre.Y);
        var row = HudView.RowDirection(place, windowWidth, windowHeight, HudView.FocalFromFov(fov, windowHeight), _settings.HudElevationDegrees);
        var (end, source) = NumberEnd.Of(best, find, row, _settings.FinderTau, _settings.EndTau, _settings.EndSecondTau);
        found = found with { End = source.ToString() };
        if (NumberCrop.Plan(best.Pin, end, origin, windowWidth, windowHeight, fov, _settings.HudElevationDegrees) is not { } crop
            || (long)crop.Width * crop.Height > _settings.ReadMaxPixels)
            return (found, double.NaN);
        found = found with { ReadArea = Bounds(crop.Band(), region) };
        if (!crop.BandInside(image.Cols, image.Rows))
            return (found, double.NaN);

        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        IReadOnlyList<SignalToken>? tokens;
        (Bgr Text, Bgr Back) colours = default;
        try
        {
            tokens = _reader.Read(image, crop);
            if (tokens is not null)
                colours = MiningBoxReader.Colours(image, best.Pin, end, box);
        }
        catch (Exception ex) when (ex is OpenCVException or InvalidOperationException or IndexOutOfRangeException or ArgumentException or OverflowException)
        {
            _reader.Dispose();
            _reader = null;
            Failed?.Invoke("reader");
            tokens = null;
        }

        var ms = Ms(started);
        if (tokens is null)
            return (found, ms);
        var number = MiningBoxReader.Number(tokens);
        var value = number is { } n ? MiningBoxReader.Value(n.Text, n.MinMargin, _settings.PixelMinMarginNats, _settings.MaxDigits) : null;
        return (found with
        {
            State = value is null ? SignalState.Unreadable : SignalState.Signal,
            Text = value?.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) ?? MiningBoxReader.TokenText(tokens),
            Value = value, TextColour = colours.Text, BackColour = colours.Back, MinMargin = number?.MinMargin ?? double.NaN, Read = true,
        }, ms);
    }

    private static PixelRect Bounds(Point2d[] points, Rect region)
    {
        double left = double.PositiveInfinity, top = double.PositiveInfinity, right = double.NegativeInfinity, bottom = double.NegativeInfinity;
        foreach (var p in points)
        {
            left = Math.Min(left, p.X);
            top = Math.Min(top, p.Y);
            right = Math.Max(right, p.X);
            bottom = Math.Max(bottom, p.Y);
        }

        if (!double.IsFinite(left) || !double.IsFinite(top) || !double.IsFinite(right) || !double.IsFinite(bottom))
            return default;
        return PixelRect.FromEdges(Math.Floor(left) + region.X, Math.Floor(top) + region.Y, Math.Ceiling(right) + region.X, Math.Ceiling(bottom) + region.Y);
    }

    private MiningFinder? Finder(int width, int height, int windowHeight, int pad)
    {
        if (_finder is not { } parts)
            return null;
        var halvings = MiningFinder.Halvings(windowHeight, _settings.HalveFromHeight);
        if (_finders.TryGetValue((width, height, halvings, pad), out var finder))
            return finder;
        if (!MiningFinder.Fits(width, height, halvings))
            return null;
        if (_finders.Count >= MaxFinders)
        {
            foreach (var old in _finders.Values)
                old.Dispose();
            _finders.Clear();
        }

        finder = new MiningFinder(parts.File, width, height, halvings, pad, parts.Calibration);
        _finders[(width, height, halvings, pad)] = finder;
        return finder;
    }

    private void TurnOffFinder()
    {
        foreach (var finder in _finders.Values)
            finder.Dispose();
        _finders.Clear();
        _finder = null;
        Failed?.Invoke("finder");
    }

    private static double Ms(long started) => (System.Diagnostics.Stopwatch.GetTimestamp() - started) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

    public void Dispose()
    {
        foreach (var finder in _finders.Values)
            finder.Dispose();
        _finders.Clear();
        _reader?.Dispose();
        _reader = null;
    }
}
