using Iris.Core.Detection;
using Iris.Core.Overlay;

namespace Iris.Core.Pipeline;

public static class IndexModel
{
    public static double FreshnessLimitMs(IndexSnapshot snapshot, PipelineSettings settings)
    {
        var median = snapshot.MedianFrameIntervalMs > 0.0 ? snapshot.MedianFrameIntervalMs : snapshot.NominalFrameIntervalMs;
        var raw = Math.Max(settings.FreshnessMinMs, settings.FreshnessIntervalFactor * median) + Math.Max(0.0, snapshot.FramePublishedP95Ms);
        return Math.Min(raw, settings.FreshnessMaxMs);
    }

    public static bool IsDrawable(MarkerRecord marker, double nowMs, PipelineSettings settings) =>
        !marker.MovedUnseen && nowMs - marker.LastFoundMs <= settings.BracketKeepMs && ReadBackedOk(marker, nowMs, settings);

    public static bool ReadBackedOk(MarkerRecord marker, double nowMs, PipelineSettings settings) =>
        (!settings.ReadBacked || marker.Status != PlateStatus.Confirmed || nowMs - marker.AgreedMs <= settings.ReadBackedMs) && !marker.VoteHidden;

    public static double VelocityWindowMs(IndexSnapshot snapshot, PipelineSettings settings) =>
        Math.Max(settings.VelocityWindowMinMs, settings.VelocityWindowFrames * snapshot.NominalFrameIntervalMs);

    public static bool IsListed(MarkerRecord marker) =>
        marker.Status == PlateStatus.Confirmed && marker.Name is { } name && marker.PlateRel is not null
        && marker.Identity is { } identity && identity.Rsi != RsiState.NotFound && string.Equals(identity.Handle, name, StringComparison.OrdinalIgnoreCase);

    public static HashSet<int>? WithheldDuplicates(IReadOnlyList<MarkerRecord> markers, double nowMs, PipelineSettings pipe)
    {
        HashSet<int>? withheld = null;
        for (var i = 0; i < markers.Count; i++)
        {
            var marker = markers[i];
            if (!CountsAsDuplicate(marker, nowMs, pipe))
                continue;
            var shared = false;
            var greens = 0;
            for (var j = 0; j < markers.Count; j++)
            {
                var other = markers[j];
                if (!CountsAsDuplicate(other, nowMs, pipe) || !string.Equals(other.Name, marker.Name, StringComparison.OrdinalIgnoreCase))
                    continue;
                shared |= j != i;
                if (other.PlateColour == PlateColor.Green)
                    greens++;
            }

            if (shared && (greens != 1 || marker.PlateColour != PlateColor.Green))
                (withheld ??= new HashSet<int>()).Add(marker.Id);
        }

        return withheld;
    }

    public static bool CountsAsDuplicate(MarkerRecord marker, double nowMs, PipelineSettings pipe) =>
        marker.Status == PlateStatus.Confirmed && marker.Name is not null && nowMs - marker.LastFoundMs < pipe.LostDuplicateEndMs
        && ReadBackedOk(marker, nowMs, pipe);

    public static (double CentreX, double Top) PositionAt(MarkerRecord marker, IndexSnapshot snapshot, double nowMs, PipelineSettings pipe, LiveSettings live, double leadMs = 0.0)
    {
        var interval = marker.TrackingIntervalMs;
        if (interval is not { } pair || pair > pipe.FreshnessMaxMs)
            return (marker.CentreX, marker.Top);
        var ageEnd = double.IsNaN(marker.MissKnownMs) ? nowMs : Math.Min(nowMs, marker.MissKnownMs + leadMs);
        var dt = Math.Min(Math.Max(0.0, ageEnd - marker.LineMs), pipe.RenderLookAheadMaxMs);
        var (vx, vy) = marker.Speed(VelocityWindowMs(snapshot, pipe), marker.MaxSpeedPxPerMs(pipe));
        var speed = Math.Sqrt(vx * vx + vy * vy);
        if (dt <= 0.0 || speed < live.MinSpeedPxPerMs)
            return (marker.CentreX, marker.Top);
        var distance = speed * dt;
        var limit = live.MaxShiftBoxHeights * marker.Height;
        var scale = distance > limit ? limit / distance : 1.0;
        return (marker.CentreX + vx * dt * scale, marker.Top + vy * dt * scale);
    }

