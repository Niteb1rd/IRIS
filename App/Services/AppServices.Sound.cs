
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Iris.Core.Config;
using Iris.Core.Overlay;

namespace Iris.App.Services;

public sealed partial class AppServices
{
    public SoundConfig SoundSettings { get; private set; } = SoundConfig.Defaults;

    public NotificationSounds Notifications { get; private set; } = null!;

    public event EventHandler? SoundSettingsApplied;

    private void LoadSoundSettings()
    {
        var warnings = new List<string>();
        SoundSettings = SoundConfigToml.Load(Paths.SoundsFile, warnings);
        foreach (var warning in warnings)
            Log.Write(Clock.UtcNow, SoundConfigToml.FileName + ": " + warning);
        Notifications = new NotificationSounds(this);
    }

    public SaveResult UpdateSoundSettings(Func<SoundConfig, SoundConfig> change)
    {
        var changed = change(SoundSettings);
        if (changed == SoundSettings)
            return SaveResult.Ok();
        var saved = SoundConfigToml.Save(Paths.SoundsFile, changed);
        if (!saved.Success)
            return saved;
        SoundSettings = changed;
        SoundSettingsApplied?.Invoke(this, EventArgs.Empty);
        return saved;
    }

    public string? AddUserSound(string path)
    {
        var fileName = Path.GetFileName(path);
        byte[] bytes;
        try
        {
            using var stream = File.OpenRead(path);
            bytes = BoundedFile.ReadBytes(stream, WavFile.MaxBytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"{fileName} was not added: {ex.Message}";
        }
        if (bytes.Length > WavFile.MaxBytes)
            return $"{fileName} was not added: it is too large for a sound of up to {WavFile.MaxSeconds:0} s.";
        if (WavFile.Read(bytes, fileName, out var problem) is null)
            return problem;

        try
        {
            Directory.CreateDirectory(Paths.SoundsFolder);
            var target = SoundFileName(fileName);
            var copy = Path.Combine(Paths.SoundsFolder, target);
            File.WriteAllBytes(copy, bytes);
            var saved = UpdateSoundSettings(s => s with { UserSounds = [.. s.UserSounds, new UserSound(s.NameFor(fileName), target, SoundConfig.DefaultVolumePercent)] });
            if (saved.Success)
                return null;
            File.Delete(copy);
            return saved.Error;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"{fileName} was not added: {ex.Message}";
        }
    }

    public SaveResult RemoveUserSound(UserSound sound)
    {
        var saved = UpdateSoundSettings(s => s.FindUserSound(sound.Name) is { } found ? s.Remove(found) : s);
        if (!saved.Success)
            return saved;
        try
        {
            var file = Path.Combine(Paths.SoundsFolder, sound.File);
            if (SoundConfigToml.IsPlainFileName(sound.File) && File.Exists(file))
                File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Write(Clock.UtcNow, $"The sound file {sound.File} could not be removed: {ex.Message}");
        }
        return saved;
    }

    private string SoundFileName(string fileName)
    {
        var stem = new string(Path.GetFileNameWithoutExtension(fileName).Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').ToArray());
        if (stem.Length == 0)
            stem = "sound";
        var name = stem + ".wav";
        bool Taken(string candidate) => File.Exists(Path.Combine(Paths.SoundsFolder, candidate))
            || SoundSettings.UserSounds.Any(u => string.Equals(u.File, candidate, StringComparison.OrdinalIgnoreCase));
        for (var n = 2; Taken(name); n++)
            name = stem + "-" + n.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".wav";
        return name;
    }
}
