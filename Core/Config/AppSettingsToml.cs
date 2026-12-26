using System.Globalization;
using System.Text;
using Iris.Core.Lookup;
using Iris.Core.Overlay;
using Iris.Core.Telemetry;
using Tomlyn;
using Tomlyn.Model;

namespace Iris.Core.Config;

public sealed class AppSettingsLoadResult
{
    public AppSettingsLoadResult(AppSettings settings, bool isNew)
    {
        Settings = settings;
        IsNew = isNew;
    }

    public AppSettings Settings { get; }

    public bool IsNew { get; }

    public List<string> Errors { get; } = new();

    public List<string> Warnings { get; } = new();

    public bool IsValid => Errors.Count == 0;
}

public static class AppSettingsToml
{
    private static readonly string[] KnownKeys =
    {
        "format_version", "cache_ttl_days", "session_log_enabled", "hosted_config_url", "hosted_config_last_hash",
        "hosted_config_auto_check", "hosted_config_last_check",
        "text_size_percent", "info_panel_left_percent", "info_panel_top_percent", "info_panel_width_percent", "info_panel_height_percent",
        "io_list_width_percent", "io_top_percent", "io_bottom_percent",
        "boundary_top", "boundary_bottom", "boundary_left", "boundary_right",
        "mining_boundary_top_px", "mining_boundary_bottom_px", "mining_boundary_width_px",
        "name_tracking_disabled", "name_brackets_disabled", "info_panel_disabled",
        "cpu_usage", "developer_trace", "diagnostic_view", "developer_stamp", "tracking_loss_display_seconds", "capture_method_override", "show_overlay_in_recordings", "hide_capture_border", "capture_copy_queue", "capture_every_frame", "capture_only_on_demand", "capture_mark_check", "capture_early_copies", "check_for_updates", "telemetry_enabled", "telemetry_port", "telemetry_log_fields",
        "settings_window_scale", "settings_dark_mode", "overlay_disabled", "hotkey_toggle_overlay",
        "hotkey_timed_overlay", "timed_overlay_seconds", "mining_disabled", "mining_label_zoom_percent", "panel_org_display", "panel_main_org_only", "import_mode",
        "hotkey_interactive_overlay", "dossier_width_percent", "date_format", "ui_accent_color", "sound_volume_percent", "ui_curve_percent",
    };

    private static readonly string[] RetiredKeys =
    {
        "interactive_exit_key", "panel_enabled", "hotkey_toggle_panel", "interactive_overlay_drawing", OldTopGapKey, "nameplate_tracking_fps", "mining_pixel_reader", "capture_on_demand",
        OldTextSizeKey, OldPanelWidthKey, OldRightGapKey, OldVerticalGapKey, OldCaptureMethodKey, OldVisibleInCaptureKey,
    };

    private const string OldTextSizeKey = "panel_text_size";
    private const string OldPanelWidthKey = "panel_width_percent";
    private const string OldRightGapKey = "panel_right_gap_percent";
    private const string OldVerticalGapKey = "panel_vertical_gap_percent";

    private const string OldTopGapKey = "panel_top_gap_percent";

    private const string OldCaptureMethodKey = "capture_method";
    private const string OldVisibleInCaptureKey = "overlay_visible_in_capture";

    private const string TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";

