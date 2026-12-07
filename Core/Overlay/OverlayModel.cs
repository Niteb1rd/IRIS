using Iris.Core.Config;
using Iris.Core.Mining;

namespace Iris.Core.Overlay;

public sealed record DetectedPlayer(string Handle, PixelRect Box);

public sealed record BracketItem(PixelRect Box, MatchKind Kind, OverlayColor Color, int MarkerId = 0, bool Underline = false, bool Pending = false);

public sealed record PanelEntry(string Handle, MatchKind Kind, OverlayColor Color, PanelOrgs Orgs, string? Note = null, string? Status = null, int MarkerId = 0)
{
    public string Key => Status is null ? Handle : "#" + MarkerId.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

public sealed record MiningLabelItem(string Text, double DigitHeight, Bgr TextColour, Bgr BackColour);

public sealed class OverlayModel
{
    public static readonly OverlayModel Empty = new(Array.Empty<BracketItem>(), Array.Empty<PanelEntry>());

    public OverlayModel(IReadOnlyList<BracketItem> brackets, IReadOnlyList<PanelEntry> panel, string? note = null, MiningLabelItem? mining = null, BoxCorners? miningBox = null)
    {
        MiningBox = miningBox;
        Brackets = brackets;
        Panel = panel;
        Note = note;
        Mining = mining;
    }

    public IReadOnlyList<BracketItem> Brackets { get; }

    public IReadOnlyList<PanelEntry> Panel { get; }

    public string? Note { get; }

    public MiningLabelItem? Mining { get; }

    public BoxCorners? MiningBox { get; }

    public bool IsEmpty => Brackets.Count == 0 && Panel.Count == 0 && Note is null && Mining is null;
}
