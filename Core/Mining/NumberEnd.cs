using OpenCvSharp;

namespace Iris.Core.Mining;

public enum EndSource
{
    Keypoint,
    SecondChance,
    Guess,
}

public static class NumberEnd
{
    public const double NearSymbols = 0.5;
    public const double FarSymbols = 8.0;
    public const double AcrossSymbols = 0.5;

    public static (Point2d End, EndSource Source) Of(MiningCandidate symbol, MiningFind find, Point2d row, double symbolTau, double endTau, double secondTau)
    {
        var centre = symbol.Pin.Centre;
        var height = symbol.Pin.Height;
        var limit = double.PositiveInfinity;
        var nearest = double.PositiveInfinity;
        foreach (var other in find.Candidates)
        {
            var (along, across) = Frame(other.Pin.Centre, centre, row);
            if (other.Score >= symbolTau && along > symbol.Pin.Width / 2.0 && Math.Abs(across) <= AcrossSymbols * height && along < nearest)
            {
                nearest = along;
                limit = along - other.Pin.Width / 2.0;
            }
        }

        foreach (var (tau, source) in new[] { (endTau, EndSource.Keypoint), (secondTau, EndSource.SecondChance) })
        {
            MiningEndPeak? farthest = null;
            var reach = double.NegativeInfinity;
            foreach (var peak in find.Ends)
            {
                var (along, across) = Frame(peak.At, centre, row);
                if (peak.Score >= tau && along >= NearSymbols * height && along <= FarSymbols * height && Math.Abs(across) <= AcrossSymbols * height
                    && along <= limit && along > reach)
                {
                    reach = along;
                    farthest = peak;
                }
            }

            if (farthest is { } end)
                return (end.At, source);
        }

        return (symbol.End, EndSource.Guess);
    }

    private static (double Along, double Across) Frame(Point2d point, Point2d centre, Point2d row)
    {
        var dx = point.X - centre.X;
        var dy = point.Y - centre.Y;
        return (dx * row.X + dy * row.Y, dy * row.X - dx * row.Y);
    }
}
