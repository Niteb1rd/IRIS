using System.Globalization;

namespace Iris.Core.Telemetry;

[Flags]
public enum CostParts
{
    None = 0,

    Values = 1,

    Capture = 2,

    OnDemand = 4,
}

public readonly record struct CostReading(double FrameMs, double MainMs, double RenderMs, double GpuMs);

public sealed class CostRun
{
    public const double StretchMs = 8000;

    public const double SettleMs = 3000;

    private const CostParts OnDemand = CostParts.Capture | CostParts.OnDemand;

    private static readonly CostParts[] First = [CostParts.None, CostParts.Values, CostParts.Capture, OnDemand, CostParts.Values | CostParts.Capture, CostParts.Values | OnDemand];
    private static readonly CostParts[] Second = [CostParts.Values, OnDemand, CostParts.Values | OnDemand, CostParts.None, CostParts.Capture, CostParts.Values | CostParts.Capture];

    public static readonly IReadOnlyList<CostParts> Plan = [.. First, .. First.Reverse(), .. Second, .. Second.Reverse()];

    private static readonly int Rounds = Plan.Count / First.Length;

    private readonly double _startMs;
    private readonly Stretch[] _stretches = Plan.Select(_ => new Stretch()).ToArray();
    private CostReading _last;

    private sealed class Stretch
    {
        public readonly List<CostReading> Readings = new();
        public (double Ms, long Count)? From;
        public (double Ms, long Count) To;

        public double FrameMs => Readings.Average(r => r.FrameMs);

        public double PicturesASecond => From is { } from && To.Ms > from.Ms ? 1000 * (To.Count - from.Count) / (To.Ms - from.Ms) : double.NaN;
    }

    public CostRun(double startMs) => _startMs = startMs;

    public static double LengthMs => Plan.Count * StretchMs;

    public CostParts? PartsAt(double nowMs) => StretchAt(nowMs) is var stretch && stretch < Plan.Count ? Plan[stretch] : null;

    public void Add(double nowMs, CostReading reading, long pictures)
    {
        var at = StretchAt(nowMs);
        var fresh = reading != _last && reading.FrameMs > 0;
        if (fresh)
            _last = reading;
        if (at == Plan.Count || nowMs - _startMs - at * StretchMs < SettleMs)
            return;
        var stretch = _stretches[at];
        stretch.From ??= (nowMs, pictures);
        stretch.To = (nowMs, pictures);
        if (fresh)
            stretch.Readings.Add(reading);
    }

    public IReadOnlyList<string> Report()
    {
        var inv = CultureInfo.InvariantCulture;
        var lines = new List<string>();
        foreach (var parts in First)
        {
            var stretches = Enumerable.Range(0, Rounds).Select(round => _stretches[IndexOf(parts, round)]).Where(s => s.Readings.Count > 0).ToArray();
            if (stretches.Length == 0)
            {
                lines.Add(Name(parts) + ": no reading");
                continue;
            }
            var own = stretches.SelectMany(s => s.Readings).ToArray();
            var frame = own.Average(r => r.FrameMs);
            var line = string.Create(inv, $"{Name(parts)}: {frame:0.00} ms a frame ({1000 / frame:0.0} FPS; main {own.Average(r => r.MainMs):0.0}, render {own.Average(r => r.RenderMs):0.0}, GPU {own.Average(r => r.GpuMs):0.0}), {own.Length} readings");
            if (parts.HasFlag(CostParts.Capture))
                line += string.Create(inv, $", {stretches.Average(s => s.PicturesASecond):0.0} pictures a second");
            if (parts != CostParts.None && Cost(parts) is { } cost)
                line += string.Create(inv, $"; costs {cost.Mean:+0.00;-0.00;0.00} ms ({cost.Mean - cost.Half:0.00} to {cost.Mean + cost.Half:0.00})");
            lines.Add(line);
        }
        lines.Add("in order: " + string.Join(", ", Plan.Select((parts, at) => Name(parts) + " " + (_stretches[at].Readings.Count == 0 ? "none" : _stretches[at].FrameMs.ToString("0.00", inv)))));
        return lines;
    }

    public (double Mean, double Half)? Cost(CostParts parts)
    {
        var more = new List<double>();
        for (var round = 0; round < Rounds; round++)
        {
            var on = _stretches[IndexOf(parts, round)];
            var off = _stretches[IndexOf(CostParts.None, round)];
            if (on.Readings.Count > 0 && off.Readings.Count > 0)
                more.Add(on.FrameMs - off.FrameMs);
        }
        if (more.Count < 2)
            return null;
        var mean = more.Average();
        var spread = Math.Sqrt(more.Sum(d => (d - mean) * (d - mean)) / (more.Count - 1));
        double[] t = [12.71, 4.30, 3.18];
        return (mean, t[Math.Min(more.Count, 4) - 2] * spread / Math.Sqrt(more.Count));
    }

    public static string Name(CostParts parts)
    {
        var capture = parts.HasFlag(OnDemand) ? "capture on demand" : parts.HasFlag(CostParts.Capture) ? "capture" : "";
        return !parts.HasFlag(CostParts.Values) ? capture.Length == 0 ? "nothing" : capture : capture.Length == 0 ? "values" : "values and " + capture;
    }

    private int StretchAt(double nowMs) => (int)Math.Clamp((nowMs - _startMs) / StretchMs, 0, Plan.Count);

    private static int IndexOf(CostParts parts, int round)
    {
        for (var i = 0; i < First.Length; i++)
        {
            if (Plan[round * First.Length + i] == parts)
                return round * First.Length + i;
        }
        throw new ArgumentOutOfRangeException(nameof(parts));
    }
}
