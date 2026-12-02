using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Text;
using System.Text.Json;
using OpenCvSharp;

namespace Iris.Core.Detection;

public sealed class PixelReaderFile
{
    public sealed record Layer(string Name, int O, int I, int Kh, int Kw, int PadY, int PadX, bool Relu, bool Residual, int PoolH, int PoolW, float[] W, float[] B);

    private const int MaxLayers = 64;
    private const int MaxSize = 4096;
    private const uint MaxTextBytes = 65536;

    public static ReadOnlySpan<byte> Magic => "IRISPR01"u8;

    public string Design { get; private init; } = string.Empty;

    public string Info { get; private init; } = string.Empty;

    public string Charset { get; private init; } = string.Empty;

    public int Height { get; private init; }

    public int WidthMultiple { get; private init; }

    public double Above { get; private init; }

    public double Below { get; private init; }

    public double Side { get; private init; }

    public double StdFloor { get; private init; }

    public double CutA { get; private init; }

    public double CutB { get; private init; }

    public IReadOnlyList<Layer> Layers { get; private init; } = Array.Empty<Layer>();

    public bool Raw { get; private init; }

    public double InScale { get; private init; }

    public int ZeroPoint { get; private init; }

    public int Scale { get; private init; } = 1;

    public int BaseHeight { get; private init; }

    public static PixelReaderFile LoadFile(string path) => Load(File.ReadAllBytes(path));

    public static PixelReaderFile Load(byte[] bytes)
    {
        using var reader = new BinaryReader(new MemoryStream(bytes, writable: false), Encoding.UTF8);
        try
        {
            if (!reader.ReadBytes(8).AsSpan().SequenceEqual(Magic))
                throw new InvalidDataException("not a pixel reader file");
            if (reader.ReadUInt32() != 1)
                throw new InvalidDataException("unknown pixel reader file version");
            var design = Text(reader);
            var info = Text(reader);
            var height = Size(reader);
            var above = reader.ReadDouble();
            var below = reader.ReadDouble();
            var side = reader.ReadDouble();
            var stdFloor = reader.ReadDouble();
            var widthMultiple = Size(reader);
            var charset = Text(reader);
            var cutA = reader.ReadDouble();
            var cutB = reader.ReadDouble();
            var count = Size(reader);
            if (count > MaxLayers || height < 1 || widthMultiple < 1 || charset.Length == 0 || !(stdFloor > 0.0))
                throw new InvalidDataException("pixel reader file header out of range");
            var layers = new List<Layer>(count);
            for (var k = 0; k < count; k++)
            {
                var name = Text(reader);
                reader.ReadUInt32();
                int o = Size(reader), i = Size(reader), kh = Size(reader), kw = Size(reader), padY = Size(reader), padX = Size(reader);
                uint relu = reader.ReadUInt32(), residual = reader.ReadUInt32();
                int poolH = Size(reader), poolW = Size(reader);
                if (o < 1 || i < 1 || kh < 1 || kw < 1 || poolH < 1 || poolW < 1)
                    throw new InvalidDataException("pixel reader layer out of range");
                var weights = Floats(reader, checked(o * i * kh * kw));
                var bias = Floats(reader, o);
                layers.Add(new Layer(name, o, i, kh, kw, padY, padX, relu == 1, residual == 1, poolH, poolW, weights, bias));
            }

            if (reader.BaseStream.Position != bytes.Length)
                throw new InvalidDataException("extra bytes after the pixel reader's layers");
            if (layers.Count == 0 || layers[^1].O != charset.Length + 1)
                throw new InvalidDataException("the pixel reader's last layer does not match its alphabet");
            CheckShapes(layers, height);
            var raw = RawRule(info, height, widthMultiple);
            return new PixelReaderFile
            {
                Design = design, Info = info, Charset = charset, Height = height, WidthMultiple = widthMultiple, Above = above, Below = below, Side = side,
                StdFloor = stdFloor, CutA = cutA, CutB = cutB, Layers = layers, Raw = raw is not null, InScale = raw?.InScale ?? 0.0, ZeroPoint = raw?.ZeroPoint ?? 0,
                Scale = raw?.Scale ?? 1, BaseHeight = raw?.BaseHeight ?? height,
            };
        }
        catch (Exception ex) when (ex is EndOfStreamException or OverflowException)
        {
            throw new InvalidDataException("the pixel reader file is cut short or damaged", ex);
        }
    }

