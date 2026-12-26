using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Threading;
using Iris.Core.Assay;
using Iris.Core.Config;
using Iris.Core.Mining;
using Iris.Core.Overlay;

namespace Iris.App.Services;

public sealed class NotificationSounds
{
    private const string UserKeyPrefix = "user:";

    private readonly AppServices _services;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly SoundNotifier _notifier = new();
    private readonly Dictionary<string, WavFile> _userFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _brokenLogged = new(StringComparer.OrdinalIgnoreCase);
    private SoundConfig _usedSounds = SoundConfig.Defaults;
    private IReadOnlyDictionary<string, double> _usedLengths = new Dictionary<string, double>();
    private SocialConfig? _usedList;

    public NotificationSounds(AppServices services)
    {
        _services = services;
        services.SoundSettingsApplied += (_, _) => Refresh();
        services.ListApplied += (_, _) => _dispatcher.BeginInvoke(new Action(Refresh));
        Refresh();
    }

    public void Feed(IReadOnlyList<BracketItem> brackets, MiningState? mining, AssayState? assay, double nowMs)
    {
        var list = _services.CurrentConfig;
        if (!ReferenceEquals(list, Volatile.Read(ref _usedList)))
        {
            Volatile.Write(ref _usedList, list);
            _notifier.Use(Volatile.Read(ref _usedSounds), list, Volatile.Read(ref _usedLengths));
        }
        var busy = _services.Sounds.IsPlaying;
        _notifier.Brackets(brackets, nowMs);
        _notifier.Mining(mining?.LockedMs ?? double.NaN, mining?.Label, nowMs);
        if (assay is not null)
            _notifier.Quality(assay.ScanMs, assay.Quality, assay.ConfirmedMs, nowMs, busy);
        if (_notifier.Due(nowMs, busy) is { } sound)
            _dispatcher.BeginInvoke(new Action(() => Notify(sound)));
    }

    private void Notify(string sound)
    {
        if (!_services.Sounds.IsPlaying)
            Play(sound);
    }

    public void Play(string name)
    {
        var config = _services.SoundSettings;
        var master = _services.Settings.SoundVolumePercent;
        if (SoundConfig.BuiltIn(name) is { } builtIn)
        {
            var volume = config.VolumeOf(builtIn) * master;
            _services.Sounds.Play("alert:" + builtIn, volume, () => UiSounds.Wav(UiSounds.Samples(builtIn), volume / 10000.0));
            return;
        }
        if (config.FindUserSound(name) is not { } user || UserFile(user) is not { } file)
            return;
        var userVolume = user.VolumePercent * master;
        _services.Sounds.Play(UserKeyPrefix + user.File, userVolume, () => file.Wav(userVolume / 10000.0));
    }

    private void Refresh()
    {
        var config = _services.SoundSettings;
        var lengths = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var sound in Enum.GetValues<AlertSound>())
            lengths[UiSounds.NameOf(sound)] = UiSounds.DurationMs(sound);
        var kept = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var user in config.UserSounds)
        {
            kept.Add(user.File);
            if (UserFile(user) is { } file)
                lengths[user.Name] = file.Seconds * 1000.0;
        }
        foreach (var gone in _userFiles.Keys.Where(k => !kept.Contains(k)).ToList())
        {
            _userFiles.Remove(gone);
            _services.Sounds.Forget(UserKeyPrefix + gone);
        }
        foreach (var gone in _brokenLogged.Keys.Where(k => !kept.Contains(k)).ToList())
            _brokenLogged.Remove(gone);
        var list = _services.CurrentConfig;
        Volatile.Write(ref _usedSounds, config);
        Volatile.Write(ref _usedLengths, lengths);
        Volatile.Write(ref _usedList, list);
        _notifier.Use(config, list, lengths);
    }

    private WavFile? UserFile(UserSound user)
    {
        if (_userFiles.TryGetValue(user.File, out var known))
            return known;
        var path = Path.Combine(_services.Paths.SoundsFolder, user.File);
        string? problem = null;
        WavFile? file = null;
        try
        {
            using var stream = File.OpenRead(path);
            var bytes = BoundedFile.ReadBytes(stream, WavFile.MaxBytes);
            file = bytes.Length > WavFile.MaxBytes ? null : WavFile.Read(bytes, user.File, out problem);
            problem ??= file is null ? "the file is too large" : null;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            problem = "the file is missing";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problem = $"the file cannot be read ({ex.GetType().Name})";
        }
        if (file is null)
        {
            var added = user.File + " was not added: ";
            if (problem is not null && problem.StartsWith(added, StringComparison.Ordinal))
                problem = problem.Substring(added.Length).TrimEnd('.');
            if (_brokenLogged.TryAdd(user.File, problem ?? string.Empty))
                _services.Log.Write(_services.Clock.UtcNow, $"The sound {user.Name} ({user.File}) cannot be played: {problem}");
            return null;
        }
        _userFiles[user.File] = file;
        return file;
    }
}