    public static string Write(AppSettings settings)
    {
        var ttl = settings.CacheTtlDays == 7 ? 7 : 30;
        var sb = new StringBuilder();
        sb.AppendLine("# IRIS settings for this PC (TOML format). Not part of the shareable list file; never exported.");
        sb.AppendLine($"format_version = {AppSettings.FormatVersion}");
        sb.AppendLine($"cache_ttl_days = {ttl}");
        sb.AppendLine($"session_log_enabled = {Bool(settings.SessionLogEnabled)}");
        sb.AppendLine($"hosted_config_url = {SocialConfigToml.Quote(settings.HostedConfigUrl ?? string.Empty)}");
        sb.AppendLine($"hosted_config_last_hash = {SocialConfigToml.Quote(settings.HostedConfigLastHash ?? string.Empty)}");
        sb.AppendLine($"hosted_config_auto_check = {Bool(settings.HostedConfigAutoCheck)}");
        sb.AppendLine($"import_mode = {SocialConfigToml.Quote(ImportModeText(settings.ImportMode))}");
        if (settings.HostedConfigLastCheck is { } lastCheck)
            sb.AppendLine($"hosted_config_last_check = {SocialConfigToml.Quote(lastCheck.UtcDateTime.ToString(TimestampFormat, CultureInfo.InvariantCulture))}");
        var (dossierWidth, listWidth) = FitBeside(
            Math.Clamp(settings.DossierWidthPercent, AppSettings.DossierWidthPercentMin, AppSettings.DossierWidthPercentMax),
            Math.Clamp(settings.IoListWidthPercent, AppSettings.IoListWidthPercentMin, AppSettings.IoListWidthPercentMax), new List<string>());
        var info = FitInfoPanel(settings.InfoPanelLeftPercent, settings.InfoPanelTopPercent, settings.InfoPanelWidthPercent, settings.InfoPanelHeightPercent);
        var mining = FitMiningBoundary(settings.MiningBoundaryTopPx, settings.MiningBoundaryBottomPx, settings.MiningBoundaryWidthPx);
        sb.AppendLine($"text_size_percent = {SnapTextSize(settings.TextSizePercent)}");
        sb.AppendLine($"info_panel_left_percent = {info.Left}");
        sb.AppendLine($"info_panel_top_percent = {info.Top}");
        sb.AppendLine($"info_panel_width_percent = {info.Width}");
        sb.AppendLine($"info_panel_height_percent = {info.Height}");
        sb.AppendLine($"io_list_width_percent = {listWidth}");
        sb.AppendLine($"io_top_percent = {Math.Clamp(settings.IoTopPercent, AppSettings.IoTopPercentMin, AppSettings.IoTopPercentMax)}");
        sb.AppendLine($"io_bottom_percent = {Math.Clamp(settings.IoBottomPercent, AppSettings.IoBottomPercentMin, AppSettings.IoBottomPercentMax)}");
        sb.AppendLine($"panel_org_display = {SocialConfigToml.Quote(OrgDisplayText(settings.PanelOrgDisplay))}");
        sb.AppendLine($"panel_main_org_only = {Bool(settings.PanelMainOrgOnly)}");
        sb.AppendLine($"dossier_width_percent = {dossierWidth}");
        sb.AppendLine($"date_format = {SocialConfigToml.Quote(DateFormatText(settings.DateFormat))}");
        sb.AppendLine($"ui_accent_color = {SocialConfigToml.Quote(AccentText(settings.UiAccentColor))}");
        sb.AppendLine($"sound_volume_percent = {SnapVolume(settings.SoundVolumePercent)}");
        sb.AppendLine($"ui_curve_percent = {SnapCurve(settings.UiCurvePercent)}");
        sb.AppendLine($"cpu_usage = {SocialConfigToml.Quote(CpuUsageText(settings.CpuUsage))}");
        sb.AppendLine($"developer_trace = {SocialConfigToml.Quote(TraceModeText(settings.DeveloperTrace))}");
        sb.AppendLine($"diagnostic_view = {Bool(settings.DiagnosticView)}");
        sb.AppendLine($"developer_stamp = {Bool(settings.DeveloperStamp)}");
        sb.AppendLine($"boundary_top = {ClampBoundary(settings.BoundaryTop)}");
        sb.AppendLine($"boundary_bottom = {ClampBoundary(settings.BoundaryBottom)}");
        sb.AppendLine($"boundary_left = {ClampBoundary(settings.BoundaryLeft)}");
        sb.AppendLine($"boundary_right = {ClampBoundary(settings.BoundaryRight)}");
        sb.AppendLine($"mining_boundary_top_px = {mining.Top}");
        sb.AppendLine($"mining_boundary_bottom_px = {mining.Bottom}");
        sb.AppendLine($"mining_boundary_width_px = {mining.Width}");
        sb.AppendLine($"tracking_loss_display_seconds = {SnapLossSeconds(settings.TrackingLossDisplaySeconds)}");
        sb.AppendLine($"capture_method_override = {SocialConfigToml.Quote(CaptureOverrideText(settings.CaptureMethodOverride))}");
        sb.AppendLine($"show_overlay_in_recordings = {Bool(settings.ShowOverlayInRecordings)}");
        sb.AppendLine($"hide_capture_border = {Bool(settings.HideCaptureBorder)}");
        sb.AppendLine($"capture_copy_queue = {Bool(settings.CaptureCopyQueue)}");
        sb.AppendLine($"capture_every_frame = {Bool(settings.CaptureEveryFrame)}");
        sb.AppendLine($"capture_only_on_demand = {Bool(settings.CaptureOnlyOnDemand)}");
        sb.AppendLine($"capture_mark_check = {Bool(settings.CaptureMarkCheck)}");
        sb.AppendLine($"capture_early_copies = {Bool(settings.CaptureEarlyCopies)}");
        sb.AppendLine($"check_for_updates = {Bool(settings.CheckForUpdates)}");
        sb.AppendLine($"telemetry_enabled = {Bool(settings.TelemetryEnabled)}");
        sb.AppendLine($"telemetry_port = {Math.Clamp(settings.TelemetryPort, TelemetrySettings.PortMin, TelemetrySettings.PortMax)}");
        sb.AppendLine($"telemetry_log_fields = {Bool(settings.TelemetryLogFields)}");
        sb.AppendLine($"settings_window_scale = {WriteWindowScale(settings.SettingsWindowScale)}");
        sb.AppendLine($"settings_dark_mode = {SocialConfigToml.Quote(DarkModeText(settings.SettingsDarkMode))}");
        sb.AppendLine($"overlay_disabled = {Bool(settings.OverlayDisabled)}");
        sb.AppendLine($"hotkey_toggle_overlay = {SocialConfigToml.Quote(HotkeyText.Normalize(settings.HotkeyToggleOverlay))}");
        sb.AppendLine($"hotkey_timed_overlay = {SocialConfigToml.Quote(HotkeyText.Normalize(settings.HotkeyTimedOverlay))}");
        sb.AppendLine($"hotkey_interactive_overlay = {SocialConfigToml.Quote(HotkeyText.Normalize(settings.HotkeyInteractiveOverlay))}");
        sb.AppendLine($"timed_overlay_seconds = {Math.Clamp(settings.TimedOverlaySeconds, AppSettings.TimedOverlaySecondsMin, AppSettings.TimedOverlaySecondsMax)}");
        sb.AppendLine($"name_tracking_disabled = {Bool(settings.NameTrackingDisabled)}");
        sb.AppendLine($"name_brackets_disabled = {Bool(settings.NameBracketsDisabled)}");
        sb.AppendLine($"info_panel_disabled = {Bool(settings.InfoPanelDisabled)}");
        sb.AppendLine($"mining_disabled = {Bool(settings.MiningDisabled)}");
        sb.AppendLine($"mining_label_zoom_percent = {SnapZoom(settings.MiningLabelZoomPercent)}");
        return sb.ToString();
    }

    private static string Bool(bool value) => value ? "true" : "false";

    public static string CaptureMethodText(CaptureMethod method) => method == CaptureMethod.WindowCapture ? "wgc" : "desktop_duplication";

    public static string CaptureOverrideText(CaptureMethod? method) => method is { } forced ? CaptureMethodText(forced) : "auto";

    public static readonly IReadOnlyList<ImportMode> ImportModes = new[] { ImportMode.Merge, ImportMode.MergeImportedWins, ImportMode.BackupExisting };

