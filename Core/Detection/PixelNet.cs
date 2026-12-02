using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Iris.Core.Detection;


public sealed class PixelTensor
{
    public int C, H, W, Ws;
    public float[] D;
    public PixelTensor(int c, int h, int w, int ws) { C = c; H = h; W = w; Ws = ws; D = new float[(long)c * h * ws]; }
    public int Idx(int c, int y, int x) => (c * H + y) * Ws + x;
    public static PixelTensor FromDense(int c, int h, int w, float[] dense)
    {
        var t = new PixelTensor(c, h, w, w);
        Array.Copy(dense, t.D, dense.Length);
        return t;
    }
    public float At(int c, int y, int x) => D[Idx(c, y, x)];
}

public sealed class PixelConv
{
    public readonly int O, Opad, I, Kh, Kw, Sy, Sx, Py, Px, Dy, Dx;
    public readonly bool Relu, Residual;
    readonly float[] _wb;
    readonly float[] _b;

    public PixelConv(float[] w, int o, int i, int kh, int kw, float[] b, int sy, int sx, int py, int px, int dy, int dx, bool relu, bool residual)
    {
        O = o; I = i; Kh = kh; Kw = kw; Sy = sy; Sx = sx; Py = py; Px = px; Dy = dy; Dx = dx; Relu = relu; Residual = residual;
        Opad = (o + 3) / 4 * 4;
        _wb = new float[Opad * i * kh * kw];
        _b = new float[Opad];
        Array.Copy(b, _b, o);
        for (int oo = 0; oo < o; oo++)
            for (int ii = 0; ii < i; ii++)
                for (int a = 0; a < kh; a++)
                    for (int c = 0; c < kw; c++)
                        _wb[((((oo / 4) * i + ii) * kh + a) * kw + c) * 4 + (oo % 4)] = w[((oo * i + ii) * kh + a) * kw + c];
    }

