namespace Iris.Core.Assay;

public readonly record struct AssayPoint(double X, double Y);

public sealed record AssayPanel(double[] ToScreen, int Width, int Height, double Scale, double Bar)
{
    public AssayPoint Screen(double x, double y) => AssayFrame.Warp(ToScreen, x, y);
}

public sealed record AssayCrop(double[] ToScreen, int Width, int Height, double Start, double Line, double Unit);

public static class AssayFrame
{
    public static IReadOnlyList<AssayPoint> Model { get; } = Array.AsReadOnly(new AssayPoint[]
    {
        new(0, 0), new(0.89, 0), new(0, 0.833), new(0.89, 0.833), new(0, 0.924), new(1, 0.924), new(1, 0.996), new(0, 0.996),
    });

    public const double Left = -0.12, Right = 1.12, Top = -0.16, Bottom = 1.73, BasePx = 380.0;

    public const double MostEnlarged = 3.0;

    public const double LeastBar = 20.0, MostBar = 4000.0;

    private const double LeastReach = 1e-6, LeastFront = 1e-9;

    public const double LeastFrameArea = 1e-6;

    public const double PointCropAcross = 1.0, PointCropDown = 1.27;

    public const int PointCropWidth = 352, PointCropHeight = 448;

    public const double CropMarginAcross = 1.0, CropMarginDown = 0.5, CropAimPx = 16.0, CropLeastFactor = 1.0, CropMostFactor = 3.0;

    public const int CropLeastPx = 8, CropMostWidth = 4096, CropMostHeight = 512;

    public static AssayPoint Warp(double[] m, double x, double y)
    {
        var w = m[6] * x + m[7] * y + m[8];
        return new AssayPoint((m[0] * x + m[1] * y + m[2]) / w, (m[3] * x + m[4] * y + m[5]) / w);
    }

    public static double[] Multiply(double[] a, double[] b)
    {
        var r = new double[9];
        for (var i = 0; i < 3; i++)
        {
            for (var j = 0; j < 3; j++)
                r[i * 3 + j] = a[i * 3] * b[j] + a[i * 3 + 1] * b[3 + j] + a[i * 3 + 2] * b[6 + j];
        }

        return r;
    }

    public static double BarOf(IReadOnlyList<AssayPoint> points) =>
        (Distance(points[5], points[4]) + Distance(points[6], points[7])) / 2.0;

    public static double TurnOf(IReadOnlyList<AssayPoint> points) =>
        Math.Atan2(points[1].Y - points[0].Y, points[1].X - points[0].X) * 180.0 / Math.PI;

    public static (int X, int Y, int Width, int Height) PointRect(double centreX, double centreY, double bar)
    {
        int x0 = Whole(centreX - PointCropAcross * bar + 0.5), x1 = Whole(centreX + PointCropAcross * bar + 0.5);
        int y0 = Whole(centreY - PointCropDown * bar + 0.5), y1 = Whole(centreY + PointCropDown * bar + 0.5);
        return (x0, y0, Math.Max(x1 - x0, CropLeastPx), Math.Max(y1 - y0, CropLeastPx));
    }

    public static AssayPoint FromPointCrop(double x, double y, (int X, int Y, int Width, int Height) rect) =>
        new((x + 0.5) * (rect.Width / (double)PointCropWidth) + rect.X - 0.5, (y + 0.5) * (rect.Height / (double)PointCropHeight) + rect.Y - 0.5);

