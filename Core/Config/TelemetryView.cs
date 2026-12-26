using System.Globalization;
using System.Text;
using Iris.Core.Lookup;
using Iris.Core.Telemetry;
using Tomlyn;
using Tomlyn.Model;

namespace Iris.Core.Config;

public enum TelemetryBackground
{
    Glass,
    None,
}

public enum TelemetryFlow
{
    Column,
    Line,
}

public enum TelemetrySide
{
    Start,

    Middle,

    End,
}

public sealed record TelemetryGroup(TelemetrySide Across, TelemetrySide Down, double X, double Y, TelemetryFlow Flow, IReadOnlyList<TelemetryValue> Values)
{
    public bool Equals(TelemetryGroup? other) =>
        other is not null && Across == other.Across && Down == other.Down && X == other.X && Y == other.Y && Flow == other.Flow && Values.SequenceEqual(other.Values);

    public override int GetHashCode() => HashCode.Combine(Across, Down, X, Y, Flow, Values.Count);
}

public sealed record TelemetryView
{
    public const int FormatVersion = 1;
    public const int TextSizePercentMin = 75;
    public const int TextSizePercentMax = 150;
    public const int TextSizePercentStep = 5;

    public static readonly IReadOnlyList<TelemetryGroup> HomeGroups =
    [
        new(TelemetrySide.End, TelemetrySide.Start, 100, 0, TelemetryFlow.Column,
            [TelemetryValue.Fps, TelemetryValue.FpsLimit, TelemetryValue.VideoMemory, TelemetryValue.Latency, TelemetryValue.PacketLoss, TelemetryValue.ServerFps]),
        new(TelemetrySide.Start, TelemetrySide.Start, 0, 0, TelemetryFlow.Column,
            [
                TelemetryValue.Shields, TelemetryValue.Hull, TelemetryValue.SessionState, TelemetryValue.GameMode, TelemetryValue.Jurisdiction, TelemetryValue.ArmisticeZone,
                TelemetryValue.CrimeStat, TelemetryValue.Location, TelemetryValue.GameTime, TelemetryValue.Shard,
            ]),
        new(TelemetrySide.Start, TelemetrySide.Start, 0, 28, TelemetryFlow.Column, [TelemetryValue.Contract]),
    ];

    public static TelemetryView Defaults { get; } = new();

    public int TextSizePercent { get; init; } = 100;

    public TelemetryBackground Background { get; init; } = TelemetryBackground.Glass;

    public bool AmberWarnings { get; init; } = true;

    public IReadOnlyList<TelemetryValue> Shown { get; init; } = [TelemetryValue.Fps, TelemetryValue.Latency, TelemetryValue.ServerFps];

    public IReadOnlyList<TelemetryGroup> Groups { get; init; } = HomeGroups;

    public bool IsShown(TelemetryValue value) => Shown.Contains(value);

    public TelemetryView WithShown(TelemetryValue value, bool shown) => IsShown(value) == shown ? this
        : this with { Shown = Enum.GetValues<TelemetryValue>().Where(v => v == value ? shown : IsShown(v)).ToArray() };

    public IReadOnlyList<TelemetryValue> ShownOf(TelemetryGroup group) => group.Values.Where(IsShown).ToArray();

    public static IReadOnlyList<TelemetryGroup> Complete(IEnumerable<TelemetryGroup> groups)
    {
        var placed = new HashSet<TelemetryValue>();
        var kept = new List<TelemetryGroup>();
        foreach (var group in groups)
        {
            var values = group.Values.Where(v => Enum.IsDefined(v) && placed.Add(v)).ToArray();
            if (values.Length > 0)
                kept.Add(group with { Values = values });
        }
        foreach (var home in HomeGroups)
        {
            var missing = home.Values.Where(v => !placed.Contains(v)).ToArray();
            if (missing.Length == 0)
                continue;
            var with = kept.FindIndex(g => g.Values.Any(home.Values.Contains));
            if (with >= 0)
                kept[with] = kept[with] with { Values = [.. kept[with].Values, .. missing] };
            else
                kept.Add(home with { Values = missing });
        }
        return kept.ToArray();
    }