    public static string ImportModeText(ImportMode mode) => mode switch
    {
        ImportMode.Merge => "merge_local",
        ImportMode.MergeImportedWins => "merge_imported",
        _ => "backup",
    };

    public static string CpuUsageText(CpuUsage usage) => usage switch
    {
        CpuUsage.High => "high",
        CpuUsage.Ultra => "ultra",
        _ => "normal",
    };

    public static string TraceModeText(TraceMode mode) => mode switch
    {
        TraceMode.Reading => "reading",
        TraceMode.Mining => "mining",
        TraceMode.Off => "off",
        _ => "all",
    };

    public static string DateFormatText(DateFormat format) => format == DateFormat.RealLife ? "real_life" : "star_citizen";

    public static string AccentText(AccentColor color) => Enum.IsDefined(color) ? color.ToString().ToLowerInvariant() : "blue";

    public static string OrgDisplayText(OrgDisplay display) => display == OrgDisplay.Sid ? "sid" : "name";

    public static string DarkModeText(DarkMode mode) => mode switch
    {
        DarkMode.On => "on",
        DarkMode.Off => "off",
        _ => "system",
    };

    private static int ClampBoundary(int value) => Math.Clamp(value, AppSettings.BoundaryPercentMin, AppSettings.BoundaryPercentMax);

    private static string WriteWindowScale(int percent) =>
        AppSettings.SettingsWindowScales.MinBy(v => Math.Abs(v - percent)).ToString(CultureInfo.InvariantCulture);

    public static AppSettingsLoadResult Read(string text) => ReadWith(text, AppSettings.Defaults);

    public static IReadOnlyList<string> MissingKeys(string text)
    {
        if (TomlGuard.Check(text) is not null)
            return Array.Empty<string>();
        var doc = Toml.Parse(text);
        if (doc.HasErrors)
            return Array.Empty<string>();
        var root = Toml.ToModel(doc);
        return KnownKeys.Where(k => !root.ContainsKey(k)).ToList();
    }

