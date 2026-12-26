namespace Iris.Core.Telemetry;

public static class MiningGate
{
    public static bool Signal(TelemetrySnapshot? latest) => latest is null || latest.OperatorMode == OperatorMode.Scanning;

    public static bool ScanPanel(TelemetrySnapshot? latest) => latest is null || latest.OperatorMode is OperatorMode.Mining or OperatorMode.Turret;
}
