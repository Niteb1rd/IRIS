using Iris.Core.Config;
using Iris.Core.Overlay;

namespace Iris.Core.Pipeline;

public sealed record EndedMarker(MarkerRecord Marker, EndReason Reason, double EndedMs);

public static class DiagnosticView
{
    public static void AddUnderlines(List<BracketItem> items, IndexSnapshot snapshot, double nowMs, PipelineSettings pipe, HashSet<int> bracketed)
    {
        foreach (var marker in snapshot.Markers)
        {
            if (bracketed.Contains(marker.Id) || !IndexModel.WithinKeep(marker, snapshot, nowMs, pipe))
                continue;
            var line = marker.Line;
            items.Add(new BracketItem(new PixelRect(Math.Round(line.X), Math.Round(line.Y), Math.Round(line.Width), Math.Round(line.Height)), MatchKind.NoMatch, OverlayColor.Grey, marker.Id, Underline: true));
        }
    }

    public static IReadOnlyList<PanelEntry> Entries(IndexSnapshot snapshot, double nowMs, PipelineSettings pipe)
    {
        var shown = new List<MarkerRecord>();
        foreach (var marker in snapshot.Markers)
        {
            if (IndexModel.IsListed(marker))
                continue;
            if (marker.Status == PlateStatus.Stopped && nowMs - marker.StatusMs > pipe.DiagnosticKeepMs)
                continue;
            shown.Add(marker);
        }

        if (shown.Count > pipe.DiagnosticMaxEntries)
        {
            var cx = snapshot.WindowWidth / 2.0;
            var cy = snapshot.WindowHeight / 2.0;
            shown = shown.OrderBy(m => (m.CentreX - cx) * (m.CentreX - cx) + (m.Top - cy) * (m.Top - cy)).ThenBy(m => m.Id).Take(pipe.DiagnosticMaxEntries).OrderBy(m => m.Id).ToList();
        }

        var entries = new List<PanelEntry>(shown.Count);
        foreach (var marker in shown)
            entries.Add(Entry(marker, StatusOf(marker, snapshot, pipe)));
        var endedShown = 0;
        for (var i = snapshot.EndedUnlisted.Count - 1; i >= 0 && endedShown < pipe.DiagnosticMaxEntries; i--)
        {
            var ended = snapshot.EndedUnlisted[i];
            if (nowMs - ended.EndedMs > pipe.DiagnosticKeepMs)
                continue;
            entries.Add(Entry(ended.Marker, "ended: " + EndText(ended.Reason)));
            endedShown++;
        }

        return entries;
    }

    private static PanelEntry Entry(MarkerRecord marker, string status) =>
        new($"#{marker.Id} {LettersOf(marker)}", MatchKind.NoMatch, OverlayColor.Grey, PanelOrgs.NotLookedUp, null, status, marker.Id);

    public static string LettersOf(MarkerRecord marker) =>
        marker.Status == PlateStatus.Confirmed && marker.Name is { Length: > 0 } name ? name : marker.Progress?.Letters ?? "---";

    public static string StatusOf(MarkerRecord marker, IndexSnapshot snapshot, PipelineSettings pipe)
    {
        var progress = marker.Progress;
        switch (marker.Status)
        {
            case PlateStatus.Stopped:
                if (marker.Name is not null)
                    return "stopped: confirmed name excluded (duplicate or exclusion)";
                return progress switch
                {
                    { RsiNotFound: true } => "stopped: RSI does not know the name",
                    { Kind: ReadKind.Excluded } => "excluded",
                    { Kind: ReadKind.Contact } => "excluded: contact code",
                    { Kind: ReadKind.Stop } stop => "stopped: " + ReasonText(stop.Reason),
                    { Reason: PixelReadPath.MultiWord or "notoneword" } label => "stopped: " + ReasonText(label.Reason),
                    _ => "stopped",
                };
            case PlateStatus.Confirmed:
            {
                var text = marker.Identity switch
                {
                    null => "confirmed, asking RSI",
                    { Rsi: RsiState.NotFound } => "RSI: not found",
                    _ => "confirmed",
                };
                return snapshot.TrackedFrameMs - marker.LastFoundMs > pipe.LostAfterAt(snapshot.NominalFrameIntervalMs) ? text + ", tracking lost" : text;
            }
        }

        if (progress is null)
            return "found, not read yet";
        if (progress.RsiNotFound)
            return "ignored: RSI does not know the name";
        return progress.Kind switch
        {
            ReadKind.Name when progress.HeldBack => $"{progress.Agreeing} reads agree, waiting (perhaps a label: a row above it)",
            ReadKind.Name when progress.Agreeing >= progress.Needed => $"{progress.Agreeing} reads agree, waiting (O/0 or time)",
            ReadKind.Name => $"reading: {progress.Agreeing} of {progress.Needed} agree",
            ReadKind.Excluded => "excluded name",
            ReadKind.Contact => "contact code",
            ReadKind.Stop => "not a name: " + ReasonText(progress.Reason),
            _ => "unclear: " + ReasonText(progress.Reason),
        };
    }

    private static string ReasonText(string? reason) => reason switch
    {
        null or "" => "no reason given",
        ReadResult.NoDistanceLine => "no plate here",
        PixelReadPath.MultiWord => "a label, not a handle",
        "nothing" => "no name row",
        PixelReadPath.MultiRow => "wrapped name, a row not found",
        PixelReadPath.LowMargin => "letters unsure",
        PixelReadPath.NoRead => "row not readable",
        PixelReadPath.NotOneName => "rows that are not one name",
        "notoneword" => "two words, not a handle",
        _ => reason,
    };

    private static string EndText(EndReason reason) => reason switch
    {
        EndReason.Boundary => "left the boundary",
        EndReason.MarkerCheck => "plate gone (checks failed)",
        EndReason.Duplicate => "same name confirmed nearby",
        EndReason.LostDuplicate => "lost, same name elsewhere",
        EndReason.PlateLimit => "plate limit, farthest from the centre",
        EndReason.BirthRead => "no plate, distance line or name row at its birth read",
        EndReason.TakenBack => "a lost plate with its name taken back here",
        EndReason.NewbornMissed => "not found by its first tracking step",
        EndReason.NameTrackingOff => "Name Tracking turned off",
        _ => reason.ToString(),
    };
}
