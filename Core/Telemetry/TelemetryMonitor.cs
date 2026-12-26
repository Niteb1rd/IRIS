using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Iris.Core.Telemetry;

public readonly record struct TelemetryRequest(bool Enabled, int Port, bool LogFields = false);

public sealed class TelemetryMonitor
{
    private const string FieldPrefix = "Telemetry fields: ";

    private readonly TelemetryClient _client;
    private readonly Func<TelemetryRequest> _wanted;
    private readonly Func<PassphraseLookup?> _findPassphrase;
    private readonly ILog _log;
    private readonly IClock _clock;
    private readonly bool _logValues;
    private readonly Lock _gate = new();
    private readonly TelemetryContractMemory _contract = new();

    private string _lastNote = string.Empty;
    private TelemetryState _state;
    private TelemetrySnapshot? _latest;
    private long _lastFrameMs;
    private long _lastValuesMs;
    private long _frames;
    private long _bytes;
    private long _decodeTicks;
    private bool _silent;
    private long _callStartedMs;
    private long _answeredMs;
    private bool _noAnswerNoted;
    private long _fieldLines;

    public TelemetryMonitor(TelemetryClient client, Func<TelemetryRequest> wanted, Func<PassphraseLookup?> findPassphrase, ILog log, IClock clock, bool logValues)
    {
        _client = client;
        _wanted = wanted;
        _findPassphrase = findPassphrase;
        _log = log;
        _clock = clock;
        _logValues = logValues;
    }

    public int SilentAfterMs { get; init; } = TelemetrySettings.SilentAfterMs;

    public int NoAnswerMs { get; init; } = TelemetrySettings.NoAnswerNoteMs;

    public TelemetrySnapshot? Latest
    {
        get
        {
            lock (_gate)
                return _latest;
        }
    }

    public TelemetryState State
    {
        get
        {
            lock (_gate)
                return _state;
        }
    }

