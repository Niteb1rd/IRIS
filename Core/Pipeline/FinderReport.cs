using Iris.Core.Config;
using Iris.Core.Detection;
using Iris.Core.Overlay;
using OpenCvSharp;

namespace Iris.Core.Pipeline;

public readonly record struct PassMarker(int Id, PixelRect Line, PlateStatus Status, double LineMs, string? Name = null, PixelRect? NameBox = null, double NameBoxMs = double.NaN);

public static class FinderReport
{
    private static readonly string[] RowNames = ["r1", "r2", "r3"];

    public static void Write(ITraceSink trace, double nowMs, Mat image, Rect origin, long sequence, double frameMs, int windowHeight, string? finderName, double tau,
        double lineAt1440, IReadOnlyList<FinderCandidate> found, IReadOnlyList<PixelRect> boxes, IReadOnlyList<int> still, double ms, IReadOnlyList<PassMarker> markers)
    {
        double originX = origin.X, originY = origin.Y;
        var lineUnit = lineAt1440 * windowHeight / 1440.0;
        if (trace.Line(nowMs, "scn", "find") is { } line)
        {
            line.Int("seq", sequence).Num("fms", frameMs).Int("winH", windowHeight).Str("finder", finderName).Num("tau", tau, 3)
                .Num("ms", ms, 1).Int("n", found.Count).Int("markers", markers.Count).Array("c");
            for (var i = 0; i < found.Count; i++)
            {
                var c = found[i];
                line.Item().Num("s", c.Score, 3).Box("b", boxes[i]).Bool("sg", c.SpeedGroup).Int("rows", c.Rows).Num("nt", c.NameTop + originY, 1).Num("dr", c.DistRight + originX, 1)
                    .Int("mid", MarkerAt(markers, boxes[i])).Int("still", still[i]).Num("bg", PlateBackground.Measure(image, c.X, c.Y, c.W, c.H) ?? double.NaN, 0);
                if (c.RowEdges is { Length: > 0 } edges)
                {
                    var ends = 0;
                    for (var k = 0; k < edges.Length && k < RowNames.Length; k++)
                    {
                        var e = edges[k];
                        line.Box(RowNames[k], new PixelRect(e.Left + originX, e.Cap + originY, e.Right - e.Left + 1, lineUnit));
                        ends |= (e.LeftFound ? 1 : 0) << (2 * k) | (e.RightFound ? 2 : 0) << (2 * k);
                    }

                    line.Int("ends", ends);
                }
            }

            trace.Write(line.EndArray().Text());
        }

        if (trace.Line(nowMs, "scn", "markers") is { } list)
        {
            list.Int("seq", sequence).Num("fms", frameMs).Array("m");
            foreach (var m in markers)
            {
                list.Item().Int("mid", m.Id).Box("b", m.Line).Num("lms", m.LineMs).Str("st", m.Status.ToString()).Bool("found", Overlaps(boxes, m.Line));
                if (m.NameBox is { } nameBox)
                    list.Str("name", m.Name).Box("nb", nameBox).Num("nbms", m.NameBoxMs);
            }

            trace.Write(list.EndArray().Text());
        }
    }

    private static int MarkerAt(IReadOnlyList<PassMarker> markers, PixelRect box)
    {
        foreach (var marker in markers)
        {
            if (SameLine(marker.Line, box))
                return marker.Id;
        }

        return 0;
    }

    private static bool Overlaps(IReadOnlyList<PixelRect> boxes, PixelRect line)
    {
        foreach (var box in boxes)
        {
            if (SameLine(line, box))
                return true;
        }

        return false;
    }

    private static bool SameLine(PixelRect a, PixelRect b)
    {
        var sharedRows = Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y);
        var sharedColumns = Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X);
        return sharedRows >= 0.5 * Math.Min(a.Height, b.Height) && sharedColumns > 0.0;
    }
}