    public PixelTensor Run(PixelTensor x)
    {
        int vl = Vector<float>.Count, xb = 2 * vl;
        int hp = x.H + 2 * Py, wp = x.W + 2 * Px;
        int ho = (hp - Dy * (Kh - 1) - 1) / Sy + 1, wo = (wp - Dx * (Kw - 1) - 1) / Sx + 1;
        int wov = (wo + xb - 1) / xb * xb;
        int reach = (Dx * (Kw - 1)) / Sx;
        int wq = Math.Max(wov + reach + 1, (wp + Sx - 1) / Sx + 1);
        int ph = Sx;
        int need = x.C * hp * ph * wq;
        if (_buf == null || _bufKey != (x.C, x.H, x.W))
        {
            _buf = new float[need];
            _bufKey = (x.C, x.H, x.W);
            _tap = new int[I * Kh * Kw];
            int t = 0;
            for (int i = 0; i < I; i++)
                for (int a = 0; a < Kh; a++)
                    for (int c = 0; c < Kw; c++)
                    {
                        int cc = c * Dx;
                        _tap[t++] = ((i * hp + a * Dy) * ph + cc % Sx) * wq + cc / Sx;
                    }
        }
        var buf = _buf; var tap = _tap!;
        for (int c = 0; c < x.C; c++)
            for (int y = 0; y < x.H; y++)
            {
                int src = x.Idx(c, y, 0);
                int rowb = ((c * hp) + y + Py) * ph;
                if (Sx == 1)
                    Array.Copy(x.D, src, buf, rowb * wq + Px, x.W);
                else
                {
                    for (int p = 0; p < Sx; p++)
                    {
                        int first = ((p - Px) % Sx + Sx) % Sx;
                        int dst = (rowb + p) * wq + (first + Px) / Sx;
                        for (int xx = first; xx < x.W; xx += Sx, dst++)
                            buf[dst] = x.D[src + xx];
                    }
                }
            }
        if (_out == null || _out.H != ho || _out.W != wo)
            _out = new PixelTensor(Opad, ho, wo, wov);
        var outp = _out;
        ref float bref = ref MemoryMarshal.GetArrayDataReference(buf);
        ref float wref = ref MemoryMarshal.GetArrayDataReference(_wb);
        ref float oref = ref MemoryMarshal.GetArrayDataReference(outp.D);
        ref float xref = ref MemoryMarshal.GetArrayDataReference(x.D);
        ref int tref = ref MemoryMarshal.GetArrayDataReference(tap);
        int taps = I * Kh * Kw;
        int rowStep = Sy * ph * wq;
        var zero = Vector<float>.Zero;
        for (int y = 0; y < ho; y++)
        {
            int ybase = y * rowStep;
            for (int ob = 0; ob < Opad / 4; ob++)
            {
                var b0 = new Vector<float>(_b[ob * 4]); var b1 = new Vector<float>(_b[ob * 4 + 1]);
                var b2 = new Vector<float>(_b[ob * 4 + 2]); var b3 = new Vector<float>(_b[ob * 4 + 3]);
                int wbase = ob * taps * 4;
                for (int x0 = 0; x0 < wov; x0 += xb)
                {
                    Vector<float> a0 = b0, a1 = b1, a2 = b2, a3 = b3, c0 = b0, c1 = b1, c2 = b2, c3 = b3;
                    int baseOff = ybase + x0;
                    int wi = wbase;
                    for (int t = 0; t < taps; t++, wi += 4)
                    {
                        nuint off = (nuint)(baseOff + Unsafe.Add(ref tref, t));
                        var v = Vector.LoadUnsafe(ref bref, off);
                        var u = Vector.LoadUnsafe(ref bref, off + (nuint)vl);
                        var w0 = new Vector<float>(Unsafe.Add(ref wref, wi));
                        var w1 = new Vector<float>(Unsafe.Add(ref wref, wi + 1));
                        var w2 = new Vector<float>(Unsafe.Add(ref wref, wi + 2));
                        var w3 = new Vector<float>(Unsafe.Add(ref wref, wi + 3));
                        a0 += w0 * v; c0 += w0 * u; a1 += w1 * v; c1 += w1 * u;
                        a2 += w2 * v; c2 += w2 * u; a3 += w3 * v; c3 += w3 * u;
                    }
                    if (Relu)
                    {
                        a0 = Vector.Max(a0, zero); a1 = Vector.Max(a1, zero); a2 = Vector.Max(a2, zero); a3 = Vector.Max(a3, zero);
                        c0 = Vector.Max(c0, zero); c1 = Vector.Max(c1, zero); c2 = Vector.Max(c2, zero); c3 = Vector.Max(c3, zero);
                    }
                    int o4 = ob * 4;
                    Store(ref oref, outp.Idx(o4, y, x0), a0, c0, vl);
                    Store(ref oref, outp.Idx(o4 + 1, y, x0), a1, c1, vl);
                    Store(ref oref, outp.Idx(o4 + 2, y, x0), a2, c2, vl);
                    Store(ref oref, outp.Idx(o4 + 3, y, x0), a3, c3, vl);
                }
            }
        }
        if (Residual)
        {
            for (int c = 0; c < O; c++)
                for (int y = 0; y < ho; y++)
                {
                    int oi = outp.Idx(c, y, 0), xi = x.Idx(c, y, 0), xx = 0;
                    for (; xx + vl <= wo; xx += vl)
                        Vector.StoreUnsafe(Vector.LoadUnsafe(ref oref, (nuint)(oi + xx)) + Vector.LoadUnsafe(ref xref, (nuint)(xi + xx)), ref oref, (nuint)(oi + xx));
                    for (; xx < wo; xx++)
                        outp.D[oi + xx] += x.D[xi + xx];
                }
        }
        return outp;
    }

    float[]? _buf; (int, int, int) _bufKey; int[]? _tap; PixelTensor? _out;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static void Store(ref float o, int idx, Vector<float> a, Vector<float> c, int vl)
    {
        Vector.StoreUnsafe(a, ref o, (nuint)idx);
        Vector.StoreUnsafe(c, ref o, (nuint)(idx + vl));
    }
}

