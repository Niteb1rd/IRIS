using System.Globalization;
using System.Text;
using Iris.Core.Lookup;
using Iris.Core.Overlay;
using Tomlyn;
using Tomlyn.Model;

namespace Iris.Core.Config;

public enum SoundRuleKind
{
    Player,
    Org,
    Attribute,
}

public sealed record NameSoundRule(SoundRuleKind Kind, OverlayColor Color, string Sound);

public sealed record MiningSoundRule(string Ore, string Sound);

public sealed record UserSound(string Name, string File, int VolumePercent);

public sealed record SoundConfig
{
    public const int FormatVersion = 1;
    public const int CooldownSecondsMin = 1;
    public const int CooldownSecondsMax = 999;
    public const int DefaultNameCooldownSeconds = 30;
    public const int DefaultMiningCooldownSeconds = 5;
    public const int VolumePercentStep = 5;

    public const int NameMaxLength = 20;

    public const int DefaultVolumePercent = 100;

    public static readonly IReadOnlyList<int> DefaultVolumes = [.. Enum.GetValues<AlertSound>().Select(_ => DefaultVolumePercent)];

    public static SoundConfig Defaults { get; } = new();

    public int NameCooldownSeconds { get; init; } = DefaultNameCooldownSeconds;

    public int MiningCooldownSeconds { get; init; } = DefaultMiningCooldownSeconds;

    public IReadOnlyList<int> Volumes { get; init; } = DefaultVolumes;

    public IReadOnlyList<UserSound> UserSounds { get; init; } = [];

    public IReadOnlyList<NameSoundRule> NameRules { get; init; } = [];

    public IReadOnlyList<MiningSoundRule> MiningRules { get; init; } = [];

    public IEnumerable<string> SoundNames => Enum.GetValues<AlertSound>().Select(UiSounds.NameOf).Concat(UserSounds.Select(u => u.Name));

    public int VolumeOf(AlertSound sound) => (int)sound < Volumes.Count ? Volumes[(int)sound] : DefaultVolumes[(int)sound];

    public SoundConfig WithVolume(AlertSound sound, int percent)
    {
        var volumes = Enum.GetValues<AlertSound>().Select(VolumeOf).ToArray();
        volumes[(int)sound] = Math.Clamp(percent, 0, 100);
        return this with { Volumes = volumes };
    }

    public static AlertSound? BuiltIn(string name)
    {
        foreach (var sound in Enum.GetValues<AlertSound>())
        {
            if (string.Equals(UiSounds.NameOf(sound), name, StringComparison.OrdinalIgnoreCase))
                return sound;
        }
        return null;
    }

    public UserSound? FindUserSound(string name) => UserSounds.FirstOrDefault(u => string.Equals(u.Name, name, StringComparison.OrdinalIgnoreCase));

    public string? NameProblem(string name, UserSound? except = null)
    {
        if (name.Length == 0)
            return "A sound needs a name.";
        if (name.Length > NameMaxLength || !name.All(char.IsAsciiLetterOrDigit))
            return $"Names are letters and digits only, at most {NameMaxLength}.";
        if (BuiltIn(name) is not null || UserSounds.Any(u => !ReferenceEquals(u, except) && string.Equals(u.Name, name, StringComparison.OrdinalIgnoreCase)))
            return $"{name} is already used.";
        return null;
    }

    public string NameFor(string fileName)
    {
        var stem = new string(Path.GetFileNameWithoutExtension(fileName).Where(char.IsAsciiLetterOrDigit).ToArray());
        if (stem.Length == 0)
            stem = "Sound";
        stem = stem[..Math.Min(stem.Length, NameMaxLength)];
        if (NameProblem(stem) is null)
            return stem;
        for (var n = 2; ; n++)
        {
            var suffix = n.ToString(CultureInfo.InvariantCulture);
            var name = stem[..Math.Min(stem.Length, NameMaxLength - suffix.Length)] + suffix;
            if (NameProblem(name) is null)
                return name;
        }
    }

    public SoundConfig Rename(UserSound sound, string name) => this with
    {
        UserSounds = UserSounds.Select(u => ReferenceEquals(u, sound) ? u with { Name = name } : u).ToArray(),
        NameRules = NameRules.Select(r => Same(r.Sound, sound.Name) ? r with { Sound = name } : r).ToArray(),
        MiningRules = MiningRules.Select(r => Same(r.Sound, sound.Name) ? r with { Sound = name } : r).ToArray(),
    };