    private static (double InScale, int ZeroPoint, int Scale, int BaseHeight)? RawRule(string info, int height, int widthMultiple)
    {
        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(info);
            root = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }

        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("in_scale", out var inScale) || !root.TryGetProperty("zero_point", out var zeroPoint))
            return null;
        if (inScale.ValueKind != JsonValueKind.Number || zeroPoint.ValueKind != JsonValueKind.Number || !root.TryGetProperty("scale", out var scale)
            || scale.ValueKind != JsonValueKind.Number || !root.TryGetProperty("base_h", out var baseH) || baseH.ValueKind != JsonValueKind.Number)
            throw new InvalidDataException("the pixel reader's raw input rule is incomplete");
        var s = inScale.GetDouble();
        var z = zeroPoint.GetDouble();
        if (!scale.TryGetInt32(out var k) || !baseH.TryGetInt32(out var b) || k < 1 || k > 4 || b < 1 || b * k != height || widthMultiple % k != 0
            || !(s > 0.0) || !double.IsFinite(s) || z != Math.Round(z) || z < 0 || z > 255)
            throw new InvalidDataException("the pixel reader's raw input rule does not fit its header");
        return (s, (int)z, k, b);
    }

    private static void CheckShapes(List<Layer> layers, int height)
    {
        var channels = 3;
        var rows = height;
        foreach (var layer in layers)
        {
            var same = 2 * layer.PadY == layer.Kh - 1 && 2 * layer.PadX == layer.Kw - 1;
            var pool = (layer.PoolH, layer.PoolW) is (1, 1) or (2, 1) or (2, 2);
            rows = rows + 2 * layer.PadY - layer.Kh + 1;
            if (layer.I != channels || !pool || rows < 1 || rows % layer.PoolH != 0 || (layer.Residual && (layer.O != layer.I || !same)))
                throw new InvalidDataException("the pixel reader's layer " + layer.Name + " does not fit the layers before it");
            rows /= layer.PoolH;
            channels = layer.O;
        }

        if (rows != 1)
            throw new InvalidDataException("the pixel reader's layers do not reduce its input height to one row");
    }

    private static int Size(BinaryReader reader)
    {
        var value = reader.ReadUInt32();
        if (value > MaxSize)
            throw new InvalidDataException("pixel reader file value out of range");
        return (int)value;
    }

    private static string Text(BinaryReader reader)
    {
        var length = reader.ReadUInt32();
        if (length > MaxTextBytes)
            throw new InvalidDataException("pixel reader file text out of range");
        var bytes = reader.ReadBytes((int)length);
        if (bytes.Length != length)
            throw new EndOfStreamException();
        return Encoding.UTF8.GetString(bytes);
    }

    private static float[] Floats(BinaryReader reader, int count)
    {
        if (4L * count > reader.BaseStream.Length - reader.BaseStream.Position)
            throw new EndOfStreamException();
        var bytes = reader.ReadBytes(4 * count);
        if (bytes.Length != 4 * count)
            throw new EndOfStreamException();
        var values = new float[count];
        Buffer.BlockCopy(bytes, 0, values, 0, bytes.Length);
        return values;
    }
}

public readonly record struct PixelRead(string? Text, double LogP, double MinMargin, bool Constrained);

public sealed record PixelLetters(string Text, double LogP, IReadOnlyList<double> Margins, IReadOnlyList<O0Glyph> O0)
{
    public double MinMargin => Margins.Count == 0 ? double.NaN : Margins.Min();
}

public interface IPixelRowReader
{
    PixelLetters? ReadLetters(Mat image, double inkLeft, double inkRight, double capTop, double lineUnit);

