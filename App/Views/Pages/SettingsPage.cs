
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Iris.App.Services;
using Iris.Core.Config;
using Iris.Core.Overlay;
using Iris.Core.Telemetry;

namespace Iris.App.Views.Pages;

internal sealed class SettingsPage : IIoPage
{
    public const string PageId = "settings";

    private static readonly string[] IconParts =
    {
        "M 10.3 2.5 H 13.7 L 14.2 5.1 A 7.5 7.5 0 0 1 16.1 6.2 L 18.6 5.3 L 20.3 8.2 L 18.3 9.9 A 7.5 7.5 0 0 1 18.3 12.1 L 20.3 13.8 L 18.6 16.7 L 16.1 15.8 A 7.5 7.5 0 0 1 14.2 16.9 " +
        "L 13.7 19.5 H 10.3 L 9.8 16.9 A 7.5 7.5 0 0 1 7.9 15.8 L 5.4 16.7 L 3.7 13.8 L 5.7 12.1 A 7.5 7.5 0 0 1 5.7 9.9 L 3.7 8.2 L 5.4 5.3 L 7.9 6.2 A 7.5 7.5 0 0 1 9.8 5.1 Z",
        "M 15 11 A 3 3 0 1 1 9 11 A 3 3 0 1 1 15 11 Z",
    };

    private const string TelemetryAbout =
        "Shows values that Star Citizen itself reports about your game, such as FPS, ping and server FPS. IRIS only reads them: it sends no input to the game, and nothing goes to the internet.";

    private readonly IoPageKit _kit;
    private ScrollViewer? _scroll;
    private DispatcherTimer? _statusTimer;
    private Border? _statusHost;
    private TelemetryStatus? _status;

    public SettingsPage(IoPageKit kit) => _kit = kit;

    public string Id => PageId;

    public string Label => "SETTINGS";

    public IReadOnlyList<string> Icon => IconParts;

    public bool IsAvailable(AppSettings settings) => true;

    public FrameworkElement Build()
    {
        var font = _kit.Font;
        var settings = _kit.Host.Settings;
        var left = new StackPanel();
        var right = new StackPanel();
        left.Children.Add(_kit.Box("Switches", font, SwitchRows(settings, font)));
        left.Children.Add(_kit.Box("Display", font, DisplayRows(settings, font)));
        right.Children.Add(_kit.Box("Hotkeys", font, HotkeyRows(settings, font)));
        right.Children.Add(_kit.Box("Panel Content", font, ContentRows(settings, font)));
        right.Children.Add(_kit.Box("Screen Areas", font, AreaRows(font)));

        var body = new StackPanel();
        body.Children.Add(_kit.TwoColumns(left, right));
        body.Children.Add(TelemetryBox(settings, font));
        body.Children.Add(SettingsFooter(font));
        var page = _kit.Page(Label, body, out var scroll);
        _scroll = scroll;
        return page;
    }

    public void Rebuild()
    {
        var offset = _scroll?.VerticalOffset ?? 0;
        if (_kit.Rebuild(this))
            _scroll?.ScrollToVerticalOffset(offset);
    }

    public void Shown()
    {
        if (_statusTimer is null)
        {
            _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _statusTimer.Tick += (_, _) => UpdateStatus();
        }
        _statusTimer.Start();
    }

    public void Hidden() => _statusTimer?.Stop();

    private void ChangeSetting(Func<AppSettings, AppSettings> change)
    {
        if (!_kit.Host.ChangeSettings(change))
            return;
        Rebuild();
        _kit.RefreshList();
    }

