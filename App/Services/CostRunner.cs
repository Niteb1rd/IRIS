using System;
using System.Windows.Threading;
using Iris.Core.Config;
using Iris.Core.Overlay;
using Iris.Core.Pipeline;
using Iris.Core.Telemetry;

namespace Iris.App.Services;

internal sealed class CostRunner : IDisposable
{
    private const string Prefix = "Cost run: ";

    private const double ReadyMs = OverlayController.ToastSeconds * 1000 + 1000;

    private const double WaitMs = 10 * 60_000;

    private readonly AppServices _services;
    private readonly OverlayController _overlay;
    private readonly Func<long> _pictures;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private CostRun? _run;
    private double _askedMs;
    private double _readySinceMs = double.NaN;

    public CostRunner(AppServices services, OverlayController overlay, Func<long> pictures)
    {
        _services = services;
        _overlay = overlay;
        _pictures = pictures;
        _timer.Tick += (_, _) => Tick(StopwatchClock.Shared.NowMs);
    }

    public void Start()
    {
        if (_run is not null)
            return;
        Log($"asked for; it starts once you are in the game with Telemetry and Game Telemetry Debug Info on, within {WaitMs / 60_000:0} minutes");
        _askedMs = StopwatchClock.Shared.NowMs;
        _readySinceMs = double.NaN;
        _timer.Start();
    }

    public void Dispose() => _timer.Stop();

    private void Tick(double now)
    {
        var debug = _services.LatestTelemetry() is { State: GameSessionState.InGame, MenuOpen: false } frame ? frame.Debug : null;
        var ready = debug is not null && _overlay.GameWindow.State == GameWindowState.Ready && !_services.IsOverlayDisabled;
        if (_run is null)
        {
            Wait(ready, now);
            return;
        }
        if (!ready)
        {
            Stop("stopped before its end: the game left the front, its menu opened, IRIS was turned off or the game's values stopped");
            return;
        }

        var parts = _run.PartsAt(now);
        if (parts is null)
        {
            var run = _run;
            Stop("done");
            foreach (var line in run.Report())
                Log(line);
            return;
        }
        if (parts != _overlay.CostRunParts)
            _overlay.SetCostRunParts(parts);
        _run.Add(now, new CostReading(debug!.FrameTimeMs, debug.MainThreadMs, debug.RenderThreadMs, debug.GpuMs ?? 0), _pictures());
    }

    private void Wait(bool ready, double now)
    {
        if (!ready)
        {
            _readySinceMs = double.NaN;
            if (now - _askedMs > WaitMs)
                Stop("not started: the game was not ready in time");
            return;
        }
        if (double.IsNaN(_readySinceMs))
        {
            _readySinceMs = now;
            _overlay.ShowNotice($"IRIS: cost run. Stand still for {CostRun.LengthMs / 60_000:0} minutes.");
        }
        if (now - _readySinceMs < ReadyMs)
            return;
        Log("started (" + Conditions() + ")");
        _run = new CostRun(now);
        _services.Sounds.Play(UiSound.InteractiveOverlayOpen, _services.Settings.SoundVolumePercent);
    }

    private string Conditions()
    {
        static string OnOff(bool off) => off ? "off" : "on";
        var bounds = _overlay.GameWindow.Bounds;
        var settings = _services.Settings;
        var choice = CaptureChoice.Of(settings, CapturePacing.IsSupported);
        var unpaced = choice.Method == CaptureMethod.WindowCapture && !(CapturePacing.IsSupported && settings.CaptureEveryFrame);
        return $"{CostRun.LengthMs / 1000:0} s; game window {bounds.Width:0}x{bounds.Height:0}, {_services.TelemetryView.Shown.Count} values shown, Name Tracking {OnOff(settings.NameTrackingDisabled)}, "
            + $"Mining Tracking {OnOff(settings.MiningDisabled)}, CPU Usage {AppSettingsToml.CpuUsageText(settings.CpuUsage)}, {CaptureChoice.MethodName(choice.Method)}"
            + (unpaced ? ", which brings its pictures here whether they are wanted or not" : "");
    }

    private void Stop(string why)
    {
        _timer.Stop();
        Log(why);
        if (_run is null)
            return;
        _run = null;
        _overlay.SetCostRunParts(null);
        _services.Sounds.Play(UiSound.InteractiveOverlayClose, _services.Settings.SoundVolumePercent);
    }

    private void Log(string text) => _services.Log.Write(_services.Clock.UtcNow, Prefix + text);
}