    public SoundConfig Remove(UserSound sound)
    {
        var fallback = UiSounds.NameOf(AlertSound.Blip);
        return this with
        {
            UserSounds = UserSounds.Where(u => !ReferenceEquals(u, sound)).ToArray(),
            NameRules = NameRules.Select(r => Same(r.Sound, sound.Name) ? r with { Sound = fallback } : r).ToArray(),
            MiningRules = MiningRules.Select(r => Same(r.Sound, sound.Name) ? r with { Sound = fallback } : r).ToArray(),
        };
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    public bool Equals(SoundConfig? other) =>
        other is not null
        && NameCooldownSeconds == other.NameCooldownSeconds
        && MiningCooldownSeconds == other.MiningCooldownSeconds
        && Volumes.SequenceEqual(other.Volumes)
        && UserSounds.SequenceEqual(other.UserSounds)
        && NameRules.SequenceEqual(other.NameRules)
        && MiningRules.SequenceEqual(other.MiningRules);

    public override int GetHashCode() => HashCode.Combine(NameCooldownSeconds, MiningCooldownSeconds, Volumes.Count, UserSounds.Count, NameRules.Count, MiningRules.Count);
}

public static class SoundConfigToml
{
    public const string FileName = "sounds.txt";

    public const string FolderName = "sounds";

