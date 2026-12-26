using Iris.Core.Detection;
using Iris.Core.Overlay;

namespace Iris.Core.Pipeline;

public enum LabelSign
{
    None,

    OneRow,

    Rows,

    RowAbove,
}

public sealed record ReadResult(
    ObservationClass Class,
    string Reason,
    string? Name = null,
    IReadOnlyList<O0Glyph>? O0 = null,
    PixelRect? Anchor = null,
    IReadOnlyList<PixelRect>? Rows = null,
    PlateColor? Color = null,
    double MinLetterMargin = double.NaN,
    IReadOnlyList<double>? LetterMargins = null)
{
    public LabelSign Label { get; init; } = LabelSign.None;

    public const string NoDistanceLine = "nodist";
}
