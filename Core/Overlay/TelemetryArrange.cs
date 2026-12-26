using Iris.Core.Config;
using Iris.Core.Telemetry;

namespace Iris.Core.Overlay;

public readonly record struct TelemetryDrop(int Group, int Index);

public readonly record struct TelemetrySnap(double X, double Y, double? GuideX = null, double? GuideY = null, TelemetrySide? Across = null, TelemetrySide? Down = null);

public static class TelemetryArrange
{
    public const double SideMarginPercent = 2;

    public const double ReachPx = 14;

    public static PixelRect Place(TelemetryGroup group, double width, double height, double windowWidth, double windowHeight)
    {
        var x = windowWidth * group.X / 100 - width * Share(group.Across);
        var y = windowHeight * group.Y / 100 - height * Share(group.Down);
        return new PixelRect(Inside(x, width, windowWidth), Inside(y, height, windowHeight), width, height);
    }

    public static TelemetryGroup At(TelemetryGroup group, PixelRect place, double windowWidth, double windowHeight, TelemetrySide? acrossBy = null, TelemetrySide? downBy = null)
    {
        if (windowWidth <= 0 || windowHeight <= 0)
            return group;
        var x = Inside(place.X, place.Width, windowWidth);
        var y = Inside(place.Y, place.Height, windowHeight);
        var across = acrossBy ?? Side(x + place.Width / 2, windowWidth);
        var down = downBy ?? Side(y + place.Height / 2, windowHeight);
        return group with
        {
            Across = across,
            Down = down,
            X = Percent(x + place.Width * Share(across), windowWidth),
            Y = Percent(y + place.Height * Share(down), windowHeight),
        };
    }

    public static TelemetrySnap Snap(PixelRect moved, IEnumerable<PixelRect> others, double windowWidth, double windowHeight)
    {
        var reach = ReachPx * PanelLook.Scale(windowHeight);
        var margin = windowWidth * SideMarginPercent / 100;
        var lines = new List<(double Line, TelemetrySide Side)>
        {
            (0, TelemetrySide.Start), (windowWidth, TelemetrySide.End), (margin, TelemetrySide.Start), (windowWidth - margin, TelemetrySide.End), (windowWidth / 2, TelemetrySide.Middle),
        };
        var levels = new List<(double Line, TelemetrySide Side)> { (0, TelemetrySide.Start), (windowHeight, TelemetrySide.End) };
        foreach (var other in others)
        {
            lines.Add((other.X, TelemetrySide.Start));
            lines.Add((other.Right, TelemetrySide.End));
            levels.Add((other.Y, TelemetrySide.Start));
        }

        double x = moved.X, y = moved.Y;
        double? guideX = null, guideY = null;
        TelemetrySide? across = null, down = null;
        var near = reach;
        foreach (var (line, side) in lines)
        {
            var to = line - moved.Width * Share(side);
            var far = Math.Abs(to - moved.X);
            if (far < near && Inside(to, moved.Width, windowWidth) == to)
                (x, guideX, across, near) = (to, line, side, far);
        }
        near = reach;
        foreach (var (line, side) in levels)
        {
            var to = line - moved.Height * Share(side);
            var far = Math.Abs(to - moved.Y);
            if (far < near && Inside(to, moved.Height, windowHeight) == to)
                (y, guideY, down, near) = (to, line, side, far);
        }
        return new TelemetrySnap(Inside(x, moved.Width, windowWidth), Inside(y, moved.Height, windowHeight), guideX, guideY, across, down);
    }

    public static PixelRect TabAt(PixelRect group, double width, double height, double gap, double ring, IReadOnlyCollection<PixelRect> taken, double windowWidth, double windowHeight)
    {
        var left = Inside(group.X - ring, width, windowWidth);
        var above = new PixelRect(left, group.Y - gap - height, width, height);
        var below = new PixelRect(left, group.Bottom + gap, width, height);
        foreach (var place in new[] { above, below, new(group.Right + gap, Inside(group.Y, height, windowHeight), width, height), new(group.X - gap - width, Inside(group.Y, height, windowHeight), width, height) })
        {
            if (Inside(place.X, width, windowWidth) == place.X && Inside(place.Y, height, windowHeight) == place.Y && !taken.Any(other => Overlap(place, other)))
                return place;
        }
        return above.Y >= 0 ? above : below;
    }

