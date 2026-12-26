using Iris.Core.Detection;

namespace Iris.Core.Assay;

public readonly record struct AssayFind(double Score, double CentreX, double CentreY, double Bar);

public readonly record struct AssayKeypoint(double X, double Y, double Score);

public readonly record struct AssayBox(int Class, double Score, double CentreX, double CentreY, double Width, double Height);

public static class AssayDecode
{
    public const int Heading = 0, Rock = 1, Label = 2, Value = 3, Word = 4, Percent = 5, Material = 6, Quality = 7;

    public const int FieldClasses = 8, PanelPoints = 8;

    public const double SameFindShare = 0.25;

    private const double LeastSameBar = 1e-6;

    public const double SameBoxDownShare = 0.5, SameBoxAcrossWidth = 0.25, SameBoxAcrossHeight = 0.5;

    private const double LeastLog = -4.0, MostBarLog = 4.0, MostBoxLog = 5.0;

    public static List<AssayFind> Finds(PixelTensor head, int strideY, int strideX, double unit, double scale, double tau, int most)
    {
        if (head.C != FinderFile.AssayFinderHeads.Length)
            throw new ArgumentException("not the assay finder's heads");
        var kept = new List<AssayFind>();
        foreach (var (score, y, x) in Peaks(head, 0, tau))
        {
            double centreX = (x + 0.5 + head.At(1, y, x)) * strideX - 0.5, centreY = (y + 0.5 + head.At(2, y, x)) * strideY - 0.5;
            var find = new AssayFind(score, (centreX + 0.5) * scale - 0.5, (centreY + 0.5) * scale - 0.5,
                unit * Math.Exp(Math.Clamp((double)head.At(3, y, x), LeastLog, MostBarLog)) * scale);
            var again = false;
            foreach (var other in kept)
                again |= !(Math.Sqrt(Square(find.CentreX - other.CentreX) + Square(find.CentreY - other.CentreY)) > SameFindShare * Math.Max(find.Bar, LeastSameBar));
            if (again)
                continue;
            kept.Add(find);
            if (kept.Count == most)
                break;
        }

        return kept;
    }

    public static AssayKeypoint[] Points(PixelTensor head, int strideY, int strideX)
    {
        if (head.C != FinderFile.AssayPointHeads.Length)
            throw new ArgumentException("not the assay point finder's heads");
        var points = new AssayKeypoint[PanelPoints];
        for (var k = 0; k < PanelPoints; k++)
        {
            var best = float.NegativeInfinity;
            int bestY = 0, bestX = 0;
            for (var y = 0; y < head.H; y++)
            {
                for (var x = 0; x < head.W; x++)
                {
                    var score = Sigmoid(head.At(k, y, x));
                    if (score > best)
                    {
                        best = score;
                        bestY = y;
                        bestX = x;
                    }
                }
            }

            points[k] = new AssayKeypoint((bestX + 0.5 + head.At(PanelPoints + 2 * k, bestY, bestX)) * strideX - 0.5,
                (bestY + 0.5 + head.At(PanelPoints + 2 * k + 1, bestY, bestX)) * strideY - 0.5, best);
        }

        return points;
    }

    public static List<AssayBox> Fields(PixelTensor head, int strideY, int strideX, double unit, double tau)
    {
        if (head.C != FinderFile.AssayFieldHeads.Length)
            throw new ArgumentException("not the assay field finder's heads");
        var all = new List<AssayBox>();
        for (var k = 0; k < FieldClasses; k++)
        {
            foreach (var (score, y, x) in Peaks(head, k, tau))
            {
                all.Add(new AssayBox(k, score, (x + 0.5 + head.At(FieldClasses + 2, y, x)) * strideX - 0.5, (y + 0.5 + head.At(FieldClasses + 3, y, x)) * strideY - 0.5,
                    unit * Math.Exp(Math.Clamp((double)head.At(FieldClasses, y, x), LeastLog, MostBoxLog)),
                    unit * Math.Exp(Math.Clamp((double)head.At(FieldClasses + 1, y, x), LeastLog, MostBoxLog))));
            }
        }

        var order = StableByScore(all, b => b.Score);
        var kept = new List<AssayBox>();
        foreach (var box in order)
        {
            var again = false;
            foreach (var other in kept)
            {
                again |= !(Math.Abs(box.CentreY - other.CentreY) > SameBoxDownShare * other.Height
                    || Math.Abs(box.CentreX - other.CentreX) > Math.Max(SameBoxAcrossWidth * other.Width, SameBoxAcrossHeight * other.Height));
            }

            if (!again)
                kept.Add(box);
        }

        return kept;
    }

    private static List<(double Score, int Y, int X)> Peaks(PixelTensor head, int map, double tau)
    {
        int rows = head.H, columns = head.W;
        var score = new float[rows * columns];
        for (var y = 0; y < rows; y++)
        {
            for (var x = 0; x < columns; x++)
                score[y * columns + x] = Sigmoid(head.At(map, y, x));
        }

        var peaks = new List<(double Score, int Y, int X)>();
        for (var y = 0; y < rows; y++)
        {
            for (var x = 0; x < columns; x++)
            {
                var s = score[y * columns + x];
                if (!(s >= tau))
                    continue;
                var peak = true;
                for (var b = Math.Max(y - 1, 0); b <= Math.Min(y + 1, rows - 1) && peak; b++)
                {
                    for (var a = Math.Max(x - 1, 0); a <= Math.Min(x + 1, columns - 1); a++)
                        peak &= !(score[b * columns + a] > s);
                }

                if (peak)
                    peaks.Add((s, y, x));
            }
        }

        return StableByScore(peaks, p => p.Score);
    }

    private static List<T> StableByScore<T>(List<T> items, Func<T, double> score)
    {
        var order = new int[items.Count];
        for (var i = 0; i < order.Length; i++)
            order[i] = i;
        Array.Sort(order, (a, b) =>
        {
            var byScore = score(items[b]).CompareTo(score(items[a]));
            return byScore != 0 ? byScore : a.CompareTo(b);
        });
        var sorted = new List<T>(items.Count);
        foreach (var i in order)
            sorted.Add(items[i]);
        return sorted;
    }

    private static float Sigmoid(float v) => 1f / (1f + MathF.Exp(-v));

    private static double Square(double v) => v * v;
}