    public static string Write(SoundConfig config)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# IRIS notification sounds (TOML format); the Interactive Overlay's Sound page writes this file");
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"format_version = {SoundConfig.FormatVersion}"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"name_cooldown_seconds = {config.NameCooldownSeconds}"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"mining_cooldown_seconds = {config.MiningCooldownSeconds}"));
        sb.AppendLine();
        sb.AppendLine("[volumes]");
        foreach (var sound in Enum.GetValues<AlertSound>())
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"{Key(sound)} = {config.VolumeOf(sound)}"));
        foreach (var user in config.UserSounds)
        {
            sb.AppendLine();
            sb.AppendLine("[[user_sounds]]");
            sb.AppendLine($"name = {SocialConfigToml.Quote(user.Name)}");
            sb.AppendLine($"file = {SocialConfigToml.Quote(user.File)}");
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"volume = {user.VolumePercent}"));
        }
        foreach (var rule in config.NameRules)
        {
            sb.AppendLine();
            sb.AppendLine("[[name_rules]]");
            sb.AppendLine($"kind = {SocialConfigToml.Quote(rule.Kind.ToString())}");
            sb.AppendLine($"color = {SocialConfigToml.Quote(rule.Color.ToString())}");
            sb.AppendLine($"sound = {SocialConfigToml.Quote(rule.Sound)}");
        }
        foreach (var rule in config.MiningRules)
        {
            sb.AppendLine();
            sb.AppendLine("[[mining_rules]]");
            sb.AppendLine($"ore = {SocialConfigToml.Quote(rule.Ore)}");
            sb.AppendLine($"sound = {SocialConfigToml.Quote(rule.Sound)}");
        }
        return sb.ToString();
    }

    public static SoundConfig Read(string text, List<string> warnings)
    {
        if (TomlGuard.Check(text) is { } refused)
        {
            warnings.Add(refused + " Using the default sounds.");
            return SoundConfig.Defaults;
        }
        TomlTable root;
        try
        {
            var doc = Toml.Parse(text);
            if (doc.HasErrors)
            {
                warnings.Add("The file is not valid TOML; using the default sounds.");
                return SoundConfig.Defaults;
            }
            root = Toml.ToModel(doc);
        }
        catch (Exception)
        {
            warnings.Add("The file is not valid TOML; using the default sounds.");
            return SoundConfig.Defaults;
        }

        if (root.TryGetValue("format_version", out var version) && version is long v && v != SoundConfig.FormatVersion)
        {
            warnings.Add($"format_version {v} is not supported; using the default sounds.");
            return SoundConfig.Defaults;
        }

        var config = SoundConfig.Defaults with
        {
            NameCooldownSeconds = Seconds(root, "name_cooldown_seconds", SoundConfig.DefaultNameCooldownSeconds, warnings),
            MiningCooldownSeconds = Seconds(root, "mining_cooldown_seconds", SoundConfig.DefaultMiningCooldownSeconds, warnings),
        };

        if (root.TryGetValue("volumes", out var raw) && raw is TomlTable volumes)
        {
            foreach (var sound in Enum.GetValues<AlertSound>())
            {
                if (volumes.TryGetValue(Key(sound), out var value))
                {
                    if (value is long percent)
                        config = config.WithVolume(sound, (int)Math.Clamp(percent, 0, 100));
                    else
                        warnings.Add($"volumes.{Key(sound)}: must be a whole number from 0 to 100.");
                }
            }
        }

        var users = new List<UserSound>();
        foreach (var table in Tables(root, "user_sounds"))
        {
            var name = Text(table, "name");
            var file = Text(table, "file");
            var volume = SoundConfig.DefaultVolumePercent;
            if (table.TryGetValue("volume", out var vol))
            {
                if (vol is long l && l is >= 0 and <= 100)
                    volume = (int)l;
                else
                    warnings.Add($"The volume of the user sound {name ?? "with no name"} must be a whole number from 0 to 100; using {SoundConfig.DefaultVolumePercent}.");
            }
            var partial = config with { UserSounds = users.ToArray() };
            if (name is null || file is null || !IsPlainFileName(file) || partial.NameProblem(name) is not null
                || users.Any(u => string.Equals(u.File, file, StringComparison.OrdinalIgnoreCase)))
            {
                warnings.Add($"A user sound ({name ?? "no name"}) was left out: its name or file is not valid.");
                continue;
            }
            users.Add(new UserSound(name, file, volume));
        }
        config = config with { UserSounds = users.ToArray() };
        var names = config.SoundNames.ToHashSet(StringComparer.OrdinalIgnoreCase);

        var nameRules = new List<NameSoundRule>();
        foreach (var table in Tables(root, "name_rules"))
        {
            var sound = Text(table, "sound");
            if (Enum.TryParse<SoundRuleKind>(Text(table, "kind"), ignoreCase: true, out var kind)
                && Enum.TryParse<OverlayColor>(Text(table, "color"), ignoreCase: true, out var color)
                && Enum.IsDefined(kind) && Enum.IsDefined(color)
                && sound is not null && names.Contains(sound)
                && !nameRules.Any(r => r.Kind == kind && r.Color == color))
                nameRules.Add(new NameSoundRule(kind, color, sound));
            else
                warnings.Add("A Name Brackets rule was left out: its kind, colour or sound is not valid, or another rule has its colour.");
        }

        var miningRules = new List<MiningSoundRule>();
        foreach (var table in Tables(root, "mining_rules"))
        {
            var ore = Text(table, "ore");
            var sound = Text(table, "sound");
            if (ore is { Length: > 0 } && sound is not null && names.Contains(sound) && !miningRules.Any(r => string.Equals(r.Ore, ore, StringComparison.OrdinalIgnoreCase)))
                miningRules.Add(new MiningSoundRule(ore, sound));
            else
                warnings.Add("A Mining Signal rule was left out: its ore or sound is not valid, or another rule has its ore.");
        }

        return config with { NameRules = nameRules.ToArray(), MiningRules = miningRules.ToArray() };
    }

    public static SoundConfig Load(string path, List<string> warnings)
    {
        if (!File.Exists(path))
            return SoundConfig.Defaults;
        try
        {
            return Read(BoundedFile.ReadText(path, CacheSettings.ConfigMaxFileBytes), warnings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warnings.Add("The file could not be read: " + ex.Message);
            return SoundConfig.Defaults;
        }
    }

    public static SaveResult Save(string path, SoundConfig config)
    {
        try
        {
            AtomicFile.WriteText(path, Write(config), keepBackup: true);
            return SaveResult.Ok();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return SaveResult.Failed("The sounds could not be saved: " + ex.Message);
        }
    }

    public static bool IsPlainFileName(string file) =>
        file.Length > 4 && file.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) && file == Path.GetFileName(file)
        && file.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && file.IndexOfAny(['/', '\\', ':']) < 0 && file != "." && file != "..";

    private static string Key(AlertSound sound) => UiSounds.NameOf(sound).Replace(' ', '_').ToLowerInvariant();

    private static int Seconds(TomlTable root, string key, int fallback, List<string> warnings)
    {
        if (!root.TryGetValue(key, out var raw))
            return fallback;
        if (raw is long value && value >= SoundConfig.CooldownSecondsMin && value <= SoundConfig.CooldownSecondsMax)
            return (int)value;
        warnings.Add($"{key}: must be a whole number from {SoundConfig.CooldownSecondsMin} to {SoundConfig.CooldownSecondsMax}; using {fallback}.");
        return fallback;
    }

    private static IEnumerable<TomlTable> Tables(TomlTable root, string key) =>
        root.TryGetValue(key, out var raw) && raw is TomlTableArray array ? array : [];

    private static string? Text(TomlTable table, string key) => table.TryGetValue(key, out var raw) && raw is string s ? s.Trim() : null;
}