    internal static AppSettingsLoadResult ReadWith(string text, AppSettings defaults)
    {
        if (TomlGuard.Check(text) is { } tooDeep)
        {
            var refused = new AppSettingsLoadResult(defaults, isNew: false);
            refused.Errors.Add(tooDeep);
            return refused;
        }

        var doc = Toml.Parse(text);
        if (doc.HasErrors)
        {
            var bad = new AppSettingsLoadResult(defaults, isNew: false);
            foreach (var d in doc.Diagnostics)
                bad.Errors.Add("TOML syntax: " + d);
            return bad;
        }

        TomlTable root;
        try
        {
            root = Toml.ToModel(doc);
        }
        catch (Exception ex)
        {
            var bad = new AppSettingsLoadResult(defaults, isNew: false);
            bad.Errors.Add("TOML structure: " + ex.Message);
            return bad;
        }

        var warnings = new List<string>();
        var errors = new List<string>();

        if (root.TryGetValue("format_version", out var versionRaw))
        {
            if (versionRaw is not long version)
                errors.Add("format_version: must be a whole number.");
            else if (version < 1 || version > AppSettings.FormatVersion)
                errors.Add($"format_version: {version} is not supported (this app reads version {AppSettings.FormatVersion}).");
        }

        foreach (var key in root.Keys)
            if (!KnownKeys.Contains(key) && !RetiredKeys.Contains(key))
                warnings.Add($"{key}: unknown setting, ignored.");

        if (errors.Count > 0)
        {
            var failed = new AppSettingsLoadResult(defaults, isNew: false);
            failed.Errors.AddRange(errors);
            failed.Warnings.AddRange(warnings);
            return failed;
        }

        var ttl = defaults.CacheTtlDays;
        if (root.TryGetValue("cache_ttl_days", out var ttlRaw))
        {
            if (ttlRaw is long days && (days == 7 || days == 30))
                ttl = (int)days;
            else
                warnings.Add($"cache_ttl_days: must be 30 or 7; using {defaults.CacheTtlDays}.");
        }

        var logEnabled = ReadBool(root, "session_log_enabled", defaults.SessionLogEnabled, warnings);

        var url = defaults.HostedConfigUrl;
        if (root.TryGetValue("hosted_config_url", out var urlRaw))
        {
            if (urlRaw is not string urlText)
            {
                warnings.Add("hosted_config_url: must be text; ignored.");
            }
            else if (urlText.Trim().Length > 0)
            {
                var problem = HostedConfigUrl.Check(urlText);
                if (problem is null)
                    url = urlText.Trim();
                else
                    warnings.Add("hosted_config_url: " + problem + " The address is ignored.");
            }
        }

        var hash = defaults.HostedConfigLastHash;
        if (root.TryGetValue("hosted_config_last_hash", out var hashRaw))
        {
            if (hashRaw is string hashText)
            {
                var candidate = hashText.Trim().ToLowerInvariant();
                if (candidate.Length == 0)
                    hash = string.Empty;
                else if (IsValidHash(candidate))
                    hash = candidate;
                else
                    warnings.Add("hosted_config_last_hash: must be 64 hex characters (a SHA-256); cleared, so the hosted config will be offered again.");
            }
            else
                warnings.Add("hosted_config_last_hash: must be text; ignored.");
        }

        var autoCheck = ReadBool(root, "hosted_config_auto_check", defaults.HostedConfigAutoCheck, warnings);
        if (autoCheck && url.Length == 0)
        {
            autoCheck = false;
            warnings.Add("hosted_config_auto_check: needs a valid hosted_config_url; switched off.");
        }

        DateTimeOffset? lastCheck = defaults.HostedConfigLastCheck;
        if (root.TryGetValue("hosted_config_last_check", out var checkRaw))
        {
            switch (checkRaw)
            {
                case string checkText when checkText.Trim().Length == 0:
                    break;
                case string checkText when TryParseTimestamp(checkText, out var parsed):
                    lastCheck = parsed;
                    break;
                case TomlDateTime tomlTime:
                    lastCheck = TruncateToSeconds(tomlTime.DateTime.ToUniversalTime());
                    break;
                case DateTimeOffset offsetValue:
                    lastCheck = TruncateToSeconds(offsetValue.ToUniversalTime());
                    break;
                case DateTime dateValue:
                    lastCheck = TruncateToSeconds(new DateTimeOffset(dateValue.Kind == DateTimeKind.Unspecified
                        ? DateTime.SpecifyKind(dateValue, DateTimeKind.Utc) : dateValue.ToUniversalTime()));
                    break;
                default:
                    warnings.Add("hosted_config_last_check: must be a date and time as text, like \"2026-10-22T09:30:00Z\"; ignored (treated as never checked).");
                    break;
            }
        }

        var oldPanel = IsOldWidth(root, OldPanelWidthKey, OldPanelWidthMin, OldPanelWidthMax, AppSettings.IoListWidthPercentMin, AppSettings.IoListWidthPercentMax);
        var oldDossier = IsOldWidth(root, "dossier_width_percent", OldDossierWidthMin, OldDossierWidthMax, AppSettings.DossierWidthPercentMin, AppSettings.DossierWidthPercentMax);
        var oldWidths = oldPanel || oldDossier;
        var panelWidth = ReadInt(root, OldPanelWidthKey, defaults.IoListWidthPercent,
            AppSettings.IoListWidthPercentMin, AppSettings.IoListWidthPercentMax, oldPanel ? new List<string>() : warnings);
        var listWidth = root.ContainsKey("io_list_width_percent")
            ? ReadInt(root, "io_list_width_percent", defaults.IoListWidthPercent, AppSettings.IoListWidthPercentMin, AppSettings.IoListWidthPercentMax, warnings)
            : panelWidth;
        var dossierWidth = oldDossier
            ? defaults.DossierWidthPercent
            : ReadInt(root, "dossier_width_percent", defaults.DossierWidthPercent, AppSettings.DossierWidthPercentMin, AppSettings.DossierWidthPercentMax, warnings);
        (dossierWidth, listWidth) = FitBeside(dossierWidth, listWidth, oldWidths && !root.ContainsKey("io_list_width_percent") ? new List<string>() : warnings);

        var textSize = root.ContainsKey("text_size_percent") || !root.TryGetValue(OldTextSizeKey, out var oldTextRaw) || oldTextRaw is not long
            ? SnapTextSize(ReadInt(root, "text_size_percent", defaults.TextSizePercent, AppSettings.TextSizePercentMin, AppSettings.TextSizePercentMax, warnings))
            : TextSizeFromPixels(ReadInt(root, OldTextSizeKey, OldTextSizeMax, OldTextSizeMin, OldTextSizeMax, warnings));

        var verticalGapKey = !root.ContainsKey(OldVerticalGapKey) && root.ContainsKey(OldTopGapKey) ? OldTopGapKey : OldVerticalGapKey;
        var oldVerticalGap = ReadInt(root, verticalGapKey, OldGapDefault, OldGapMin, OldGapMax, warnings);
        var oldRightGap = ReadInt(root, OldRightGapKey, OldGapDefault, OldGapMin, OldGapMax, warnings);
        var oldPanelKeys = root.ContainsKey(OldPanelWidthKey) || root.ContainsKey(OldRightGapKey) || root.ContainsKey(verticalGapKey);

        var newInfoKeys = InfoPanelKeys.Any(root.ContainsKey);
        var info = newInfoKeys || !oldPanelKeys
            ? (Left: ReadInt(root, "info_panel_left_percent", defaults.InfoPanelLeftPercent, AppSettings.InfoPanelLeftPercentMin, 100 - AppSettings.InfoPanelWidthPercentMin, warnings),
               Top: ReadInt(root, "info_panel_top_percent", defaults.InfoPanelTopPercent, 0, 100 - AppSettings.InfoPanelHeightPercentMin, warnings),
               Width: ReadInt(root, "info_panel_width_percent", defaults.InfoPanelWidthPercent, AppSettings.InfoPanelWidthPercentMin, AppSettings.InfoPanelWidthPercentMax, warnings),
               Height: ReadInt(root, "info_panel_height_percent", defaults.InfoPanelHeightPercent, AppSettings.InfoPanelHeightPercentMin, 100, warnings))
            : (Left: 100 - oldRightGap - panelWidth, Top: oldVerticalGap, Width: panelWidth, Height: 100 - 2 * oldVerticalGap);
        info = FitInfoPanel(info.Left, info.Top, info.Width, info.Height);

        var newIoKeys = root.ContainsKey("io_top_percent") || root.ContainsKey("io_bottom_percent");
        var ioTop = newIoKeys || !oldPanelKeys
            ? ReadInt(root, "io_top_percent", defaults.IoTopPercent, AppSettings.IoTopPercentMin, AppSettings.IoTopPercentMax, warnings)
            : Math.Clamp(oldVerticalGap, AppSettings.IoTopPercentMin, AppSettings.IoTopPercentMax);
        var ioBottom = newIoKeys || !oldPanelKeys
            ? ReadInt(root, "io_bottom_percent", defaults.IoBottomPercent, AppSettings.IoBottomPercentMin, AppSettings.IoBottomPercentMax, warnings)
            : Math.Clamp(oldVerticalGap, AppSettings.IoBottomPercentMin, AppSettings.IoBottomPercentMax);

        var boundaryTop = ReadInt(root, "boundary_top", defaults.BoundaryTop, AppSettings.BoundaryPercentMin, AppSettings.BoundaryPercentMax, warnings);
        var boundaryBottom = ReadInt(root, "boundary_bottom", defaults.BoundaryBottom, AppSettings.BoundaryPercentMin, AppSettings.BoundaryPercentMax, warnings);
        var boundaryLeft = ReadInt(root, "boundary_left", defaults.BoundaryLeft, AppSettings.BoundaryPercentMin, AppSettings.BoundaryPercentMax, warnings);
        var boundaryRight = ReadInt(root, "boundary_right", defaults.BoundaryRight, AppSettings.BoundaryPercentMin, AppSettings.BoundaryPercentMax, warnings);
        var mining = FitMiningBoundary(
            ReadInt(root, "mining_boundary_top_px", defaults.MiningBoundaryTopPx, 0, AppSettings.MiningBoundaryPxMax - AppSettings.MiningBoundaryHeightPxMin, warnings),
            ReadInt(root, "mining_boundary_bottom_px", defaults.MiningBoundaryBottomPx, AppSettings.MiningBoundaryHeightPxMin, AppSettings.MiningBoundaryPxMax, warnings),
            ReadInt(root, "mining_boundary_width_px", defaults.MiningBoundaryWidthPx, AppSettings.MiningBoundaryWidthPxMin, AppSettings.MiningBoundaryWidthPxMax, warnings));

        var cpuUsage = ReadCpuUsage(root, defaults.CpuUsage, warnings);
        var developerTrace = ReadTraceMode(root, defaults.DeveloperTrace, warnings);
        var diagnosticView = ReadBool(root, "diagnostic_view", defaults.DiagnosticView, warnings);
        var developerStamp = ReadBool(root, "developer_stamp", defaults.DeveloperStamp, warnings);
        var lossSeconds = SnapLossSeconds(ReadInt(root, "tracking_loss_display_seconds", defaults.TrackingLossDisplaySeconds,
            AppSettings.TrackingLossSecondsMin, AppSettings.TrackingLossSecondsMax, warnings));

        var captureOverride = ReadCaptureOverride(root, defaults.CaptureMethodOverride, warnings);
        var showOverlay = root.ContainsKey("show_overlay_in_recordings") || !(root.ContainsKey(OldCaptureMethodKey) || root.ContainsKey(OldVisibleInCaptureKey))
            ? ReadBool(root, "show_overlay_in_recordings", defaults.ShowOverlayInRecordings, warnings)
            : OldOverlayShown(root);
        var hideBorder = ReadBool(root, "hide_capture_border", defaults.HideCaptureBorder, warnings);
        var copyQueue = ReadBool(root, "capture_copy_queue", defaults.CaptureCopyQueue, warnings);
        var everyFrame = ReadBool(root, "capture_every_frame", defaults.CaptureEveryFrame, warnings);
        var onDemand = ReadBool(root, "capture_only_on_demand", defaults.CaptureOnlyOnDemand, warnings);
        var markCheck = ReadBool(root, "capture_mark_check", defaults.CaptureMarkCheck, warnings);
        var earlyCopies = ReadBool(root, "capture_early_copies", defaults.CaptureEarlyCopies, warnings);
        var checkForUpdates = ReadBool(root, "check_for_updates", defaults.CheckForUpdates, warnings);
        var telemetryEnabled = ReadBool(root, "telemetry_enabled", defaults.TelemetryEnabled, warnings);
        var telemetryPort = ReadInt(root, "telemetry_port", defaults.TelemetryPort, TelemetrySettings.PortMin, TelemetrySettings.PortMax, warnings);
        var telemetryLogFields = ReadBool(root, "telemetry_log_fields", defaults.TelemetryLogFields, warnings);
        var windowScale = ReadWindowScale(root, defaults.SettingsWindowScale, warnings);
        var darkMode = ReadDarkMode(root, defaults.SettingsDarkMode, warnings);
        var overlayDisabled = ReadBool(root, "overlay_disabled", defaults.OverlayDisabled, warnings);
        var hotkeyOverlay = ReadHotkey(root, "hotkey_toggle_overlay", defaults.HotkeyToggleOverlay, warnings);
        var hotkeyTimed = ReadHotkey(root, "hotkey_timed_overlay", defaults.HotkeyTimedOverlay, warnings);
        var hotkeyInteractive = ReadHotkey(root, "hotkey_interactive_overlay", defaults.HotkeyInteractiveOverlay, warnings);
        var timedSeconds = ReadTimedSeconds(root, defaults.TimedOverlaySeconds, warnings);
        var miningDisabled = ReadBool(root, "mining_disabled", defaults.MiningDisabled, warnings);
        var nameTrackingDisabled = ReadBool(root, "name_tracking_disabled", defaults.NameTrackingDisabled, warnings);
        var nameBracketsDisabled = ReadBool(root, "name_brackets_disabled", defaults.NameBracketsDisabled, warnings);
        var infoPanelDisabled = ReadBool(root, "info_panel_disabled", defaults.InfoPanelDisabled, warnings);
        var miningZoom = SnapZoom(ReadInt(root, "mining_label_zoom_percent", defaults.MiningLabelZoomPercent,
            AppSettings.MiningLabelZoomPercentMin, AppSettings.MiningLabelZoomPercentMax, warnings));
        var orgDisplay = ReadOrgDisplay(root, defaults.PanelOrgDisplay, warnings);
        var mainOrgOnly = ReadBool(root, "panel_main_org_only", defaults.PanelMainOrgOnly, warnings);
        var dateFormat = ReadDateFormat(root, defaults.DateFormat, warnings);
        var accent = ReadAccent(root, defaults.UiAccentColor, warnings);
        var volume = SnapVolume(ReadInt(root, "sound_volume_percent", defaults.SoundVolumePercent,
            AppSettings.SoundVolumePercentMin, AppSettings.SoundVolumePercentMax, warnings));
        var curve = SnapCurve(ReadInt(root, "ui_curve_percent", defaults.UiCurvePercent,
            AppSettings.UiCurvePercentMin, AppSettings.UiCurvePercentMax, warnings));
        var importMode = ReadImportMode(root, defaults.ImportMode, warnings);

        var settings = new AppSettings
        {
            OverlayDisabled = overlayDisabled,
            HotkeyToggleOverlay = hotkeyOverlay,
            HotkeyTimedOverlay = hotkeyTimed,
            HotkeyInteractiveOverlay = hotkeyInteractive,
            TimedOverlaySeconds = timedSeconds,
            MiningDisabled = miningDisabled,
            NameTrackingDisabled = nameTrackingDisabled,
            NameBracketsDisabled = nameBracketsDisabled,
            InfoPanelDisabled = infoPanelDisabled,
            MiningLabelZoomPercent = miningZoom,
            TextSizePercent = textSize,
            InfoPanelLeftPercent = info.Left,
            InfoPanelTopPercent = info.Top,
            InfoPanelWidthPercent = info.Width,
            InfoPanelHeightPercent = info.Height,
            IoListWidthPercent = listWidth,
            IoTopPercent = ioTop,
            IoBottomPercent = ioBottom,
            PanelOrgDisplay = orgDisplay,
            PanelMainOrgOnly = mainOrgOnly,
            DateFormat = dateFormat,
            UiAccentColor = accent,
            SoundVolumePercent = volume,
            UiCurvePercent = curve,
            DossierWidthPercent = dossierWidth,
            ImportMode = importMode,
            BoundaryTop = boundaryTop,
            BoundaryBottom = boundaryBottom,
            BoundaryLeft = boundaryLeft,
            BoundaryRight = boundaryRight,
            MiningBoundaryTopPx = mining.Top,
            MiningBoundaryBottomPx = mining.Bottom,
            MiningBoundaryWidthPx = mining.Width,
            CpuUsage = cpuUsage,
            DeveloperTrace = developerTrace,
            DiagnosticView = diagnosticView,
            DeveloperStamp = developerStamp,
            TrackingLossDisplaySeconds = lossSeconds,
            CaptureMethodOverride = captureOverride,
            ShowOverlayInRecordings = showOverlay,
            HideCaptureBorder = hideBorder,
            CaptureCopyQueue = copyQueue,
            CaptureEveryFrame = everyFrame,
            CaptureOnlyOnDemand = onDemand,
            CaptureMarkCheck = markCheck,
            CaptureEarlyCopies = earlyCopies,
            CheckForUpdates = checkForUpdates,
            TelemetryEnabled = telemetryEnabled,
            TelemetryPort = telemetryPort,
            TelemetryLogFields = telemetryLogFields,
            SettingsWindowScale = windowScale,
            SettingsDarkMode = darkMode,
            CacheTtlDays = ttl,
            SessionLogEnabled = logEnabled,
            HostedConfigUrl = url,
            HostedConfigLastHash = hash,
            HostedConfigAutoCheck = autoCheck,
            HostedConfigLastCheck = lastCheck,
        };
        var result = new AppSettingsLoadResult(settings, isNew: false);
        result.Warnings.AddRange(warnings);
        return result;
    }

