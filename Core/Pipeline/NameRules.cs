using Iris.Core.Detection;

namespace Iris.Core.Pipeline;

public static class NameRules
{
    public static ReadResult? Length(string text, int min, int max) =>
        text.Length > max ? new ReadResult(ObservationClass.Stop, "toolong")
        : text.Length < min ? new ReadResult(ObservationClass.Unclear, "short")
        : null;

    public static ReadResult? Pixel(string text, int min, int max)
    {
        if (text.Contains(' '))
            return new ReadResult(ObservationClass.Stop, "notoneword");
        foreach (var ch in text)
        {
            if (!NameShape.NameAlphabet.Contains(ch))
                return new ReadResult(ObservationClass.Stop, "badchars");
        }

        if (Length(text, min, max) is { } length)
            return length;
        return NameShape.HasValidEdges(text) ? null : new ReadResult(ObservationClass.Unclear, "edgehyphen");
    }
}
