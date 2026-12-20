
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Iris.App.Services;
using Iris.Core.Config;
using Iris.Core.Mining;
using Iris.Core.Overlay;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Iris.App.Views;

public partial class ConfigWindow
{
    private AppSettings? _shownHotkeys;

    private void LoadSettingsControls()
    {
        var settings = _services.Settings;
        _shownHotkeys = settings;
        CacheTtlCombo.SelectedIndex = settings.CacheTtlDays == 7 ? 1 : 0;
        OverlayHotkeyBox.HotkeyValue = settings.HotkeyToggleOverlay;
        TimedHotkeyBox.HotkeyValue = settings.HotkeyTimedOverlay;
        InteractiveHotkeyBox.HotkeyValue = settings.HotkeyInteractiveOverlay;
        TimedSecondsBox.Text = settings.TimedOverlaySeconds.ToString(CultureInfo.InvariantCulture);
        ImportModeCombo.SelectedIndex = Math.Max(0, IndexOfImportMode(settings.ImportMode));
        DeveloperTraceRow.Visibility = AppVersion.Diagnostics ? Visibility.Visible : Visibility.Collapsed;
        DeveloperTraceCombo.SelectedIndex = (int)settings.DeveloperTrace;
        DiagnosticViewCheck.Visibility = DeveloperTraceRow.Visibility;
        DiagnosticViewCheck.IsChecked = settings.DiagnosticView;
        _visibleInCaptureStored = settings.ShowOverlayInRecordings;
        _hideBorderStored = settings.HideCaptureBorder;
        ShowCaptureControls();
        CheckForUpdatesCheck.IsChecked = settings.CheckForUpdates;
        WindowScaleCombo.SelectedIndex = ScaleIndex(settings.SettingsWindowScale);
        _darkModeShownOn = AppTheme.Resolve(settings.SettingsDarkMode);
        DarkModeCombo.SelectedIndex = _darkModeShownOn ? 0 : 1;
        LogEnabledCheck.IsChecked = settings.SessionLogEnabled;
        HostedUrlBox.Text = settings.HostedConfigUrl;
        HostedUrlError.Text = string.Empty;
        HostedUrlError.Visibility = Visibility.Collapsed;
        HostedAutoCheck.IsChecked = settings.HostedConfigAutoCheck && IsHostedUrlUsable();
        UpdateAutoCheckState();
        UpdateHotkeyErrors();
        UpdateSaveButton();
    }

    private AppSettings BuildSettings() => _services.Settings with
    {
        CacheTtlDays = CacheTtlCombo.SelectedIndex == 1 ? 7 : 30,
        HotkeyToggleOverlay = OverlayHotkeyBox.HotkeyValue,
        HotkeyTimedOverlay = TimedHotkeyBox.HotkeyValue,
        HotkeyInteractiveOverlay = InteractiveHotkeyBox.HotkeyValue,
        TimedOverlaySeconds = AppSettings.TryParseTimedSeconds(TimedSecondsBox.Text, out var timedSeconds) ? timedSeconds : _services.Settings.TimedOverlaySeconds,
        ImportMode = ImportModeCombo.SelectedIndex >= 0 && ImportModeCombo.SelectedIndex < AppSettingsToml.ImportModes.Count
            ? AppSettingsToml.ImportModes[ImportModeCombo.SelectedIndex]
            : _services.Settings.ImportMode,
        DeveloperTrace = SelectedTraceMode(),
        DiagnosticView = DiagnosticViewCheck.IsChecked == true,
        ShowOverlayInRecordings = OverlayVisibleInCaptureCheck.IsEnabled ? OverlayVisibleInCaptureCheck.IsChecked == true : _visibleInCaptureStored,
        HideCaptureBorder = HideCaptureBorderCheck.IsEnabled ? HideCaptureBorderCheck.IsChecked == true : _hideBorderStored,
        CheckForUpdates = CheckForUpdatesCheck.IsChecked == true,
        SettingsWindowScale = WindowScaleCombo.SelectedIndex >= 0
            ? AppSettings.SettingsWindowScales[WindowScaleCombo.SelectedIndex]
            : _services.Settings.SettingsWindowScale,
        SettingsDarkMode = SelectedDarkMode(),
        SessionLogEnabled = LogEnabledCheck.IsChecked == true,
        HostedConfigUrl = HostedUrlBox.Text.Trim(),
        HostedConfigAutoCheck = HostedAutoCheck.IsChecked == true && IsHostedUrlUsable(),
    };