    private IEnumerable<UIElement> SwitchRows(AppSettings settings, double font)
    {
        var iris = !settings.OverlayDisabled;
        var names = iris && !settings.NameTrackingDisabled;
        yield return _kit.Switch("IRIS", iris, 0, true, font, on => ChangeSetting(s => s with { OverlayDisabled = !on }));
        yield return _kit.Switch("Name Tracking", !settings.NameTrackingDisabled, 1, iris, font, on => ChangeSetting(s => s with { NameTrackingDisabled = !on }));
        yield return _kit.Switch("Name Brackets", !settings.NameBracketsDisabled, 2, names, font, on => ChangeSetting(s => s with { NameBracketsDisabled = !on }));
        yield return _kit.Switch("Info Panel", !settings.InfoPanelDisabled, 2, names, font, on => ChangeSetting(s => s with { InfoPanelDisabled = !on }));
        yield return _kit.Switch("Mining Tracking", !settings.MiningDisabled, 1, iris, font, on => ChangeSetting(s => s with { MiningDisabled = !on }));
    }

    private IEnumerable<UIElement> DisplayRows(AppSettings settings, double font)
    {
        yield return _kit.Stepper("Text Size", settings.TextSizePercent, AppSettings.TextSizePercentMin, AppSettings.TextSizePercentMax, AppSettings.TextSizePercentStep, "%", font,
            value => ChangeSetting(s => s with { TextSizePercent = value }));
        yield return _kit.Labelled("Accent Color", Swatches(settings.UiAccentColor, font), font);
        yield return _kit.Choice("Date Format", new[] { ("STAR CITIZEN", DateFormat.StarCitizen), ("REAL LIFE", DateFormat.RealLife) }, settings.DateFormat, font,
            value => ChangeSetting(s => s with { DateFormat = value }));
        yield return _kit.Choice("CPU Usage", new[] { ("NORMAL", CpuUsage.Normal), ("HIGH", CpuUsage.High), ("ULTRA", CpuUsage.Ultra) }, settings.CpuUsage, font,
            value => ChangeSetting(s => s with { CpuUsage = value }));
        yield return _kit.Hint("Text size, accent color and date format apply the next time the overlay opens.", font);
    }

    private UIElement TelemetryBox(AppSettings settings, double font)
    {
        var left = new StackPanel();
        left.Children.Add(_kit.Switch("Telemetry", settings.TelemetryEnabled, 0, true, font, on =>
        {
            ChangeSetting(s => s with { TelemetryEnabled = on });
            _kit.RefreshRail();
        }));
        var about = _kit.Hint(TelemetryAbout, font);
        about.Margin = new Thickness(0, font * 0.55 / _kit.Scale, 0, 0);
        left.Children.Add(about);
        _status = settings.TelemetryEnabled ? StatusNow() : null;
        _statusHost = new Border
        {
            Margin = _kit.FitsTwoColumns ? new Thickness(font * 1.5 / _kit.Scale, 0, 0, 0) : new Thickness(0, font * 0.8 / _kit.Scale, 0, 0),
            Child = StatusRoom(_status is { } status ? StatusRows(status, font) : StepRows(font), font),
        };
        return _kit.Box("Telemetry", font, new UIElement[] { _kit.TwoColumns(left, _statusHost) });
    }

    private Grid StatusRoom(UIElement shown, double font)
    {
        var room = new Grid();
        foreach (var other in new UIElement[] { StepRows(font), StatusRows(TelemetryStatus.Of(TelemetryState.Receiving, hasDebug: true), font) })
        {
            other.Visibility = Visibility.Hidden;
            room.Children.Add(other);
        }
        room.Children.Add(shown);
        return room;
    }

    private TelemetryStatus StatusNow() => TelemetryStatus.Of(_kit.Host.TelemetryState, _kit.Host.Telemetry?.Debug is not null);

    private void UpdateStatus()
    {
        if (_statusHost is null || _status is null)
            return;
        var now = StatusNow();
        if (now == _status)
            return;
        _status = now;
        _statusHost.Child = StatusRoom(StatusRows(now, _kit.Font), _kit.Font);
    }

