using OpenCvSharp;

namespace Iris.Core.Detection;

public static class RowColour
{
    public const double RingGapLines = 2.0 / 12.0;

    public const double RingLines = 0.5;

    public const double TextShare = 0.2;

    public const int MinRingPixels = 10;

    public const double TintShare = 0.5;

    public static PlateColorSettings Thresholds { get; } = new()
    {
        WhiteSaturation = 0.15, GreenSaturation = 0.25, GreenHueFrom = 80.0, GreenHueTo = 165.0, RedHueFrom = 330.0, RedHueTo = 20.0,
    };

    public static PlateColor? Classify(Mat image, Rect box, double lineHeight)
    {
        if (TextBgr(image, box, lineHeight) is not { } text)
            return null;
        var (hue, saturation) = HueSaturation(text.B, text.G, text.R);
        var colour = PlateColors.Classify(hue, saturation, Thresholds);
        return colour is PlateColor.Green or PlateColor.Red ? colour : PlateColor.White;
    }

    public static (double B, double G, double R)? Tint(Mat image, Rect box)
    {
        if (Pixels(image, Clip(image, box)) is not { Length: > 0 } px)
            return null;
        var largest = new int[256];
        foreach (var p in px)
            largest[Largest(p)]++;
        var cut = At(largest, Math.Min(px.Length - 1, (int)(px.Length * (1.0 - TintShare))));
        var (hb, hg, hr) = (new int[256], new int[256], new int[256]);
        var count = 0;
        foreach (var p in px)
        {
            if (Largest(p) < cut)
                continue;
            hb[p.Item0]++;
            hg[p.Item1]++;
            hr[p.Item2]++;
            count++;
        }

        double b = Median(hb, count), g = Median(hg, count), r = Median(hr, count);
        var mx = Math.Max(b, Math.Max(g, r));
        return mx <= 0 ? null : (b / mx, g / mx, r / mx);
    }

    private static (double B, double G, double R)? TextBgr(Mat image, Rect box, double lineHeight)
    {
        var inner = Clip(image, box);
        if (inner.Width <= 0 || inner.Height <= 0)
            return null;
        var gap = Math.Max(1, (int)Math.Round(RingGapLines * lineHeight));
        var reach = gap + Math.Max(1, (int)Math.Round(RingLines * lineHeight));
        var outer = Clip(image, new Rect(inner.X - reach, inner.Y - reach, inner.Width + 2 * reach, inner.Height + 2 * reach));
        var hole = Clip(image, new Rect(inner.X - gap, inner.Y - gap, inner.Width + 2 * gap, inner.Height + 2 * gap));
        if (Pixels(image, outer) is not { } around || Pixels(image, inner) is not { Length: > 0 } px)
            return null;
        var (hb, hg, hr) = (new int[256], new int[256], new int[256]);
        var ringCount = 0;
        for (var y = 0; y < outer.Height; y++)
        {
            for (var x = 0; x < outer.Width; x++)
            {
                if (hole.Contains(outer.X + x, outer.Y + y))
                    continue;
                var p = around[y * outer.Width + x];
                hb[p.Item0]++;
                hg[p.Item1]++;
                hr[p.Item2]++;
                ringCount++;
            }
        }

        if (ringCount < MinRingPixels)
            return null;
        int b2 = MedianTwice(hb, ringCount), g2 = MedianTwice(hg, ringCount), r2 = MedianTwice(hr, ringCount);
        int Far(Vec3b p) => Math.Max(Math.Abs(2 * p.Item0 - b2), Math.Max(Math.Abs(2 * p.Item1 - g2), Math.Abs(2 * p.Item2 - r2)));
        var far = new int[511];
        foreach (var p in px)
            far[Far(p)]++;
        var cut = At(far, Math.Min(px.Length - 1, (int)(px.Length * (1.0 - TextShare))));
        Array.Clear(hb);
        Array.Clear(hg);
        Array.Clear(hr);
        var count = 0;
        foreach (var p in px)
        {
            if (Far(p) < cut)
                continue;
            hb[p.Item0]++;
            hg[p.Item1]++;
            hr[p.Item2]++;
            count++;
        }

        return (Median(hb, count), Median(hg, count), Median(hr, count));
    }

    public static (double Hue, double Saturation) HueSaturation(double b, double g, double r)
    {
        var mx = Math.Max(r, Math.Max(g, b));
        var mn = Math.Min(r, Math.Min(g, b));
        var saturation = mx == 0 ? 0.0 : (mx - mn) / mx;
        double hue;
        if (mx == mn)
            hue = 0.0;
        else if (mx == r)
            hue = ((60.0 * ((g - b) / (mx - mn))) % 360.0 + 360.0) % 360.0;
        else if (mx == g)
            hue = 60.0 * ((b - r) / (mx - mn)) + 120.0;
        else
            hue = 60.0 * ((r - g) / (mx - mn)) + 240.0;
        return (hue, saturation);
    }

    private static int Largest(Vec3b p) => Math.Max(p.Item0, Math.Max(p.Item1, p.Item2));

    private static Rect Clip(Mat image, Rect box)
    {
        int x0 = Math.Max(0, box.X), y0 = Math.Max(0, box.Y), x1 = Math.Min(image.Cols, box.X + box.Width), y1 = Math.Min(image.Rows, box.Y + box.Height);
        return new Rect(x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
    }

    private static Vec3b[]? Pixels(Mat image, Rect box)
    {
        if (box.Width <= 0 || box.Height <= 0 || box.X < 0 || box.Y < 0 || box.X + box.Width > image.Cols || box.Y + box.Height > image.Rows
            || image.Depth() != MatType.CV_8U || image.Channels() is not (3 or 4))
            return null;
        using var part = new Mat(image, box);
        using var bgr = new Mat();
        if (part.Channels() == 4)
            Cv2.CvtColor(part, bgr, ColorConversionCodes.BGRA2BGR);
        else
            part.CopyTo(bgr);
        bgr.GetArray(out Vec3b[] data);
        return data;
    }

    private static int At(int[] histogram, int index)
    {
        var seen = 0;
        for (var v = 0; v < histogram.Length; v++)
        {
            seen += histogram[v];
            if (index < seen)
                return v;
        }

        return histogram.Length - 1;
    }

    private static double Median(int[] histogram, int count) => MedianTwice(histogram, count) / 2.0;

    private static int MedianTwice(int[] histogram, int count) =>
        count == 0 ? 0 : count % 2 == 1 ? 2 * At(histogram, count / 2) : At(histogram, count / 2 - 1) + At(histogram, count / 2);
}
