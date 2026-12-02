using Iris.Core.Overlay;

namespace Iris.Core.Pipeline;

public sealed class WhiteDuplicateRule
{
    private sealed class Sighting
    {
        public readonly Dictionary<long, (string Name, double FrameMs)> Names = new();
        public PixelRect Box;
        public double BoxFrameMs;
    }

    private readonly Dictionary<int, Sighting> _plates = new();
    private int _window;

    public WhiteDuplicateRule(int windowTicks) => _window = windowTicks;

    public int WindowTicks
    {
        get => _window;
        set => _window = Math.Max(1, value);
    }

    public void Forget(int plateId) => _plates.Remove(plateId);

    public void Clear() => _plates.Clear();

    public int? Note(int plateId, string name, long tick, double frameMs, bool white, PixelRect box)
    {
        if (!white)
            return null;

        if (!_plates.TryGetValue(plateId, out var mine))
            _plates[plateId] = mine = new Sighting();
        mine.Names[tick] = (name, frameMs);
        mine.Box = box;
        mine.BoxFrameMs = frameMs;
        foreach (var stale in mine.Names.Keys.Where(k => k <= tick - _window).ToList())
            mine.Names.Remove(stale);

        foreach (var (otherId, other) in _plates)
        {
            if (otherId == plateId)
                continue;
            var shared = false;
            for (var n = tick - _window + 1; n <= tick && !shared; n++)
                shared = other.Names.TryGetValue(n, out var theirs) && mine.Names.TryGetValue(n, out var ours) && theirs.Name == name && ours.Name == name
                    && theirs.FrameMs == ours.FrameMs;
            if (!shared || other.BoxFrameMs != frameMs || Overlaps(other.Box, box))
                continue;
            return otherId;
        }

        return null;
    }

    private static bool Overlaps(PixelRect a, PixelRect b) =>
        Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X) > 0 && Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Y, b.Y) > 0;
}
