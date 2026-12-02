using System.Runtime.Intrinsics.X86;

namespace Iris.Core.Detection;

public sealed class FinderQuant
{
    public const int ActMax = Quant8.ActMax;

    public const int WeightMax = Quant8.WeightMax;

    public const int FirstWeightMax = Quant8.FirstWeightMax;

    private readonly List<Quant8.Layer> _layers = new();
    private readonly Quant8.Buf[] _bufs;
    private readonly PixelTensor _head;
    private readonly bool _vector;

    public FinderQuant(FinderFile file, int paddedHeight, int paddedWidth, IReadOnlyList<double> clips, bool vector)
    {
        if (vector && !Avx2.IsSupported)
            throw new PlatformNotSupportedException("the 8-bit finder's vector kernels need AVX2");
        _vector = vector;
        var count = file.Layers.Count;
        if (count < 2 || clips.Count != count - 1 || clips.Any(c => !(c >= QuantCalibration.MinClip) || !double.IsFinite(c))
            || file.Layers.Any(l => l.W.Any(v => !float.IsFinite(v)) || l.B.Any(v => !float.IsFinite(v))))
            throw new ArgumentException("the calibration does not match the finder's layers");
        if (file.Channels.Length != 3 || file.Channels[0] != "B" || file.Channels[1] != "G" || file.Channels[2] != "R")
            throw new ArgumentException("the 8-bit finder reads the channels B, G, R only");
        var zeroPoint = -file.InOffset / file.InScale;
        if (Math.Abs(zeroPoint - Math.Round(zeroPoint)) > 1e-9 || zeroPoint < 0 || zeroPoint > 255)
            throw new ArgumentException("the finder's input offset is not a whole byte");

        var all = new List<Quant8.Layer>();
        int h = paddedHeight, w = paddedWidth;
        foreach (var l in file.Layers)
        {
            var q = new Quant8.Layer
            {
                O = l.O, Op = (l.O + 7) / 8 * 8, I = l.I, Ip = (l.I + 3) / 4 * 4, Kh = l.Kh, Kw = l.Kw, Sy = l.StrideY, Sx = l.StrideX, Py = l.PadY, Px = l.PadX,
                Dy = l.DilY, Dx = l.DilX, Relu = l.Relu, Residual = l.Residual,
            };
            q.Ho = (h + 2 * q.Py - q.Dy * (q.Kh - 1) - 1) / q.Sy + 1;
            q.Wo = (w + 2 * q.Px - q.Dx * (q.Kw - 1) - 1) / q.Sx + 1;
            q.WoR = (q.Wo + 7) / 8 * 8;
            if (q.Ho < 1 || q.Wo < 1)
                throw new ArgumentException("the picture is too small for the finder's layers");
            all.Add(q);
            h = q.Ho;
            w = q.Wo;
        }

        _bufs = new Quant8.Buf[count];
        for (var i = 0; i < count; i++)
        {
            var q = all[i];
            int ih = i == 0 ? paddedHeight : all[i - 1].Ho, iw = i == 0 ? paddedWidth : all[i - 1].Wo;
            var b = new Quant8.Buf
            {
                H = ih, W = iw, C = q.Ip, Py = q.Py, Px = q.Px, Hb = ih + 2 * q.Py + 1,
                Wb = iw + 2 * q.Px + 8 * q.Sx + q.Dx * q.Kw,
                Zp = i == 0 ? (int)Math.Round(zeroPoint) : 0,
                Scale = i == 0 ? (float)file.InScale : (float)(clips[i - 1] / ActMax),
            };
            b.A = new byte[b.Hb * b.Wb * b.C + 64];
            if (b.Zp != 0)
                Array.Fill(b.A, (byte)b.Zp);
            _bufs[i] = b;
        }

        for (var i = 0; i < count; i++)
        {
            Quant8.Quantise(file.Layers[i].W, file.Layers[i].B, all[i], _bufs[i], i == 0 ? FirstWeightMax : WeightMax, i == 0 ? 255 : ActMax);
            all[i].Acc = new int[all[i].WoR * all[i].Op + 64];
            _layers.Add(all[i]);
        }

        var last = all[^1];
        _head = new PixelTensor(last.O, last.Ho, last.Wo, last.Wo);
        InputStride = _bufs[0].RowStride;
    }

    public const int InputChannels = 4;

    public byte[] Input => _bufs[0].A;

    public int InputStride { get; }

    public int InputOffset(int y) => _bufs[0].Off(y, 0);

    public PixelTensor Run()
    {
        for (var i = 0; i < _layers.Count; i++)
        {
            var q = _layers[i];
            var inb = _bufs[i];
            var last = i == _layers.Count - 1;
            for (var y = 0; y < q.Ho; y++)
            {
                if (_vector)
                    Quant8.RowVector(q, inb, y);
                else
                    Quant8.RowScalar(q, inb, y);
                if (last)
                    HeadEpilogue(q, inb, y);
                else if (_vector)
                    Quant8.EpilogueVector(q, inb, _bufs[i + 1], y);
                else
                    Quant8.EpilogueScalar(q, inb, _bufs[i + 1], y);
            }
        }

        return _head;
    }

    private void HeadEpilogue(Quant8.Layer q, Quant8.Buf inb, int y)
    {
        var d = _head.D;
        for (var o = 0; o < q.O; o++)
        {
            float m = q.M[o], cb = q.Cb[o];
            var row = _head.Idx(o, y, 0);
            for (var x = 0; x < q.Wo; x++)
            {
                var v = q.Acc[x * q.Op + o] * m + cb;
                if (q.Relu)
                    v = MathF.Max(v, 0f);
                if (q.Residual)
                    v += inb.A[inb.Off(y, x) + o] * inb.Scale;
                d[row + x] = v;
            }
        }
    }
}