    private StackPanel StepRows(double font)
    {
        var rows = new StackPanel();
        rows.Children.Add(_kit.Text("Before you turn it on", font * 0.9));
        var number = 0;
        foreach (var step in new[]
        {
            $"In Star Citizen, open {TelemetryStatus.OptionsPlace}.",
            "At the end of that list, turn on Game Telemetry and Game Telemetry Debug Info.",
            "Turn on the switch here. Then, look for the new Telemetry button on the left.",
        })
        {
            var row = new DockPanel { Margin = new Thickness(0, font * 0.45 / _kit.Scale, 0, 0) };
            var mark = _kit.Text((++number).ToString(System.Globalization.CultureInfo.InvariantCulture), font * 0.9, _kit.AccentBrush);
            mark.Width = font * 1.4 / _kit.Scale;
            row.Children.Add(mark);
            var text = _kit.Text(step, font * 0.9, regular: true);
            text.TextWrapping = TextWrapping.Wrap;
            row.Children.Add(text);
            rows.Children.Add(row);
        }
        return rows;
    }

    private StackPanel StatusRows(TelemetryStatus status, double font)
    {
        var rows = new StackPanel();
        rows.Children.Add(CheckRow("Game Telemetry", status.Telemetry, font));
        rows.Children.Add(CheckRow("Game Telemetry Debug Info", status.DebugInfo, font));
        var hint = status.Works ? _kit.Hint(status.Hint, font) : _kit.Text(status.Hint, font * 0.9, regular: true);
        hint.TextWrapping = TextWrapping.Wrap;
        hint.Margin = new Thickness(0, font * 0.3 / _kit.Scale, 0, 0);
        rows.Children.Add(hint);
        if (status.Works)
        {
            var open = _kit.AccentButton("OPEN TELEMETRY PAGE", font, () => _kit.OpenPage(TelemetryPage.PageId));
            open.HorizontalAlignment = HorizontalAlignment.Left;
            open.Margin = new Thickness(0, font * 0.7 / _kit.Scale, 0, 0);
            rows.Children.Add(open);
        }
        return rows;
    }