    public static bool TryParseTimestamp(string? text, out DateTimeOffset value)
    {
        if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
        {
            value = TruncateToSeconds(parsed);
            return true;
        }
        value = default;
        return false;
    }

    public static DateTimeOffset TruncateToSeconds(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        return new DateTimeOffset(utc.Ticks - utc.Ticks % TimeSpan.TicksPerSecond, TimeSpan.Zero);
    }

    public static bool IsValidHash(string? text)
    {
        if (text is null || text.Length != 64)
            return false;
        foreach (var c in text)
            if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F')))
                return false;
        return true;
    }

    private static bool ReadBool(TomlTable root, string key, bool fallback, List<string> warnings)
    {
        if (!root.TryGetValue(key, out var raw))
            return fallback;
        if (raw is bool value)
            return value;
        warnings.Add($"{key}: must be true or false; using {Bool(fallback)}.");
        return fallback;
    }

    private static int SnapZoom(int percent)
    {
        var step = AppSettings.MiningLabelZoomPercentStep;
        var snapped = (int)Math.Round(percent / (double)step, MidpointRounding.AwayFromZero) * step;
        return Math.Clamp(snapped, AppSettings.MiningLabelZoomPercentMin, AppSettings.MiningLabelZoomPercentMax);
    }

    private static int SnapVolume(int percent)
    {
        var step = AppSettings.SoundVolumePercentStep;
        var snapped = (int)Math.Round(percent / (double)step, MidpointRounding.AwayFromZero) * step;
        return Math.Clamp(snapped, AppSettings.SoundVolumePercentMin, AppSettings.SoundVolumePercentMax);
    }

