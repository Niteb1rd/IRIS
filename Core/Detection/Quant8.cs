using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Iris.Core.Detection;

internal static class Quant8
{
    public const int ActMax = 127;
    public const int WeightMax = 127;
    public const int FirstWeightMax = 64;

    internal sealed class Buf
    {
        public int H, W, C, Py, Px, Hb, Wb, Zp;
        public float Scale;
        public byte[] A = Array.Empty<byte>();
        public int RowStride => Wb * C;
        public int Off(int y, int x) => (y + Py) * RowStride + (x + Px) * C;
    }

    internal sealed class Layer
    {
        public int O, Op, I, Ip, Kh, Kw, Sy, Sx, Py, Px, Dy, Dx, Ho, Wo, WoR;
        public bool Relu, Residual;
        public sbyte[] Wq = Array.Empty<sbyte>();
        public sbyte[] W8 = Array.Empty<sbyte>();
        public float[] M = Array.Empty<float>(), Cb = Array.Empty<float>();
        public int[] Acc = Array.Empty<int>();
    }

    public static void Quantise(float[] w, float[] b, Layer q, Buf input, int weightMax, int inputMax)
    {
        int taps = q.Kh * q.Kw, per = q.I * taps;
        q.Wq = new sbyte[q.O * per];
        q.M = new float[q.Op];
        q.Cb = new float[q.Op];
        for (var o = 0; o < q.O; o++)
        {
            double max = 0;
            for (var k = 0; k < per; k++)
                max = Math.Max(max, Math.Abs(w[o * per + k]));
            var scale = max > 0 ? max / weightMax : 1.0;
            long sum = 0;
            for (var k = 0; k < per; k++)
            {
                var v = (int)Math.Clamp(Math.Round(w[o * per + k] / scale, MidpointRounding.ToEven), -weightMax, weightMax);
                q.Wq[o * per + k] = (sbyte)v;
                sum += v;
            }

            q.M[o] = (float)(input.Scale * scale);
            q.Cb[o] = (float)(b[o] - (double)input.Scale * scale * input.Zp * sum);
        }

        int groups = q.Ip / 4;
        q.W8 = new sbyte[taps * groups * q.Op * 4 + 64];
        for (var a = 0; a < q.Kh; a++)
        {
            for (var c = 0; c < q.Kw; c++)
            {
                for (var i = 0; i < q.I; i++)
                {
                    for (var o = 0; o < q.O; o++)
                        q.W8[(((a * q.Kw + c) * groups + i / 4) * q.Op + o) * 4 + (i & 3)] = q.Wq[((o * q.I + i) * q.Kh + a) * q.Kw + c];
                }
            }
        }

        for (var t = 0; t < taps * groups; t++)
        {
            for (var o = 0; o < q.O; o++)
            {
                for (var pair = 0; pair < 2; pair++)
                {
                    int w0 = q.W8[(t * q.Op + o) * 4 + 2 * pair], w1 = q.W8[(t * q.Op + o) * 4 + 2 * pair + 1];
                    int pos = inputMax * (Math.Max(w0, 0) + Math.Max(w1, 0)), neg = inputMax * (Math.Max(-w0, 0) + Math.Max(-w1, 0));
                    if (pos > short.MaxValue || neg > -short.MinValue)
                        throw new ArgumentException("the network's 8-bit weights could saturate");
                }
            }
        }
    }

    public static void RowScalar(Layer q, Buf b, int y)
    {
        var rs = b.RowStride;
        for (var x = 0; x < q.Wo; x++)
        {
            for (var o = 0; o < q.Op; o++)
            {
                var acc = 0;
                if (o < q.O)
                {
                    for (var a = 0; a < q.Kh; a++)
                    {
                        for (var c = 0; c < q.Kw; c++)
                        {
                            var p = (y * q.Sy + a * q.Dy) * rs + (x * q.Sx + c * q.Dx) * b.C;
                            for (var i = 0; i < q.I; i++)
                                acc += q.Wq[((o * q.I + i) * q.Kh + a) * q.Kw + c] * b.A[p + i];
                        }
                    }
                }

                q.Acc[x * q.Op + o] = acc;
            }
        }
    }