    private static int IndexOfImportMode(ImportMode mode)
    {
        for (int i = 0; i < AppSettingsToml.ImportModes.Count; i++)
            if (AppSettingsToml.ImportModes[i] == mode)
                return i;
        return -1;
    }

    private void OnTimedSecondsTextInput(object sender, TextCompositionEventArgs e) => e.Handled = !e.Text.All(char.IsAsciiDigit);

    private void OnTimedSecondsChanged(object sender, TextChangedEventArgs e)
    {
        ValidateTimedSeconds();
        OnSettingChanged(sender, e);
    }

    private bool ValidateTimedSeconds()
    {
        if (TimedSecondsError is null)
            return true;
        var valid = AppSettings.TryParseTimedSeconds(TimedSecondsBox.Text, out _);
        TimedSecondsError.Text = valid ? string.Empty : AppSettings.TimedOverlaySecondsError;
        TimedSecondsError.Visibility = valid ? Visibility.Collapsed : Visibility.Visible;
        return valid;
    }

    private DarkMode SelectedDarkMode()
    {
        var saved = _services.Settings.SettingsDarkMode;
        if (DarkModeCombo.SelectedIndex < 0)
            return saved;
        var on = DarkModeCombo.SelectedIndex == 0;
        if (saved == DarkMode.System && on == _darkModeShownOn)
            return DarkMode.System;
        return on ? DarkMode.On : DarkMode.Off;
    }

    private static int ScaleIndex(int percent)
    {
        var scales = AppSettings.SettingsWindowScales;
        for (var i = 0; i < scales.Count; i++)
            if (scales[i] == percent)
                return i;
        return 0;
    }

    private void ApplyWindowScale()
    {
        var scale = _services.Settings.SettingsWindowScale / 100.0;
        if (scale <= 0 || Math.Abs(scale - _windowScale) < 0.001)
            return;
        var ratio = scale / _windowScale;
        _windowScale = scale;
        RootGrid.LayoutTransform = scale == 1.0 ? Transform.Identity : new ScaleTransform(scale, scale);

        var area = WorkArea();
        MinWidth = Math.Min(BaseMinWidth * scale, area.Width);
        MinHeight = Math.Min(BaseMinHeight * scale, area.Height);
        var width = double.IsNaN(Width) ? ActualWidth : Width;
        var height = double.IsNaN(Height) ? ActualHeight : Height;
        Width = Math.Clamp(width * ratio, MinWidth, area.Width);
        Height = Math.Clamp(height * ratio, MinHeight, area.Height);
        if (!IsLoaded)
            return;

        Left = Math.Max(area.Left, Math.Min(Left, area.Right - Width));
        Top = Math.Max(area.Top, Math.Min(Top, area.Bottom - Height));
    }

    private const double BaseMinWidth = 750;
    private const double BaseMinHeight = 445;

    private Rect WorkArea()
    {
        var handle = new WindowInteropHelper(this).Handle;
        var source = PresentationSource.FromVisual(this);
        if (handle == IntPtr.Zero || source?.CompositionTarget is null)
            return SystemParameters.WorkArea;
        var pixels = Forms.Screen.FromHandle(handle).WorkingArea;
        var toDip = source.CompositionTarget.TransformFromDevice;
        return new Rect(toDip.Transform(new Point(pixels.Left, pixels.Top)), toDip.Transform(new Point(pixels.Right, pixels.Bottom)));
    }

    internal const string DuplicationOverlayTip = "Desktop Duplication captures the screen, so the overlay is always hidden from capture software (IRIS would read its own overlay otherwise).";
    internal const string DuplicationBorderTip = "Desktop Duplication draws no capture border.";
    internal const string BorderTip = "Windows 11 only. Asks Windows to drop the yellow border it draws around captured windows; Windows asks you once to allow it.";

    private void ShowCaptureControls()
    {
        var duplication = _services.Settings.CaptureMethodOverride == CaptureMethod.DesktopDuplication;
        OverlayVisibleInCaptureCheck.IsEnabled = !duplication;
        OverlayVisibleInCaptureCheck.IsChecked = !duplication && _visibleInCaptureStored;
        OverlayVisibleInCaptureCheck.ToolTip = duplication ? DuplicationOverlayTip : null;
        ShowCaptureChoice();
    }