    PixelLetters? ReadDistance(Mat image, double inkLeft, double inkRight, double capTop, double lineUnit) => null;

    string Arithmetic { get; }
}

public sealed class PixelReader : IDisposable, IPixelRowReader
{
    public const double LineUnitAt1440 = 12.0;

    private const int MaxBaseWidth = 1024;

    private readonly (PixelConv Conv, int PoolH, int PoolW)[]? _layers;
    private readonly ReaderQuant? _quant;
    private readonly Mat _bgr = new();
    private readonly Mat _cut = new();
    private readonly Mat _sized = new();
    private readonly Mat _padded = new();
    private byte[] _base = Array.Empty<byte>();

    public PixelReader(PixelReaderFile file, QuantCalibration? calibration = null)
    {
        if (!file.Raw)
            throw new InvalidDataException("the reader standardises its input; only raw-input readers are read now");
        Source = file;
        Classes = file.Charset.Length + 1;
        Arithmetic = "float";
        if (calibration is not null)
        {
            if (!Avx2.IsSupported)
            {
                Arithmetic = "float (no AVX2)";
            }
            else
            {
                try
                {
                    _quant = new ReaderQuant(file, calibration.Clips, vector: true);
                    Arithmetic = "8-bit";
                }
                catch (ArgumentException ex)
                {
                    Arithmetic = "float (" + ex.Message + ")";
                }
            }
        }

        if (_quant is null)
        {
            _layers = file.Layers
                .Select(l => (new PixelConv(l.W, l.O, l.I, l.Kh, l.Kw, l.B, 1, 1, l.PadY, l.PadX, 1, 1, l.Relu, l.Residual), l.PoolH, l.PoolW))
                .ToArray();
        }
    }

    public PixelReader(PixelReaderFile file, QuantCalibration calibration, bool vector)
    {
        if (!file.Raw)
            throw new InvalidDataException("the reader standardises its input; only raw-input readers are read now");
        Source = file;
        Classes = file.Charset.Length + 1;
        _quant = new ReaderQuant(file, calibration.Clips, vector);
        Arithmetic = "8-bit";
    }

    public PixelReaderFile Source { get; }

    public int Classes { get; }

    public string Arithmetic { get; }

    public bool ReadsDistances => _readsDistances ??= DistanceFormat.Alphabet.All(c => Source.Charset.Contains(c));

    public bool ReadsNames => _readsNames ??= Source.Charset.Any(char.IsAsciiLetterUpper);

    private bool? _readsDistances, _readsNames;

    public static double LineUnit(int windowHeight) => LineUnitAt1440 * windowHeight / 1440.0;

    public PixelLetters? ReadDistance(Mat image, double inkLeft, double inkRight, double capTop, double lineUnit) =>
        ReadsDistances ? ReadLetters(image, inkLeft, inkRight, capTop, lineUnit) : null;

    public PixelRead? Read(Mat image, double inkLeft, double inkRight, double capTop, double lineUnit, double? side = null, bool distance = false)
    {
        if (Base(image, inkLeft, inkRight, capTop, lineUnit, side ?? Source.Side) is not { } width)
            return null;
        if (Forward(width, out var steps) is not { } logProbabilities)
            return null;
        var (greedy, margin) = Greedy(logProbabilities, steps, Classes, Source.Charset);
        if (!(distance || !ReadsNames))
            return new PixelRead(greedy, LogP(logProbabilities, steps, greedy), margin, false);
        var (text, how) = DistanceFormat.Text(logProbabilities, steps, Classes, Source.Charset);
        return new PixelRead(text, text is null ? double.NegativeInfinity : LogP(logProbabilities, steps, text), margin, how == "constrained");
    }