    private static int SnapCurve(int percent)
    {
        var step = AppSettings.UiCurvePercentStep;
        var snapped = (int)Math.Round(percent / (double)step, MidpointRounding.AwayFromZero) * step;
        return Math.Clamp(snapped, AppSettings.UiCurvePercentMin, AppSettings.UiCurvePercentMax);
    }

    internal static int SnapLossSeconds(int seconds)
    {
        var step = AppSettings.TrackingLossSecondsStep;
        var snapped = (int)Math.Round(seconds / (double)step, MidpointRounding.AwayFromZero) * step;
        return Math.Clamp(snapped, AppSettings.TrackingLossSecondsMin, AppSettings.TrackingLossSecondsMax);
    }

    private static int ReadInt(TomlTable root, string key, int fallback, int min, int max, List<string> warnings)
    {
        if (!root.TryGetValue(key, out var raw))
            return fallback;
        if (raw is long value)
        {
            if (value >= min && value <= max)
                return (int)value;
            var clamped = value < min ? min : max;
            warnings.Add($"{key}: {value} is outside {min} to {max}; using {clamped}.");
            return clamped;
        }

        warnings.Add($"{key}: must be a whole number from {min} to {max}; using {fallback}.");
        return fallback;
    }

    private static readonly string[] InfoPanelKeys = { "info_panel_left_percent", "info_panel_top_percent", "info_panel_width_percent", "info_panel_height_percent" };

    private const int OldTextSizeMin = 8;
    private const int OldTextSizeMax = 25;
    private const int OldGapMin = 0;
    private const int OldGapMax = 15;

