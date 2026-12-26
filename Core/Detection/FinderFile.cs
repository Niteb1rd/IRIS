using System.Text;

namespace Iris.Core.Detection;

public sealed class FinderFile
{
    public sealed record Layer(string Name, int O, int I, int Kh, int Kw, int PadY, int PadX, bool Relu, bool Residual,
        int PoolH, int PoolW, int StrideY, int StrideX, int DilY, int DilX, float[] W, float[] B);

    private const int MaxLayers = 64, MaxSize = 4096;
    private const uint MaxTextBytes = 65536;
    public static ReadOnlySpan<byte> Magic => "IRISFD01"u8;

    public string Design = "", Info = "", ChannelOrder = "", Heads = "";
    public int Version = 1;
    public string[] Channels = { "B", "G", "R" };
    public double SgThreshold = 0.5;
    public double EndWinX = double.NaN, EndWinY = double.NaN, EndTau = double.NaN, EndMid = double.NaN;

    public static readonly string[] EdgeHeads = { "r1l", "r1r", "r1c", "r2l", "r2r", "r2c", "r3l", "r3r", "r3c", "endl", "endr", "endl_dx", "endr_dx", "end_cap" };

    public static readonly string[] KnownChannels = { "B", "G", "R", "max", "maxmin" };

    public static readonly string[] SignalHeads =
    {
        "heat_pin", "heat_em", "heat_ir", "heat_cs", "log_w", "log_h", "dx", "dy", "has_num", "n_start", "n_end", "n_cap", "theta", "end_dx", "end_dy",
        "heat_end", "end_ox", "end_oy",
    };

    public static readonly string[] AssayFinderHeads = { "heat", "dx", "dy", "log_l" };

    public static readonly string[] AssayPointHeads =
    {
        "heat0", "heat1", "heat2", "heat3", "heat4", "heat5", "heat6", "heat7",
        "dx0", "dy0", "dx1", "dy1", "dx2", "dy2", "dx3", "dy3", "dx4", "dy4", "dx5", "dy5", "dx6", "dy6", "dx7", "dy7",
    };

    public static readonly string[] AssayFieldHeads =
    {
        "heat_heading", "heat_rock", "heat_label", "heat_value", "heat_word", "heat_percent", "heat_material", "heat_quality", "log_w", "log_h", "dx", "dy",
    };

    public int Head(string name) => Array.IndexOf(Heads.Split(','), name);
    public double LineAt1440, WorkScale, InScale, InOffset, Tau, MergeDyLines, MergeOverlap, SgAspect;
    public double RowsRow0, RowsPitch, RowsHalf, RowsAbove, RowsBelow, RowsKernel, RowsInk, RowsShare;
    public int Resize, PadMultiple, PadMode, Stride, PeakKernel, RowsMax;

    public int StrideX;
    public List<(string Name, double Tau)> Points = new();
    public List<Layer> Layers = new();

    public static FinderFile LoadFile(string path) => Load(File.ReadAllBytes(path));