    public PixelLetters? ReadLetters(Mat image, double inkLeft, double inkRight, double capTop, double lineUnit)
    {
        if (Base(image, inkLeft, inkRight, capTop, lineUnit, Source.Side) is not { } width)
            return null;
        if (Forward(width, out var steps) is not { } logProbabilities)
            return null;
        var letters = GreedyLetters(logProbabilities, steps, Classes);
        var text = new StringBuilder(letters.Count);
        var margins = new double[letters.Count];
        var o0 = new List<O0Glyph>();
        int oClass = Source.Charset.IndexOf('O') + 1, zeroClass = Source.Charset.IndexOf('0') + 1;
        for (var i = 0; i < letters.Count; i++)
        {
            var (k, peak, margin) = letters[i];
            var ch = Source.Charset[k - 1];
            text.Append(ch);
            margins[i] = margin;
            if ((ch == 'O' || ch == '0') && oClass > 0 && zeroClass > 0)
            {
                double lo = logProbabilities[peak * Classes + oClass], l0 = logProbabilities[peak * Classes + zeroClass];
                o0.Add(new O0Glyph(i, 1.0 / (1.0 + Math.Exp(l0 - lo))));
            }
        }

        var read = text.ToString();
        return new PixelLetters(read, LogP(logProbabilities, steps, read), margins, o0);
    }

    public byte[] BaseBytes => _base;

    public int? Base(Mat image, double inkLeft, double inkRight, double capTop, double lineUnit, double side)
    {
        if (image.Empty() || !(lineUnit > 0.0))
            return null;
        var source = image;
        if (image.Channels() == 4)
        {
            Cv2.CvtColor(image, _bgr, ColorConversionCodes.BGRA2BGR);
            source = _bgr;
        }
        else if (image.Channels() != 3)
        {
            return null;
        }

        var file = Source;
        var x0 = (int)Math.Round(inkLeft - side * lineUnit);
        var y0 = (int)Math.Round(capTop - file.Above * lineUnit);
        var x1 = (int)Math.Round(inkRight + 1 + side * lineUnit);
        var y1 = (int)Math.Round(capTop + file.Below * lineUnit);
        int height = source.Rows, width = source.Cols;
        if ((long)x1 - x0 > MaxBaseWidth * 4L || (long)y1 - y0 > MaxBaseWidth || x1 <= x0 || y1 <= y0)
            return null;
        int padLeft = Math.Max(0, -x0), padTop = Math.Max(0, -y0), padRight = Math.Max(0, x1 - width), padBottom = Math.Max(0, y1 - height);
        int left = Math.Max(0, x0), top = Math.Max(0, y0), right = Math.Min(width, x1), bottom = Math.Min(height, y1);
        if (right <= left || bottom <= top)
            return null;
        using (var part = new Mat(source, new Rect(left, top, right - left, bottom - top)))
        {
            if (padLeft > 0 || padTop > 0 || padRight > 0 || padBottom > 0)
                Cv2.CopyMakeBorder(part, _cut, padTop, padBottom, padLeft, padRight, BorderTypes.Replicate);
            else
                part.CopyTo(_cut);
        }

        var rows = file.BaseHeight;
        var baseWidth = Math.Max(8, (int)Math.Round((double)_cut.Cols * rows / _cut.Rows));
        if (baseWidth > MaxBaseWidth)
            return null;
        var sized = _cut;
        if (_cut.Rows != rows || _cut.Cols != baseWidth)
        {
            Cv2.Resize(_cut, _sized, new Size(baseWidth, rows), 0, 0, rows < _cut.Rows ? InterpolationFlags.Area : InterpolationFlags.Linear);
            sized = _sized;
        }

        var multiple = file.WidthMultiple / file.Scale;
        var paddedWidth = (baseWidth + multiple - 1) / multiple * multiple;
        if (paddedWidth != baseWidth)
        {
            Cv2.CopyMakeBorder(sized, _padded, 0, 0, 0, paddedWidth - baseWidth, BorderTypes.Replicate);
            sized = _padded;
        }

        var count = rows * paddedWidth * 3;
        if (_base.Length < count)
            _base = new byte[count];
        for (var y = 0; y < rows; y++)
            Marshal.Copy(sized.Ptr(y), _base, y * paddedWidth * 3, paddedWidth * 3);
        return paddedWidth;
    }