    public bool Equals(TelemetryView? other) =>
        other is not null
        && TextSizePercent == other.TextSizePercent
        && Background == other.Background
        && AmberWarnings == other.AmberWarnings
        && Shown.SequenceEqual(other.Shown)
        && Groups.SequenceEqual(other.Groups);

    public override int GetHashCode() => HashCode.Combine(TextSizePercent, Background, AmberWarnings, Shown.Count, Groups.Count);
}

public static class TelemetryViewToml
{
    public const string FileName = "telemetry.txt";

    private static readonly string[] AcrossWords = ["left", "center", "right"];
    private static readonly string[] DownWords = ["top", "middle", "bottom"];

    public static string Write(TelemetryView view)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine("# IRIS telemetry values on the screen (TOML format); the Interactive Overlay's Telemetry page writes this file");
        sb.AppendLine(string.Create(inv, $"format_version = {TelemetryView.FormatVersion}"));
        sb.AppendLine(string.Create(inv, $"text_size_percent = {view.TextSizePercent}"));
        sb.AppendLine($"background = {SocialConfigToml.Quote(view.Background.ToString().ToLowerInvariant())}");
        sb.AppendLine($"amber_warnings = {(view.AmberWarnings ? "true" : "false")}");
        sb.AppendLine($"shown = [{Keys(view.Shown)}]");
        sb.AppendLine();
        sb.AppendLine("# where the values stand: x and y are the place of the group's anchor in percent of the game window; hidden values keep their place too");
        foreach (var group in view.Groups)
        {
            sb.AppendLine();
            sb.AppendLine("[[groups]]");
            sb.AppendLine($"anchor = {SocialConfigToml.Quote(DownWords[(int)group.Down] + " " + AcrossWords[(int)group.Across])}");
            sb.AppendLine(string.Create(inv, $"x = {group.X:0.0##}"));
            sb.AppendLine(string.Create(inv, $"y = {group.Y:0.0##}"));
            sb.AppendLine($"flow = {SocialConfigToml.Quote(group.Flow.ToString().ToLowerInvariant())}");
            sb.AppendLine($"values = [{Keys(group.Values)}]");
        }
        return sb.ToString();
    }

    public static TelemetryView Read(string text, List<string> warnings)
    {
        if (TomlGuard.Check(text) is { } refused)
        {
            warnings.Add(refused + " Using the default telemetry values.");
            return TelemetryView.Defaults;
        }
        TomlTable root;
        try
        {
            var doc = Toml.Parse(text);
            if (doc.HasErrors)
            {
                warnings.Add("The file is not valid TOML; using the default telemetry values.");
                return TelemetryView.Defaults;
            }
            root = Toml.ToModel(doc);
        }
        catch (Exception)
        {
            warnings.Add("The file is not valid TOML; using the default telemetry values.");
            return TelemetryView.Defaults;
        }

        if (root.TryGetValue("format_version", out var version) && version is long v && v != TelemetryView.FormatVersion)
        {
            warnings.Add($"format_version {v} is not supported; using the default telemetry values.");
            return TelemetryView.Defaults;
        }

        var view = TelemetryView.Defaults;
        if (root.TryGetValue("text_size_percent", out var size))
        {
            if (size is long percent && percent is >= TelemetryView.TextSizePercentMin and <= TelemetryView.TextSizePercentMax)
                view = view with { TextSizePercent = (int)percent };
            else
                warnings.Add($"text_size_percent: must be a whole number from {TelemetryView.TextSizePercentMin} to {TelemetryView.TextSizePercentMax}; using {view.TextSizePercent}.");
        }
        if (root.TryGetValue("background", out var background))
        {
            if (background is string word && Word<TelemetryBackground>(word) is { } known)
                view = view with { Background = known };
            else
                warnings.Add("background: must be \"glass\" or \"none\"; using \"glass\".");
        }
        if (root.TryGetValue("amber_warnings", out var amber))
        {
            if (amber is bool on)
                view = view with { AmberWarnings = on };
            else
                warnings.Add("amber_warnings: must be true or false; using true.");
        }
        if (root.TryGetValue("shown", out var shown))
        {
            if (Values(shown, "shown", warnings) is { } values)
                view = view with { Shown = Enum.GetValues<TelemetryValue>().Where(values.Contains).ToArray() };
            else
                warnings.Add("shown: must be a list of names in quotes; using the default ones.");
        }

        if (!root.TryGetValue("groups", out var raw))
            return view;
        if (raw is not TomlTableArray tables)
        {
            warnings.Add("groups: must be [[groups]] tables; using the default places.");
            return view;
        }
        var groups = new List<TelemetryGroup>();
        foreach (var table in tables)
        {
            if (Group(table, warnings) is { } group)
                groups.Add(group);
        }
        return view with { Groups = TelemetryView.Complete(groups) };
    }

    public static TelemetryView Load(string path, List<string> warnings)
    {
        if (!File.Exists(path))
            return TelemetryView.Defaults;
        try
        {
            return Read(BoundedFile.ReadText(path, CacheSettings.ConfigMaxFileBytes), warnings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warnings.Add("The file could not be read: " + ex.Message);
            return TelemetryView.Defaults;
        }
    }

    public static SaveResult Save(string path, TelemetryView view)
    {
        try
        {
            AtomicFile.WriteText(path, Write(view), keepBackup: true);
            return SaveResult.Ok();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return SaveResult.Failed("The telemetry values could not be saved: " + ex.Message);
        }
    }

    private static TelemetryGroup? Group(TomlTable table, List<string> warnings)
    {
        var values = table.TryGetValue("values", out var raw) ? Values(raw, "values", warnings) : null;
        var words = table.TryGetValue("anchor", out var anchor) && anchor is string text ? text.Trim().ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries) : [];
        var down = words.Length == 2 ? Array.IndexOf(DownWords, words[0]) : -1;
        var across = words.Length == 2 ? Array.IndexOf(AcrossWords, words[1]) : -1;
        if (values is null || down < 0 || across < 0 || Percent(table, "x") is not { } x || Percent(table, "y") is not { } y)
        {
            warnings.Add("A group was left out: it needs an anchor (\"top left\"), x and y from 0 to 100, and its values.");
            return null;
        }
        var flow = TelemetryFlow.Column;
        if (table.TryGetValue("flow", out var how))
        {
            if (how is string word && Word<TelemetryFlow>(word) is { } known)
                flow = known;
            else
                warnings.Add("flow: must be \"column\" or \"line\"; using \"column\".");
        }
        return new TelemetryGroup((TelemetrySide)across, (TelemetrySide)down, x, y, flow, values);
    }

    private static IReadOnlyList<TelemetryValue>? Values(object raw, string key, List<string> warnings)
    {
        if (raw is not TomlArray array)
            return null;
        var values = new List<TelemetryValue>();
        foreach (var item in array)
        {
            if (item is not string name)
                return null;
            if (TelemetryValues.FromKey(name.Trim()) is { } value)
                values.Add(value);
            else
                warnings.Add($"{key}: an unknown value was left out.");
        }
        return values;
    }

    private static double? Percent(TomlTable table, string key)
    {
        double? number = table.TryGetValue(key, out var raw) ? raw switch { double d => d, long l => l, _ => null } : null;
        return number is >= 0 and <= 100 ? number : null;
    }

    private static T? Word<T>(string word) where T : struct, Enum =>
        Enum.TryParse<T>(word.Trim(), ignoreCase: true, out var value) && Enum.IsDefined(value) && !char.IsAsciiDigit(word.Trim().FirstOrDefault('0')) ? value : null;

    private static string Keys(IEnumerable<TelemetryValue> values) => string.Join(", ", values.Select(v => SocialConfigToml.Quote(TelemetryValues.Of(v).Key)));
}
