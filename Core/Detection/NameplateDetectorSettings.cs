namespace Iris.Core.Detection;

public sealed record NameplateDetectorSettings
{
    public static NameplateDetectorSettings Default { get; } = new();

    public double RegionLeft { get; init; } = 0.15;

    public double RegionRight { get; init; } = 0.85;

    public double RegionTop { get; init; } = 0.10;

    public double RegionBottom { get; init; } = 0.70;

    public int ReferenceHeight { get; init; } = 1440;

    private const double ContextLinePx = 22.0;
    private const double ContextTolerancePx = 4.0;
    private const double ContextVerticalPx = 11.0;

    public int ContextPadding(int scaleHeight) => 3 * Scale(scaleHeight, ContextLinePx) + Scale(scaleHeight, ContextTolerancePx) + 2;

    public int VerticalContextPadding(int scaleHeight) => Scale(scaleHeight, ContextVerticalPx) + 2;

    public int MinNameLength { get; init; } = 4;

    public int MaxNameLength { get; init; } = 64;

    public double StackTintTolerance { get; init; } = 0.10;

    public const int EvidenceMaxKeys = 16;

    public const double EvidenceLlrClip = 4.0;

    public const double EvidenceDecideLlr = 2.9444389791664403;

    public int Scale(int frameHeight, double value) =>
        Math.Max(1, (int)Math.Floor(value * frameHeight / ReferenceHeight + 0.5));

    public string? Validate()
    {
        if (!(RegionLeft >= 0 && RegionLeft < RegionRight && RegionRight <= 1))
            return "The scan region needs 0 <= left < right <= 1.";
        if (!(RegionTop >= 0 && RegionTop < RegionBottom && RegionBottom <= 1))
            return "The scan region needs 0 <= top < bottom <= 1.";
        if (ReferenceHeight <= 0)
            return "ReferenceHeight must be positive.";
        if (MinNameLength < 1 || MaxNameLength < MinNameLength)
            return "The name length limits are not usable.";
        if (!(StackTintTolerance >= 0))
            return "StackTintTolerance must not be negative.";
        return null;
    }
}
