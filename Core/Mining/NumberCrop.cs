using OpenCvSharp;

namespace Iris.Core.Mining;

public sealed record NumberCrop
{
    public const double DigitShare = 0.518;

    public const double DropShare = 0.059;

    public const double MarginDigits = 3.0;

    public const double PositionStep = 8.0;

    public const double AimDigitPx = 16.0;

    public const double MaxFactor = 3.0;

    public const double StraightenDegrees = 5.0;

    public const double LeastDigitPx = 1.5;

    public bool Straightened { get; init; }

    public double Turn { get; init; }

    public double Slant { get; init; }

    public double Start { get; init; }

    public double End { get; init; }

    public double Line { get; init; }

    public double Digit { get; init; }

    public int Left { get; init; }

    public int Top { get; init; }

    public int Right { get; init; }

    public int Bottom { get; init; }

    public int Width { get; init; }

    public int Height { get; init; }

    public double FactorX => Width / (double)(Right - Left);

    public double FactorY => Height / (double)(Bottom - Top);

    public double StartX => (Start - Left + 0.5) * FactorX - 0.5;

    public double LineY => (Line - Top + 0.5) * FactorY - 0.5;

    public double DigitHeight => Digit * FactorY;

    private double[]? ToPicture { get; init; }

    public static NumberCrop? Plan(MiningPin symbol, Point2d end, Point2d origin, int windowWidth, int windowHeight, double fovDegrees, double elevationDegrees)
    {
        double cx = symbol.Centre.X, cy = symbol.Centre.Y, endX = end.X, endY = end.Y;
        var place = new Point2d(origin.X + cx, origin.Y + cy);
        var focal = HudView.FocalFromFov(fovDegrees, windowHeight);
        var (turn, slant) = HudView.TurnSlant(place, windowWidth, windowHeight, focal, elevationDegrees) ?? (0.0, 0.0);
        double[]? toPicture = null;
        if ((Math.Abs(turn) >= StraightenDegrees || Math.Abs(slant) >= StraightenDegrees)
            && HudView.Rectify(place, windowWidth, windowHeight, focal, elevationDegrees) is { } rectify)
        {
            toPicture = Shifted(rectify, -origin.X, -origin.Y, -cx, -cy);
            if (Inverse(toPicture) is not { } inverse)
                return null;
            var unit = inverse[6] * cx + inverse[7] * cy + inverse[8];
            if (!(Math.Abs(unit) > 0.0) || !double.IsFinite(unit))
                return null;
            if (Front(Array.ConvertAll(inverse, v => v / unit), endX, endY) is not { } framed)
                return null;
            (endX, endY) = (framed.X, framed.Y);
        }

        var digit = DigitShare * symbol.Height;
        if (!double.IsFinite(digit) || !double.IsFinite(symbol.Width) || !double.IsFinite(endX) || !double.IsFinite(endY) || !double.IsFinite(cx)
            || !double.IsFinite(cy) || !(digit >= LeastDigitPx))
            return null;
        var start = cx + symbol.Width / 2.0;
        var bandEnd = Math.Max(endX, start);
        var line = cy + DropShare * symbol.Height;
        var left = Math.Round(start - MarginDigits * digit + 0.5);
        var top = Math.Round(line - (MarginDigits + 0.5) * digit + 0.5);
        var right = Math.Round(bandEnd + MarginDigits * digit + 0.5);
        var bottom = Math.Round(line + (MarginDigits + 0.5) * digit + 0.5);
        if (!(Math.Abs(left) < 1e6) || !(Math.Abs(top) < 1e6) || !(right > left) || !(bottom > top) || !(right - left < 1e5) || !(bottom - top < 1e5))
            return null;
        var factor = Math.Clamp(AimDigitPx / digit, 1.0, MaxFactor);
        return new NumberCrop
        {
            Straightened = toPicture is not null, Turn = turn, Slant = slant, Start = start, End = bandEnd, Line = line, Digit = digit,
            Left = (int)left, Top = (int)top, Right = (int)right, Bottom = (int)bottom,
            Width = (int)Math.Floor((right - left) * factor + 0.5), Height = (int)Math.Floor((bottom - top) * factor + 0.5),
            ToPicture = toPicture,
        };
    }

    public Point2d InPicture(double x, double y) => ToPicture is { } m && Apply(m, x, y) is { } p ? p : new Point2d(x, y);

    public Point2d[] Band() =>
    [
        InPicture(Start, Line - Digit / 2.0), InPicture(End, Line - Digit / 2.0), InPicture(End, Line + Digit / 2.0), InPicture(Start, Line + Digit / 2.0),
    ];