    public static PixelRect Within(PixelRect place, double windowWidth, double windowHeight) =>
        place with { X = Inside(place.X, place.Width, windowWidth), Y = Inside(place.Y, place.Height, windowHeight) };

    private static bool Overlap(PixelRect a, PixelRect b) => a.X < b.Right && b.X < a.Right && a.Y < b.Bottom && b.Y < a.Bottom;

    public static TelemetryDrop? DropAt(double x, double y, IEnumerable<(int Group, PixelRect Place, IReadOnlyList<PixelRect> Rows, TelemetryFlow Flow)> groups, double windowHeight)
    {
        var reach = ReachPx * PanelLook.Scale(windowHeight);
        TelemetryDrop? hit = null;
        foreach (var (group, place, rows, flow) in groups)
        {
            if (x < place.X - reach || x > place.Right + reach || y < place.Y - reach || y > place.Bottom + reach)
                continue;
            var index = rows.Count(row => flow == TelemetryFlow.Line ? x > row.X + row.Width / 2 : y > row.Y + row.Height / 2);
            hit = new TelemetryDrop(group, index);
        }
        return hit;
    }

    public static (TelemetryView View, int Group) Join(TelemetryView view, TelemetryValue value, TelemetryDrop drop)
    {
        var groups = view.Groups;
        if (drop.Group < 0 || drop.Group >= groups.Count || GroupOf(view, value) is var from && from < 0)
            return (view, drop.Group);
        var shown = view.ShownOf(groups[drop.Group]);
        TelemetryValue? before = drop.Index < shown.Count ? shown[Math.Max(0, drop.Index)] : null;
        if (before == value)
            return (view, drop.Group);
        var lists = groups.Select(g => g.Values.Where(v => v != value).ToList()).ToArray();
        var into = lists[drop.Group];
        into.Insert(before is { } next ? into.IndexOf(next) : into.Count, value);
        return Rebuilt(view, lists, drop.Group);
    }

    public static (TelemetryView View, int Group) TakeOut(TelemetryView view, TelemetryValue value, PixelRect place, double windowWidth, double windowHeight)
    {
        var from = GroupOf(view, value);
        if (from < 0)
            return (view, from);
        var group = view.Groups[from];
        if (view.ShownOf(group).Count <= 1)
            return (WithGroup(view, from, At(group, place, windowWidth, windowHeight)), from);
        var alone = At(new TelemetryGroup(TelemetrySide.Start, TelemetrySide.Start, 0, 0, TelemetryFlow.Column, [value]), place, windowWidth, windowHeight);
        var left = group with { Values = group.Values.Where(v => v != value).ToArray() };
        var groups = view.Groups.Select((g, i) => i == from ? left : g).Append(alone).ToArray();
        return (view with { Groups = groups }, groups.Length - 1);
    }

    public static TelemetryView WithGroup(TelemetryView view, int index, TelemetryGroup group) =>
        index < 0 || index >= view.Groups.Count || view.Groups[index] == group ? view
            : view with { Groups = view.Groups.Select((g, i) => i == index ? group : g).ToArray() };

    public static TelemetryView Reset(TelemetryView view) => view with { Groups = TelemetryView.HomeGroups };

    public static int GroupOf(TelemetryView view, TelemetryValue value)
    {
        for (var i = 0; i < view.Groups.Count; i++)
        {
            if (view.Groups[i].Values.Contains(value))
                return i;
        }
        return -1;
    }

    private static (TelemetryView View, int Group) Rebuilt(TelemetryView view, List<TelemetryValue>[] lists, int follow)
    {
        var groups = new List<TelemetryGroup>();
        var index = follow;
        for (var i = 0; i < lists.Length; i++)
        {
            if (lists[i].Count == 0)
                continue;
            if (i == follow)
                index = groups.Count;
            groups.Add(view.Groups[i].Values.SequenceEqual(lists[i]) ? view.Groups[i] : view.Groups[i] with { Values = lists[i].ToArray() });
        }
        return (view with { Groups = groups.ToArray() }, index);
    }

    private static double Share(TelemetrySide side) => (int)side / 2.0;

    private static TelemetrySide Side(double middle, double size) => middle < size / 3 ? TelemetrySide.Start : middle > size * 2 / 3 ? TelemetrySide.End : TelemetrySide.Middle;

    private static double Percent(double pixels, double size) => Math.Round(Math.Clamp(pixels / size * 100, 0, 100), 3);

    private static double Inside(double start, double length, double size) => Math.Max(0, Math.Min(start, size - length));
}
