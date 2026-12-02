using System.Text.RegularExpressions;

namespace Iris.Core.Detection;

public static class DistanceFormat
{
    public const string Alphabet = "0123456789.kms[]/- ";
    static readonly Regex Fmt = new(@"^\d{1,4}\.\d(k?m)( \[-?\d{1,4}m/s\])?$", RegexOptions.CultureInvariant);
    static readonly Dictionary<(int, char), int> Edges = Build();
    static readonly HashSet<int> Final = new() { 8, 19 };

    static Dictionary<(int, char), int> Build()
    {
        var e = new Dictionary<(int, char), int>();
        const string D = "0123456789";
        for (int i = 0; i < 4; i++) foreach (var d in D) e[(i, d)] = i + 1;
        for (int i = 1; i < 5; i++) e[(i, '.')] = 5;
        foreach (var d in D) e[(5, d)] = 6;
        e[(6, 'k')] = 7; e[(6, 'm')] = 8; e[(7, 'm')] = 8; e[(8, ' ')] = 9; e[(9, '[')] = 10; e[(10, '-')] = 11;
        foreach (var d in D) { e[(10, d)] = 12; e[(11, d)] = 12; e[(12, d)] = 13; e[(13, d)] = 14; e[(14, d)] = 15; }
        foreach (var n in new[] { 12, 13, 14, 15 }) e[(n, 'm')] = 16;
        e[(16, '/')] = 17; e[(17, 's')] = 18; e[(18, ']')] = 19;
        return e;
    }

    static readonly Regex DistancePartFmt = new(@"^\d{1,4}\.\d(k?m)$", RegexOptions.CultureInvariant);

    public static int DistancePartLength(string text)
    {
        var end = text.IndexOfAny([' ', '(', '[']);
        return end < 0 ? text.Length : end;
    }

    public static bool IsDistancePart(string text) => DistancePartFmt.IsMatch(text[..DistancePartLength(text)]);

    public static (string? Text, string How) Text(float[] lp, int T, int C, string alpha)
    {
        var g = string.Concat(PixelCtc.Greedy(lp, T, C).Select(k => alpha[k - 1]));
        if (Fmt.IsMatch(g)) return (g, "greedy");
        return (Constrained(lp, T, C, alpha), "constrained");
    }

    public static string? Constrained(float[] lp, int T, int C, string alpha, int beam = 60)
    {
        var st = new List<(int N, int Last, float Sc, string Tx)> { (0, 0, 0f, "") };
        for (int t = 0; t < T; t++)
        {
            var index = new Dictionary<(int, int), int>();
            var nx = new List<(int N, int Last, float Sc, string Tx)>();
            void Offer(int n, int last, float sc, string tx)
            {
                if (!index.TryGetValue((n, last), out var i)) { index[(n, last)] = nx.Count; nx.Add((n, last, sc, tx)); }
                else if (nx[i].Sc < sc) nx[i] = (n, last, sc, tx);
            }
            int o = t * C;
            foreach (var (n, last, sc, tx) in st)
            {
                Offer(n, 0, (float)(sc + lp[o]), tx);
                if (last != 0) Offer(n, last, (float)(sc + lp[o + last]), tx);
                for (int k = 1; k <= alpha.Length; k++)
                {
                    if (k == last || !Edges.TryGetValue((n, alpha[k - 1]), out var m)) continue;
                    Offer(m, k, (float)(sc + lp[o + k]), tx + alpha[k - 1]);
                }
            }
            st = nx.OrderByDescending(s => s.Sc).Take(beam).ToList();
        }
        string? best = null; float bs = float.NegativeInfinity;
        foreach (var s in st)
        {
            if (!Final.Contains(s.N)) continue;
            if (best is null || s.Sc > bs || (s.Sc == bs && string.CompareOrdinal(s.Tx, best) > 0)) { best = s.Tx; bs = s.Sc; }
        }
        return best;
    }
}
