using OpenCvSharp;

namespace Iris.Core.Pipeline;

public static class CompareSample
{
    public const int MaxWidth = 512;
    public const int MaxHeight = 256;

    public static Rect Of(Rect scan)
    {
        var width = Math.Min(scan.Width, MaxWidth);
        var height = Math.Min(scan.Height, MaxHeight);
        return new Rect(scan.X + (scan.Width - width) / 2, scan.Y + (scan.Height - height) / 2, width, height);
    }

    public static int FirstByte(int offset, int pitch, Rect region, Rect part) => offset + (part.Y - region.Y) * pitch + (part.X - region.X) * 4;
}
