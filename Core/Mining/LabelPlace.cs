using OpenCvSharp;

namespace Iris.Core.Mining;

public sealed class LabelPlace
{
    private const int MaxLooks = 64;

    private readonly MiningSettings _settings;
    private readonly List<(Point2d Centre, double Ms)> _looks = new();
    private double _movingMs = double.NegativeInfinity;
    private double _slowSinceMs = double.NegativeInfinity;

    public LabelPlace(MiningSettings settings) => _settings = settings;

    public Point2d Place { get; private set; } = new(double.NaN, double.NaN);

    public (double X, double Y) Velocity { get; private set; }

    public bool Fast { get; private set; }

    public void Reset()
    {
        _looks.Clear();
        Place = new Point2d(double.NaN, double.NaN);
        Velocity = (0.0, 0.0);
        Fast = false;
        _movingMs = double.NegativeInfinity;
        _slowSinceMs = double.NegativeInfinity;
    }

    public void Add(Point2d centre, double ms, int windowHeight, double digitHeight)
    {
        if (!double.IsFinite(centre.X) || !double.IsFinite(centre.Y) || !double.IsFinite(ms))
            return;
        if (_looks.Count > 0 && ms <= _looks[^1].Ms)
            return;
        var previousMs = _looks.Count > 0 ? _looks[^1].Ms : double.NaN;
        if (_looks.Count > 0 && ms - previousMs > _settings.PoseResetMs)
            Reset();
        _looks.Add((centre, ms));
        var keep = Math.Max(Math.Max(1, _settings.LabelMedianLooks), Math.Max(2, _settings.LabelFastLooks));
        while (_looks.Count > MaxLooks || (_looks.Count > keep && ms - _looks[0].Ms > _settings.LabelSlowFitMs))
            _looks.RemoveAt(0);
        if (_looks.Count == 1)
        {
            Place = centre;
            Velocity = (0.0, 0.0);
            Fast = false;
            _slowSinceMs = ms;
            return;
        }

        var scale = windowHeight > 0 ? windowHeight / 1440.0 : 1.0;
        var band = _settings.LabelDeadBandPx * scale;
        var maxOff = _settings.LabelFitMaxLines * (double.IsFinite(digitHeight) ? Math.Max(1.0, digitHeight) : 1.0);
        var median = Median(_settings.LabelMedianLooks);
        if (!Fast && Distance(median, Place) > band)
        {
            Fast = true;
            _movingMs = ms;
        }

        if (Fast)
        {
            var fit = Fit(Math.Max(0, _looks.Count - Math.Max(2, _settings.LabelFastLooks)), maxOff);
            (Place, Velocity) = fit is { } line ? (line.End, line.Velocity) : (median, (0.0, 0.0));
            var speed = Math.Sqrt(Velocity.X * Velocity.X + Velocity.Y * Velocity.Y);
            if (speed >= _settings.LabelFastMinSpeed * scale || Distance(median, Place) > band)
                _movingMs = ms;
            if (ms - _movingMs <= _settings.LabelFastHoldMs)
                return;
            Fast = false;
            _slowSinceMs = ms;
        }

        var velocity = SlowVelocity(maxOff);
        var target = new Point2d(median.X + velocity.X * _settings.LabelDriftMs, median.Y + velocity.Y * _settings.LabelDriftMs);
        var share = 1.0 - Math.Exp(-(ms - previousMs) / Math.Max(1e-6, _settings.LabelDriftMs));
        Place = new Point2d(Place.X + share * (target.X - Place.X), Place.Y + share * (target.Y - Place.Y));
        Velocity = velocity;
    }

    private (double X, double Y) SlowVelocity(double maxOff)
    {
        var newest = _looks[^1].Ms;
        var first = _looks.Count;
        while (first > 0 && _looks[first - 1].Ms >= _slowSinceMs && newest - _looks[first - 1].Ms <= _settings.LabelSlowFitMs)
            first--;
        if (_looks.Count - first < Math.Max(2, _settings.LabelFastLooks))
            return (0.0, 0.0);
        return Fit(first, maxOff) is { } line ? line.Velocity : (0.0, 0.0);
    }

    private Point2d Median(int n)
    {
        var count = Math.Clamp(n, 1, _looks.Count);
        var xs = new double[count];
        var ys = new double[count];
        for (var i = 0; i < count; i++)
        {
            var (c, _) = _looks[_looks.Count - count + i];
            xs[i] = c.X;
            ys[i] = c.Y;
        }

        Array.Sort(xs);
        Array.Sort(ys);
        return new Point2d(Middle(xs), Middle(ys));

        static double Middle(double[] v) => v.Length % 2 == 1 ? v[v.Length / 2] : (v[v.Length / 2 - 1] + v[v.Length / 2]) / 2.0;
    }

    private (Point2d End, (double X, double Y) Velocity)? Fit(int first, double maxOffPx)
    {
        var count = _looks.Count - first;
        if (count < 2)
            return null;
        double mt = 0, mx = 0, my = 0;
        for (var i = first; i < _looks.Count; i++)
        {
            mt += _looks[i].Ms;
            mx += _looks[i].Centre.X;
            my += _looks[i].Centre.Y;
        }

        mt /= count;
        mx /= count;
        my /= count;
        double stt = 0, stx = 0, sty = 0;
        for (var i = first; i < _looks.Count; i++)
        {
            var d = _looks[i].Ms - mt;
            stt += d * d;
            stx += d * (_looks[i].Centre.X - mx);
            sty += d * (_looks[i].Centre.Y - my);
        }

        if (!(stt > 0.0))
            return null;
        var (vx, vy) = (stx / stt, sty / stt);
        for (var i = first; i < _looks.Count; i++)
        {
            var d = _looks[i].Ms - mt;
            if (Distance(_looks[i].Centre, new Point2d(mx + vx * d, my + vy * d)) > maxOffPx)
                return null;
        }

        var end = _looks[^1].Ms - mt;
        return (new Point2d(mx + vx * end, my + vy * end), (vx, vy));
    }

    private static double Distance(Point2d a, Point2d b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}