    public float[]? Forward(int baseWidth, out int steps)
    {
        PixelTensor current;
        if (_quant is not null)
        {
            if (_quant.Run(_base, baseWidth) is not { } logits)
            {
                steps = 0;
                return null;
            }

            current = logits;
        }
        else
        {
            current = RealInput(baseWidth);
            foreach (var (conv, poolH, poolW) in _layers!)
            {
                if (current.W + 2 * conv.Px - conv.Kw + 1 < poolW)
                {
                    steps = 0;
                    return null;
                }

                current = conv.Run(current);
                if (poolH != 1 || poolW != 1)
                    current = PixelOps.Pool(current, poolH, poolW, conv.O);
            }
        }

        if (current.H != 1)
            throw new InvalidDataException("the pixel reader's layers do not reduce its input height to one row");
        steps = current.W;
        return PixelOps.LogSoftmaxT(current, Classes);
    }

    private PixelTensor RealInput(int baseWidth)
    {
        var file = Source;
        int k = file.Scale, rows = file.BaseHeight * k, width = baseWidth * k;
        var tensor = new PixelTensor(3, rows, width, width);
        var data = tensor.D;
        float scale = (float)file.InScale, offset = (float)(-file.ZeroPoint * file.InScale);
        var plane = rows * width;
        for (var y = 0; y < rows; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var p = ((y / k) * baseWidth + x / k) * 3;
                var at = y * width + x;
                data[at] = _base[p] * scale + offset;
                data[plane + at] = _base[p + 1] * scale + offset;
                data[2 * plane + at] = _base[p + 2] * scale + offset;
            }
        }

        return tensor;
    }

    public static (string Text, double MinMargin) Greedy(float[] logProbabilities, int steps, int classes, string charset)
    {
        var text = new StringBuilder();
        var least = double.NaN;
        foreach (var (k, _, margin) in GreedyLetters(logProbabilities, steps, classes))
        {
            least = double.IsNaN(least) ? margin : Math.Min(least, margin);
            text.Append(charset[k - 1]);
        }

        return (text.ToString(), least);
    }

    public static IReadOnlyList<(int Class, int Peak, double Margin)> GreedyLetters(float[] logProbabilities, int steps, int classes)
    {
        var letters = new List<(int, int, double)>();
        var t = 0;
        while (t < steps)
        {
            var k = Best(logProbabilities, t, classes);
            if (k == 0)
            {
                t++;
                continue;
            }

            var last = t;
            while (last + 1 < steps && Best(logProbabilities, last + 1, classes) == k)
                last++;
            var peak = t;
            for (var step = t + 1; step <= last; step++)
            {
                if (logProbabilities[step * classes + k] > logProbabilities[peak * classes + k])
                    peak = step;
            }

            var other = float.NegativeInfinity;
            for (var c = 1; c < classes; c++)
            {
                if (c != k && logProbabilities[peak * classes + c] > other)
                    other = logProbabilities[peak * classes + c];
            }

            letters.Add((k, peak, logProbabilities[peak * classes + k] - other));
            t = last + 1;
        }

        return letters;
    }

    private static int Best(float[] logProbabilities, int step, int classes)
    {
        var best = 0;
        for (var c = 1; c < classes; c++)
        {
            if (logProbabilities[step * classes + c] > logProbabilities[step * classes + best])
                best = c;
        }

        return best;
    }

    private double LogP(float[] logProbabilities, int steps, string text)
    {
        if (text.Length == 0)
            return double.NegativeInfinity;
        var labels = new List<int>(text.Length);
        foreach (var ch in text)
        {
            var index = Source.Charset.IndexOf(ch);
            if (index < 0)
                return double.NegativeInfinity;
            labels.Add(index + 1);
        }

        return PixelCtc.LogP(logProbabilities, steps, Classes, labels);
    }

    public void Dispose()
    {
        _bgr.Dispose();
        _cut.Dispose();
        _sized.Dispose();
        _padded.Dispose();
    }
}
