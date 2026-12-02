using Iris.Core.Overlay;

namespace Iris.Core.Pipeline;

public static class BoxMath
{
    public static double Overlap(PixelRect a, PixelRect b)
    {
        var iw = Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X);
        var ih = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Y, b.Y);
        if (iw <= 0 || ih <= 0)
            return 0.0;
        var inter = iw * ih;
        return inter / (a.Width * a.Height + b.Width * b.Height - inter);
    }
}
