using System.Runtime.Intrinsics.X86;
using Iris.Core.Detection;

namespace Iris.Core.Mining;

public sealed class MiningReaderQuant
{
    private readonly Quant8.Layer[] _layers;
    private readonly (int H, int W)[] _pools;
    private readonly Quant8.Buf[] _bufs;
    private readonly Quant8.Buf?[] _pre;
    private readonly int[] _rows, _widths;
    private readonly int[] _firstShift;
    private readonly int _attention;
    private readonly bool _vector;
    private PixelTensor _head = new(1, 1, 1, 1);
    private byte[] _rowMax = Array.Empty<byte>();
    private float[] _scores = Array.Empty<float>();
    private float[] _weights = Array.Empty<float>();
    private float[] _sum = Array.Empty<float>();
    private byte[] _acrossByte = Array.Empty<byte>();
    private int _capacityRows, _capacityWidth;

    public MiningReaderQuant(MiningReaderFile file, IReadOnlyList<double> clips, bool vector)
    {
        if (vector && !Avx2.IsSupported)
            throw new PlatformNotSupportedException("the 8-bit mining reader's vector kernels need AVX2");
        var count = file.Layers.Count;
        if (clips.Count != count - 1 || clips.Any(c => !(c >= QuantCalibration.MinClip) || !double.IsFinite(c)))
            throw new ArgumentException("the calibration does not match the mining reader's layers");
        _vector = vector;
        _attention = file.Attention;
        _layers = new Quant8.Layer[count];
        _pools = new (int, int)[count];
        _bufs = new Quant8.Buf[count];
        _pre = new Quant8.Buf?[count];
        _rows = new int[count + 1];
        _widths = new int[count + 1];
        for (var i = 0; i < count; i++)
        {
            var l = file.Layers[i];
            _layers[i] = new Quant8.Layer
            {
                O = l.O, Op = (l.O + 7) / 8 * 8, I = l.I, Ip = (l.I + 3) / 4 * 4, Kh = l.Kh, Kw = l.Kw, Sy = 1, Sx = 1, Py = l.PadY, Px = l.PadX, Dy = 1, Dx = l.DilX,
                Relu = l.Relu, Residual = l.Residual,
            };
            _pools[i] = (l.PoolH, l.PoolW);
            _bufs[i] = new Quant8.Buf
            {
                C = _layers[i].Ip, Py = l.PadY, Px = l.PadX, Zp = i == 0 ? file.ZeroPoint : 0,
                Scale = i == 0 ? (float)file.InScale : (float)(clips[i - 1] / Quant8.ActMax),
            };
        }

        for (var i = 0; i < count; i++)
            Quant8.Quantise(file.Layers[i].W, file.Layers[i].B, _layers[i], _bufs[i], i == 0 ? Quant8.FirstWeightMax : Quant8.WeightMax, i == 0 ? 255 : Quant8.ActMax);

        var first = _layers[0];
        var taps = first.I * first.Kh * first.Kw;
        _firstShift = new int[first.O];
        for (var o = 0; o < first.O; o++)
        {
            var sum = 0;
            for (var k = 0; k < taps; k++)
                sum += first.Wq[o * taps + k];
            _firstShift[o] = file.ZeroPoint * sum;
            first.Cb[o] = file.Layers[0].B[o];
        }
    }

    public const int InputChannels = 8;

