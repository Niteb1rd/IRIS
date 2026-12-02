using System.Runtime.Intrinsics.X86;

namespace Iris.Core.Detection;

public sealed class ReaderQuant
{
    private readonly Quant8.Layer[] _layers;
    private readonly (int H, int W)[] _pools;
    private readonly Quant8.Buf[] _bufs;
    private readonly Quant8.Buf?[] _pre;
    private readonly int[] _widths;
    private readonly int _scale;
    private readonly int _baseRows;
    private readonly bool _vector;
    private PixelTensor _head = new(1, 1, 1, 1);
    private byte[] _rowMax = Array.Empty<byte>();
    private int _capacity;

    public ReaderQuant(PixelReaderFile file, IReadOnlyList<double> clips, bool vector)
    {
        if (vector && !Avx2.IsSupported)
            throw new PlatformNotSupportedException("the 8-bit reader's vector kernels need AVX2");
        if (!file.Raw)
            throw new ArgumentException("the 8-bit reader reads raw-input files only");
        var count = file.Layers.Count;
        if (count < 2 || clips.Count != count - 1 || clips.Any(c => !(c >= QuantCalibration.MinClip) || !double.IsFinite(c))
            || file.Layers.Any(l => l.W.Any(v => !float.IsFinite(v)) || l.B.Any(v => !float.IsFinite(v))))
            throw new ArgumentException("the calibration does not match the reader's layers");
        for (var i = 0; i < count; i++)
        {
            var l = file.Layers[i];
            var last = i == count - 1;
            if (last ? l.Relu || l.Residual || l.PoolH != 1 || l.PoolW != 1 : !l.Relu || (i == 0 && l.Residual))
                throw new ArgumentException("the reader's layer " + l.Name + " does not fit 7-bit unsigned activations");
        }

        _vector = vector;
        _scale = file.Scale;
        _baseRows = file.BaseHeight;
        _layers = new Quant8.Layer[count];
        _pools = new (int, int)[count];
        _bufs = new Quant8.Buf[count];
        _pre = new Quant8.Buf?[count];
        _widths = new int[count + 1];
        var rows = file.Height;
        for (var i = 0; i < count; i++)
        {
            var l = file.Layers[i];
            var q = new Quant8.Layer
            {
                O = l.O, Op = (l.O + 7) / 8 * 8, I = l.I, Ip = (l.I + 3) / 4 * 4, Kh = l.Kh, Kw = l.Kw, Sy = 1, Sx = 1, Py = l.PadY, Px = l.PadX, Dy = 1, Dx = 1,
                Relu = l.Relu, Residual = l.Residual,
            };
            q.Ho = rows + 2 * q.Py - q.Kh + 1;
            _layers[i] = q;
            _pools[i] = (l.PoolH, l.PoolW);
            _bufs[i] = new Quant8.Buf
            {
                H = rows, C = q.Ip, Py = q.Py, Px = q.Px, Hb = rows + 2 * q.Py + 1, Zp = i == 0 ? file.ZeroPoint : 0,
                Scale = i == 0 ? (float)file.InScale : (float)(clips[i - 1] / Quant8.ActMax),
            };
            rows = q.Ho / l.PoolH;
        }

        for (var i = 0; i < count; i++)
            Quant8.Quantise(file.Layers[i].W, file.Layers[i].B, _layers[i], _bufs[i], i == 0 ? Quant8.FirstWeightMax : Quant8.WeightMax, i == 0 ? 255 : Quant8.ActMax);
    }

    public const int BaseChannels = 3;

    public PixelTensor? Run(byte[] baseBytes, int baseWidth)
    {
        if (baseWidth < 1 || baseBytes.Length < (long)_baseRows * baseWidth * BaseChannels)
            throw new ArgumentException("the base input is smaller than its rows and width");
        var count = _layers.Length;
        var widths = _widths;
        widths[0] = baseWidth * _scale;
        for (var i = 0; i < count; i++)
        {
            var wo = widths[i] + 2 * _layers[i].Px - _layers[i].Kw + 1;
            if (wo < _pools[i].W)
                return null;
            widths[i + 1] = wo / _pools[i].W;
        }

        if (baseWidth > _capacity)
            Grow((baseWidth + 63) / 64 * 64);

        Fill(baseBytes, baseWidth, widths[0]);
        for (var i = 0; i < count; i++)
        {
            var q = _layers[i];
            var inb = _bufs[i];
            q.Wo = widths[i] + 2 * q.Px - q.Kw + 1;
            q.WoR = (q.Wo + 7) / 8 * 8;
            var last = i == count - 1;
            var outb = last ? null : _pre[i] ?? _bufs[i + 1];
            if (outb is not null)
            {
                outb.W = q.Wo;
                if (!ReferenceEquals(outb, _pre[i]))
                    ClearRightHalo(outb, widths[i + 1]);
            }

            for (var y = 0; y < q.Ho; y++)
            {
                if (_vector)
                    Quant8.RowVector(q, inb, y);
                else
                    Quant8.RowScalar(q, inb, y);
                if (last)
                    Head(q, y);
                else if (_vector)
                    Quant8.EpilogueVector(q, inb, outb!, y);
                else
                    Quant8.EpilogueScalar(q, inb, outb!, y);
            }

            if (_pre[i] is { } pre)
            {
                var next = _bufs[i + 1];
                ClearRightHalo(next, widths[i + 1]);
                Pool(pre, next, _pools[i], q.Ho, widths[i + 1]);
            }
        }

        return _head;
    }