    public static OverlayModel ModelAt(IndexSnapshot snapshot, double nowMs, PipelineSettings pipe, LiveSettings live, OverlayModel? previous = null, double? panelKeepMs = null, double leadMs = 0.0,
        bool diagnostic = false)
    {
        var keepMs = panelKeepMs ?? pipe.PanelStaleMs;
        var note = snapshot.BlankPictureNote ? BlankPictureWatch.NoteText
            : snapshot.LateFrameNote ? LateFrameWindow.NoteText
            : null;
        var mining = MiningItem(snapshot);
        if (snapshot.Markers.Count == 0 && snapshot.RecentlyEnded.Count == 0 && (!diagnostic || snapshot.EndedUnlisted.Count == 0))
            return NoteOnly(note, mining, previous);

        var items = new List<BracketItem>();
        var listed = new List<MarkerRecord>();
        var withheld = WithheldDuplicates(snapshot.Markers, nowMs, pipe);
        var bracketed = diagnostic ? new HashSet<int>() : null;
        foreach (var marker in snapshot.Markers)
        {
            if (!IsListed(marker) || nowMs - marker.LastFoundMs > keepMs)
                continue;
            listed.Add(marker);
            if (!IsDrawable(marker, nowMs, pipe) || (withheld is not null && withheld.Contains(marker.Id)))
                continue;
            var rel = marker.PlateRel!.Value;
            var (cx, top) = PositionAt(marker, snapshot, nowMs, pipe, live, leadMs);
            var box = new PixelRect(Math.Round(cx + rel.X), Math.Round(top + rel.Y), rel.Width, rel.Height);
            if (snapshot.Boundary is { } area && snapshot.WindowWidth > 0 && snapshot.WindowHeight > 0 && area.DistanceOutside(box, snapshot.WindowWidth, snapshot.WindowHeight) > 0.0)
                continue;
            var identity = marker.Identity!;
            items.Add(new BracketItem(box, identity.Kind, identity.Color, marker.Id));
            bracketed?.Add(marker.Id);
        }

        foreach (var ended in snapshot.RecentlyEnded)
        {
            if (nowMs - ended.LastFoundMs <= keepMs)
                listed.Add(ended);
        }

        IReadOnlyList<PanelEntry> inProgress = Array.Empty<PanelEntry>();
        if (bracketed is not null)
        {
            DiagnosticView.AddUnderlines(items, snapshot, nowMs, pipe, bracketed);
            inProgress = DiagnosticView.Entries(snapshot, nowMs, pipe);
        }

        if (listed.Count == 0 && items.Count == 0 && inProgress.Count == 0)
            return NoteOnly(note, mining, previous);

        var panel = listed.Count == 0 ? inProgress : Panel(listed);
        if (listed.Count > 0 && inProgress.Count > 0)
            panel = panel.Concat(inProgress).ToList();
        if (previous is not null && previous.Panel.SequenceEqual(panel))
            panel = previous.Panel;
        if (previous is not null && ReferenceEquals(previous.Panel, panel) && previous.Note == note && Equals(previous.Mining, mining) && previous.Brackets.SequenceEqual(items))
            return previous;
        return new OverlayModel(items, panel, null, note, mining);
    }

    public static MiningLabelItem? MiningItem(IndexSnapshot snapshot) =>
        snapshot.Mining is { Label: { } label } state ? new MiningLabelItem(label, state.SignalBox, state.DigitHeight, state.TextColour, state.BackColour) : null;

    private static OverlayModel NoteOnly(string? note, MiningLabelItem? mining, OverlayModel? previous)
    {
        if (note is null && mining is null)
            return OverlayModel.Empty;
        if (previous is not null && previous.Brackets.Count == 0 && previous.Panel.Count == 0 && previous.Note == note && Equals(previous.Mining, mining))
            return previous;
        return new OverlayModel(Array.Empty<BracketItem>(), Array.Empty<PanelEntry>(), null, note, mining);
    }

    public static IReadOnlyList<PanelEntry> Panel(IReadOnlyList<MarkerRecord> listed)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<PanelEntry>();
        foreach (var marker in listed.OrderBy(m => m.Id))
        {
            var identity = marker.Identity!;
            if (seen.Add(identity.Handle))
                entries.Add(new PanelEntry(identity.Handle, identity.Kind, identity.Color, identity.Orgs));
        }

        return entries.OrderBy(e => (int)e.Kind).ToList();
    }
}