    public async Task RunAsync(CancellationToken stop)
    {
        var attempt = 0;
        string? refused = null;
        long refusedAtMs = 0;
        var wasOn = false;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var want = _wanted();
                if (!want.Enabled)
                {
                    if (wasOn)
                        Note(TelemetryState.Off, "off");
                    wasOn = false;
                    attempt = 0;
                    refused = null;
                    await Task.Delay(TelemetrySettings.SettingsPollMs, stop).ConfigureAwait(false);
                    continue;
                }
                wasOn = true;

                var lookup = _findPassphrase();
                if (lookup is not { State: PassphraseState.Found, Value: not null } found)
                {
                    Note(LookupState(lookup), LookupText(lookup));
                    await WaitAsync(TelemetrySettings.LookupRetryMs, want, stop).ConfigureAwait(false);
                    continue;
                }
                var passphrase = found.Value!;
                if (refused == passphrase && Environment.TickCount64 - refusedAtMs < TelemetrySettings.RejectedRetryMs)
                {
                    lock (_gate)
                        _state = TelemetryState.BadPassphrase;
                    await WaitAsync(TelemetrySettings.LookupRetryMs, want, stop).ConfigureAwait(false);
                    continue;
                }

                TelemetryEnd end;
                lock (_gate)
                {
                    if (_state is TelemetryState.Off or TelemetryState.NoGame or TelemetryState.NoProfile or TelemetryState.NoPassphrase)
                        _state = TelemetryState.Connecting;
                    _callStartedMs = Environment.TickCount64;
                    _answeredMs = 0;
                    _noAnswerNoted = false;
                }
                var fields = _logValues && want.LogFields && _fieldLines < TelemetrySettings.FieldMaxLinesPerRun ? new TelemetryFieldLog(passphrase) : null;
                using (var session = CancellationTokenSource.CreateLinkedTokenSource(stop))
                {
                    var watch = WatchAsync(want, session);
                    end = await _client.RunAsync(want.Port, passphrase, () => OnConnected(want.Port, fields is not null), (snapshot, message, ticks) => OnFrame(snapshot, message, ticks, passphrase, fields), session.Token).ConfigureAwait(false);
                    session.Cancel();
                    await watch.ConfigureAwait(false);
                }
                if (fields is not null)
                {
                    WriteFields(fields.Finish(Environment.TickCount64));
                    if (fields.LeftOut)
                        _log.Write(_clock.UtcNow, FieldPrefix + "some lines were left out (they held the passphrase's text)");
                }
                var good = EndSession();
                if (stop.IsCancellationRequested)
                    break;
                if (end.Kind == TelemetryEndKind.Stopped)
                    continue;

                Note(EndState(end.Kind, end.GrpcStatus), EndText(end, want.Port));
                if (end.Kind == TelemetryEndKind.Unauthenticated)
                {
                    refused = passphrase;
                    refusedAtMs = Environment.TickCount64;
                }
                else
                {
                    refused = null;
                }

                if (good)
                    attempt = 0;
                var wait = TelemetrySettings.BackoffMs(attempt);
                attempt++;
                if (end.Kind == TelemetryEndKind.Unreachable)
                    wait = Math.Min(wait, TelemetrySettings.LookupRetryMs);
                await WaitAsync(wait, want, stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _ = EndSession();
                Note(TelemetryState.Connecting, "stopped by an error (" + ex.GetType().Name + "); trying again");
                try
                {
                    await Task.Delay(TelemetrySettings.BackoffMaxMs, stop).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    public static TelemetryState LookupState(PassphraseLookup? lookup) => lookup?.State switch
    {
        null => TelemetryState.NoGame,
        PassphraseState.NoFile => TelemetryState.NoProfile,
        PassphraseState.Missing => TelemetryState.NoPassphrase,
        PassphraseState.Invalid => TelemetryState.BadPassphrase,
        _ => TelemetryState.Connecting,
    };

    public static TelemetryState EndState(TelemetryEndKind end, int? grpcStatus = null) => end switch
    {
        TelemetryEndKind.Unreachable or TelemetryEndKind.Unavailable => TelemetryState.NoAnswer,
        TelemetryEndKind.NotTelemetry => grpcStatus is null ? TelemetryState.NotTelemetry : TelemetryState.Unreadable,
        TelemetryEndKind.Unauthenticated => TelemetryState.BadPassphrase,
        TelemetryEndKind.Malformed or TelemetryEndKind.Refused => TelemetryState.Unreadable,
        _ => TelemetryState.Connecting,
    };

    public static string LookupText(PassphraseLookup? lookup) => lookup?.State switch
    {
        null => "waiting for Star Citizen to run",
        PassphraseState.NoFile => "the game's profile file (attributes.xml) could not be read",
        PassphraseState.Missing => "the game's profile holds no telemetry passphrase; turn on Game Telemetry in the game (Options > Comms, FOIP, VR & Head Tracking)",
        PassphraseState.Invalid => "the telemetry passphrase in the game's profile is not one the game accepts; make a new one in the game's options",
        _ => "the telemetry passphrase was found",
    };

    public static string EndText(TelemetryEnd end, int port)
    {
        var p = port.ToString(CultureInfo.InvariantCulture);
        var text = end.Kind switch
        {
            TelemetryEndKind.Unreachable => $"nothing answers on port {p}; is Game Telemetry on in the game (Options > Comms, FOIP, VR & Head Tracking), and is this the game's port?",
            TelemetryEndKind.NotTelemetry => $"port {p} answers, but not as the game's telemetry service",
            TelemetryEndKind.Unauthenticated => "the game refused the passphrase from its profile; it may have made a new one that is not saved yet",
            TelemetryEndKind.Throttled => "the game refuses calls for a moment (too many wrong passphrases were sent to it)",
            TelemetryEndKind.Unavailable => "the game stopped its telemetry service, or has no passphrase yet",
            TelemetryEndKind.Ended => "the game ended the stream",
            TelemetryEndKind.Dropped => "the connection to the game was lost",
            TelemetryEndKind.Malformed => "the stream could not be read",
            TelemetryEndKind.Refused => "the game refused the call",
            _ => "stopped",
        };
        var extra = new List<string>();
        if (end.GrpcStatus is { } status)
            extra.Add("status " + status.ToString(CultureInfo.InvariantCulture));
        if (end.Detail.Length > 0)
            extra.Add(end.Detail);
        if (end.Frames > 0)
            extra.Add(end.Frames.ToString(CultureInfo.InvariantCulture) + " frames received");
        return extra.Count == 0 ? text : text + " (" + string.Join("; ", extra) + ")";
    }

    public static string? ValuesText(TelemetrySnapshot snapshot, ReadOnlySpan<byte> frame, string passphrase)
    {
        if (passphrase.Length > 0 && frame.IndexOf(Encoding.UTF8.GetBytes(passphrase)) >= 0)
            return null;
        var text = ValuesText(snapshot);
        return TelemetryPassphrase.IsIn(text, passphrase, TelemetrySettings.MaxTextChars) ? null : text;
    }

    public static string ValuesText(TelemetrySnapshot snapshot)
    {
        var inv = CultureInfo.InvariantCulture;
        var parts = new List<string>
        {
            "state " + (snapshot.HasGame ? snapshot.State.ToString() : "not sent"),
            "menu " + (snapshot.MenuOpen ? "open" : "closed"),
            "mode " + (snapshot.GameMode.Length == 0 ? "unknown" : "\"" + snapshot.GameMode + "\""),
            "seat mode " + (snapshot.OperatorMode == OperatorMode.None ? "none" : snapshot.OperatorMode.ToString()),
        };
        if (snapshot.Shields is { } shields)
        {
            var sides = string.Join("/", snapshot.ShieldSides.Select(side => (side * 100f).ToString("0", inv)));
            parts.Add("shields " + (snapshot.ShieldsOff ? "off, " : "") + (shields * 100f).ToString("0", inv) + " %" + (sides.Length == 0 ? "" : " (sides " + sides
                + (snapshot.ShieldSidesMayHoldMore ? ", those of 100 or more" : "") + ")"));
        }
        if (snapshot.Debug is not { } debug)
        {
            parts.Add("no debug values (turn on Game Telemetry Debug Info in the game for FPS, ping and shard)");
            return string.Join(", ", parts);
        }
        parts.Add("FPS " + debug.Fps.ToString("0.#", inv));
        parts.Add("frame " + debug.FrameTimeMs.ToString("0.0", inv) + " ms (main " + debug.MainThreadMs.ToString("0.0", inv) + ", render " + debug.RenderThreadMs.ToString("0.0", inv)
            + ", GPU " + (debug.GpuMs is { } gpu ? gpu.ToString("0.0", inv) : "none") + ")");
        parts.Add("ping " + (debug.LatencyMs is { } latency ? latency.ToString("0", inv) + " ms" : "none"));
        parts.Add("packet loss " + (debug.PacketLossPercent is { } loss ? loss.ToString("0.0", inv) + " %" : "none"));
        parts.Add("server FPS " + (debug.ServerFps is { } server ? server.ToString("0.#", inv) : "none"));
        parts.Add("video memory " + (debug.VideoMemoryUsedMb is { } used
            ? used.ToString(inv) + " of " + (debug.VideoMemoryBudgetMb ?? 0).ToString(inv) + " MB"
            : "none"));
        parts.Add("shard " + (debug.ShardName is null ? "none" : "\"" + debug.ShardName + "\""));
        return string.Join(", ", parts);
    }

    private void OnConnected(int port, bool logFields)
    {
        lock (_gate)
        {
            _answeredMs = Environment.TickCount64;
            _lastFrameMs = 0;
            _lastValuesMs = Environment.TickCount64;
            _frames = 0;
            _bytes = 0;
            _decodeTicks = 0;
            _silent = false;
            _state = TelemetryState.NoFrames;
        }
        Say("connected on port " + port.ToString(CultureInfo.InvariantCulture) + ", waiting for the first frame");
        if (logFields)
        {
            _log.Write(_clock.UtcNow, FieldPrefix + "every field the game sends is logged by its field numbers (telemetry_log_fields): each when it first comes, and a table of all of them every "
                + (TelemetrySettings.FieldTableEveryMs / 60000).ToString(CultureInfo.InvariantCulture) + " minutes and when the session ends");
        }
    }

    private void OnFrame(TelemetrySnapshot snapshot, ReadOnlyMemory<byte> message, long decodeTicks, string passphrase, TelemetryFieldLog? fields)
    {
        var now = Environment.TickCount64;
        var bytes = message.Length;
        snapshot = _contract.Complete(snapshot);
        string? note = null;
        string? values = null;
        lock (_gate)
        {
            if (_lastFrameMs == 0)
                note = "receiving frames";
            else if (_silent)
                note = "receiving frames again";
            _silent = false;
            _state = TelemetryState.Receiving;
            _latest = snapshot;
            _lastFrameMs = now;
            _frames++;
            _bytes += bytes;
            _decodeTicks += decodeTicks;
            if (_logValues && now - _lastValuesMs >= TelemetrySettings.LogEveryMs)
            {
                var seconds = (now - _lastValuesMs) / 1000.0;
                var inv = CultureInfo.InvariantCulture;
                if (ValuesText(snapshot, message.Span, passphrase) is { } shown)
                    values = string.Create(inv, $"{_frames / seconds:0.0} frames a second, {(double)_bytes / _frames:0} bytes a frame, decoding {_decodeTicks * 1000.0 / Stopwatch.Frequency / _frames:0.000} ms a frame; {shown}");
                _lastValuesMs = now;
                _frames = 0;
                _bytes = 0;
                _decodeTicks = 0;
            }
        }
        if (note is not null)
            Say(note);
        if (values is not null)
            _log.Write(_clock.UtcNow, "Telemetry: " + values);
        if (fields is not null)
            WriteFields(fields.Add(message.Span, now));
    }

    private void WriteFields(IReadOnlyList<string> lines)
    {
        foreach (var line in lines)
        {
            if (_fieldLines >= TelemetrySettings.FieldMaxLinesPerRun)
                return;
            _log.Write(_clock.UtcNow, FieldPrefix + line);
            if (++_fieldLines == TelemetrySettings.FieldMaxLinesPerRun)
                _log.Write(_clock.UtcNow, FieldPrefix + "stopped: " + TelemetrySettings.FieldMaxLinesPerRun.ToString(CultureInfo.InvariantCulture) + " lines were written in this run of IRIS");
        }
    }

    private bool EndSession()
    {
        _contract.Clear();
        lock (_gate)
        {
            var good = _answeredMs != 0 && Environment.TickCount64 - _answeredMs >= TelemetrySettings.SessionResetMs;
            _latest = null;
            _lastFrameMs = 0;
            _silent = false;
            _callStartedMs = 0;
            _answeredMs = 0;
            if (_state is TelemetryState.Receiving or TelemetryState.NoFrames)
                _state = TelemetryState.Connecting;
            return good;
        }
    }

    private async Task WaitAsync(int milliseconds, TelemetryRequest want, CancellationToken stop)
    {
        var until = Environment.TickCount64 + milliseconds;
        while (true)
        {
            var left = until - Environment.TickCount64;
            if (left <= 0 || _wanted() != want)
                return;
            await Task.Delay((int)Math.Min(left, TelemetrySettings.SettingsPollMs), stop).ConfigureAwait(false);
        }
    }

    private async Task WatchAsync(TelemetryRequest running, CancellationTokenSource session)
    {
        try
        {
            while (!session.IsCancellationRequested)
            {
                await Task.Delay(TelemetrySettings.SettingsPollMs, session.Token).ConfigureAwait(false);
                if (_wanted() != running)
                {
                    session.Cancel();
                    return;
                }
                var note = false;
                var noAnswer = false;
                lock (_gate)
                {
                    if (!_noAnswerNoted && _answeredMs == 0 && _callStartedMs != 0 && Environment.TickCount64 - _callStartedMs >= NoAnswerMs)
                    {
                        _noAnswerNoted = true;
                        _state = TelemetryState.NoFrames;
                        noAnswer = true;
                    }
                    if (!_silent && _lastFrameMs != 0 && Environment.TickCount64 - _lastFrameMs >= SilentAfterMs)
                    {
                        _silent = true;
                        _state = TelemetryState.NoFrames;
                        _latest = null;
                        note = true;
                    }
                }
                if (noAnswer)
                    Say("port " + running.Port.ToString(CultureInfo.InvariantCulture) + " took the call; no answer yet (the game may send none at the main menu)");
                if (note)
                    Say("connected, but no frame for " + (SilentAfterMs / 1000.0).ToString("0.#", CultureInfo.InvariantCulture) + " s");
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void Note(TelemetryState state, string text)
    {
        lock (_gate)
            _state = state;
        Say(text);
    }

    private void Say(string text)
    {
        lock (_gate)
        {
            if (text == _lastNote)
                return;
            _lastNote = text;
        }
        _log.Write(_clock.UtcNow, "Telemetry: " + text);
    }
}
