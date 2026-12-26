using System.Text;
using Iris.Core.Config;

namespace Iris.Core.Overlay;

public sealed record PanelOrgs(IReadOnlyList<OrgMembership>? Orgs, ColorMatch? Match)
{
    public static readonly PanelOrgs NotLookedUp = new(null, null);
}

public static class PanelText
{
    public const string NotesPrefix = "Notes: ";

    public const double NotesLabelWidth = 2.8;

    public static string NotesLine(string note, double lineWidth) => NotesPrefix + TextCut.ToWidth(note.Trim(), lineWidth - NotesLabelWidth, OverlayTextWidth.Of);

    public const int MaxLines = 2;

    public const int NameMinLength = 20;
    public const string NameCut = "..";
    public const string Prefix = "Orgs: ";

    public const string NotLookedUpText = "Orgs: not looked up";

    public const string NoneFoundText = "Orgs: none found";
    public const string HiddenMainOrgText = "Hidden main org";
    public const string RedactedText = "REDACTED";
    private const string Etc = ", etc.";
    private const string Separator = ", ";
    private const double LeastNameWidth = 2.5;

    public static IReadOnlyList<string> Lines(PanelOrgs orgs, OrgDisplay display, bool mainOrgOnly, double lineWidth)
    {
        if (orgs.Orgs is null)
            return new[] { NotLookedUpText };
        if (orgs.Orgs.Count == 0)
            return new[] { NoneFoundText };

        var items = Items(orgs.Orgs, orgs.Match, display, mainOrgOnly);
        for (var shown = items.Count; shown >= 1; shown--)
            if (Fit(items.GetRange(0, shown), shown < items.Count ? Etc : "", lineWidth) is { } lines)
                return lines;

        var tail = items.Count > 1 ? Etc : "";
        return new[] { Prefix + TextCut.ToWidth(items[0].Text(NameMinLength), lineWidth - OverlayTextWidth.Of(Prefix + tail), OverlayTextWidth.Of) + tail };
    }

    public static string CleanName(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return string.Empty;
        var text = name.Normalize(NormalizationForm.FormC);
        var sb = new StringBuilder(text.Length);
        var pendingSpace = false;
        foreach (var raw in text)
        {
            var c = raw switch
            {
                '‘' or '’' => '\'',
                '“' or '”' => '"',
                '–' or '—' => '-',
                _ => raw,
            };
            if (char.IsWhiteSpace(c))
            {
                pendingSpace = sb.Length > 0;
                continue;
            }

            if (c is (>= '!' and <= '~') or (>= 'À' and <= 'ÿ'))
            {
                if (pendingSpace)
                    sb.Append(' ');
                pendingSpace = false;
                sb.Append(c);
            }
        }

        return sb.ToString();
    }

    private readonly record struct Item(string Name, string Mark)
    {
        public string Text(int letters) => (Name.Length > letters ? Name[..(letters - NameCut.Length)].TrimEnd() + NameCut : Name) + Mark;
    }

    private static List<Item> Items(IReadOnlyList<OrgMembership> orgs, ColorMatch? match, OrgDisplay display, bool mainOrgOnly)
    {
        var ordered = orgs.Where(o => o.IsMain).Concat(orgs.Where(o => !o.IsMain)).ToList();
        var deciding = DecidingIndex(ordered, match);
        var main = ordered.FindIndex(o => o.IsMain);

        List<OrgMembership> shown;
        bool markMain;
        if (mainOrgOnly && main >= 0)
        {
            shown = new List<OrgMembership> { ordered[main] };
            if (deciding >= 0 && deciding != main && match is { Kind: MatchKind.OrgList or MatchKind.OrgAttribute })
                shown.Add(ordered[deciding]);
            markMain = false;
        }
        else
        {
            shown = ordered;
            if (deciding > 0)
            {
                var first = shown[deciding];
                shown.RemoveAt(deciding);
                shown.Insert(0, first);
            }

            markMain = !mainOrgOnly;
        }

        var items = new List<Item>(shown.Count);
        foreach (var o in shown)
        {
            var mark = markMain && o.IsMain && !o.IsRedacted ? "*" : "";
            var attribute = match is { Kind: MatchKind.OrgAttribute, DecidingOrgSid: { } dsid, DecidingAttribute: { } attr }
                            && o.Sid is not null && string.Equals(o.Sid, dsid, StringComparison.OrdinalIgnoreCase)
                ? $" ({attr})"
                : "";
            items.Add(new Item(Label(o, display), mark + attribute));
        }

        return items;
    }

