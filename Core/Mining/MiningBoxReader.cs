using System.Globalization;
using Iris.Core.Detection;
using OpenCvSharp;

namespace Iris.Core.Mining;

public readonly record struct SignalToken(int Class, double Margin);

public sealed class MiningBoxReader : IDisposable
{
    public const double CapShare = 0.518;
    public const double CapTopShare = 0.300;
    public const double InkLeftShare = 1.574;

    public const double LineUnit = 12.0;
    public const double CanvasMargin = 4.0;

    private static readonly string[] TokenNames = MiningReaderFile.TokenList.Split(' ');

    private readonly MiningReaderQuant _net;
    private readonly Mat _native = new(), _crop = new();
    private byte[] _pixels = Array.Empty<byte>();

    public MiningBoxReader(MiningReaderFile file, QuantCalibration calibration) =>
        _net = new MiningReaderQuant(file, calibration.Clips, System.Runtime.Intrinsics.X86.Avx2.IsSupported);

    public string Arithmetic => "8-bit";

    public IReadOnlyList<SignalToken>? Read(Mat image, NumberCrop crop)
    {
        if (!crop.Cut(image, _native, _crop))
            return null;
        int width = _crop.Cols, height = _crop.Rows, channels = _crop.Channels();
        if (width != crop.Width || height != crop.Height || channels < 3 || _crop.Depth() != MatType.CV_8U)
            return null;
        var rowBytes = width * channels;
        if (_pixels.Length < rowBytes * height)
            _pixels = new byte[rowBytes * height];
        for (var y = 0; y < height; y++)
            System.Runtime.InteropServices.Marshal.Copy(_crop.Ptr(y), _pixels, y * rowBytes, rowBytes);
        return _net.Run(_pixels, channels, width, height, crop.StartX, crop.LineY, crop.DigitHeight) is { } logits ? Tokens(logits) : null;
    }

    public static IReadOnlyList<SignalToken> Tokens(PixelTensor logits)
    {
        var steps = logits.W;
        var logProbabilities = PixelOps.LogSoftmaxT(logits, logits.C);
        var tokens = new List<SignalToken>();
        foreach (var (k, _, margin) in PixelReader.GreedyLetters(logProbabilities, steps, logits.C))
            tokens.Add(new SignalToken(k, margin));
        return tokens;
    }

    public static string TokenText(IReadOnlyList<SignalToken> tokens)
    {
        var text = new System.Text.StringBuilder();
        foreach (var token in tokens)
        {
            var name = token.Class >= 1 && token.Class <= TokenNames.Length ? TokenNames[token.Class - 1] : "?";
            text.Append(token.Class > MiningReaderFile.CommaClass ? "[" + name + "]" : name);
        }

        return text.ToString();
    }

    public static (string Text, double MinMargin)? Number(IReadOnlyList<SignalToken> tokens)
    {
        var at = -1;
        for (var i = 0; i < tokens.Count && at < 0; i++)
        {
            if (tokens[i].Class == MiningReaderFile.PinClass)
                at = i + 1;
        }

        if (at < 0)
            return null;
        var text = new System.Text.StringBuilder();
        var least = double.NaN;
        for (; at < tokens.Count && tokens[at].Class >= 1 && tokens[at].Class <= MiningReaderFile.CommaClass; at++)
        {
            text.Append(TokenNames[tokens[at].Class - 1]);
            if (tokens[at].Class < MiningReaderFile.CommaClass)
                least = double.IsNaN(least) ? tokens[at].Margin : Math.Min(least, tokens[at].Margin);
        }

        return (text.ToString(), least);
    }

    public static int? Value(string text, double minMargin, double minMarginNats, int maxDigits)
    {
        var digits = Digits(text);
        return digits.Length >= 1 && digits.Length <= maxDigits && digits[0] != '0' && minMargin >= minMarginNats
            && int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    public static string Digits(string text) => new(text.Where(char.IsAsciiDigit).ToArray());

    public static string NumberDigits(string text)
    {
        const string pin = "[PIN]";
        var at = text.IndexOf(pin, StringComparison.Ordinal);
        if (at < 0)
            return text.Contains('[') ? string.Empty : Digits(text);
        var from = at + pin.Length;
        var to = text.IndexOf('[', from);
        return Digits(to < 0 ? text[from..] : text[from..to]);
    }

    public static (Bgr Text, Bgr Back) Colours(Mat image, MiningPin symbol, Point2d end, BoxCorners box)
    {
        var area = box.Bounds;
        var digit = NumberCrop.DigitShare * symbol.Height;
        var capTop = symbol.Centre.Y + NumberCrop.DropShare * symbol.Height - digit / 2.0;
        return Colours(image,
            (int)Math.Round(symbol.Right), (int)Math.Round(Math.Min(end.X, area.Right)), (int)Math.Round(capTop), (int)Math.Round(capTop + digit),
            (int)Math.Round(area.X), (int)Math.Round(area.Right), (int)Math.Round(area.Y), (int)Math.Round(area.Bottom));
    }

    private static (Bgr Text, Bgr Back) Colours(Mat image, int inkLeft, int inkRight, int capTop, int capBottom, int boxLeft, int boxRight, int boxTop, int boxBottom)
    {
        var channels = image.Channels();
        var width = image.Cols;
        var heightPx = image.Rows;
        if (channels < 3 || width <= 0 || heightPx <= 0)
            return (default, default);
        int left = Math.Max(0, boxLeft), right = Math.Min(width, boxRight);
        if (right <= left)
            return (default, default);
        var pixels = new List<(int Brightness, byte B, byte G, byte R, bool Number)>();
        var row = new byte[width * channels];
        for (var y = Math.Max(0, boxTop); y < Math.Min(heightPx, boxBottom); y++)
        {
            System.Runtime.InteropServices.Marshal.Copy(image.Ptr(y), row, 0, row.Length);
            for (var x = left; x < right; x++)
            {
                byte b = row[x * channels], g = row[x * channels + 1], r = row[x * channels + 2];
                var inNumber = x >= inkLeft && x < inkRight && y >= capTop && y < capBottom;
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
        _native.Dispose();
        _crop.Dispose();
    }
}
