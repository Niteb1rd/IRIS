using OpenCvSharp;

namespace Iris.Core.Mining;

public sealed class BoxPoseFilter
{
    private readonly MiningSettings _settings;
    private readonly OneEuro _x;
    private readonly OneEuro _y;
    private readonly OneEuro _length;
    private readonly LabelSizeHold _size;
    private double _lastMs = double.NaN;

    public BoxPoseFilter(MiningSettings settings)
    {
        _settings = settings;
        _size = new LabelSizeHold(settings);
        _x = new OneEuro(settings.PoseMinCutoffHz, settings.PoseBeta);
        _y = new OneEuro(settings.PoseMinCutoffHz, settings.PoseBeta);
        _length = new OneEuro(settings.PoseSizeMinCutoffHz, settings.PoseSizeBeta);
    }

    public bool HasPose => double.IsFinite(_lastMs);

    public void Reset()
    {
        _lastMs = double.NaN;
        _size.Reset();
    }

    public double HeldHeight => _size.Target;

    public bool SizeSettling => _size.Settling;

    public void Add(BoxCorners box, double frameMs)
    {
        var top = new Point2d(box.TopRight.X - box.TopLeft.X, box.TopRight.Y - box.TopLeft.Y);
        var bottom = new Point2d(box.BottomRight.X - box.BottomLeft.X, box.BottomRight.Y - box.BottomLeft.Y);
        var length = (Math.Sqrt(top.X * top.X + top.Y * top.Y) + Math.Sqrt(bottom.X * bottom.X + bottom.Y * bottom.Y)) / 2.0;
        var centre = box.Centre;
        var height = box.Height;
        if (HasPose && frameMs <= _lastMs)
            return;
        if (!HasPose || frameMs - _lastMs > _settings.PoseResetMs)
        {
            _x.Start(centre.X);
            _y.Start(centre.Y);
            _length.Start(length);
            _lastMs = frameMs;
            _size.Reset();
            _size.Add(height, frameMs);
            return;
        }

        var dt = (frameMs - _lastMs) / 1000.0;
        _x.Add(centre.X, dt);
        _y.Add(centre.Y, dt);
        _length.Add(length, dt);
        _lastMs = frameMs;
        _size.Add(height, frameMs);
    }

    public BoxCorners Corners(int windowWidth, int windowHeight, double fovDegrees, double ms)
    {
        var centre = new Point2d(_x.Value, _y.Value);
        var length = _length.Value;
        var height = _size.HasValue ? _size.Shown(ms) : 0.0;
        if (height > 0.0 && length > 0.0 && windowHeight > 0
            && HudView.Box(centre, length, height, windowWidth, windowHeight, HudView.FocalFromFov(fovDegrees, windowHeight), _settings.HudElevationDegrees) is { } seen)
            return seen;
        var (hl, hh) = (length / 2.0, height / 2.0);
        return new BoxCorners(
            new Point2d(centre.X - hl, centre.Y - hh), new Point2d(centre.X + hl, centre.Y - hh),
            new Point2d(centre.X + hl, centre.Y + hh), new Point2d(centre.X - hl, centre.Y + hh));
    }

    private sealed class OneEuro(double minCutoffHz, double beta)
    {
        private const double SpeedCutoffHz = 1.0;
        private double _raw;

        public double Value { get; private set; }

        public double Speed { get; private set; }

        public void Start(double value)
        {
            Value = value;
            _raw = value;
            Speed = 0.0;
        }

        public void Add(double value, double dt)
        {
            var rate = (value - _raw) / dt;
            _raw = value;
            Speed += Alpha(SpeedCutoffHz, dt) * (rate - Speed);
            var cutoff = minCutoffHz + beta * Math.Abs(Speed);
            Value += Alpha(cutoff, dt) * (value - Value);
        }

        private static double Alpha(double cutoffHz, double dt)
        {
            var tau = 1.0 / (2.0 * Math.PI * cutoffHz);
            return 1.0 / (1.0 + tau / dt);
        }
    }
}
