using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Media;
using System.Threading;
using Iris.Core;
using Iris.Core.Overlay;

namespace Iris.App.Services;

public sealed class UiSoundPlayer : IDisposable
{
    private readonly ILog _log;
    private readonly IClock _clock;
    private readonly Dictionary<string, (int Volume, SoundPlayer Player)> _players = new(StringComparer.Ordinal);
    private bool _failureLogged;
    private long _playingUntil;

    public UiSoundPlayer(ILog log, IClock clock)
    {
        _log = log;
        _clock = clock;
    }

    public void Play(UiSound sound, int volumePercent) => Play("ui:" + sound, volumePercent, () => UiSounds.Wav(sound, volumePercent));

    public void Play(string key, int volumeKey, Func<byte[]> wav)
    {
        if (volumeKey <= 0)
            return;
        try
        {
            if (!_players.TryGetValue(key, out var entry) || entry.Volume != volumeKey)
            {
                if (_players.Remove(key))
                {
                    entry.Player.Stop();
                    entry.Player.Dispose();
                }
                var bytes = wav();
                var player = new SoundPlayer(new MemoryStream(bytes));
                player.Load();
                _lengthsMs[key] = WavLengthMs(bytes);
                entry = (volumeKey, player);
                _players[key] = entry;
            }
            entry.Player.Play();
            Interlocked.Exchange(ref _playingUntil, Environment.TickCount64 + (long)Math.Ceiling(_lengthsMs.GetValueOrDefault(key)));
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException or Win32Exception)
        {
            if (_failureLogged)
                return;
            _failureLogged = true;
            _log.Write(_clock.UtcNow, "A sound could not be played: " + ex.Message);
        }
    }

    public void Forget(string prefix)
    {
        foreach (var key in _players.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToList())
        {
            var (_, player) = _players[key];
            _players.Remove(key);
            player.Stop();
            player.Dispose();
        }
    }

    public bool IsPlaying => Environment.TickCount64 < Interlocked.Read(ref _playingUntil);

    private readonly Dictionary<string, double> _lengthsMs = new(StringComparer.Ordinal);

    private static double WavLengthMs(byte[] bytes)
    {
        if (bytes.Length < 44)
            return 0;
        var byteRate = BitConverter.ToInt32(bytes, 28);
        var data = BitConverter.ToInt32(bytes, 40);
        return byteRate > 0 ? data * 1000.0 / byteRate : 0;
    }

    public void Dispose()
    {
        foreach (var (_, player) in _players.Values)
        {
            player.Stop();
            player.Dispose();
        }
        _players.Clear();
    }
}
