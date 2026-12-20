using OpenCvSharp;

namespace Iris.Core.Mining;

public static class HudView
{
    public static double FocalFromFov(double verticalFovDegrees, int windowHeight) =>
        windowHeight / 2.0 / Math.Tan(verticalFovDegrees * Math.PI / 360.0);

    public static BoxCorners? Box(Point2d centre, double length, double height, int windowWidth, int windowHeight, double focal, double elevationDegrees)
    {
        if (View.At(centre, windowWidth, windowHeight, focal, elevationDegrees) is not { } view)
            return null;
        var (u, v) = view.Axes();
        var lu = Math.Sqrt(u.X * u.X + u.Y * u.Y);
        var lv = Math.Sqrt(v.X * v.X + v.Y * v.Y);
        if (!(lu > 0.0) || !(lv > 0.0))
            return null;
        var a = length / 2.0 / lu;
        var b = height / 2.0 / lv;
        if (view.Project(-a, -b) is not { } tl || view.Project(a, -b) is not { } tr || view.Project(a, b) is not { } br || view.Project(-a, b) is not { } bl)
            return null;
        var box = new BoxCorners(tl, tr, br, bl);
        return box.Offset(centre.X - box.Centre.X, centre.Y - box.Centre.Y);
    }

    public static Point2d RowDirection(Point2d at, int windowWidth, int windowHeight, double focal, double elevationDegrees)
    {
        if (View.At(at, windowWidth, windowHeight, focal, elevationDegrees) is not { } view)
            return new Point2d(1.0, 0.0);
        var (u, _) = view.Axes();
        var length = Math.Sqrt(u.X * u.X + u.Y * u.Y);
        return length > 0.0 ? new Point2d(u.X / length, u.Y / length) : new Point2d(1.0, 0.0);
    }

    public static (double Turn, double Slant)? TurnSlant(Point2d at, int windowWidth, int windowHeight, double focal, double elevationDegrees)
    {
        if (View.At(at, windowWidth, windowHeight, focal, elevationDegrees) is not { } view)
            return null;
        var (u, v) = view.Axes();
        if ((u.X == 0.0 && u.Y == 0.0) || (v.X == 0.0 && v.Y == 0.0))
            return null;
        var turn = Math.Atan2(u.Y, u.X) * 180.0 / Math.PI;
        var (px, py) = (-u.Y, u.X);
        return (turn, Math.Atan2(px * v.Y - py * v.X, px * v.X + py * v.Y) * 180.0 / Math.PI);
    }

    public static double[]? Rectify(Point2d at, int windowWidth, int windowHeight, double focal, double elevationDegrees)
    {
        if (View.At(at, windowWidth, windowHeight, focal, elevationDegrees) is not { } view)
            return null;
        var (u, v) = view.Axes();
        var lu = Math.Sqrt(u.X * u.X + u.Y * u.Y);
        var lv = Math.Sqrt(v.X * v.X + v.Y * v.Y);
        if (!(lu > 0.0) || !(lv > 0.0))
            return null;
        var w0 = view.R20 / lu;
        var w1 = view.R21 / lv;
        var w2 = view.R22 - view.T * view.R21;
        if (!(w2 > 1e-6))
            return null;
        var x0 = view.F * view.R00 / lu + view.Cx * w0;
        var x1 = view.Cx * w1;
        var x2 = view.F * view.R02 + view.Cx * w2;
        var y0 = view.F * view.R10 / lu + view.Cy * w0;
        var y1 = view.F * view.R11 / lv + view.Cy * w1;
        var y2 = view.F * (view.R12 - view.T * view.R11) + view.Cy * w2;
        return [x0 / w2, x1 / w2, x2 / w2, y0 / w2, y1 / w2, y2 / w2, w0 / w2, w1 / w2, 1.0];
    }

    private readonly record struct View(double Cx, double Cy, double F, double T, double R00, double R02, double R10, double R11, double R12, double R20, double R21, double R22)
    {
        public static View? At(Point2d at, int windowWidth, int windowHeight, double focal, double elevationDegrees)
        {
            if (windowWidth <= 0 || windowHeight <= 0 || !(focal > 0.0) || !double.IsFinite(at.X) || !double.IsFinite(at.Y))
                return null;
            var cx = windowWidth / 2.0;
            var cy = windowHeight / 2.0;
            var dx = (at.X - cx) / focal;
            var dy = (at.Y - cy) / focal;
            var dz = 1.0;
            var n = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            dx /= n;
            dy /= n;
            dz /= n;
            var t = Math.Tan(elevationDegrees * Math.PI / 180.0);
            var py = -t / Math.Sqrt(t * t + 1.0);

            var r = Math.Sqrt(dy * dy + dz * dz);
            var phi = Math.Atan2(dz, dy);
            var a = Math.Acos(Math.Clamp(py / r, -1.0, 1.0));
            double? pitch = null;
            foreach (var candidate in new[] { a - phi, -a - phi })
            {
                var p = Math.IEEERemainder(candidate, 2.0 * Math.PI);
                if (Math.Sin(p) * dy + Math.Cos(p) * dz <= 0.0)
                    continue;
                if (pitch is null || Math.Abs(p) < Math.Abs(pitch.Value))
                    pitch = p;
            }
            if (pitch is not { } pp)
                return null;
            var (sp, cp) = (Math.Sin(pp), Math.Cos(pp));
            var yaw = -Math.Atan2(dx, sp * dy + cp * dz);
            var (sy, cyw) = (Math.Sin(yaw), Math.Cos(yaw));
            return new View(cx, cy, focal, t, cyw, -sy, sy * sp, cp, cyw * sp, sy * cp, -sp, cyw * cp);
        }

        public Point2d? Project(double u, double v)
        {
            var (x, y, z) = (u, v - T, 1.0);
            var vx = R00 * x + R02 * z;
            var vy = R10 * x + R11 * y + R12 * z;
            var vz = R20 * x + R21 * y + R22 * z;
            if (!(vz > 1e-6))
                return null;
            return new Point2d(Cx + F * vx / vz, Cy + F * vy / vz);
        }

        public (Point2d U, Point2d V) Axes()
        {
            const double e = 1e-4;
            var p0 = Project(0.0, 0.0);
            var pu = Project(e, 0.0);
            var pv = Project(0.0, e);
            if (p0 is not { } o || pu is not { } a || pv is not { } b)
                return (default, default);
            return (new Point2d((a.X - o.X) / e, (a.Y - o.Y) / e), new Point2d((b.X - o.X) / e, (b.Y - o.Y) / e));
        }
    }
}