    public static FinderFile Load(byte[] bytes)
    {
        using var r = new BinaryReader(new MemoryStream(bytes, writable: false), Encoding.UTF8);
        try
        {
            if (!r.ReadBytes(8).AsSpan().SequenceEqual(Magic)) throw new InvalidDataException("not a finder file");
            uint ver = r.ReadUInt32();
            if (ver is < 1 or > 4) throw new InvalidDataException("unknown finder file version");
            var f = new FinderFile { Version = (int)ver, Design = Text(r), Info = Text(r) };
            f.LineAt1440 = r.ReadDouble(); f.WorkScale = r.ReadDouble();
            f.Resize = Size(r);
            f.ChannelOrder = Text(r);
            f.InScale = r.ReadDouble(); f.InOffset = r.ReadDouble();
            f.PadMultiple = Size(r); f.PadMode = Size(r);
            f.Stride = f.StrideX = Size(r);
            f.Heads = Text(r);
            f.Tau = r.ReadDouble();
            int np = Size(r);
            for (int i = 0; i < np; i++) f.Points.Add((Text(r), r.ReadDouble()));
            f.PeakKernel = Size(r);
            f.MergeDyLines = r.ReadDouble(); f.MergeOverlap = r.ReadDouble(); f.SgAspect = r.ReadDouble();
            f.RowsRow0 = r.ReadDouble(); f.RowsPitch = r.ReadDouble(); f.RowsHalf = r.ReadDouble(); f.RowsAbove = r.ReadDouble();
            f.RowsBelow = r.ReadDouble(); f.RowsKernel = r.ReadDouble(); f.RowsInk = r.ReadDouble(); f.RowsShare = r.ReadDouble();
            f.RowsMax = Size(r);
            if (ver >= 2)
            {
                f.Channels = Text(r).Split(',');
                f.SgThreshold = r.ReadDouble();
                if (f.Channels.Length < 1 || f.Channels.Any(c => !KnownChannels.Contains(c)) || !(f.SgThreshold > 0 && f.SgThreshold < 1))
                    throw new InvalidDataException("finder file channels out of range");
            }
            if (ver == 3)
            {
                f.EndWinX = r.ReadDouble(); f.EndWinY = r.ReadDouble(); f.EndTau = r.ReadDouble(); f.EndMid = r.ReadDouble();
                if (!(f.EndWinX > 0 && f.EndWinX <= 16) || !(f.EndWinY > 0 && f.EndWinY <= 16) || !(f.EndTau > 0 && f.EndTau < 1) || !(f.EndMid >= 0 && f.EndMid <= 4))
                    throw new InvalidDataException("finder file second step out of range");
            }
            if (ver == 4)
            {
                f.StrideX = Size(r);
                if (f.StrideX < 1 || f.PadMultiple != f.Stride || f.WorkScale != 1.0)
                    throw new InvalidDataException("finder file version 4 header out of range");
            }
            int n = Size(r);
            if (n < 1 || n > MaxLayers || f.Resize != 1 || f.ChannelOrder != "BGR" || f.PadMultiple < 1 || f.PadMode != 1
                || f.Stride < 1 || f.PeakKernel % 2 != 1 || !(f.LineAt1440 > 0) || !(f.WorkScale > 0) || f.RowsMax > 3)
                throw new InvalidDataException("finder file header out of range");
            for (int k = 0; k < n; k++)
            {
                var name = Text(r);
                uint kind = r.ReadUInt32();
                int o = Size(r), i = Size(r), kh = Size(r), kw = Size(r), py = Size(r), px = Size(r);
                uint relu = r.ReadUInt32(), res = r.ReadUInt32();
                int ph = Size(r), pw = Size(r), sy = Size(r), sx = Size(r), dy = Size(r), dx = Size(r);
                if (kind != 2 || o < 1 || i < 1 || kh < 1 || kw < 1 || ph != 1 || pw != 1 || sy < 1 || sx < 1 || dy < 1 || dx < 1)
                    throw new InvalidDataException("finder layer out of range");
                var w = Floats(r, checked(o * i * kh * kw));
                var b = Floats(r, o);
                f.Layers.Add(new Layer(name, o, i, kh, kw, py, px, relu == 1, res == 1, ph, pw, sy, sx, dy, dx, w, b));
            }
            if (r.BaseStream.Position != bytes.Length) throw new InvalidDataException("extra bytes after the finder's layers");
            if (f.Layers[^1].O != f.Heads.Split(',').Length) throw new InvalidDataException("the last layer does not match the heads");
            var hs = f.Heads.Split(',');
            if (ver == 4)
            {
                if (!hs.SequenceEqual(AssayFinderHeads) && !hs.SequenceEqual(AssayPointHeads) && !hs.SequenceEqual(AssayFieldHeads))
                    throw new InvalidDataException("finder version 4 heads out of range");
            }
            else if (!hs.SequenceEqual(SignalHeads)
                && (hs.Length < 5 || hs[0] != "heat" || hs[1] != "log_w" || hs[2] != "log_h" || hs[3] != "dx" || hs[4] != "dy"
                    || (f.Head("rows0") >= 0 && !(f.Head("rows1") == f.Head("rows0") + 1 && f.Head("rows2") == f.Head("rows0") + 2 && f.Head("rows3") == f.Head("rows0") + 3))))
                throw new InvalidDataException("finder heads out of range");
            if (ver == 3 && hs.SequenceEqual(SignalHeads))
                throw new InvalidDataException("finder heads out of range");
            if (ver == 3)
            {
                int d = f.Head("dright");
                if (f.Head("sg") < 0 || f.Head("rows0") < 0 || f.Head("ntop") < 0 || d < 0 || hs.Length != d + 1 + EdgeHeads.Length
                    || EdgeHeads.Where((e, i) => hs[d + 1 + i] != e).Any())
                    throw new InvalidDataException("finder version 3 heads out of range");
            }
            int ch = f.Channels.Length;
            foreach (var l in f.Layers)
            {
                if (l.I != ch || (l.Residual && (l.O != l.I || l.StrideY != 1 || l.StrideX != 1
                                                 || 2 * l.PadY != l.DilY * (l.Kh - 1) || 2 * l.PadX != l.DilX * (l.Kw - 1))))
                    throw new InvalidDataException("the finder's layer " + l.Name + " does not fit the layers before it");
                ch = l.O;
            }
            CheckStride(f);
            return f;
        }
        catch (Exception ex) when (ex is EndOfStreamException or OverflowException)
        {
            throw new InvalidDataException("the finder file is cut short or damaged", ex);
        }
    }

    public static void CheckStride(FinderFile f)
    {
        long sy = 1, sx = 1;
        foreach (var l in f.Layers)
        {
            sy *= l.StrideY;
            sx *= l.StrideX;
        }

        if (sy != f.Stride || sx != f.StrideX)
            throw new InvalidDataException("the finder header's stride does not match its layers");
    }

    private static int Size(BinaryReader r)
    {
        var v = r.ReadUInt32();
        if (v > MaxSize) throw new InvalidDataException("finder file value out of range");
        return (int)v;
    }

    private static string Text(BinaryReader r)
    {
        var n = r.ReadUInt32();
        if (n > MaxTextBytes) throw new InvalidDataException("finder file text out of range");
        var b = r.ReadBytes((int)n);
        if (b.Length != n) throw new EndOfStreamException();
        return Encoding.UTF8.GetString(b);
    }

    private static float[] Floats(BinaryReader r, int count)
    {
        if (4L * count > r.BaseStream.Length - r.BaseStream.Position) throw new EndOfStreamException();
        var b = r.ReadBytes(4 * count);
        var v = new float[count];
        Buffer.BlockCopy(b, 0, v, 0, b.Length);
        return v;
    }
}
