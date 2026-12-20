using System.Globalization;
using Iris.Core.Mining;
using Iris.Core.Overlay;
using OpenCvSharp;

namespace Iris.Core.Pipeline;

public sealed class MiningLossCapture : IDisposable
{
    private sealed record Shot(Mat Image, Rect Window, long Sequence, double FrameMs, SignalRead Read);

    private readonly MiningSettings _settings;
    private readonly Dictionary<(int Value, bool Unsure), double> _lastSent = new();
    private readonly List<Shot> _after = new();
    private int? _streakValue;
    private int _streak;
    private Shot? _good;

    public MiningLossCapture(MiningSettings settings) => _settings = settings;

    public Action<LossGroup>? Emit { get; set; }

    public void Clear()
    {
        _streakValue = null;
        _streak = 0;
        DropGroup();
    }

    public void Dispose() => Clear();

    public void Add(SignalRead read, FrameRegion region, CapturedFrame frame, MiningTable table)
    {
        if (Emit is null)
            return;
        if (read.State is SignalState.None)
        {
            Clear();
            return;
        }

        if (read.State == SignalState.Signal && read.Value is { } value)
        {
            if (value != _streakValue)
            {
                _streakValue = value;
                _streak = 0;
            }

            _streak++;
            DropGroup();
            if (_streak >= _settings.LossStreakReads && Cut(read, region, frame) is { } good)
                _good = good;
            return;
        }

        if (read.State != SignalState.Unreadable || _good is null || _streakValue is not { } label)
            return;
        if (Cut(read, region, frame) is not { } shot)
            return;
        _after.Add(shot);
        if (_after.Count < _settings.LossAfterReads)
            return;
        Finish(label, table);
        _streak = 0;
    }

    private Shot? Cut(SignalRead read, FrameRegion region, CapturedFrame frame)
    {
        if (read.Box.IsEmpty || !(read.DigitHeight > 0))
            return null;
        var area = read.Box;
        if (!read.ReadArea.IsEmpty)
        {
            var span = read.ReadArea;
            area = PixelRect.FromEdges(Math.Min(area.X, span.X), Math.Min(area.Y, span.Y), Math.Max(area.Right, span.Right), Math.Max(area.Bottom, span.Bottom));
        }

        var m = _settings.LossCropMarginLines * read.DigitHeight;
        var box = new PixelRect(area.X - m, area.Y - m, area.Width + 2 * m, area.Height + 2 * m);
        return LossGroup.Cut(region.Image, region.Region, box) is { } cut ? new Shot(cut.Image, cut.Window, frame.Sequence, frame.FrameMs, read) : null;
    }

    private void DropGroup()
    {
        foreach (var shot in _after)
            shot.Image.Dispose();
        _after.Clear();
        _good?.Image.Dispose();
        _good = null;
    }

    public static bool Mismatch(string digits, IEnumerable<SignalRead> reads) =>
        reads.Any(read => MiningBoxReader.NumberDigits(read.Text).Length != digits.Length);

    private void Finish(int value, MiningTable table)
    {
        var digits = value.ToString(CultureInfo.InvariantCulture);
        var mismatch = Mismatch(digits, _after.Select(a => a.Read));
        var inTable = table.Contains(value) || table.AboveLimitLabel(value) is not null;
        var unsure = !inTable || mismatch;
        var good = _good!;
        var key = (value, unsure);
        if (_lastSent.TryGetValue(key, out var lastMs) && good.FrameMs - lastMs < _settings.LossCooldownMs)
        {
            DropGroup();
            return;
        }

        _lastSent[key] = good.FrameMs;
        var shots = new List<LossShot> { new("before", good.Image, good.Window, good.Sequence, good.FrameMs) };
        for (var i = 0; i < _after.Count; i++)
            shots.Add(new LossShot("after" + (i + 1).ToString(CultureInfo.InvariantCulture), _after[i].Image, _after[i].Window, _after[i].Sequence, _after[i].FrameMs));
        var label = value.ToString("N0", CultureInfo.InvariantCulture);
        var line = TraceLine.Begin(good.FrameMs, "mng", "loss").Str("kind", "mining").Str("label", label).Bool("unsure", unsure)
            .Str("reason", !inTable ? "value not in the table" : mismatch ? "digit count differs" : "unreadable after a sure streak")
            .Str("tableLabel", table.Lookup(value) ?? table.AboveLimitLabel(value)).Num("dh", good.Read.DigitHeight, 1).Array("shots");
        for (var i = 0; i < shots.Count; i++)
        {
            var read = i == 0 ? good.Read : _after[i - 1].Read;
            var shot = shots[i];
            line.Item().Str("role", shot.Role).Int("seq", shot.Sequence).Num("fms", shot.FrameMs)
                .Box("win", new PixelRect(shot.Window.X, shot.Window.Y, shot.Window.Width, shot.Window.Height))
                .Str("state", read.State.ToString()).Str("text", read.Text).Num("margin", read.MinMargin, 2);
        }

        var sidecar = line.EndArray().Text();
        _good = null;
        _after.Clear();
        Emit!(new LossGroup(unsure, digits, shots, sidecar));
    }
}
