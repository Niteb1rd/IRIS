using OpenCvSharp;

namespace Iris.Core.Mining;

public enum LabelStage
{
    Held,

    Slow,

    Fast,
}

public sealed class LabelPlace
{
    private readonly MiningSettings _settings;
    private readonly List<(Point2d Centre, double Ms)> _looks = new();
    private double _movingMs = double.NegativeInfinity;

    public LabelPlace(MiningSettings settings) => _settings = settings;

    public Point2d Place { get; private set; } = new(double.NaN, double.NaN);

    public (double X, double Y) Velocity { get; private set; }

    public LabelStage Stage { get; private set; }

    public bool Fast => Stage == LabelStage.Fast;

    public void Reset()
    {
        _looks.Clear();
        Place = new Point2d(double.NaN, double.NaN);
        Velocity = (0.0, 0.0);
        Stage = LabelStage.Held;
        _movingMs = double.NegativeInfinity;
    }

    public void Stop(Point2d at)
    {
        if (!double.IsFinite(at.X) || !double.IsFinite(at.Y) || _looks.Count == 0)
            return;
        Place = at;
        Velocity = (0.0, 0.0);
        if (Stage == LabelStage.Fast)
            Stage = LabelStage.Slow;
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
        var keep = Math.Max(3, Math.Max(_settings.LabelSlowLooks, Math.Max(_settings.LabelFastLooks, _settings.LabelMedianLooks)));
        while (_looks.Count > keep)
            _looks.RemoveAt(0);
        if (_looks.Count == 1)
        {
            Place = centre;
            Velocity = (0.0, 0.0);
            Stage = LabelStage.Held;
            return;
        }

        var scale = windowHeight > 0 ? windowHeight / 1440.0 : 1.0;
        var band = _settings.LabelDeadBandPx * scale;
        var fastPx = _settings.LabelFastPx * scale;
        var maxOff = _settings.LabelFitMaxLines * (double.IsFinite(digitHeight) ? Math.Max(1.0, digitHeight) : 1.0);
        var jump = Distance(centre, Place);

        if (Stage != LabelStage.Fast && jump > fastPx)
        {
            Stage = LabelStage.Fast;
            _movingMs = ms;
            Place = centre;
            Velocity = Speed(2);
            return;
        }

        if (Stage == LabelStage.Fast)
        {
            var (place, velocity) = Fit(Math.Max(0, _looks.Count - Math.Max(2, _settings.LabelFastLooks)), maxOff) ?? (centre, Speed(3));
            if (jump > fastPx || Math.Sqrt(velocity.X * velocity.X + velocity.Y * velocity.Y) >= _settings.LabelFastMinSpeed * scale)
                _movingMs = ms;
            if (ms - _movingMs <= _settings.LabelFastHoldMs)
            {
                Place = place;
                Velocity = velocity;
                return;
            }

            Stage = LabelStage.Slow;
        }

        if (Stage == LabelStage.Held && Distance(Median(_settings.LabelMedianLooks), Place) > band)
            Stage = LabelStage.Slow;
        Velocity = (0.0, 0.0);
        if (Stage != LabelStage.Slow)
            return;

        var target = Median(_settings.LabelSlowLooks);
        var share = 1.0 - Math.Exp(-(ms - previousMs) / Math.Max(1e-6, _settings.LabelSlowMs));
        Place = new Point2d(Place.X + share * (target.X - Place.X), Place.Y + share * (target.Y - Place.Y));
        if (Distance(Place, target) <= _settings.LabelArrivePx * scale)
            Stage = LabelStage.Held;
    }

    private (double X, double Y) Speed(int n)
    {
        var first = _looks[Math.Max(0, _looks.Count - Math.Max(2, n))];
        var (last, lastMs) = _looks[^1];
        var span = lastMs - first.Ms;
        return span > 0.0 ? ((last.X - first.Centre.X) / span, (last.Y - first.Centre.Y) / span) : (0.0, 0.0);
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
