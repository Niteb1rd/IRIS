namespace Iris.Core.Config;

public sealed record AppSettings
{
    public const int FormatVersion = 1;

    public static AppSettings Defaults => DefaultSettings.Values;

    public int CacheTtlDays { get; init; }

    public bool SessionLogEnabled { get; init; }

    public string HostedConfigUrl { get; init; } = string.Empty;

    public string HostedConfigLastHash { get; init; } = string.Empty;

    public bool HostedConfigAutoCheck { get; init; }

    public DateTimeOffset? HostedConfigLastCheck { get; init; }


    public const int TextSizePercentMin = 75;
    public const int TextSizePercentMax = 150;
    public const int TextSizePercentStep = 5;

    public const double TextSizeAt100Px = 20;

    public int TextSizePercent { get; init; }

    public double TextSizeAt1440 => TextSizePercent * TextSizeAt100Px / 100.0;

    public const int InfoPanelAreaPercent = 25;
    public const int InfoPanelLeftPercentMin = 100 - InfoPanelAreaPercent;
    public const int InfoPanelWidthPercentMin = 8;
    public const int InfoPanelWidthPercentMax = InfoPanelAreaPercent;
    public const int InfoPanelHeightPercentMin = 20;

    public int InfoPanelLeftPercent { get; init; }

    public int InfoPanelTopPercent { get; init; }

    public int InfoPanelWidthPercent { get; init; }

    public int InfoPanelHeightPercent { get; init; }

    public const int IoListWidthPercentMin = 15;

    public const int IoListWidthPercentMax = 22;

    public const int IoTopPercentMin = 5;
    public const int IoTopPercentMax = 30;
    public const int IoBottomPercentMin = 0;
    public const int IoBottomPercentMax = 30;

    public int IoListWidthPercent { get; init; }

    public int IoTopPercent { get; init; }

    public int IoBottomPercent { get; init; }

    public OrgDisplay PanelOrgDisplay { get; init; }

    public DateFormat DateFormat { get; init; }

    public AccentColor UiAccentColor { get; init; }

    public const int SoundVolumePercentMin = 0;
    public const int SoundVolumePercentMax = 100;
    public const int SoundVolumePercentStep = 5;

    public int SoundVolumePercent { get; init; }

    public const int UiCurvePercentMin = 0;
    public const int UiCurvePercentMax = 200;
    public const int UiCurvePercentStep = 10;

    public int UiCurvePercent { get; init; }

    public ImportMode ImportMode { get; init; }

    public bool PanelMainOrgOnly { get; init; }

    public const int DossierWidthPercentMin = 40;
    public const int DossierWidthPercentMax = 55;

    public int DossierWidthPercent { get; init; }


    public const int BoundaryPercentMin = 0;
    public const int BoundaryPercentMax = 30;

    public int BoundaryTop { get; init; }

    public int BoundaryBottom { get; init; }

    public int BoundaryLeft { get; init; }

    public int BoundaryRight { get; init; }


    public const int MiningBoundaryPxMax = 1440;
    public const int MiningBoundaryHeightPxMin = 40;
    public const int MiningBoundaryWidthPxMin = 100;
    public const int MiningBoundaryWidthPxMax = 10000;

    public int MiningBoundaryTopPx { get; init; }

    public int MiningBoundaryBottomPx { get; init; }

    public int MiningBoundaryWidthPx { get; init; }


    public CpuUsage CpuUsage { get; init; }

    public TraceMode DeveloperTrace { get; init; }

    public const int TrackingLossSecondsMin = 5;
    public const int TrackingLossSecondsMax = 30;
    public const int TrackingLossSecondsStep = 5;

    public int TrackingLossDisplaySeconds { get; init; }

    public CaptureMethod? CaptureMethodOverride { get; init; }

    public bool ShowOverlayInRecordings { get; init; }

    public bool OverlayShownInCapture => ShowOverlayInRecordings && CaptureMethodOverride != CaptureMethod.DesktopDuplication;

    public bool CheckForUpdates { get; init; }

    public bool HideCaptureBorder { get; init; }

    public bool CaptureCopyQueue { get; init; }

    public bool CaptureEveryFrame { get; init; }

    public bool CaptureOnlyOnDemand { get; init; }

    public bool CaptureMarkCheck { get; init; }

    public bool CaptureEarlyCopies { get; init; }

    public bool TelemetryEnabled { get; init; }

    public int TelemetryPort { get; init; }

    public bool TelemetryLogFields { get; init; }

    public bool DiagnosticView { get; init; }

    public bool DeveloperStamp { get; init; }

    public bool NameTrackingDisabled { get; init; }

    public bool NameBracketsDisabled { get; init; }

    public bool InfoPanelDisabled { get; init; }

    public bool MiningDisabled { get; init; }

    public const int MiningLabelZoomPercentMin = 100;
    public const int MiningLabelZoomPercentMax = 200;
    public const int MiningLabelZoomPercentStep = 10;

    public int MiningLabelZoomPercent { get; init; }


    public static IReadOnlyList<int> SettingsWindowScales { get; } = new[] { 100, 110, 125, 150, 175 };

    public int SettingsWindowScale { get; init; }

    public DarkMode SettingsDarkMode { get; init; }


    public bool OverlayDisabled { get; init; }

    public string HotkeyToggleOverlay { get; init; } = string.Empty;

    public const int TimedOverlaySecondsMin = 10;
    public const int TimedOverlaySecondsMax = 999;

    public const string TimedOverlaySecondsError = "Only 10-999 is accepted.";

    public static bool TryParseTimedSeconds(string? text, out int seconds)
    {
        seconds = 0;
        var trimmed = text?.Trim() ?? string.Empty;
        if (trimmed.Length is 0 or > 3 || !trimmed.All(char.IsAsciiDigit))
            return false;
        seconds = int.Parse(trimmed, System.Globalization.CultureInfo.InvariantCulture);
        return seconds >= TimedOverlaySecondsMin && seconds <= TimedOverlaySecondsMax;
    }

    public string HotkeyTimedOverlay { get; init; } = string.Empty;

    public string HotkeyInteractiveOverlay { get; init; } = string.Empty;

    public int TimedOverlaySeconds { get; init; }
}

public enum DarkMode
{
    System,

    On,

    Off,
}

public enum AccentColor
{
    Blue,
    Cyan,
    Mint,
    Green,
    Amber,
    Red,
    Magenta,
    Purple,
    White,
}

public enum DateFormat
{
    StarCitizen,

    RealLife,
}

public enum OrgDisplay
{
    FullName,

    Sid,
}

public enum TraceMode
{
    All,

    Reading,

    Mining,

    Off,
}

public enum CpuUsage
{
    Normal,

    High,

    Ultra,
}

public enum CaptureMethod
{
    DesktopDuplication,

    WindowCapture,
}
