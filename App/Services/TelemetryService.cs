using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Iris.Core.Overlay;
using Iris.Core.Telemetry;

namespace Iris.App.Services;

internal sealed class TelemetryService : IDisposable
{
    private static readonly TimeSpan StopWait = TimeSpan.FromSeconds(2);

    private readonly AppServices _services;
    private readonly TelemetryClient _client = new();
    private readonly CancellationTokenSource _stop = new();
    private readonly TelemetryMonitor _monitor;
    private readonly Task _run;
    private bool _disposed;

    public TelemetryService(AppServices services)
    {
        _services = services;
        _monitor = new TelemetryMonitor(_client, Wanted, FindPassphrase, services.Log, services.Clock, logValues: AppVersion.Diagnostics);
        services.LatestTelemetry = () => _monitor.Latest;
        services.TelemetryReaderState = () => _monitor.State;
        var stop = _stop.Token;
        _run = Task.Run(() => _monitor.RunAsync(stop));
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _services.LatestTelemetry = static () => null;
        _services.TelemetryReaderState = static () => TelemetryState.Off;
        try
        {
            _stop.Cancel();
            _run.Wait(StopWait);
        }
        catch (Exception ex) when (ex is AggregateException or ObjectDisposedException)
        {
        }
        _client.Dispose();
        _stop.Dispose();
    }

    private TelemetryRequest Wanted()
    {
        var settings = _services.Settings;
        return new TelemetryRequest(settings.TelemetryEnabled, settings.TelemetryPort, settings.TelemetryLogFields);
    }

    private static PassphraseLookup? FindPassphrase()
    {
        Process[] processes;
        try
        {
            processes = Process.GetProcessesByName(GameWindowTracker.GameProcessName);
        }
        catch (InvalidOperationException)
        {
            return null;
        }

        try
        {
            if (processes.Length == 0)
                return null;
            foreach (var process in processes)
            {
                int id;
                try
                {
                    id = process.Id;
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
                {
                    continue;
                }
                if (!NativeMethods.TryGetProcessImagePath((uint)id, out var exe))
                    continue;
                var path = StarCitizenDisplaySettings.AttributesPathFor(exe, File.Exists, GameWindowTracker.FindAttributesCandidates);
                if (path is null)
                    continue;
                return TelemetryPassphrase.Parse(GameWindowTracker.TryReadText(path));
            }
            return new PassphraseLookup(PassphraseState.NoFile, null);
        }
        finally
        {
            foreach (var process in processes)
                process.Dispose();
        }
    }
}
