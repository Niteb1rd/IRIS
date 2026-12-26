
using System;
using System.Collections.Generic;
using Iris.Core.Config;
using Iris.Core.Telemetry;

namespace Iris.App.Services;

public sealed partial class AppServices
{
    private volatile Func<TelemetrySnapshot?> _latestTelemetry = static () => null;
    private volatile Func<TelemetryState> _telemetryReaderState = static () => TelemetryState.Off;

    internal Func<TelemetrySnapshot?> LatestTelemetry
    {
        get => _latestTelemetry;
        set => _latestTelemetry = value;
    }

    internal Func<TelemetryState> TelemetryReaderState
    {
        get => _telemetryReaderState;
        set => _telemetryReaderState = value;
    }

    public TelemetryView TelemetryView { get; private set; } = Iris.Core.Config.TelemetryView.Defaults;

    public event EventHandler? TelemetryViewApplied;

    private void LoadTelemetryView()
    {
        var warnings = new List<string>();
        TelemetryView = TelemetryViewToml.Load(Paths.TelemetryFile, warnings);
        foreach (var warning in warnings)
            Log.Write(Clock.UtcNow, TelemetryViewToml.FileName + ": " + warning);
    }

    public SaveResult UpdateTelemetryView(Func<TelemetryView, TelemetryView> change)
    {
        var changed = change(TelemetryView);
        if (changed == TelemetryView)
            return SaveResult.Ok();
        var saved = TelemetryViewToml.Save(Paths.TelemetryFile, changed);
        if (!saved.Success)
            return saved;
        TelemetryView = changed;
        TelemetryViewApplied?.Invoke(this, EventArgs.Empty);
        return saved;
    }
}
