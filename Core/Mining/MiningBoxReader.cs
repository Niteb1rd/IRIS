using System.Globalization;
using Iris.Core.Detection;
using OpenCvSharp;

namespace Iris.Core.Mining;

public sealed class MiningBoxReader : IDisposable
{
    public const double CapShare = 0.518;
    public const double CapTopShare = 0.300;
    public const double InkLeftShare = 1.574;
    public const double InkRightShare = 0.224;

    public const double LineUnit = 12.0;
    public const double CanvasMargin = 4.0;

    private const double CanvasBoxHeight = LineUnit / CapShare;

    private readonly PixelReader _reader;
    private readonly Mat _canvas = new();

    public MiningBoxReader(PixelReader reader) => _reader = reader;

    public string Arithmetic => _reader.Arithmetic;

    public (string Text, double MinMargin, Bgr TextColour, Bgr BackColour)? Read(Mat image, BoxCorners corners)
    {
        var height = corners.Height;
        var length = corners.Length;
        if (!(height >= 1.0) || !(length >= height))
            return null;
        var boxLength = CanvasBoxHeight * length / height;
        var m = CanvasMargin;
        var target = new[]
        {
            new Point2f((float)m, (float)m), new Point2f((float)(m + boxLength), (float)m),
            new Point2f((float)(m + boxLength), (float)(m + CanvasBoxHeight)), new Point2f((float)m, (float)(m + CanvasBoxHeight)),
        };
        using (var warp = Cv2.GetPerspectiveTransform(corners.ToArray(), target))
        {
            Cv2.WarpPerspective(image, _canvas, warp, new Size((int)Math.Ceiling(boxLength + 2 * m), (int)Math.Ceiling(CanvasBoxHeight + 2 * m)),
                InterpolationFlags.Linear, BorderTypes.Replicate);
        }

        var inkLeft = m + InkLeftShare * CanvasBoxHeight;
        var inkRight = Math.Max(inkLeft, m + boxLength - InkRightShare * CanvasBoxHeight - 1);
        var capTop = m + CapTopShare * CanvasBoxHeight;
        if (_reader.Base(_canvas, inkLeft, inkRight, capTop, LineUnit, _reader.Source.Side) is not { } width
            || _reader.Forward(width, out var steps) is not { } logProbabilities)
            return null;
        var (text, margin) = PixelReader.Greedy(logProbabilities, steps, _reader.Classes, _reader.Source.Charset);
        var (textColour, backColour) = Colours(_canvas, (int)Math.Round(inkLeft), (int)Math.Round(inkRight), (int)Math.Round(capTop), (int)LineUnit,
            (int)Math.Round(m), (int)Math.Round(m + boxLength), (int)Math.Round(m), (int)Math.Round(m + CanvasBoxHeight));
        return (text, margin, textColour, backColour);
    }

    public static int? Value(string text, double minMargin, double minMarginNats, int maxDigits)
    {
        var digits = Digits(text);
        return digits.Length >= 1 && digits.Length <= maxDigits && digits[0] != '0' && minMargin >= minMarginNats
            && int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    public static string Digits(string text) => new(text.Where(char.IsAsciiDigit).ToArray());

    private static (Bgr Text, Bgr Back) Colours(Mat canvas, int inkLeft, int inkRight, int capTop, int capHeight, int boxLeft, int boxRight, int boxTop, int boxBottom)
    {
        var channels = canvas.Channels();
        var width = canvas.Cols;
        var heightPx = canvas.Rows;
        var pixels = new List<(int Brightness, byte B, byte G, byte R, bool Number)>();
        var row = new byte[width * channels];
        for (var y = Math.Max(0, boxTop); y < Math.Min(heightPx, boxBottom); y++)
        {
            System.Runtime.InteropServices.Marshal.Copy(canvas.Ptr(y), row, 0, row.Length);
            for (var x = Math.Max(0, boxLeft); x < Math.Min(width, boxRight); x++)
            {
                byte b = row[x * channels], g = row[x * channels + 1], r = row[x * channels + 2];
                var inNumber = x >= inkLeft && x <= inkRight && y >= capTop && y < capTop + capHeight;
                pixels.Add((b + g + r, b, g, r, inNumber));
            }
        }

        var number = pixels.Where(p => p.Number).OrderByDescending(p => p.Brightness).ToList();
        if (number.Count == 0 || pixels.Count == 0)
            return (default, default);
        var bright = number.Take(Math.Max(1, number.Count / 4)).ToList();
        var text = new Bgr((byte)bright.Average(p => p.B), (byte)bright.Average(p => p.G), (byte)bright.Average(p => p.R));
        var cut = bright[^1].Brightness;
        var rest = pixels.Where(p => p.Brightness < cut).OrderBy(p => p.Brightness).ToList();
        if (rest.Count == 0)
            rest = pixels.OrderBy(p => p.Brightness).ToList();
        var mid = rest[rest.Count / 2];
        return (text, new Bgr(mid.B, mid.G, mid.R));
    }

    public void Dispose()
    {
        _reader.Dispose();
        _canvas.Dispose();
    }
}