    private const int OldGapDefault = 5;

    internal static int SnapTextSize(int percent)
    {
        var step = AppSettings.TextSizePercentStep;
        var snapped = (int)Math.Round(percent / (double)step, MidpointRounding.AwayFromZero) * step;
        return Math.Clamp(snapped, AppSettings.TextSizePercentMin, AppSettings.TextSizePercentMax);
    }

    internal static int TextSizeFromPixels(int pixels) => SnapTextSize((int)Math.Round(pixels * 100 / AppSettings.TextSizeAt100Px, MidpointRounding.AwayFromZero));

    public static (int Left, int Top, int Width, int Height) FitInfoPanel(int left, int top, int width, int height)
    {
        width = Math.Clamp(width, AppSettings.InfoPanelWidthPercentMin, AppSettings.InfoPanelWidthPercentMax);
        left = Math.Clamp(left, AppSettings.InfoPanelLeftPercentMin, 100 - width);
        height = Math.Clamp(height, AppSettings.InfoPanelHeightPercentMin, 100);
        top = Math.Clamp(top, 0, 100 - height);
        return (left, top, width, height);
    }

    internal static (int Top, int Bottom, int Width) FitMiningBoundary(int top, int bottom, int width)
    {
        top = Math.Clamp(top, 0, AppSettings.MiningBoundaryPxMax - AppSettings.MiningBoundaryHeightPxMin);
        bottom = Math.Clamp(bottom, top + AppSettings.MiningBoundaryHeightPxMin, AppSettings.MiningBoundaryPxMax);
        return (top, bottom, Math.Clamp(width, AppSettings.MiningBoundaryWidthPxMin, AppSettings.MiningBoundaryWidthPxMax));
    }

    private const int OldPanelWidthMin = 8;
    private const int OldPanelWidthMax = 25;
    private const int OldDossierWidthMin = 25;
    private const int OldDossierWidthMax = 45;

    private static bool IsOldWidth(TomlTable root, string key, int oldMin, int oldMax, int min, int max)
        => root.TryGetValue(key, out var raw) && raw is long value && value >= oldMin && value <= oldMax && (value < min || value > max);

    private static (int Dossier, int Panel) FitBeside(int dossier, int panel, List<string> warnings)
    {
        if (DossierText.Fits(dossier, panel))
            return (dossier, panel);
        var fittedDossier = Math.Max(AppSettings.DossierWidthPercentMin, DossierText.MaxDossierPercent(panel));
        var fittedPanel = Math.Min(panel, DossierText.MaxPanelPercent(fittedDossier));
        warnings.Add($"dossier_width_percent {dossier} and io_list_width_percent {panel} do not fit beside each other; using {fittedDossier} and {fittedPanel}.");
        return (fittedDossier, fittedPanel);
    }

    private static CpuUsage ReadCpuUsage(TomlTable root, CpuUsage fallback, List<string> warnings)
    {
        const string Key = "cpu_usage";
        if (!root.TryGetValue(Key, out var raw))
            return fallback;
        if (raw is string text)
        {
            foreach (var usage in new[] { CpuUsage.Normal, CpuUsage.High, CpuUsage.Ultra })
            {
                if (text.Trim().Equals(CpuUsageText(usage), StringComparison.OrdinalIgnoreCase))
                    return usage;
            }
        }

        warnings.Add($"{Key}: must be \"normal\", \"high\" or \"ultra\"; using \"{CpuUsageText(fallback)}\".");
        return fallback;
    }

    private static TraceMode ReadTraceMode(TomlTable root, TraceMode fallback, List<string> warnings)
    {
        const string Key = "developer_trace";
        if (!root.TryGetValue(Key, out var raw))
            return fallback;
        if (raw is string text)
        {
            foreach (var mode in new[] { TraceMode.All, TraceMode.Reading, TraceMode.Mining, TraceMode.Off })
            {
                if (text.Trim().Equals(TraceModeText(mode), StringComparison.OrdinalIgnoreCase))
                    return mode;
            }
        }

        warnings.Add($"{Key}: must be \"all\", \"reading\", \"mining\" or \"off\"; using \"{TraceModeText(fallback)}\".");
        return fallback;
    }

    private static int ReadWindowScale(TomlTable root, int fallback, List<string> warnings)
    {
        const string Key = "settings_window_scale";
        if (!root.TryGetValue(Key, out var raw))
            return fallback;
        if (raw is long value && AppSettings.SettingsWindowScales.Any(v => v == value))
            return (int)value;
        warnings.Add($"{Key}: must be one of {string.Join(", ", AppSettings.SettingsWindowScales)}; using {fallback.ToString(CultureInfo.InvariantCulture)}.");
        return fallback;
    }

    private static ImportMode ReadImportMode(TomlTable root, ImportMode fallback, List<string> warnings)
    {
        const string Key = "import_mode";
        if (!root.TryGetValue(Key, out var raw))
            return fallback;
        if (raw is string text)
        {
            foreach (var mode in ImportModes)
            {
                if (text.Trim().Equals(ImportModeText(mode), StringComparison.OrdinalIgnoreCase))
                    return mode;
            }
        }

        warnings.Add($"{Key}: must be \"merge_local\", \"merge_imported\" or \"backup\"; using \"{ImportModeText(fallback)}\".");
        return fallback;
    }

    private static OrgDisplay ReadOrgDisplay(TomlTable root, OrgDisplay fallback, List<string> warnings)
    {
        const string Key = "panel_org_display";
        if (!root.TryGetValue(Key, out var raw))
            return fallback;
        if (raw is string text)
        {
            foreach (var display in new[] { OrgDisplay.FullName, OrgDisplay.Sid })
            {
                if (text.Trim().Equals(OrgDisplayText(display), StringComparison.OrdinalIgnoreCase))
                    return display;
            }
        }

        warnings.Add($"{Key}: must be \"name\" or \"sid\"; using \"{OrgDisplayText(fallback)}\".");
        return fallback;
    }

