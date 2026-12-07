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
    double MinMargin, bool Read)
{
    public static readonly SignalRead Nothing = new(SignalState.None, string.Empty, null, default, default, 0.0, default, default, double.NaN, double.NaN, false);

    public bool Found => State is SignalState.Signal or SignalState.Unreadable;
}

public sealed class MiningSignalReader : IDisposable
{
    private const int MaxFinders = 4;

    private readonly MiningSettings _settings;
    private readonly Dictionary<(int Width, int Height, int WindowHeight), MiningFinder> _finders = new();
    private (FinderFile File, QuantCalibration Calibration)? _finder;
    private MiningBoxReader? _reader;

    public MiningSignalReader(MiningSettings? settings, (FinderFile File, QuantCalibration Calibration)? finder, MiningBoxReader? reader)
    {
        _settings = settings ?? MiningSettings.Default;
        _finder = finder;
        _reader = reader;
    }

    public MiningSettings Settings => _settings;

    public Action<string>? Failed { get; set; }

    public (double FinderMs, double ReadMs) LastMs { get; private set; } = (double.NaN, double.NaN);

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

    public SignalRead Search(Mat image, Rect region, int windowHeight) => Look(image, region, windowHeight, read: true, expected: null);

    public SignalRead Track(Mat image, Rect region, int windowHeight, bool read, (Point2d Centre, double DigitHeight, double Reach)? expected = null) =>
        Look(image, region, windowHeight, read, expected);

    private SignalRead Look(Mat image, Rect region, int windowHeight, bool read, (Point2d Centre, double DigitHeight, double Reach)? expected)
    {
        LastMs = (double.NaN, double.NaN);
        if (image.Empty())
            return SignalRead.Nothing;
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        List<MiningCandidate> candidates;
        try
        {
            if (Finder(image.Cols, image.Rows, windowHeight) is not { } finder)
                return SignalRead.Nothing;
            candidates = finder.Find(image, _settings.FinderTau);
        }
        catch (Exception ex) when (ex is OpenCVException or InvalidOperationException or IndexOutOfRangeException or ArgumentException or OverflowException)
        {
            TurnOffFinder();
            return SignalRead.Nothing;
        }

        var finderMs = Ms(started);
        if (candidates.Count == 0)
        {
            LastMs = (finderMs, double.NaN);
            return SignalRead.Nothing;
        }

        MiningCandidate? chosen = null;
        var minDigit = _settings.MinDigitPx * windowHeight / 1440.0;
        foreach (var candidate in candidates)
        {
            var digit = candidate.Corners.Height * MiningBoxReader.CapShare;
            if (digit < minDigit)
                continue;
            if (expected is { } e && e.DigitHeight > 0.0)
            {
                var centre = candidate.Corners.Centre;
                var dx = centre.X + region.X - e.Centre.X;
                var dy = centre.Y + region.Y - e.Centre.Y;
                var ratio = digit / e.DigitHeight;
                if (Math.Sqrt(dx * dx + dy * dy) > e.Reach
                    || ratio > _settings.TrackSizeRatio || ratio < 1.0 / _settings.TrackSizeRatio)
                    continue;
            }

            chosen = candidate;
            break;
        }

        if (chosen is not { } best)
        {
            LastMs = (finderMs, double.NaN);
            return SignalRead.Nothing;
        }

        var corners = best.Corners.Offset(region.X, region.Y);
        var height = best.Corners.Height;
        var found = SignalRead.Nothing with
        {
            State = SignalState.Unreadable, Corners = corners, Box = corners.Bounds, DigitHeight = height * MiningBoxReader.CapShare, Score = best.Score,
        };
        if (!read || _reader is null || best.Off || !best.Corners.Inside(image.Cols, image.Rows))
        {
            LastMs = (finderMs, double.NaN);
            return found;
        }

        started = System.Diagnostics.Stopwatch.GetTimestamp();
        (string Text, double MinMargin, Bgr TextColour, Bgr BackColour)? result;
        try
        {
            result = _reader.Read(image, Padded(best.Corners, height * MiningBoxReader.CapShare));
        }
        catch (Exception ex) when (ex is OpenCVException or InvalidOperationException or IndexOutOfRangeException or ArgumentException or OverflowException)
        {
            _reader.Dispose();
            _reader = null;
            Failed?.Invoke("reader");
            result = null;
        }

        LastMs = (finderMs, Ms(started));
        if (result is not { } r)
            return found;
        var value = MiningBoxReader.Value(r.Text, r.MinMargin, _settings.PixelMinMarginNats, _settings.MaxDigits);
        return found with
        {
            State = value is null ? SignalState.Unreadable : SignalState.Signal,
            Text = value?.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) ?? r.Text,
            Value = value, TextColour = r.TextColour, BackColour = r.BackColour, MinMargin = r.MinMargin, Read = true,
        };
    }

    private BoxCorners Padded(BoxCorners box, double digitHeight)
    {
        var pad = _settings.ReadPadLeftLines * digitHeight;
        if (pad <= 0)
            return box;
        return box with { TopLeft = Back(box.TopRight, box.TopLeft, pad), BottomLeft = Back(box.BottomRight, box.BottomLeft, pad) };

        static Point2d Back(Point2d right, Point2d left, double by)
        {
            var dx = left.X - right.X;
            var dy = left.Y - right.Y;
            var length = Math.Sqrt(dx * dx + dy * dy);
            return length < 1e-6 ? left : new Point2d(left.X + dx / length * by, left.Y + dy / length * by);
        }
    }

    private MiningFinder? Finder(int width, int height, int windowHeight)
    {
        if (_finder is not { } parts)
            return null;
        if (_finders.TryGetValue((width, height, windowHeight), out var finder))
            return finder;
        if (!PlateFinder.Fits(parts.File, width, height, windowHeight))
            return null;
        if (_finders.Count >= MaxFinders)
        {
            foreach (var old in _finders.Values)
                old.Dispose();
            _finders.Clear();
        }

        finder = new MiningFinder(parts.File, width, height, windowHeight, parts.Calibration);
        _finders[(width, height, windowHeight)] = finder;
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