    private static string Label(OrgMembership o, OrgDisplay display)
    {
        if (o.IsRedacted)
            return o.IsMain ? HiddenMainOrgText : RedactedText;
        if (display == OrgDisplay.FullName && CleanName(o.Name) is { Length: > 0 } name)
            return name;
        return o.Sid!;
    }

    private static int DecidingIndex(List<OrgMembership> ordered, ColorMatch? match)
    {
        if (match?.DecidingOrgSid is { } sid)
            return ordered.FindIndex(o => o.Sid is not null && string.Equals(o.Sid, sid, StringComparison.OrdinalIgnoreCase));
        if (match is { Kind: MatchKind.OrgAttribute, DecidingAttribute: RedactedText })
            return ordered.FindIndex(o => o.IsRedacted);
        if (match is { Kind: MatchKind.OrgAttribute, DecidingAttribute: ColorResolver.HiddenMainOrgText })
            return ordered.FindIndex(o => o.IsMain && o.IsRedacted);
        return -1;
    }

    private static List<string>? Fit(List<Item> items, string tail, double lineWidth)
    {
        var first = items[0];
        var room = lineWidth - OverlayTextWidth.Of(Prefix + first.Mark + (items.Count > 1 ? "," : tail));
        if (OverlayTextWidth.Of((first with { Mark = "" }).Text(NameMinLength)) > room)
        {
            if (room < LeastNameWidth)
                return null;
            items[0] = first with { Name = TextCut.ToWidth(first.Name, room, OverlayTextWidth.Of) };
        }

        var longest = items.Max(item => item.Name.Length);
        if (Wrap(items, longest, tail, lineWidth) is { } whole)
            return whole;
        if (Wrap(items, NameMinLength, tail, lineWidth) is not { } best)
            return null;
        int least = NameMinLength, most = longest - 1;
        while (least < most)
        {
            var letters = (least + most + 1) / 2;
            if (Wrap(items, letters, tail, lineWidth) is { } lines)
                (best, least) = (lines, letters);
            else
                most = letters - 1;
        }

        return best;
    }

    private static List<string>? Wrap(List<Item> items, int letters, string tail, double lineWidth)
    {
        var lines = new List<string>(MaxLines);
        var line = new StringBuilder(Prefix);
        var width = OverlayTextWidth.Of(Prefix);
        for (var i = 0; i < items.Count; i++)
        {
            var text = items[i].Text(letters);
            var textWidth = OverlayTextWidth.Of(text);
            var joined = OverlayTextWidth.Of(Separator) + textWidth;
            if (i > 0 && width + joined + OverlayTextWidth.Of(i < items.Count - 1 ? "," : tail) <= lineWidth)
            {
                line.Append(Separator).Append(text);
                width += joined;
                continue;
            }

            if (i > 0)
            {
                if (lines.Count + 1 >= MaxLines || width + OverlayTextWidth.Of(",") > lineWidth)
                    return null;
                lines.Add(line.Append(',').ToString());
                line.Clear();
                width = 0.0;
            }

            if (width + textWidth > lineWidth)
                return null;
            line.Append(text);
            width += textWidth;
        }

        if (width + OverlayTextWidth.Of(tail) > lineWidth)
            return null;
        lines.Add(line.Append(tail).ToString());
        return lines;
    }
}
