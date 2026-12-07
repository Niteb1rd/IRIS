using Iris.Core.Mining;
using OpenCvSharp;

namespace Iris.Core.Overlay;

public sealed record MiningLabelSprite(MiningLabelItem Look, byte[] Pixels, int Width, int Height, double DigitPx, double Zoom);

public sealed class MiningLabelWarp
{
    public static BoxCorners? Place(BoxCorners box, MiningLabelSprite sprite, MiningSettings settings, bool snap = true)
    {
        var length = box.Length;
        var height = box.Height;
        if (!(length > 1.0) || !(height > 1.0) || sprite.Width <= 0 || sprite.Height <= 0 || !(sprite.DigitPx > 0.0))
            return null;
        if (Homography.ToQuad(box) is not { } toBox)
            return null;

        var digit = sprite.Zoom * MiningBoxReader.CapShare * height;
        var k = digit / sprite.DigitPx;
        if (Math.Abs(k - 1.0) < NativeScaleSnap)
            k = 1.0;
        var w = sprite.Width * k / length;
        var h = sprite.Height * k / height;
        var left = 0.5 - w / 2.0;
        var top = 1.0 + settings.LabelGapLines * digit / height;
        var quad = new BoxCorners(toBox.Map(left, top), toBox.Map(left + w, top), toBox.Map(left + w, top + h), toBox.Map(left, top + h));
        if (!snap)
            return quad;
        var snapX = Math.Round(quad.TopLeft.X - 0.5) + 0.5 - quad.TopLeft.X;
        var snapY = Math.Round(quad.TopLeft.Y - 0.5) + 0.5 - quad.TopLeft.Y;
        return quad.Offset(snapX, snapY);
    }

    private const double NativeScaleSnap = 0.02;

    public void Draw(byte[] pixels, int stride, int width, int height, double originX, double originY, MiningLabelSprite sprite, BoxCorners quad)
    {
        if (width <= 0 || height <= 0 || stride < width * 4 || pixels.Length < stride * (height - 1) + width * 4)
            return;
        if (Homography.ToQuad(quad) is not { } toQuad || toQuad.Inverse() is not { } fromQuad)
            return;

        var bounds = quad.Bounds;
        var x0 = Math.Max(0, (int)Math.Floor(bounds.X - originX));
        var y0 = Math.Max(0, (int)Math.Floor(bounds.Y - originY));
        var x1 = Math.Min(width - 1, (int)Math.Ceiling(bounds.X + bounds.Width - originX));
        var y1 = Math.Min(height - 1, (int)Math.Ceiling(bounds.Y + bounds.Height - originY));
        var src = sprite.Pixels;
        int sw = sprite.Width, sh = sprite.Height;
        for (var y = y0; y <= y1; y++)
        {
            var row = y * stride;
            var gy = y + originY;
            for (var x = x0; x <= x1; x++)
            {
                var (u, v) = fromQuad.MapXY(x + originX, gy);
                if (u < -0.01 || v < -0.01 || u > 1.01 || v > 1.01)
                    continue;
                var sx = u * sw - 0.5;
                var sy = v * sh - 0.5;
                var ix = (int)Math.Floor(sx);
                var iy = (int)Math.Floor(sy);
                var fx = sx - ix;
                var fy = sy - iy;
                double b = 0, g = 0, r = 0, a = 0;
                Add(ix, iy, (1 - fx) * (1 - fy));
                Add(ix + 1, iy, fx * (1 - fy));
                Add(ix, iy + 1, (1 - fx) * fy);
                Add(ix + 1, iy + 1, fx * fy);
                if (a <= 0.0)
                    continue;
                var at = row + x * 4;
                pixels[at] = (byte)Math.Min(255.0, b + 0.5);
                pixels[at + 1] = (byte)Math.Min(255.0, g + 0.5);
                pixels[at + 2] = (byte)Math.Min(255.0, r + 0.5);
                pixels[at + 3] = (byte)Math.Min(255.0, a + 0.5);

                void Add(int px, int py, double weight)
                {
                    if (weight <= 0.0 || px < 0 || py < 0 || px >= sw || py >= sh)
                        return;
                    var s = (py * sw + px) * 4;
                    b += src[s] * weight;
                    g += src[s + 1] * weight;
                    r += src[s + 2] * weight;
                    a += src[s + 3] * weight;
                }
            }
        }
    }

    public readonly record struct Homography(double A, double B, double C, double D, double E, double F, double G, double H, double I)
    {
        public static Homography? ToQuad(BoxCorners q)
        {
            double x0 = q.TopLeft.X, y0 = q.TopLeft.Y, x1 = q.TopRight.X, y1 = q.TopRight.Y, x2 = q.BottomRight.X, y2 = q.BottomRight.Y, x3 = q.BottomLeft.X, y3 = q.BottomLeft.Y;
            double dx1 = x1 - x2, dx2 = x3 - x2, dx3 = x0 - x1 + x2 - x3;
            double dy1 = y1 - y2, dy2 = y3 - y2, dy3 = y0 - y1 + y2 - y3;
            var det = dx1 * dy2 - dx2 * dy1;
            if (!(Math.Abs(det) > 1e-9))
                return null;
            var g = (dx3 * dy2 - dx2 * dy3) / det;
            var h = (dx1 * dy3 - dx3 * dy1) / det;
            return new Homography(x1 - x0 + g * x1, x3 - x0 + h * x3, x0, y1 - y0 + g * y1, y3 - y0 + h * y3, y0, g, h, 1.0);
        }

        public Point2d Map(double u, double v)
        {
            var (x, y) = MapXY(u, v);
            return new Point2d(x, y);
        }

        public (double X, double Y) MapXY(double u, double v)
        {
            var w = G * u + H * v + I;
            return ((A * u + B * v + C) / w, (D * u + E * v + F) / w);
        }

        public Homography? Inverse()
        {
            var a = E * I - F * H;
            var b = C * H - B * I;
            var c = B * F - C * E;
            var d = F * G - D * I;
            var e = A * I - C * G;
            var f = C * D - A * F;
            var g = D * H - E * G;
            var h = B * G - A * H;
            var i = A * E - B * D;
            var det = A * a + B * d + C * g;
            if (!(Math.Abs(det) > 1e-12))
                return null;
            return new Homography(a, b, c, d, e, f, g, h, i);
        }
    }
}