    public PixelTensor? Run(byte[] pixels, int channels, int width, int height, double startX, double lineY, double digitHeight)
    {
        if (channels < 3 || width < 1 || height < 1 || pixels.Length < (long)width * height * channels || !(digitHeight > 0.0))
            throw new ArgumentException("the crop is smaller than its rows and width");
        var count = _layers.Length;
        _rows[0] = height;
        _widths[0] = width;
        for (var i = 0; i < count; i++)
        {
            var q = _layers[i];
            int ho = _rows[i] + 2 * q.Py - q.Kh + 1, wo = _widths[i] + 2 * q.Px - q.Dx * (q.Kw - 1);
            if (ho < _pools[i].H || wo < _pools[i].W)
                return null;
            _rows[i + 1] = i == _attention ? 1 : ho / _pools[i].H;
            _widths[i + 1] = wo / _pools[i].W;
        }

        if (height > _capacityRows || width > _capacityWidth)
            Grow(Math.Max(_capacityRows, (height + 15) / 16 * 16), Math.Max(_capacityWidth, (width + 63) / 64 * 64));

        Fill(pixels, channels, width, height, startX, lineY, digitHeight);
        for (var i = 0; i < count; i++)
        {
            var q = _layers[i];
            var inb = _bufs[i];
            q.Ho = _rows[i] + 2 * q.Py - q.Kh + 1;
            q.Wo = _widths[i] + 2 * q.Px - q.Dx * (q.Kw - 1);
            q.WoR = (q.Wo + 7) / 8 * 8;
            if (i == _attention)
            {
                for (var y = 0; y < q.Ho; y++)
                {
                    Row(q, inb, y);
                    for (var x = 0; x < q.Wo; x++)
                        _scores[y * q.Wo + x] = q.Acc[x * q.Op] * q.M[0] + q.Cb[0];
                }

                Collapse(inb, _bufs[i + 1], q.I, q.Ho, q.Wo);
                continue;
            }

            var last = i == count - 1;
            var outb = last ? null : _pre[i] ?? _bufs[i + 1];
            if (outb is not null)
            {
                outb.W = q.Wo;
                if (!ReferenceEquals(outb, _pre[i]))
                    ClearHalo(outb, _rows[i + 1], _widths[i + 1]);
            }

            for (var y = 0; y < q.Ho; y++)
            {
                Row(q, inb, y);
                if (i == 0)
                {
                    for (var x = 0; x < q.Wo; x++)
                        for (var o = 0; o < q.O; o++)
                            q.Acc[x * q.Op + o] -= _firstShift[o];
                }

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
                ClearHalo(next, _rows[i + 1], _widths[i + 1]);
                Pool(pre, next, _pools[i], _rows[i + 1], _widths[i + 1]);
            }
        }

        return _head;
    }

    private void Row(Quant8.Layer q, Quant8.Buf b, int y)
    {
        if (_vector)
            Quant8.RowVector(q, b, y);
        else
            Quant8.RowScalar(q, b, y);
    }

    private void Grow(int rows, int width)
    {
        _capacityRows = rows;
        _capacityWidth = width;
        var count = _layers.Length;
        int rowMax = 0, cells = 0, channels = 0;
        for (var i = 0; i < count; i++)
        {
            var q = _layers[i];
            var b = _bufs[i];
            b.H = rows;
            b.W = width;
            b.Hb = rows + 2 * q.Py + 1;
            b.Wb = width + 2 * q.Px + 8 + q.Dx * q.Kw;
            b.A = new byte[b.Hb * b.Wb * b.C + 64];
            if (b.Zp != 0)
                Array.Fill(b.A, (byte)b.Zp);
            int ho = rows + 2 * q.Py - q.Kh + 1, wo = width + 2 * q.Px - q.Dx * (q.Kw - 1);
            q.Acc = new int[(wo + 7) / 8 * 8 * q.Op + 64];
            _pre[i] = null;
            if (i == _attention)
            {
                cells = ho * wo;
                channels = q.I;
                rows = 1;
                width = wo;
                continue;
            }

            if (i + 1 < count && _pools[i] != (1, 1))
            {
                var next = _bufs[i + 1];
                var pre = new Quant8.Buf { H = ho, W = wo, C = next.C, Hb = ho, Wb = wo, Scale = next.Scale };
                pre.A = new byte[ho * wo * next.C + 64];
                _pre[i] = pre;
                rowMax = Math.Max(rowMax, wo * next.C);
            }

            rows = ho / _pools[i].H;
            width = wo / _pools[i].W;
        }

        _head = new PixelTensor(_layers[^1].O, 1, width, width);
        _rowMax = new byte[rowMax + 64];
        _scores = new float[cells];
        _weights = new float[_capacityRows];
        _sum = new float[channels];
        _acrossByte = new byte[_capacityWidth];
    }