    public static AssayPanel? Fit(IReadOnlyList<AssayPoint> points)
    {
        if (points.Count != Model.Count)
            throw new ArgumentException("rule K2 takes the eight points");
        double cx = 0, cy = 0;
        foreach (var p in points)
        {
            cx += p.X;
            cy += p.Y;
        }

        cx /= points.Count;
        cy /= points.Count;
        var reach = LeastReach;
        foreach (var p in points)
            reach = Math.Max(reach, Math.Max(Math.Abs(p.X - cx), Math.Abs(p.Y - cy)));
        if (!double.IsFinite(reach))
            return null;
        var to = new AssayPoint[points.Count];
        for (var i = 0; i < to.Length; i++)
            to[i] = new AssayPoint((points[i].X - cx) / reach, (points[i].Y - cy) / reach);
        if (AssayHomography.Fit(Model, to) is not { } unit)
            return null;
        var model = Multiply(new[] { reach, 0, cx, 0, reach, cy, 0, 0, 1.0 }, unit);
        var on = new AssayPoint[Model.Count];
        for (var i = 0; i < on.Length; i++)
            on[i] = Warp(model, Model[i].X, Model[i].Y);
        var bar = BarOf(on);
        if (!double.IsFinite(bar) || !(bar >= LeastBar && bar <= MostBar))
            return null;
        var scale = Math.Min(Math.Max(BasePx, bar), MostEnlarged * bar);
        int width = Whole((Right - Left) * scale), height = Whole((Bottom - Top) * scale);
        var toScreen = Multiply(model, new[] { 1 / scale, 0, Left + 0.5 / scale, 0, 1 / scale, Top + 0.5 / scale, 0, 0, 1.0 });
        var front = 0;
        foreach (var (x, y) in new[] { (0, 0), (width, 0), (0, height), (width, height) })
        {
            var w = toScreen[6] * x + toScreen[7] * y + toScreen[8];
            front += w > LeastFront ? 1 : w < -LeastFront ? -1 : 0;
        }

        if (Math.Abs(front) != 4)
            return null;
        AssayPoint a = Warp(toScreen, 0, 0), b = Warp(toScreen, width, 0), c = Warp(toScreen, width, height), d = Warp(toScreen, 0, height);
        var area = 0.5 * Math.Abs(a.X * b.Y - b.X * a.Y + b.X * c.Y - c.X * b.Y + c.X * d.Y - d.X * c.Y + d.X * a.Y - a.X * d.Y);
        return area >= LeastFrameArea * bar * bar ? new AssayPanel(toScreen, width, height, scale, bar) : null;
    }

    public static double Residual(IReadOnlyList<AssayPoint> points, AssayPanel panel)
    {
        var sum = 0.0;
        for (var i = 0; i < Model.Count; i++)
        {
            var at = panel.Screen((Model[i].X - Left) * panel.Scale - 0.5, (Model[i].Y - Top) * panel.Scale - 0.5);
            double dx = points[i].X - at.X, dy = points[i].Y - at.Y;
            sum += dx * dx + dy * dy;
        }

        return Math.Sqrt(sum / Model.Count) / panel.Bar;
    }

    public static AssayCrop CropOf(AssayPanel panel, double centreX, double centreY, double width, double height)
    {
        AssayPoint top = panel.Screen(centreX, centreY - height / 2), bottom = panel.Screen(centreX, centreY + height / 2);
        var onScreen = Distance(bottom, top);
        var factor = Math.Min(Math.Max(CropAimPx / Math.Max(onScreen, 1e-3), CropLeastFactor), CropMostFactor);
        var r = onScreen * factor / height;
        var wide = Math.Max(Whole((width + 2 * CropMarginAcross * height) * r), CropLeastPx);
        var tall = Math.Max(Whole((1 + 2 * CropMarginDown) * height * r), CropLeastPx);
        double x0 = centreX - width / 2 - CropMarginAcross * height, y0 = centreY - (0.5 + CropMarginDown) * height;
        var toScreen = Multiply(panel.ToScreen, new[] { 1 / r, 0, x0 + 0.5 / r, 0, 1 / r, y0 + 0.5 / r, 0, 0, 1.0 });
        return new AssayCrop(toScreen, Math.Min(wide, CropMostWidth), Math.Min(tall, CropMostHeight), CropMarginAcross * height * r - 0.5,
            (0.5 + CropMarginDown) * height * r - 0.5, height * r);
    }

    private static double Distance(AssayPoint a, AssayPoint b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    private static int Whole(double v) => (int)Math.Round(v, MidpointRounding.ToEven);
}