public static class PixelOps
{
    public static PixelTensor Pool(PixelTensor x, int kh, int kw, int channels)
    {
        int ho = x.H / kh, wo = x.W / kw;
        int vl = Vector<float>.Count;
        var o = new PixelTensor(channels, ho, wo, (wo + 2 * vl - 1) / (2 * vl) * (2 * vl));
        for (int c = 0; c < channels; c++)
            for (int y = 0; y < ho; y++)
            {
                int oi = o.Idx(c, y, 0);
                if (kw == 1)
                {
                    int r0 = x.Idx(c, y * kh, 0), r1 = x.Idx(c, y * kh + 1, 0), xx = 0;
                    ref float xr = ref MemoryMarshal.GetArrayDataReference(x.D);
                    ref float orf = ref MemoryMarshal.GetArrayDataReference(o.D);
                    for (; xx + vl <= wo; xx += vl)
                        Vector.StoreUnsafe(Vector.Max(Vector.LoadUnsafe(ref xr, (nuint)(r0 + xx)), Vector.LoadUnsafe(ref xr, (nuint)(r1 + xx))), ref orf, (nuint)(oi + xx));
                    for (; xx < wo; xx++) o.D[oi + xx] = MathF.Max(x.D[r0 + xx], x.D[r1 + xx]);
                }
                else
                {
                    int r0 = x.Idx(c, y * 2, 0), r1 = x.Idx(c, y * 2 + 1, 0);
                    for (int xx = 0; xx < wo; xx++)
                    {
                        int k = 2 * xx;
                        o.D[oi + xx] = MathF.Max(MathF.Max(x.D[r0 + k], x.D[r0 + k + 1]), MathF.Max(x.D[r1 + k], x.D[r1 + k + 1]));
                    }
                }
            }
        return o;
    }

    public static float[] LogSoftmaxT(PixelTensor z, int ncls)
    {
        int T = z.W;
        var r = new float[T * ncls];
        for (int t = 0; t < T; t++)
        {
            double m = double.NegativeInfinity;
            for (int k = 0; k < ncls; k++) m = Math.Max(m, z.D[z.Idx(k, 0, t)]);
            double s = 0;
            for (int k = 0; k < ncls; k++) s += Math.Exp(z.D[z.Idx(k, 0, t)] - m);
            double ls = Math.Log(s);
            for (int k = 0; k < ncls; k++) r[t * ncls + k] = (float)(z.D[z.Idx(k, 0, t)] - m - ls);
        }
        return r;
    }
}

public static class PixelCtc
{
    public static List<int> Greedy(float[] lp, int T, int C)
    {
        var r = new List<int>(); int prev = 0;
        for (int t = 0; t < T; t++)
        {
            int k = 0; float m = lp[t * C];
            for (int c = 1; c < C; c++) if (lp[t * C + c] > m) { m = lp[t * C + c]; k = c; }
            if (k != 0 && k != prev) r.Add(k);
            prev = k;
        }
        return r;
    }

    public static double LogP(float[] lp, int T, int C, List<int> lab)
    {
        if (lab.Count == 0) { double s0 = 0; for (int t = 0; t < T; t++) s0 += lp[t * C]; return s0; }
        int S = 2 * lab.Count + 1;
        var a = new double[S]; var b = new double[S];
        Array.Fill(a, double.NegativeInfinity);
        a[0] = lp[0]; a[1] = lp[lab[0]];
        for (int t = 1; t < T; t++)
        {
            for (int s = 0; s < S; s++)
            {
                int k = s % 2 == 0 ? 0 : lab[s / 2];
                double v = a[s];
                if (s >= 1) v = Lse(v, a[s - 1]);
                if (s >= 2 && k != 0 && lab[s / 2] != lab[s / 2 - 1]) v = Lse(v, a[s - 2]);
                b[s] = v + lp[t * C + k];
            }
            (a, b) = (b, a);
        }
        return Lse(a[S - 1], a[S - 2]);
    }

    static double Lse(double x, double y)
    {
        if (double.IsNegativeInfinity(x)) return y;
        if (double.IsNegativeInfinity(y)) return x;
        double m = Math.Max(x, y);
        return m + Math.Log(Math.Exp(x - m) + Math.Exp(y - m));
    }
}