    public static void RowVector(Layer q, Buf b, int y)
    {
        int groups = q.Ip / 4, rs = b.RowStride, px = q.Sx * b.C, op4 = q.Op * 4;
        ref var input = ref MemoryMarshal.GetArrayDataReference(b.A);
        ref var weights = ref MemoryMarshal.GetArrayDataReference(q.W8);
        ref var sums = ref MemoryMarshal.GetArrayDataReference(q.Acc);
        var ones = Vector256.Create((short)1);
        for (var t8 = 0; t8 < q.Op; t8 += 8)
        {
            for (var x0 = 0; x0 < q.WoR; x0 += 8)
            {
                Vector256<int> s0 = default, s1 = default, s2 = default, s3 = default, s4 = default, s5 = default, s6 = default, s7 = default;
                for (var a = 0; a < q.Kh; a++)
                {
                    var row = (y * q.Sy + a * q.Dy) * rs;
                    for (var c = 0; c < q.Kw; c++)
                    {
                        var p = row + (x0 * q.Sx + c * q.Dx) * b.C;
                        var wp = ((a * q.Kw + c) * groups * q.Op + t8) * 4;
                        for (var g = 0; g < groups; g++, p += 4, wp += op4)
                        {
                            var wv = Vector256.LoadUnsafe(ref weights, (nuint)wp);
                            s0 = Avx2.Add(s0, Avx2.MultiplyAddAdjacent(Avx2.MultiplyAddAdjacent(Broadcast(ref input, p), wv), ones));
                            s1 = Avx2.Add(s1, Avx2.MultiplyAddAdjacent(Avx2.MultiplyAddAdjacent(Broadcast(ref input, p + px), wv), ones));
                            s2 = Avx2.Add(s2, Avx2.MultiplyAddAdjacent(Avx2.MultiplyAddAdjacent(Broadcast(ref input, p + 2 * px), wv), ones));
                            s3 = Avx2.Add(s3, Avx2.MultiplyAddAdjacent(Avx2.MultiplyAddAdjacent(Broadcast(ref input, p + 3 * px), wv), ones));
                            s4 = Avx2.Add(s4, Avx2.MultiplyAddAdjacent(Avx2.MultiplyAddAdjacent(Broadcast(ref input, p + 4 * px), wv), ones));
                            s5 = Avx2.Add(s5, Avx2.MultiplyAddAdjacent(Avx2.MultiplyAddAdjacent(Broadcast(ref input, p + 5 * px), wv), ones));
                            s6 = Avx2.Add(s6, Avx2.MultiplyAddAdjacent(Avx2.MultiplyAddAdjacent(Broadcast(ref input, p + 6 * px), wv), ones));
                            s7 = Avx2.Add(s7, Avx2.MultiplyAddAdjacent(Avx2.MultiplyAddAdjacent(Broadcast(ref input, p + 7 * px), wv), ones));
                        }
                    }
                }

                var at = (nuint)(x0 * q.Op + t8);
                var step = (nuint)q.Op;
                s0.StoreUnsafe(ref sums, at);
                s1.StoreUnsafe(ref sums, at + step);
                s2.StoreUnsafe(ref sums, at + 2 * step);
                s3.StoreUnsafe(ref sums, at + 3 * step);
                s4.StoreUnsafe(ref sums, at + 4 * step);
                s5.StoreUnsafe(ref sums, at + 5 * step);
                s6.StoreUnsafe(ref sums, at + 6 * step);
                s7.StoreUnsafe(ref sums, at + 7 * step);
            }
        }
    }

    private static Vector256<byte> Broadcast(ref byte input, int offset) => Vector256.Create(Unsafe.ReadUnaligned<int>(ref Unsafe.Add(ref input, offset))).AsByte();