    public bool BandInside(int width, int height)
    {
        foreach (var p in Band())
        {
            if (!(p.X >= 0.0) || !(p.X <= width - 1) || !(p.Y >= 0.0) || !(p.Y <= height - 1))
                return false;
        }

        return true;
    }

    public bool Cut(Mat image, Mat native, Mat into)
    {
        if (image.Empty() || Width < 1 || Height < 1)
            return false;
        var size = new Size(Width, Height);
        if (ToPicture is { } m)
        {
            double fx = FactorX, fy = FactorY;
            var shiftX = Left + 0.5 / fx - 0.5;
            var shiftY = Top + 0.5 / fy - 0.5;
            using var map = new Mat(3, 3, MatType.CV_64FC1);
            for (var r = 0; r < 3; r++)
            {
                map.Set(r, 0, m[3 * r] / fx);
                map.Set(r, 1, m[3 * r + 1] / fy);
                map.Set(r, 2, m[3 * r] * shiftX + m[3 * r + 1] * shiftY + m[3 * r + 2]);
            }

            Cv2.WarpPerspective(image, into, map, size, InterpolationFlags.Linear | InterpolationFlags.WarpInverseMap, BorderTypes.Replicate);
            return true;
        }

        int x0 = Math.Max(0, Left), y0 = Math.Max(0, Top), x1 = Math.Min(image.Cols, Right), y1 = Math.Min(image.Rows, Bottom);
        if (x1 <= x0 || y1 <= y0)
            return false;
        using var part = new Mat(image, new Rect(x0, y0, x1 - x0, y1 - y0));
        var whole = x0 == Left && y0 == Top && x1 == Right && y1 == Bottom;
        var same = Width == Right - Left && Height == Bottom - Top;
        if (whole && same)
        {
            part.CopyTo(into);
            return true;
        }

        var source = part;
        if (!whole)
        {
            Cv2.CopyMakeBorder(part, same ? into : native, y0 - Top, Bottom - y1, x0 - Left, Right - x1, BorderTypes.Replicate | BorderTypes.Isolated);
            if (same)
                return true;
            source = native;
        }

        Cv2.Resize(source, into, size, 0, 0, InterpolationFlags.Linear);
        return true;
    }

    public static byte PositionByte(int at, double from, double digitHeight) =>
        (byte)Math.Clamp(Math.Round(128 + PositionStep * (at - from) / digitHeight), 0.0, 255.0);

    private static double[] Shifted(double[] m, double ax, double ay, double bx, double by)
    {
        var r = new double[9];
        for (var c = 0; c < 3; c++)
        {
            r[c] = m[c] + ax * m[6 + c];
            r[3 + c] = m[3 + c] + ay * m[6 + c];
            r[6 + c] = m[6 + c];
        }

        for (var row = 0; row < 3; row++)
            r[3 * row + 2] = r[3 * row] * bx + r[3 * row + 1] * by + r[3 * row + 2];
        return r;
    }

    private static double[]? Inverse(double[] m)
    {
        var c0 = m[4] * m[8] - m[5] * m[7];
        var c1 = m[5] * m[6] - m[3] * m[8];
        var c2 = m[3] * m[7] - m[4] * m[6];
        var det = m[0] * c0 + m[1] * c1 + m[2] * c2;
        if (!double.IsFinite(det) || det == 0.0)
            return null;
        return
        [
            c0 / det, (m[2] * m[7] - m[1] * m[8]) / det, (m[1] * m[5] - m[2] * m[4]) / det,
            c1 / det, (m[0] * m[8] - m[2] * m[6]) / det, (m[2] * m[3] - m[0] * m[5]) / det,
            c2 / det, (m[1] * m[6] - m[0] * m[7]) / det, (m[0] * m[4] - m[1] * m[3]) / det,
        ];
    }

    private static Point2d? Apply(double[] m, double x, double y)
    {
        var w = m[6] * x + m[7] * y + m[8];
        return w != 0.0 ? new Point2d((m[0] * x + m[1] * y + m[2]) / w, (m[3] * x + m[4] * y + m[5]) / w) : null;
    }

    private static Point2d? Front(double[] m, double x, double y)
    {
        var w = m[6] * x + m[7] * y + m[8];
        return w > 1e-6 ? new Point2d((m[0] * x + m[1] * y + m[2]) / w, (m[3] * x + m[4] * y + m[5]) / w) : null;
    }
}