    private UIElement CheckRow(string name, TelemetryCheck check, double font)
    {
        var (data, brush) = check.Mark switch
        {
            TelemetryMark.Good => ("M 4.5 12.8 L 9.8 18 L 19.5 6.8", _kit.AccentBrush),
            TelemetryMark.Bad => ("M 6 6 L 18 18 M 18 6 L 6 18", GlassParts.WarningBrush),
            _ => ("M 7 12 H 17", GlassParts.SecondaryBrush),
        };
        var side = font * 1.2 / _kit.Scale;
        var mark = new Viewbox
        {
            Width = side,
            Height = side,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, font * 0.7 / _kit.Scale, 0),
            Child = new Canvas
            {
                Width = 24,
                Height = 24,
                Children =
                {
                    new Path { Data = Geometry.Parse(data), Stroke = brush, StrokeThickness = 2.4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round },
                },
            },
        };
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, font * 0.45 / _kit.Scale) };
        row.Children.Add(mark);
        var label = _kit.Text(name, font);
        label.VerticalAlignment = VerticalAlignment.Center;
        label.Margin = new Thickness(0, 0, font * 0.7 / _kit.Scale, 0);
        row.Children.Add(label);
        var state = _kit.Text(check.Text, font * 0.9, check.Mark == TelemetryMark.Bad ? GlassParts.WarningBrush : GlassParts.SecondaryBrush, regular: true);
        state.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(state);
        return row;
    }

    private IEnumerable<UIElement> ContentRows(AppSettings settings, double font)
    {
        yield return _kit.Choice("Organization Name", new[] { ("FULL NAME", OrgDisplay.FullName), ("SID", OrgDisplay.Sid) }, settings.PanelOrgDisplay, font,
            value => ChangeSetting(s => s with { PanelOrgDisplay = value }));
        yield return _kit.Switch("Display Only Main Org", settings.PanelMainOrgOnly, 0, true, font,
            on => ChangeSetting(s => s with { PanelMainOrgOnly = on }));
        yield return _kit.Stepper("Keep Lost Players in Info Panel", settings.TrackingLossDisplaySeconds, AppSettings.TrackingLossSecondsMin, AppSettings.TrackingLossSecondsMax,
            AppSettings.TrackingLossSecondsStep, "s", font, value => ChangeSetting(s => s with { TrackingLossDisplaySeconds = value }));
        yield return _kit.Stepper("Mining Label Zoom", settings.MiningLabelZoomPercent, AppSettings.MiningLabelZoomPercentMin, AppSettings.MiningLabelZoomPercentMax,
            AppSettings.MiningLabelZoomPercentStep, "%", font, value => ChangeSetting(s => s with { MiningLabelZoomPercent = value }));
    }

    private IEnumerable<UIElement> AreaRows(double font)
    {
        var grid = new UniformGrid { Columns = 2 };
        foreach (var (kind, label) in new[]
        {
            (EditKind.NameBoundary, "Resize Name Tracking Boundary"),
            (EditKind.MiningBoundary, "Resize Mining Tracking Boundary"),
            (EditKind.InteractiveOverlay, "Resize Interactive Overlay"),
            (EditKind.InfoPanel, "Resize Info Panel"),
        })
        {
            var button = _kit.GlassButton(label.ToUpperInvariant(), font, () => _kit.StartEditor(kind));
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.Margin = new Thickness(0, 0, font * 0.4 / _kit.Scale, font * 0.4 / _kit.Scale);
            if (button.Child is TextBlock text)
                text.TextWrapping = TextWrapping.Wrap;
            grid.Children.Add(button);
        }
        yield return grid;
        yield return _kit.Hint("Each opens a rectangle over the game: drag its edges, corners or middle, then Save. Arrow keys move the last edge by one step; Esc cancels.", font);
    }

    private IEnumerable<UIElement> HotkeyRows(AppSettings settings, double font)
    {
        yield return HotkeyRow(HotkeyAction.ToggleOverlay, "Toggle IRIS On/Off", settings, font);
        yield return HotkeyRow(HotkeyAction.InteractiveOverlay, "Toggle Interactive Overlay", settings, font);
        yield return HotkeyRow(HotkeyAction.TimedOverlay, "Activate IRIS for", settings, font);
        yield return _kit.Hint("Click a hotkey, then press the new combination. Esc cancels.", font);
    }

    private UIElement HotkeyRow(HotkeyAction action, string label, AppSettings settings, double font)
    {
        var error = _kit.Text(_kit.Host.HotkeyError(action) ?? string.Empty, font * 0.8, GlassParts.WarningBrush, regular: true);
        error.TextWrapping = TextWrapping.Wrap;
        error.Visibility = error.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        var box = new HotkeyBox
        {
            HotkeyValue = HotkeyManager.TextOf(settings, action),
            Colours = (GlassParts.TextBrush, GlassParts.SecondaryBrush, GlassParts.WarningBrush),
            Background = GlassParts.PillBrush,
            BorderBrush = GlassParts.SecondaryBrush,
            BorderThickness = new Thickness(Math.Max(1, PanelLook.SelectedRingPx * _kit.Look)),
            FontFamily = OverlayFonts.Bold.FontFamily,
            FontWeight = FontWeights.Bold,
            FontSize = Math.Max(1, font * 0.85 / _kit.Scale),
            Padding = new Thickness(font * 0.5 / _kit.Scale, font * 0.25 / _kit.Scale, font * 0.5 / _kit.Scale, font * 0.25 / _kit.Scale),
            Width = font * 10 / _kit.Scale,
            VerticalAlignment = VerticalAlignment.Center,
        };
        box.HotkeyChanged += (_, _) =>
        {
            var text = box.HotkeyValue;
            var current = _kit.Host.Settings;
            var saved = HotkeyManager.TextOf(current, action);
            foreach (var other in Enum.GetValues<HotkeyAction>())
            {
                if (other != action && text.Length > 0 && HotkeyManager.TextOf(current, other) == text)
                {
                    error.Text = $"Same as the {HotkeyManager.NameOf(other)} hotkey. Choose a different one.";
                    error.Visibility = Visibility.Visible;
                    box.HotkeyValue = saved;
                    return;
                }
            }
            if (!_kit.Host.ChangeSettings(s => action switch
            {
                HotkeyAction.ToggleOverlay => s with { HotkeyToggleOverlay = text },
                HotkeyAction.TimedOverlay => s with { HotkeyTimedOverlay = text },
                _ => s with { HotkeyInteractiveOverlay = text },
            }))
            {
                box.HotkeyValue = saved;
                return;
            }
            Rebuild();
        };
        var clear = GlassParts.CloseButton(font * 1.5 / _kit.Scale, "Clear the hotkey", box.ClearHotkey);
        clear.Margin = new Thickness(font * 0.4 / _kit.Scale, 0, 0, 0);
        var controls = new StackPanel { Orientation = Orientation.Horizontal };
        var row = new StackPanel();
        TextBlock? secondsError = null;
        if (action == HotkeyAction.TimedOverlay)
        {
            secondsError = _kit.Hint(AppSettings.TimedOverlaySecondsError, font);
            secondsError.Foreground = GlassParts.WarningBrush;
            secondsError.Visibility = Visibility.Collapsed;
            controls.Children.Add(SecondsBox(settings.TimedOverlaySeconds, font, secondsError));
            var unit = _kit.Text("s", font);
            unit.VerticalAlignment = VerticalAlignment.Center;
            unit.Margin = new Thickness(font * 0.3 / _kit.Scale, 0, font * 0.6 / _kit.Scale, 0);
            controls.Children.Add(unit);
        }
        controls.Children.Add(box);
        controls.Children.Add(clear);
        row.Children.Add(_kit.Labelled(label, controls, font));
        if (secondsError is not null)
            row.Children.Add(secondsError);
        row.Children.Add(error);
        return row;
    }

    private TextBox SecondsBox(int seconds, double font, TextBlock error) =>
        _kit.NumberBox(seconds, AppSettings.TimedOverlaySecondsMin, AppSettings.TimedOverlaySecondsMax, font, error,
            "While IRIS is off, the hotkey turns it on for this many seconds (10-999; not saved).",
            value => value != _kit.Host.Settings.TimedOverlaySeconds && _kit.Host.ChangeSettings(s => s with { TimedOverlaySeconds = value }));

    private UIElement SettingsFooter(double font)
    {
        var footer = new StackPanel { Margin = new Thickness(font * 0.2 / _kit.Scale, font * 0.2 / _kit.Scale, 0, font * 0.4 / _kit.Scale) };
        var text = _kit.Text("Capture, update, cache, import/export, and mining database options are found in Tray Settings.", font * 0.8, GlassParts.SecondaryBrush, regular: true);
        text.TextWrapping = TextWrapping.Wrap;
        footer.Children.Add(text);
        var button = _kit.GlassButton("OPEN TRAY SETTINGS", font, _kit.Host.OpenTraySettings);
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.Margin = new Thickness(0, font * 0.6 / _kit.Scale, 0, 0);
        footer.Children.Add(button);
        return footer;
    }

    private UIElement Swatches(AccentColor current, double font)
    {
        var side = font * 1.3 / _kit.Scale;
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var colour in Enum.GetValues<AccentColor>())
        {
            var picked = colour == current;
            var swatch = new Border
            {
                Width = side,
                Height = side,
                Margin = new Thickness(0, 0, side * 0.25, side * 0.25),
                CornerRadius = new CornerRadius(side * 0.2),
                Background = GlassParts.AccentAt(colour, 1),
                BorderBrush = picked ? GlassParts.TextBrush : Brushes.Transparent,
                BorderThickness = new Thickness(picked ? Math.Max(2, side * 0.12) : 0),
                ToolTip = colour.ToString(),
                Cursor = picked ? null : Cursors.Hand,
            };
            if (!picked)
            {
                var chosen = colour;
                swatch.MouseLeftButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    ChangeSetting(s => s with { UiAccentColor = chosen });
                };
            }
            row.Children.Add(swatch);
        }
        return row;
    }
}