    private static AccentColor ReadAccent(TomlTable root, AccentColor fallback, List<string> warnings)
    {
        const string Key = "ui_accent_color";
        if (!root.TryGetValue(Key, out var raw))
            return fallback;
        if (raw is string text)
        {
            foreach (var color in Enum.GetValues<AccentColor>())
            {
                if (text.Trim().Equals(AccentText(color), StringComparison.OrdinalIgnoreCase))
                    return color;
            }
        }

        warnings.Add($"{Key}: must be one of {string.Join(", ", Enum.GetValues<AccentColor>().Select(c => "\"" + AccentText(c) + "\""))}; using \"{AccentText(fallback)}\".");
        return fallback;
    }

    private static DateFormat ReadDateFormat(TomlTable root, DateFormat fallback, List<string> warnings)
    {
        const string Key = "date_format";
        if (!root.TryGetValue(Key, out var raw))
            return fallback;
        if (raw is string text)
        {
            foreach (var format in new[] { DateFormat.StarCitizen, DateFormat.RealLife })
            {
                if (text.Trim().Equals(DateFormatText(format), StringComparison.OrdinalIgnoreCase))
                    return format;
            }
        }

        warnings.Add($"{Key}: must be \"star_citizen\" or \"real_life\"; using \"{DateFormatText(fallback)}\".");
        return fallback;
    }

    private static DarkMode ReadDarkMode(TomlTable root, DarkMode fallback, List<string> warnings)
    {
        const string Key = "settings_dark_mode";
        if (!root.TryGetValue(Key, out var raw))
            return fallback;
        if (raw is string text)
        {
            foreach (var mode in new[] { DarkMode.System, DarkMode.On, DarkMode.Off })
            {
                if (text.Trim().Equals(DarkModeText(mode), StringComparison.OrdinalIgnoreCase))
                    return mode;
            }
        }

        warnings.Add($"{Key}: must be \"system\", \"on\" or \"off\"; using \"{DarkModeText(fallback)}\".");
        return fallback;
    }

    private static int ReadTimedSeconds(TomlTable root, int fallback, List<string> warnings)
    {
        const string Key = "timed_overlay_seconds";
        if (!root.TryGetValue(Key, out var raw))
            return fallback;
        if (raw is long value && value >= AppSettings.TimedOverlaySecondsMin && value <= AppSettings.TimedOverlaySecondsMax)
            return (int)value;
        warnings.Add($"{Key}: must be a whole number from {AppSettings.TimedOverlaySecondsMin} to {AppSettings.TimedOverlaySecondsMax}; using {fallback.ToString(CultureInfo.InvariantCulture)}.");
        return fallback;
    }

    private static CaptureMethod? ReadCaptureOverride(TomlTable root, CaptureMethod? fallback, List<string> warnings)
    {
        const string Key = "capture_method_override";
        if (!root.TryGetValue(Key, out var raw))
            return fallback;
        if (raw is string text)
        {
            var value = text.Trim();
            if (value.Equals("auto", StringComparison.OrdinalIgnoreCase))
                return null;
            if (value.Equals("desktop_duplication", StringComparison.OrdinalIgnoreCase))
                return CaptureMethod.DesktopDuplication;
            if (value.Equals("wgc", StringComparison.OrdinalIgnoreCase))
                return CaptureMethod.WindowCapture;
        }

        warnings.Add($"{Key}: must be \"auto\", \"desktop_duplication\" or \"wgc\"; using \"{CaptureOverrideText(fallback)}\".");
        return fallback;
    }

    private static bool OldOverlayShown(TomlTable root)
    {
        var windowCapture = root.TryGetValue(OldCaptureMethodKey, out var method) && method is string text && text.Trim().Equals("wgc", StringComparison.OrdinalIgnoreCase);
        var visible = !root.TryGetValue(OldVisibleInCaptureKey, out var raw) || raw is not bool value || value;
        return windowCapture && visible;
    }

    private static string ReadHotkey(TomlTable root, string key, string fallback, List<string> warnings)
    {
        if (!root.TryGetValue(key, out var raw))
            return fallback;
        var fallbackText = fallback.Length == 0 ? "no hotkey is set" : $"using {fallback}";
        if (raw is not string text)
        {
            warnings.Add($"{key}: must be text like \"Ctrl+Shift+O\"; {fallbackText}.");
            return fallback;
        }
        if (text.Trim().Length == 0)
            return string.Empty;
        if (HotkeyText.TryParse(text, out var hotkey, out var problem))
        {
            if (HotkeyText.EscapeProblem(hotkey!) is not { } escape)
                return HotkeyText.Format(hotkey!);
            problem = escape;
        }
        warnings.Add($"{key}: {problem} {char.ToUpperInvariant(fallbackText[0])}{fallbackText[1..]}.");
        return fallback;
    }

    public static AppSettingsLoadResult Load(string path)
    {
        if (!File.Exists(path))
            return new AppSettingsLoadResult(AppSettings.Defaults, isNew: true);

        string text;
        try
        {
            text = BoundedFile.ReadText(path, CacheSettings.ConfigMaxFileBytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var unreadable = new AppSettingsLoadResult(AppSettings.Defaults, isNew: false);
            unreadable.Errors.Add("The file could not be read: " + ex.Message);
            return unreadable;
        }

        return Read(text);
    }

    public static SaveResult Save(string path, AppSettings settings, WatchedFile? watched = null)
    {
        var text = Write(settings);

        var check = Read(text);
        if (!check.IsValid)
            return SaveResult.Failed("The settings are not valid and were not saved: " + string.Join(" ", check.Errors));

        try
        {
            AtomicFile.WriteText(path, text, keepBackup: true);
            watched?.Wrote(text);
            return SaveResult.Ok();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return SaveResult.Failed("The settings could not be saved: " + ex.Message);
        }
    }
}
