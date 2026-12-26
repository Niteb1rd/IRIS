namespace Iris.Core.Assay;

public readonly record struct AssayField(AssayBox Box, string? Text, double Margin);

public readonly record struct AssayRow(AssayField Material, AssayField? Quality);

public enum AssayListMiss
{
    None,

    Heading,

    NoRow,

    QualityMissing,

    QualityNoNumber,

    QualityUnsure,
}

public sealed record AssayList(AssayListMiss Miss, IReadOnlyList<int> Values, double Margin);

public static class AssayRules
{
    public const string FirstHeading = "SCAN RESULTS", SecondHeading = "COMPOSITION";

    public const string InertName = "INERT MATERIALS";

    public const int NameEdits = 2, InertRun = 5;

    public const double PitchShare = 0.091;

    public const int MostQuality = 1000;

    public static int Edits(string a, string b)
    {
        var previous = new int[b.Length + 1];
        var current = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
            previous[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= b.Length; j++)
                current[j] = Math.Min(Math.Min(previous[j] + 1, current[j - 1] + 1), previous[j - 1] + (a[i - 1] != b[j - 1] ? 1 : 0));
            (previous, current) = (current, previous);
        }

        return previous[b.Length];
    }

    public static string Bare(string text) => text.Replace(" ", string.Empty, StringComparison.Ordinal);

    public static bool IsInert(string text)
    {
        if (Edits(text, InertName) <= NameEdits)
            return true;
        string bare = Bare(text), name = Bare(InertName);
        for (var i = 0; i + InertRun <= bare.Length; i++)
        {
            if (name.Contains(bare.Substring(i, InertRun), StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    public static int? Number(string text)
    {
        if (text.Length is < 1 or > 4 || (text.Length > 1 && text[0] == '0'))
            return null;
        var value = 0;
        foreach (var c in text)
        {
            if (c is < '0' or > '9')
                return null;
            value = value * 10 + (c - '0');
        }

        return value <= MostQuality ? value : null;
    }

    public static AssayRead Merge(AssayRead first, AssayRead second) =>
        first.Text == second.Text ? new AssayRead(first.Text, Math.Max(first.Margin, second.Margin)) : new AssayRead(string.Empty, -1.0);

    public static (bool Found, double Below) Headings(IReadOnlyList<AssayField> fields)
    {
        List<AssayField> first = HeadingsLike(fields, FirstHeading), second = HeadingsLike(fields, SecondHeading);
        var any = false;
        var found = false;
        double most = double.NegativeInfinity, below = 0.0;
        foreach (var p in first)
        {
            foreach (var q in second)
            {
                if (p.Equals(q))
                    continue;
                any = true;
                if (!(q.Box.CentreY > p.Box.CentreY))
                    continue;
                var sum = p.Box.Score + q.Box.Score;
                if (!found || sum > most)
                {
                    found = true;
                    most = sum;
                    below = q.Box.CentreY;
                }
            }
        }

        if (any)
            return (found, below);
        if (second.Count > 0)
            return (true, second[0].Box.CentreY);
        return first.Count > 0 ? (true, first[0].Box.CentreY) : (false, 0.0);
    }

    public static int? HighestQuality(IReadOnlyList<AssayField> fields, double cut)
    {
        var (found, below) = Headings(fields);
        if (!found)
            return null;
        int? highest = null;
        foreach (var field in fields)
        {
            if (field.Box.Class != AssayDecode.Quality || field.Text is null || !(field.Box.CentreY > below) || !(field.Margin >= cut))
                continue;
            if (Number(field.Text) is { } value && (highest is null || value > highest))
                highest = value;
        }

        return highest;
    }

    public static (List<AssayRow> Rows, bool Inert, double Pitch) Rows(IReadOnlyList<AssayField> fields, double below, double scale)
    {
        var materials = new List<AssayField>();
        var qualities = new List<AssayField>();
        foreach (var field in fields)
        {
            if (field.Text is null || !(field.Box.CentreY > below))
                continue;
            if (field.Box.Class == AssayDecode.Material)
                materials.Add(field);
            else if (field.Box.Class == AssayDecode.Quality)
                qualities.Add(field);
        }

        materials = TopToBottom(materials);
        var pitch = Step(materials, scale);
        var one = new List<AssayField>();
        foreach (var field in materials)
        {
            if (one.Count > 0 && field.Box.CentreY - one[^1].Box.CentreY < pitch / 2)
            {
                if (field.Box.Score > one[^1].Box.Score)
                    one[^1] = field;
            }
            else
                one.Add(field);
        }

        if (one.Count < materials.Count)
            pitch = Step(one, scale);
        var rows = new List<AssayRow>();
        var inert = false;
        foreach (var material in one)
        {
            if (IsInert(material.Text!))
            {
                inert = true;
                break;
            }

            AssayField? nearest = null;
            foreach (var quality in qualities)
            {
                var away = Math.Abs(quality.Box.CentreY - material.Box.CentreY);
                if (away <= pitch / 2 && (nearest is null || away < Math.Abs(nearest.Value.Box.CentreY - material.Box.CentreY)))
                    nearest = quality;
            }

            rows.Add(new AssayRow(material, nearest));
        }

        if (!inert && rows.Count > 0 && rows[^1].Quality is { Text: "0" })
            rows.RemoveAt(rows.Count - 1);
        return (rows, inert, pitch);
    }

    public static AssayList List(IReadOnlyList<AssayField> fields, double scale, double cut)
    {
        var (found, below) = Headings(fields);
        if (!found)
            return new AssayList(AssayListMiss.Heading, Array.Empty<int>(), 0.0);
        var (rows, _, _) = Rows(fields, below, scale);
        if (rows.Count == 0)
            return new AssayList(AssayListMiss.NoRow, Array.Empty<int>(), 0.0);
        var values = new int[rows.Count];
        var margin = double.PositiveInfinity;
        var missing = false;
        var noNumber = false;
        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].Quality is not { } quality)
            {
                missing = true;
                continue;
            }

            if (Number(quality.Text!) is { } value)
                values[i] = value;
            else
                noNumber = true;
            margin = Math.Min(margin, quality.Margin);
        }

        if (missing)
            return new AssayList(AssayListMiss.QualityMissing, Array.Empty<int>(), 0.0);
        if (noNumber)
            return new AssayList(AssayListMiss.QualityNoNumber, Array.Empty<int>(), 0.0);
        return new AssayList(margin >= cut ? AssayListMiss.None : AssayListMiss.QualityUnsure, values, margin);
    }

    private static List<AssayField> HeadingsLike(IReadOnlyList<AssayField> fields, string heading)
    {
        var like = new List<AssayField>();
        var bare = Bare(heading);
        foreach (var field in fields)
        {
            if (field.Box.Class == AssayDecode.Heading && field.Text is not null && Edits(Bare(field.Text), bare) <= NameEdits)
                like.Add(field);
        }

        return Stable(like, (a, b) => b.Box.Score.CompareTo(a.Box.Score));
    }

    private static List<AssayField> TopToBottom(List<AssayField> fields) => Stable(fields, (a, b) => a.Box.CentreY.CompareTo(b.Box.CentreY));

    private static double Step(List<AssayField> sorted, double scale)
    {
        if (sorted.Count < 2)
            return PitchShare * scale;
        var steps = new double[sorted.Count - 1];
        for (var i = 0; i < steps.Length; i++)
            steps[i] = sorted[i + 1].Box.CentreY - sorted[i].Box.CentreY;
        Array.Sort(steps);
        return steps.Length % 2 == 1 ? steps[steps.Length / 2] : (steps[steps.Length / 2 - 1] + steps[steps.Length / 2]) / 2.0;
    }

    private static List<AssayField> Stable(List<AssayField> fields, Comparison<AssayField> compare)
    {
        var order = new int[fields.Count];
        for (var i = 0; i < order.Length; i++)
            order[i] = i;
        Array.Sort(order, (a, b) =>
        {
            var by = compare(fields[a], fields[b]);
            return by != 0 ? by : a.CompareTo(b);
        });
        var sorted = new List<AssayField>(fields.Count);
        foreach (var i in order)
            sorted.Add(fields[i]);
        return sorted;
    }
}