    private void Grow(int capacity)
    {
        var count = _layers.Length;
        var width = capacity * _scale;
        var rowMax = 0;
        for (var i = 0; i < count; i++)
        {
            var q = _layers[i];
            var b = _bufs[i];
            b.W = width;
            b.Wb = width + 2 * q.Px + 8 + q.Kw;
            b.A = new byte[b.Hb * b.Wb * b.C + 64];
            if (b.Zp != 0)
                Array.Fill(b.A, (byte)b.Zp);
            var wo = width + 2 * q.Px - q.Kw + 1;
            q.Acc = new int[((wo + 7) / 8 * 8) * q.Op + 64];
            if (i + 1 < count && _pools[i] != (1, 1))
            {
                var next = _bufs[i + 1];
                var pre = new Quant8.Buf { H = q.Ho, W = wo, C = next.C, Hb = q.Ho, Wb = wo, Scale = next.Scale };
                pre.A = new byte[q.Ho * wo * next.C + 64];
                _pre[i] = pre;
                rowMax = Math.Max(rowMax, wo * next.C);
            }

            width = wo / _pools[i].W;
        }

        var lastLayer = _layers[^1];
        _head = new PixelTensor(lastLayer.O, 1, width, width);
        _rowMax = new byte[rowMax + 64];
        _capacity = capacity;
    }

    private void Fill(byte[] baseBytes, int baseWidth, int width)
    {
        var b = _bufs[0];
        b.W = width;
        var zp = (byte)b.Zp;
        var k = _scale;
        for (var y = 0; y < b.H; y++)
        {
            var src = (y / k) * baseWidth * BaseChannels;
            var dst = b.Off(y, 0);
            for (var x = 0; x < width; x++, dst += b.C)
            {
                var p = src + (x / k) * BaseChannels;
                b.A[dst] = baseBytes[p];
                b.A[dst + 1] = baseBytes[p + 1];
                b.A[dst + 2] = baseBytes[p + 2];
                b.A[dst + 3] = zp;
            }
        }

        ClearRightHalo(b, width);
    }

    private static void ClearRightHalo(Quant8.Buf b, int width)
    {
        b.W = width;
        if (b.Px == 0)
            return;
        for (var y = 0; y < b.H; y++)
            Array.Fill(b.A, (byte)b.Zp, b.Off(y, width), b.Px * b.C);
    }

    private void Pool(Quant8.Buf pre, Quant8.Buf next, (int H, int W) pool, int rows, int outWidth)
    {
        var c = pre.C;
        var span = pre.W * c;
        for (var y = 0; y + pool.H <= rows; y += pool.H)
        {
            var dst = next.Off(y / pool.H, 0);
            if (pool.W == 1)
            {
                Quant8.MaxBytes(pre.A, pre.Off(y, 0), pre.A, pre.Off(y + 1, 0), next.A, dst, outWidth * c);
                continue;
            }

            Quant8.MaxBytes(pre.A, pre.Off(y, 0), pre.A, pre.Off(y + 1, 0), _rowMax, 0, span);
            for (var x = 0; x < outWidth; x++)
                Quant8.MaxBytes(_rowMax, 2 * x * c, _rowMax, (2 * x + 1) * c, next.A, dst + x * c, c);
        }
    }

    private void Head(Quant8.Layer q, int y)
    {
        var d = _head.D;
        _head.W = q.Wo;
        for (var o = 0; o < q.O; o++)
        {
            float m = q.M[o], cb = q.Cb[o];
            var row = _head.Idx(o, y, 0);
            for (var x = 0; x < q.Wo; x++)
                d[row + x] = q.Acc[x * q.Op + o] * m + cb;
        }
    }
}