    private void ShowCaptureChoice()
    {
        var shown = _services.Settings with { ShowOverlayInRecordings = OverlayVisibleInCaptureCheck.IsChecked == true };
        var choice = CaptureChoice.Of(shown, CapturePacing.IsSupported);
        CaptureHintText.Text = choice.Reason switch
        {
            CaptureReason.Override => "IRIS captures with " + CaptureChoice.MethodName(choice.Method) + ", set by capture_method_override in settings.txt.",
            CaptureReason.EveryFrame when shown.CaptureEveryFrame => "IRIS captures with Windows Graphics Capture, which gets every frame of the game on this Windows.",
            CaptureReason.EveryFrame => "IRIS captures with Windows Graphics Capture; capture_every_frame is off in settings.txt, so Windows paces it at about 50 frames a second.",
            CaptureReason.OverlayInRecordings => "IRIS captures with Windows Graphics Capture for the overlay in recordings; this Windows limits it to about 50 frames a second.",
            _ => "IRIS captures with Desktop Duplication. Showing the overlay in recordings needs Windows Graphics Capture, which this Windows limits to about 50 frames a second.",
        };
        var wgc = choice.Method == CaptureMethod.WindowCapture;
        var border = wgc && CaptureBorder.IsSupported;
        HideCaptureBorderCheck.IsEnabled = border;
        HideCaptureBorderCheck.IsChecked = border && _hideBorderStored;
        HideCaptureBorderCheck.ToolTip = wgc ? BorderTip : DuplicationBorderTip;
    }

    private bool ValidateHostedUrl()
    {
        var text = HostedUrlBox.Text.Trim();
        var problem = text.Length == 0 ? null : HostedConfigUrl.Check(text);
        HostedUrlError.Text = problem ?? string.Empty;
        HostedUrlError.Visibility = problem is null ? Visibility.Collapsed : Visibility.Visible;
        return problem is null;
    }

    private void OnHotkeyBoxChanged(object? sender, EventArgs e)
    {
        if (!_ready)
            return;
        UpdateHotkeyErrors();
        UpdateSaveButton();
    }

    private void OnClearOverlayHotkey(object sender, RoutedEventArgs e) => OverlayHotkeyBox.ClearHotkey();

    private void OnClearTimedHotkey(object sender, RoutedEventArgs e) => TimedHotkeyBox.ClearHotkey();

    private void OnClearInteractiveHotkey(object sender, RoutedEventArgs e) => InteractiveHotkeyBox.ClearHotkey();

    private void OnHotkeyStatusChanged(object? sender, EventArgs e) => UpdateHotkeyErrors();

    private void UpdateHotkeyErrors()
    {
        if (OverlayHotkeyError is null || TimedHotkeyError is null || InteractiveHotkeyError is null)
            return;
        var saved = _services.Settings;
        var rows = new (HotkeyAction Action, HotkeyBox Box, TextBlock Error)[]
        {
            (HotkeyAction.ToggleOverlay, OverlayHotkeyBox, OverlayHotkeyError),
            (HotkeyAction.TimedOverlay, TimedHotkeyBox, TimedHotkeyError),
            (HotkeyAction.InteractiveOverlay, InteractiveHotkeyBox, InteractiveHotkeyError),
        };

        foreach (var row in rows)
        {
            var text = row.Box.HotkeyValue;
            string? message = null;
            foreach (var other in rows)
            {
                if (other.Action != row.Action && text.Length > 0 && other.Box.HotkeyValue == text)
                {
                    message = $"Same as the {HotkeyManager.NameOf(other.Action)} hotkey. Choose different ones.";
                    break;
                }
            }

            if (message is null && text == HotkeyManager.TextOf(saved, row.Action))
                message = _overlay.Hotkeys.ErrorOf(row.Action);
            ShowHotkeyError(row.Error, message);
        }
    }

