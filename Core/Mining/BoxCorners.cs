using Iris.Core.Overlay;
using OpenCvSharp;

namespace Iris.Core.Mining;

public readonly record struct BoxCorners(Point2d TopLeft, Point2d TopRight, Point2d BottomRight, Point2d BottomLeft)
{
    public Point2d Centre => new((TopLeft.X + TopRight.X + BottomRight.X + BottomLeft.X) / 4.0, (TopLeft.Y + TopRight.Y + BottomRight.Y + BottomLeft.Y) / 4.0);

    public double Length => (Distance(TopLeft, TopRight) + Distance(BottomLeft, BottomRight)) / 2.0;

    public double Height => (Distance(TopLeft, BottomLeft) + Distance(TopRight, BottomRight)) / 2.0;

    public double TurnDegrees
    {
        get
        {
            var (tx, ty) = Unit(TopRight.X - TopLeft.X, TopRight.Y - TopLeft.Y);
            var (bx, by) = Unit(BottomRight.X - BottomLeft.X, BottomRight.Y - BottomLeft.Y);
            var (x, y) = (tx + bx, ty + by);
            return x == 0.0 && y == 0.0 ? double.NaN : Math.Atan2(y, x) * 180.0 / Math.PI;
        }
    }

    public double[] Coordinates() => [TopLeft.X, TopLeft.Y, TopRight.X, TopRight.Y, BottomRight.X, BottomRight.Y, BottomLeft.X, BottomLeft.Y];

    public BoxCorners Offset(double dx, double dy) =>
        new(Shift(TopLeft, dx, dy), Shift(TopRight, dx, dy), Shift(BottomRight, dx, dy), Shift(BottomLeft, dx, dy));

    public PixelRect Bounds
    {
        get
        {
            var left = Math.Floor(Math.Min(Math.Min(TopLeft.X, TopRight.X), Math.Min(BottomRight.X, BottomLeft.X)));
            var top = Math.Floor(Math.Min(Math.Min(TopLeft.Y, TopRight.Y), Math.Min(BottomRight.Y, BottomLeft.Y)));
            var right = Math.Ceiling(Math.Max(Math.Max(TopLeft.X, TopRight.X), Math.Max(BottomRight.X, BottomLeft.X)));
            var bottom = Math.Ceiling(Math.Max(Math.Max(TopLeft.Y, TopRight.Y), Math.Max(BottomRight.Y, BottomLeft.Y)));
            return new PixelRect(left, top, right - left, bottom - top);
        }
    }

    public bool Inside(int width, int height) => In(TopLeft, width, height) && In(TopRight, width, height) && In(BottomRight, width, height) && In(BottomLeft, width, height);

    public double MaxDistance(BoxCorners other) =>
        Math.Max(Math.Max(Distance(TopLeft, other.TopLeft), Distance(TopRight, other.TopRight)), Math.Max(Distance(BottomRight, other.BottomRight), Distance(BottomLeft, other.BottomLeft)));

    public Point2f[] ToArray() =>
        [new((float)TopLeft.X, (float)TopLeft.Y), new((float)TopRight.X, (float)TopRight.Y), new((float)BottomRight.X, (float)BottomRight.Y), new((float)BottomLeft.X, (float)BottomLeft.Y)];

    private static bool In(Point2d p, int width, int height) => p.X >= -0.5 && p.Y >= -0.5 && p.X <= width - 0.5 && p.Y <= height - 0.5;

    private static Point2d Shift(Point2d p, double dx, double dy) => new(p.X + dx, p.Y + dy);

    private static (double X, double Y) Unit(double x, double y)
    {
        var length = Math.Sqrt(x * x + y * y);
        return length > 0.0 ? (x / length, y / length) : (0.0, 0.0);
    }

    private static double Distance(Point2d a, Point2d b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}
