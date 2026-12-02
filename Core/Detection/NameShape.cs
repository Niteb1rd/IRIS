namespace Iris.Core.Detection;

public static class NameShape
{
    public const string NameAlphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_-";

    public static bool HasValidEdges(string? name) =>
        !string.IsNullOrEmpty(name) && name[0] != '-' && name[^1] != '-';
}