    private void FollowSavedHotkeys()
    {
        var saved = _services.Settings;
        if (_shownHotkeys is { } shown)
        {
            Follow(OverlayHotkeyBox, shown.HotkeyToggleOverlay, saved.HotkeyToggleOverlay);
            Follow(TimedHotkeyBox, shown.HotkeyTimedOverlay, saved.HotkeyTimedOverlay);
            Follow(InteractiveHotkeyBox, shown.HotkeyInteractiveOverlay, saved.HotkeyInteractiveOverlay);
            var shownSeconds = shown.TimedOverlaySeconds.ToString(CultureInfo.InvariantCulture);
            if (TimedSecondsBox.Text == shownSeconds)
                TimedSecondsBox.Text = saved.TimedOverlaySeconds.ToString(CultureInfo.InvariantCulture);
        }
        _shownHotkeys = saved;

        static void Follow(HotkeyBox box, string shown, string saved)
        {
            if (string.Equals(box.HotkeyValue, HotkeyText.Normalize(shown), StringComparison.Ordinal) && !string.Equals(shown, saved, StringComparison.Ordinal))
                box.HotkeyValue = saved;
        }
    }

    private static void ShowHotkeyError(TextBlock block, string? message)
    {
        block.Text = message ?? string.Empty;
        block.Visibility = message is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnServicesSettingsApplied(object? sender, EventArgs e)
    {
        if (_isClosed || !_ready)
            return;
        FollowSavedHotkeys();
        ApplyWindowScale();
        UpdateHotkeyErrors();
        UpdateSaveButton();
    }

    private TraceMode SelectedTraceMode() =>
        DeveloperTraceCombo is null || DeveloperTraceCombo.SelectedIndex < 0
            ? _services.Settings.DeveloperTrace
            : (TraceMode)Math.Clamp(DeveloperTraceCombo.SelectedIndex, (int)TraceMode.All, (int)TraceMode.Off);

    internal const string RecordingTip =
        "Recording software must be set to capture desktop to record the IRIS overlay. If set to capture Star Citizen, the overlay will not be captured."
        + "\n\nWARNING: Your dossier notes will be visible as well.";

    private void OnVisibleInCaptureClick(object sender, RoutedEventArgs e)
    {
        if (HideCaptureBorderCheck.IsEnabled)
            _hideBorderStored = HideCaptureBorderCheck.IsChecked == true;
        ShowCaptureChoice();
        if (OverlayVisibleInCaptureCheck.IsChecked != true)
            return;
        PromptDialog.Tell(RecordingTip, owner: this, userJustActed: true, okText: "Close");
    }

    private void OnHostedUrlLostFocus(object sender, KeyboardFocusChangedEventArgs e) => ValidateHostedUrl();

    private bool IsHostedUrlUsable() => HostedConfigUrl.Check(HostedUrlBox.Text) is null;

    private void UpdateAutoCheckState()
    {
        var usable = IsHostedUrlUsable();
        if (!usable && HostedAutoCheck.IsChecked == true)
            HostedAutoCheck.IsChecked = false;
        HostedAutoCheck.IsEnabled = usable;
    }

    private void OnHostedUrlTextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_ready)
            return;
        UpdateAutoCheckState();
        UpdateSaveButton();
    }

    private void OnOpenLogFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            var folder = _services.Paths.LogsFolder;
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo(WindowsTools.Explorer) { UseShellExecute = false, ArgumentList = { folder } });
        }
        catch (Exception ex)
        {
            SetFooter("Could not open the log folder: " + ex.Message);
        }
    }

    private void OnEditMiningData(object sender, RoutedEventArgs e)
    {
        var source = new MiningTableSource(_services.Paths.MiningFile);
        if (!source.EnsureFile(out var error))
        {
            SetFooter("Could not write Config\\mining.txt: " + error);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(source.FilePath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            SetFooter("Could not open Config\\mining.txt: " + ex.Message);
        }
    }

    private async void OnRefreshCache(object sender, RoutedEventArgs e)
    {
        if (_updater.IsRefreshing)
            return;

        SetFooter("Refreshing the cache… this takes a long time (about one request per second, slower if RSI asks us to wait).");
        var message = await _updater.RunFullRefreshAsync();
        if (message is null || _isClosed)
            return;
        SetFooter(message);
    }

    private void OnRefreshingChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnRefreshingChanged(sender, e)));
            return;
        }
        RefreshCacheButton.IsEnabled = !_updater.IsRefreshing;
    }
}
