using Iris.Core.Detection;

namespace Iris.Core.Assay;

public readonly record struct AssayToken(int Class, double Margin);

public readonly record struct AssayRead(string Text, double Margin);

public static class AssayText
{
    public static List<AssayToken> Decode(PixelTensor logits, ReadOnlySpan<int> classes)
    {
        var count = classes.IsEmpty ? logits.C : classes.Length;
        if (count < 2 || (!classes.IsEmpty && classes[0] != 0))
            throw new ArgumentException("the classes start with the blank and hold a character");
        var steps = logits.W;
        var log = new double[steps * count];
        var best = new int[steps];
        for (var t = 0; t < steps; t++)
        {
            var most = double.NegativeInfinity;
            for (var j = 0; j < count; j++)
            {
                var v = (double)logits.At(classes.IsEmpty ? j : classes[j], 0, t);
                log[t * count + j] = v;
                if (v > most)
                {
                    most = v;
                    best[t] = j;
                }
            }

            var sum = 0.0;
            for (var j = 0; j < count; j++)
                sum += Math.Exp(log[t * count + j] - most);
            var norm = Math.Log(sum);
            for (var j = 0; j < count; j++)
                log[t * count + j] = (log[t * count + j] - most) - norm;
        }

        var tokens = new List<AssayToken>();
        for (var start = 0; start < steps;)
        {
            var j = best[start];
            var end = start;
            while (end < steps && best[end] == j)
                end++;
            if (j != 0)
            {
                var at = start;
                for (var t = start + 1; t < end; t++)
                {
                    if (log[t * count + j] > log[at * count + j])
                        at = t;
                }

                var other = double.NegativeInfinity;
                for (var i = 1; i < count; i++)
                {
                    if (i != j)
                        other = Math.Max(other, log[at * count + i]);
                }

                tokens.Add(new AssayToken(classes.IsEmpty ? j : classes[j], log[at * count + j] - other));
            }

            start = end;
        }

        return tokens;
    }

    public static AssayRead Read(IReadOnlyList<AssayToken> tokens, string characters)
    {
        var text = new char[tokens.Count];
        var least = tokens.Count > 0 ? double.PositiveInfinity : 0.0;
        for (var i = 0; i < tokens.Count; i++)
        {
            text[i] = characters[tokens[i].Class - 1];
            least = Math.Min(least, tokens[i].Margin);
        }

        return new AssayRead(new string(text), least);
    }

    public static int[] DigitClasses(string characters)
    {
        var classes = new int[11];
        for (var d = 0; d < 10; d++)
        {
            var at = characters.IndexOf((char)('0' + d));
            if (at < 0)
                throw new ArgumentException("the reader's characters lack a digit");
            classes[d + 1] = at + 1;
        }

        return classes;
    }
}