    public static void EpilogueScalar(Layer q, Buf inb, Buf outb, int y)
    {
        var invOut = 1f / outb.Scale;
        for (var x = 0; x < q.Wo; x++)
        {
            int oo = outb.Off(y, x), ii = inb.Off(y, x);
            for (var o = 0; o < q.O; o++)
            {
                var v = q.Acc[x * q.Op + o] * q.M[o] + q.Cb[o];
                if (q.Relu)
                    v = MathF.Max(v, 0f);
                if (q.Residual)
                    v += inb.A[ii + o] * inb.Scale;
                outb.A[oo + o] = (byte)Math.Clamp((int)MathF.Round(v * invOut), 0, ActMax);
            }
        }
    }

    public static void EpilogueVector(Layer q, Buf inb, Buf outb, int y)
    {
        var vInv = Vector256.Create(1f / outb.Scale);
        var vScale = Vector256.Create(inb.Scale);
        var vMax = Vector256.Create(ActMax);
        var order = Vector256.Create(0, 4, 0, 0, 0, 0, 0, 0);
        ref var sums = ref MemoryMarshal.GetArrayDataReference(q.Acc);
        ref var m = ref MemoryMarshal.GetArrayDataReference(q.M);
        ref var cb = ref MemoryMarshal.GetArrayDataReference(q.Cb);
        ref var input = ref MemoryMarshal.GetArrayDataReference(inb.A);
        ref var output = ref MemoryMarshal.GetArrayDataReference(outb.A);
        for (var x = 0; x < q.Wo; x++)
        {
            int oo = outb.Off(y, x), ii = inb.Off(y, x), row = x * q.Op;
            var o = 0;
            for (; o + 8 <= q.O; o += 8)
            {
                var acc = Vector256.LoadUnsafe(ref sums, (nuint)(row + o));
                var v = Avx.Add(Avx.Multiply(Avx.ConvertToVector256Single(acc), Vector256.LoadUnsafe(ref m, (nuint)o)), Vector256.LoadUnsafe(ref cb, (nuint)o));
                if (q.Relu)
                    v = Avx.Max(v, Vector256<float>.Zero);
                if (q.Residual)
                {
                    var xi = Avx2.ConvertToVector256Int32(Vector128.LoadUnsafe(ref input, (nuint)(ii + o)));
                    v = Avx.Add(v, Avx.Multiply(Avx.ConvertToVector256Single(xi), vScale));
                }

                var r = Avx.ConvertToVector256Int32(Avx.Multiply(v, vInv));
                r = Avx2.Min(Avx2.Max(r, Vector256<int>.Zero), vMax);
                var shorts = Avx2.PackSignedSaturate(r, r);
                var bytes = Avx2.PackUnsignedSaturate(shorts, shorts);
                var eight = Avx2.PermuteVar8x32(bytes.AsInt32(), order).AsUInt64().ToScalar();
                Unsafe.WriteUnaligned(ref Unsafe.Add(ref output, oo + o), eight);
            }

            for (; o < q.O; o++)
            {
                var v = q.Acc[row + o] * q.M[o] + q.Cb[o];
                if (q.Relu)
                    v = MathF.Max(v, 0f);
                if (q.Residual)
                    v += inb.A[ii + o] * inb.Scale;
                outb.A[oo + o] = (byte)Math.Clamp((int)MathF.Round(v * (1f / outb.Scale)), 0, ActMax);
            }
        }
    }

    public static void MaxBytes(byte[] a, int ai, byte[] b, int bi, byte[] dst, int di, int n)
    {
        var k = 0;
        for (; k + 16 <= n; k += 16)
            Vector128.Max(Vector128.Create(new ReadOnlySpan<byte>(a, ai + k, 16)), Vector128.Create(new ReadOnlySpan<byte>(b, bi + k, 16))).CopyTo(new Span<byte>(dst, di + k, 16));
        for (; k < n; k++)
            dst[di + k] = Math.Max(a[ai + k], b[bi + k]);
    }
}
