using System.Text;

namespace Iris.Core.Mining;

public sealed class MiningReaderFile
{
    public sealed record Layer(string Name, int O, int I, int Kh, int Kw, int PadY, int PadX, int DilX, bool Relu, bool Residual, int PoolH, int PoolW, float[] W, float[] B);

    public const string ChannelList = "B,G,R,py,px";
    public const string TokenList = "0 1 2 3 4 5 6 7 8 9 , PIN IR EM CS";
    public const string AttentionName = "att";

    public const int Classes = 16;

    public const int CommaClass = 11;

    public const int PinClass = 12;

    private const int MaxLayers = 64, MaxSize = 4096;
    private const uint MaxTextBytes = 65536;

    public static ReadOnlySpan<byte> Magic => "IRISMR01"u8;

    public string Design = "", Info = "";

    public int Version = 1;

    public string Characters = "";

    public int ClassCount => Version == 1 ? Classes : Characters.Length + 1;

    public double InScale;
    public int ZeroPoint;
    public List<Layer> Layers = new();

    public int Attention;

    public static MiningReaderFile Load(byte[] bytes) => Load(bytes, 1);

    public static MiningReaderFile Load(byte[] bytes, int version)
    {
        if (version is not (1 or 2))
            throw new ArgumentOutOfRangeException(nameof(version));
        using var r = new BinaryReader(new MemoryStream(bytes, writable: false), Encoding.UTF8);
        try
        {
            if (!r.ReadBytes(8).AsSpan().SequenceEqual(Magic))
                throw new InvalidDataException("not a mining reader file");
            if (r.ReadUInt32() != version)
                throw new InvalidDataException("unknown mining reader file version");
            var f = new MiningReaderFile { Version = version, Design = Text(r), Info = Text(r), InScale = r.ReadDouble(), ZeroPoint = Size(r) };
            if (!(f.InScale > 0) || !double.IsFinite(f.InScale) || f.ZeroPoint > 255)
                throw new InvalidDataException("mining reader input out of range");
            if (Text(r) != ChannelList)
                throw new InvalidDataException("the mining reader's channels or tokens are not the ones IRIS reads");
            double[] rule;
            if (version == 1)
            {
                if (Text(r) != TokenList)
                    throw new InvalidDataException("the mining reader's channels or tokens are not the ones IRIS reads");
                rule =
                [
                    NumberCrop.DigitShare, NumberCrop.DropShare, NumberCrop.MarginDigits, NumberCrop.PositionStep, NumberCrop.AimDigitPx, NumberCrop.MaxFactor,
                    NumberCrop.StraightenDegrees,
                ];
            }
            else
            {
                f.Characters = Text(r);
                if (f.Characters.Length is < 1 or > 255 || f.Characters.Distinct().Count() != f.Characters.Length)
                    throw new InvalidDataException("the assay reader's characters are out of range");
                rule =
                [
                    Assay.AssayFrame.CropMarginAcross, Assay.AssayFrame.CropMarginDown, Assay.AssayFrame.CropAimPx, Assay.AssayFrame.CropLeastFactor,
                    Assay.AssayFrame.CropMostFactor, NumberCrop.PositionStep,
                ];
            }

            foreach (var value in rule)
            {
                if (r.ReadDouble() != value)
                    throw new InvalidDataException(version == 2 ? "the scan panel reader was trained on another crop rule" : "the mining reader was trained on another crop rule");
            }

            var n = Size(r);
            if (n < 4 || n > MaxLayers)
                throw new InvalidDataException("mining reader layers out of range");
            f.Attention = -1;
            for (var k = 0; k < n; k++)
            {
                var name = Text(r);
                int o = Size(r), i = Size(r), kh = Size(r), kw = Size(r), py = Size(r), px = Size(r), dil = Size(r);
                uint relu = r.ReadUInt32(), res = r.ReadUInt32();
                int ph = Size(r), pw = Size(r);
                if (o < 1 || i < 1 || kh < 1 || kw < 1 || kh % 2 != 1 || kw % 2 != 1 || dil < 1 || relu > 1 || res > 1 || py != kh / 2 || px != kw / 2 * dil
                    || !((ph == 1 && pw == 1) || (ph == 2 && pw is 1 or 2)))
                    throw new InvalidDataException("mining reader layer out of range");
                var w = Floats(r, checked(o * i * kh * kw));
                var b = Floats(r, o);
                if (name == AttentionName)
                {
                    if (f.Attention >= 0)
                        throw new InvalidDataException("the mining reader has two attention layers");
                    f.Attention = k;
                }

                f.Layers.Add(new Layer(name, o, i, kh, kw, py, px, dil, relu == 1, res == 1, ph, pw, w, b));
            }

            if (r.BaseStream.Position != bytes.Length)
                throw new InvalidDataException("extra bytes after the mining reader's layers");
            Check(f);
            return f;
        }
        catch (Exception ex) when (ex is EndOfStreamException or OverflowException)
        {
            throw new InvalidDataException("the mining reader file is cut short or damaged", ex);
        }
    }

    private static void Check(MiningReaderFile f)
    {
        var count = f.Layers.Count;
        if (f.Attention < 1 || f.Attention > count - 3)
            throw new InvalidDataException("the mining reader's attention layer is missing or misplaced");
        var channels = ChannelList.Split(',').Length;
        for (var k = 0; k < count; k++)
        {
            var l = f.Layers[k];
            var attention = k == f.Attention;
            var last = k == count - 1;
            var fits = l.I == channels
                && (!l.Residual || (l.O == l.I && l.PoolH == 1 && l.PoolW == 1 && k > 0))
                && (k < f.Attention ? l.DilX == 1 && l.Relu
                    : attention ? l.O == 1 && l.Kh == 1 && l.Kw == 1 && !l.Relu && !l.Residual && l.PoolH == 1 && l.PoolW == 1
                    : l.Kh == 1 && l.PoolH == 1 && l.PoolW == 1 && (last ? !l.Relu && !l.Residual && l.O == f.ClassCount : l.Relu));
            if (!fits || l.W.Any(v => !float.IsFinite(v)) || l.B.Any(v => !float.IsFinite(v)))
                throw new InvalidDataException("the mining reader's layer " + l.Name + " does not fit");
            if (!attention)
                channels = l.O;
        }
    }

    private static int Size(BinaryReader r)
    {
        var v = r.ReadUInt32();
        if (v > MaxSize)
            throw new InvalidDataException("mining reader file value out of range");
        return (int)v;
    }

    private static string Text(BinaryReader r)
    {
        var n = r.ReadUInt32();
        if (n > MaxTextBytes)
            throw new InvalidDataException("mining reader file text out of range");
        var b = r.ReadBytes((int)n);
        if (b.Length != n)
            throw new EndOfStreamException();
        return Encoding.UTF8.GetString(b);
    }

    private static float[] Floats(BinaryReader r, int count)
    {
        if (4L * count > r.BaseStream.Length - r.BaseStream.Position)
            throw new EndOfStreamException();
        var b = r.ReadBytes(4 * count);
        var v = new float[count];
        Buffer.BlockCopy(b, 0, v, 0, b.Length);
        return v;
    }
}
