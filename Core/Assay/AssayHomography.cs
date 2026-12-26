namespace Iris.Core.Assay;

public static class AssayHomography
{
    public const int MostSteps = 30;

    private const double FirstDamping = 1e-3, DampingFactor = 10.0, LeastDamping = 1e-12, MostDamping = 1e12;

    private const double DoneStep = 1e-12, DoneGainShare = 1e-18, LeastCost = 1e-30;

    private const double LeastPivot = 1e-300, LeastDepth = 1e-12;

    private const int Unknowns = 8;

    public static double[]? Fit(IReadOnlyList<AssayPoint> from, IReadOnlyList<AssayPoint> to)
    {
        var count = from.Count;
        if (count < 4 || to.Count != count)
            return null;
        for (var i = 0; i < count; i++)
        {
            if (!double.IsFinite(from[i].X) || !double.IsFinite(from[i].Y) || !double.IsFinite(to[i].X) || !double.IsFinite(to[i].Y))
                return null;
        }

        var normal = new double[Unknowns * Unknowns];
        var right = new double[Unknowns];
        var row = new double[Unknowns];
        for (var i = 0; i < count; i++)
        {
            double x = from[i].X, y = from[i].Y, u = to[i].X, v = to[i].Y;
            Set(row, x, y, 1, 0, 0, 0, -u * x, -u * y);
            Add(normal, right, row, u);
            Set(row, 0, 0, 0, x, y, 1, -v * x, -v * y);
            Add(normal, right, row, v);
        }

        if (Solve(normal, right) is not { } h)
            return null;

        var gradient = new double[Unknowns];
        var damped = new double[Unknowns * Unknowns];
        var trial = new double[Unknowns];
        var cost = Parts(from, to, h, normal, gradient);
        var lambda = FirstDamping;
        for (var step = 0; step < MostSteps && double.IsFinite(cost); step++)
        {
            Array.Copy(normal, damped, damped.Length);
            for (var k = 0; k < Unknowns; k++)
                damped[k * Unknowns + k] += lambda * normal[k * Unknowns + k];
            var move = Solve(damped, gradient);
            var next = double.NaN;
            if (move is not null)
            {
                for (var k = 0; k < Unknowns; k++)
                    trial[k] = h[k] + move[k];
                next = Cost(from, to, trial);
            }

            if (move is not null && next <= cost)
            {
                var largest = 0.0;
                for (var k = 0; k < Unknowns; k++)
                    largest = Math.Max(largest, Math.Abs(move[k]));
                var gain = cost - next;
                Array.Copy(trial, h, Unknowns);
                var before = cost;
                cost = Parts(from, to, h, normal, gradient);
                lambda = Math.Max(lambda / DampingFactor, LeastDamping);
                if (largest < DoneStep || gain <= DoneGainShare * Math.Max(before, LeastCost))
                    break;
            }
            else
            {
                lambda *= DampingFactor;
                if (lambda > MostDamping)
                    break;
            }
        }

        var result = new[] { h[0], h[1], h[2], h[3], h[4], h[5], h[6], h[7], 1.0 };
        foreach (var value in result)
        {
            if (!double.IsFinite(value))
                return null;
        }

        return result;
    }

    private static double Cost(IReadOnlyList<AssayPoint> from, IReadOnlyList<AssayPoint> to, double[] h)
    {
        var sum = 0.0;
        for (var i = 0; i < from.Count; i++)
        {
            double x = from[i].X, y = from[i].Y;
            var w = h[6] * x + h[7] * y + 1;
            if (Math.Abs(w) < LeastDepth)
                return double.PositiveInfinity;
            double du = to[i].X - (h[0] * x + h[1] * y + h[2]) / w, dv = to[i].Y - (h[3] * x + h[4] * y + h[5]) / w;
            sum += du * du + dv * dv;
        }

        return sum;
    }

    private static double Parts(IReadOnlyList<AssayPoint> from, IReadOnlyList<AssayPoint> to, double[] h, double[] normal, double[] gradient)
    {
        Array.Clear(normal);
        Array.Clear(gradient);
        var row = new double[Unknowns];
        var sum = 0.0;
        for (var i = 0; i < from.Count; i++)
        {
            double x = from[i].X, y = from[i].Y;
            var w = h[6] * x + h[7] * y + 1;
            if (Math.Abs(w) < LeastDepth)
                return double.PositiveInfinity;
            double px = (h[0] * x + h[1] * y + h[2]) / w, py = (h[3] * x + h[4] * y + h[5]) / w;
            double eu = to[i].X - px, ev = to[i].Y - py;
            Set(row, x / w, y / w, 1 / w, 0, 0, 0, -px * x / w, -px * y / w);
            Add(normal, gradient, row, eu);
            Set(row, 0, 0, 0, x / w, y / w, 1 / w, -py * x / w, -py * y / w);
            Add(normal, gradient, row, ev);
            sum += eu * eu + ev * ev;
        }

        return sum;
    }

    private static void Set(double[] row, double a, double b, double c, double d, double e, double f, double g, double h)
    {
        row[0] = a;
        row[1] = b;
        row[2] = c;
        row[3] = d;
        row[4] = e;
        row[5] = f;
        row[6] = g;
        row[7] = h;
    }

    private static void Add(double[] normal, double[] right, double[] row, double value)
    {
        for (var a = 0; a < Unknowns; a++)
        {
            if (row[a] == 0.0)
                continue;
            for (var b = 0; b < Unknowns; b++)
                normal[a * Unknowns + b] += row[a] * row[b];
            right[a] += row[a] * value;
        }
    }

    private static double[]? Solve(double[] matrix, double[] right)
    {
        const int n = Unknowns;
        var a = (double[])matrix.Clone();
        var b = (double[])right.Clone();
        for (var c = 0; c < n; c++)
        {
            var pivot = c;
            for (var r = c + 1; r < n; r++)
            {
                if (Math.Abs(a[r * n + c]) > Math.Abs(a[pivot * n + c]))
                    pivot = r;
            }

            if (!(Math.Abs(a[pivot * n + c]) >= LeastPivot))
                return null;
            if (pivot != c)
            {
                for (var k = 0; k < n; k++)
                    (a[c * n + k], a[pivot * n + k]) = (a[pivot * n + k], a[c * n + k]);
                (b[c], b[pivot]) = (b[pivot], b[c]);
            }

            for (var r = c + 1; r < n; r++)
            {
                var f = a[r * n + c] / a[c * n + c];
                if (f == 0.0)
                    continue;
                for (var k = c; k < n; k++)
                    a[r * n + k] -= f * a[c * n + k];
                b[r] -= f * b[c];
            }
        }

        var x = new double[n];
        for (var c = n - 1; c >= 0; c--)
        {
            var sum = b[c];
            for (var k = c + 1; k < n; k++)
                sum -= a[c * n + k] * x[k];
            x[c] = sum / a[c * n + c];
            if (!double.IsFinite(x[c]))
                return null;
        }

        return x;
    }
}
