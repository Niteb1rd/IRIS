namespace Iris.Core.Pipeline;

public sealed record ReadProgress(string? Letters, ReadKind Kind, string? Reason, int Agreeing, int Needed, bool RsiNotFound = false, bool HeldBack = false)
{
    public const char Unsure = '?';

    public static string? Mark(string? name, IReadOnlyList<double>? margins, double minMarginNats)
    {
        if (string.IsNullOrEmpty(name))
            return null;
        if (margins is null || margins.Count != name.Length)
            return new string(Unsure, name.Length);
        var letters = name.ToCharArray();
        for (var i = 0; i < letters.Length; i++)
        {
            if (!(margins[i] >= minMarginNats))
                letters[i] = Unsure;
        }

        return new string(letters);
    }
}