    private void Fill(byte[] pixels, int channels, int width, int height, double startX, double lineY, double digitHeight)
    {
        var b = _bufs[0];
        var zp = (byte)b.Zp;
        for (var x = 0; x < width; x++)
            _acrossByte[x] = NumberCrop.PositionByte(x, startX, digitHeight);
        for (var y = 0; y < height; y++)
        {
            var down = NumberCrop.PositionByte(y, lineY, digitHeight);
            var src = y * width * channels;
            var dst = b.Off(y, 0);
            for (var x = 0; x < width; x++, src += channels, dst += InputChannels)
            {
                b.A[dst] = pixels[src];
                b.A[dst + 1] = pixels[src + 1];
                b.A[dst + 2] = pixels[src + 2];
                b.A[dst + 3] = down;
                b.A[dst + 4] = _acrossByte[x];
                b.A[dst + 5] = zp;
                b.A[dst + 6] = zp;
                b.A[dst + 7] = zp;
            }
        }

        ClearHalo(b, height, width);
    }

    private static void ClearHalo(Quant8.Buf b, int rows, int width)
    {
        b.H = rows;
        b.W = width;
        if (b.Px > 0)
        {
            for (var y = 0; y < rows; y++)
                Array.Fill(b.A, (byte)b.Zp, b.Off(y, width), b.Px * b.C);
        }

        for (var y = rows; y < rows + b.Py; y++)
            Array.Fill(b.A, (byte)b.Zp, b.Off(y, -b.Px), (width + 2 * b.Px) * b.C);
    }

    private void Pool(Quant8.Buf pre, Quant8.Buf next, (int H, int W) pool, int outRows, int outWidth)
    {
        var c = pre.C;
        var span = pre.W * c;
        for (var y = 0; y < outRows; y++)
        {
            var dst = next.Off(y, 0);
            if (pool.W == 1)
            {
                Quant8.MaxBytes(pre.A, pre.Off(2 * y, 0), pre.A, pre.Off(2 * y + 1, 0), next.A, dst, outWidth * c);
                continue;
            }

            Quant8.MaxBytes(pre.A, pre.Off(2 * y, 0), pre.A, pre.Off(2 * y + 1, 0), _rowMax, 0, span);
            for (var x = 0; x < outWidth; x++)
                Quant8.MaxBytes(_rowMax, 2 * x * c, _rowMax, (2 * x + 1) * c, next.A, dst + x * c, c);
        }
    }

    private void Collapse(Quant8.Buf inb, Quant8.Buf outb, int channels, int rows, int width)
    {
        ClearHalo(outb, 1, width);
        var scale = inb.Scale;
        var inverse = 1f / outb.Scale;
        for (var x = 0; x < width; x++)
        {
            var most = float.NegativeInfinity;
            for (var y = 0; y < rows; y++)
                most = MathF.Max(most, _scores[y * width + x]);
            var total = 0f;
            for (var y = 0; y < rows; y++)
            {
                var e = MathF.Exp(_scores[y * width + x] - most);
                _weights[y] = e;
                total += e;
            }

            Array.Clear(_sum, 0, channels);
            for (var y = 0; y < rows; y++)
            {
                var weight = _weights[y] / total;
                var at = inb.Off(y, x);
                for (var c = 0; c < channels; c++)
                    _sum[c] += inb.A[at + c] * scale * weight;
            }

            var to = outb.Off(0, x);
            for (var c = 0; c < channels; c++)
                outb.A[to + c] = (byte)Math.Clamp((int)MathF.Round(_sum[c] * inverse), 0, Quant8.ActMax);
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
