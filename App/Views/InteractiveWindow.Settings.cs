
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Iris.App.Services;
using Iris.Core.Config;
using Iris.Core.Overlay;

namespace Iris.App.Views;

public sealed partial class InteractiveWindow
{
    private const double SettingsColumnLines = 28;

    private ScrollViewer? _settingsScroll;

    private FrameworkElement MakeSettingsPage()
    {
        var place = DossierPx();
        var font = FontPx;
        var gap = font * 0.8 / Scale;
        var content = new DockPanel { LastChildFill = true };
        var header = PageHeader("SETTINGS", font);
        header.Margin = new Thickness(0, 0, 0, gap);
        DockPanel.SetDock(header, Dock.Top);
        content.Children.Add(header);

        var settings = _host.Settings;
        var left = new StackPanel();
        var right = new StackPanel();
        left.Children.Add(SettingsBox("Switches", font, SwitchRows(settings, font)));
        left.Children.Add(SettingsBox("Display", font, DisplayRows(settings, font)));
        right.Children.Add(SettingsBox("Hotkeys", font, HotkeyRows(settings, font)));
        right.Children.Add(SettingsBox("Panel Content", font, ContentRows(settings, font)));
        right.Children.Add(SettingsBox("Screen Areas", font, AreaRows(font)));

        var pad = PanelLook.FramePadPx * PanelLook.Scale(_bounds.Height);
        var inner = place.Width - 2 * pad - font;
        var columns = new Grid();
        if (inner >= 2 * font * SettingsColumnLines + gap * Scale)
        {
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(gap) });
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(right, 2);
            columns.Children.Add(left);
            columns.Children.Add(right);
        }
        else
        {
            var one = new StackPanel();
            one.Children.Add(left);
            one.Children.Add(right);
            columns.Children.Add(one);
        }

        var body = new StackPanel();
        body.Children.Add(columns);
        body.Children.Add(SettingsFooter(font));
        var scroll = new ScrollViewer
        {
            Content = body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            PanningMode = PanningMode.VerticalOnly,
            Padding = new Thickness(0, 0, font * 0.5 / Scale, 0),
        };
        _settingsScroll = scroll;
        content.Children.Add(scroll);
        return PageFrame(content, place);
    }

    private Border PageHeader(string titleText, double font)
    {
        var title = Text(titleText, font * DossierTitleScale);
        title.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
        title.LineHeight = HeaderTextHeight(font);
        title.VerticalAlignment = VerticalAlignment.Center;
        return GlassParts.Pill(title, null, font * PillLines / Scale, Look, AccentColour);
    }

    private FrameworkElement PageFrame(UIElement content, DossierPlacement place)
    {
        var framed = GlassParts.Framed(content, Look, AccentColour);
        framed.Width = place.Width / Scale;
        framed.Height = (place.Bottom - place.Top) / Scale;
        Canvas.SetLeft(framed, DossierHostLeft(place.Left / Scale));
        Canvas.SetTop(framed, DossierHostTop(place.Top / Scale));
        return framed;
    }

    private void ChangeSetting(Func<AppSettings, AppSettings> change)
    {
        if (!_host.ChangeSettings(change))
            return;
        RebuildSettingsPage();
        RefreshRows();
    }

    private void RebuildSettingsPage()
    {
        if (_page != IoPage.Settings || _pageFrame is null)
            return;
        var offset = _settingsScroll?.VerticalOffset ?? 0;
        _dossierHost.Children.Remove(_pageFrame);
        _pageFrame = MakeSettingsPage();
        _dossierHost.Children.Add(_pageFrame);
        _settingsScroll?.ScrollToVerticalOffset(offset);
    }


    private IEnumerable<UIElement> SwitchRows(AppSettings settings, double font)
    {
        var iris = !settings.OverlayDisabled;
        var names = iris && !settings.NameTrackingDisabled;
        yield return Switch("IRIS", iris, 0, true, font, on => ChangeSetting(s => s with { OverlayDisabled = !on }));
        yield return Switch("Name Tracking", !settings.NameTrackingDisabled, 1, iris, font, on => ChangeSetting(s => s with { NameTrackingDisabled = !on }));
        yield return Switch("Name Brackets", !settings.NameBracketsDisabled, 2, names, font, on => ChangeSetting(s => s with { NameBracketsDisabled = !on }));
        yield return Switch("Info Panel", !settings.InfoPanelDisabled, 2, names, font, on => ChangeSetting(s => s with { InfoPanelDisabled = !on }));
        yield return Switch("Mining Tracking", !settings.MiningDisabled, 1, iris, font, on => ChangeSetting(s => s with { MiningDisabled = !on }));
    }

    private IEnumerable<UIElement> DisplayRows(AppSettings settings, double font)
    {
        yield return Stepper("Text Size", settings.TextSizePercent, AppSettings.TextSizePercentMin, AppSettings.TextSizePercentMax, AppSettings.TextSizePercentStep, "%", font,
            value => ChangeSetting(s => s with { TextSizePercent = value }));
        yield return Labelled("Accent Color", Swatches(settings.UiAccentColor, font), font);
        yield return Choice("Date Format", new[] { ("STAR CITIZEN", DateFormat.StarCitizen), ("REAL LIFE", DateFormat.RealLife) }, settings.DateFormat, font,
            value => ChangeSetting(s => s with { DateFormat = value }));
        yield return Choice("CPU Usage", new[] { ("NORMAL", CpuUsage.Normal), ("HIGH", CpuUsage.High), ("ULTRA", CpuUsage.Ultra) }, settings.CpuUsage, font,
            value => ChangeSetting(s => s with { CpuUsage = value }));
        yield return Hint("Text size, accent color and date format apply the next time the overlay opens.", font);
    }

    private IEnumerable<UIElement> ContentRows(AppSettings settings, double font)
    {
        yield return Choice("Organization Name", new[] { ("FULL NAME", OrgDisplay.FullName), ("SID", OrgDisplay.Sid) }, settings.PanelOrgDisplay, font,
            value => ChangeSetting(s => s with { PanelOrgDisplay = value }));
        yield return Switch("Display Only Main Org", settings.PanelMainOrgOnly, 0, true, font,
            on => ChangeSetting(s => s with { PanelMainOrgOnly = on }));
        yield return Stepper("Keep Lost Players in Info Panel", settings.TrackingLossDisplaySeconds, AppSettings.TrackingLossSecondsMin, AppSettings.TrackingLossSecondsMax,
            AppSettings.TrackingLossSecondsStep, "s", font, value => ChangeSetting(s => s with { TrackingLossDisplaySeconds = value }));
        yield return Stepper("Mining Label Zoom", settings.MiningLabelZoomPercent, AppSettings.MiningLabelZoomPercentMin, AppSettings.MiningLabelZoomPercentMax,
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
            var button = GlassButton(label.ToUpperInvariant(), font, () => StartEditor(kind));
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.Margin = new Thickness(0, 0, font * 0.4 / Scale, font * 0.4 / Scale);
            if (button.Child is TextBlock text)
                text.TextWrapping = TextWrapping.Wrap;
            grid.Children.Add(button);
        }
        yield return grid;
        yield return Hint("Each opens a rectangle over the game: drag its edges, corners or middle, then Save. Arrow keys move the last edge by one step; Esc cancels.", font);
    }

    private IEnumerable<UIElement> HotkeyRows(AppSettings settings, double font)
    {
        yield return HotkeyRow(HotkeyAction.ToggleOverlay, "Toggle IRIS On/Off", settings, font);
        yield return HotkeyRow(HotkeyAction.InteractiveOverlay, "Toggle Interactive Overlay", settings, font);
        yield return HotkeyRow(HotkeyAction.TimedOverlay, "Activate IRIS for", settings, font);
        yield return Hint("Click a hotkey, then press the new combination. Esc cancels.", font);
    }

    private UIElement HotkeyRow(HotkeyAction action, string label, AppSettings settings, double font)
    {
        var error = Text(_host.HotkeyError(action) ?? string.Empty, font * 0.8, GlassParts.WarningBrush, regular: true);
        error.TextWrapping = TextWrapping.Wrap;
        error.Visibility = error.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        var box = new HotkeyBox
        {
            HotkeyValue = HotkeyManager.TextOf(settings, action),
            Colours = (GlassParts.TextBrush, GlassParts.SecondaryBrush, GlassParts.WarningBrush),
            Background = GlassParts.PillBrush,
            BorderBrush = GlassParts.SecondaryBrush,
            BorderThickness = new Thickness(Math.Max(1, PanelLook.SelectedRingPx * Look)),
            FontFamily = OverlayFonts.Bold.FontFamily,
            FontWeight = FontWeights.Bold,
            FontSize = Math.Max(1, font * 0.85 / Scale),
            Padding = new Thickness(font * 0.5 / Scale, font * 0.25 / Scale, font * 0.5 / Scale, font * 0.25 / Scale),
            Width = font * 10 / Scale,
            VerticalAlignment = VerticalAlignment.Center,
        };
        box.HotkeyChanged += (_, _) =>
        {
            var text = box.HotkeyValue;
            var current = _host.Settings;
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
            if (!_host.ChangeSettings(s => action switch
            {
                HotkeyAction.ToggleOverlay => s with { HotkeyToggleOverlay = text },
                HotkeyAction.TimedOverlay => s with { HotkeyTimedOverlay = text },
                _ => s with { HotkeyInteractiveOverlay = text },
            }))
            {
                box.HotkeyValue = saved;
                return;
            }
            RebuildSettingsPage();
        };
        var clear = GlassParts.CloseButton(font * 1.5 / Scale, "Clear the hotkey", box.ClearHotkey);
        clear.Margin = new Thickness(font * 0.4 / Scale, 0, 0, 0);
        var controls = new StackPanel { Orientation = Orientation.Horizontal };
        var row = new StackPanel();
        TextBlock? secondsError = null;
        if (action == HotkeyAction.TimedOverlay)
        {
            secondsError = Hint(AppSettings.TimedOverlaySecondsError, font);
            secondsError.Foreground = GlassParts.WarningBrush;
            secondsError.Visibility = Visibility.Collapsed;
            controls.Children.Add(SecondsBox(settings.TimedOverlaySeconds, font, secondsError));
            var unit = Text("s", font);
            unit.VerticalAlignment = VerticalAlignment.Center;
            unit.Margin = new Thickness(font * 0.3 / Scale, 0, font * 0.6 / Scale, 0);
            controls.Children.Add(unit);
        }
        controls.Children.Add(box);
        controls.Children.Add(clear);
        row.Children.Add(Labelled(label, controls, font));
        if (secondsError is not null)
            row.Children.Add(secondsError);
        row.Children.Add(error);
        return row;
    }

    private TextBox SecondsBox(int seconds, double font, TextBlock error) =>
        NumberBox(seconds, AppSettings.TimedOverlaySecondsMin, AppSettings.TimedOverlaySecondsMax, font, error,
            "While IRIS is off, the hotkey turns it on for this many seconds (10-999; not saved).",
            value => value != _host.Settings.TimedOverlaySeconds && _host.ChangeSettings(s => s with { TimedOverlaySeconds = value }));

    private TextBox NumberBox(int value, int min, int max, double font, TextBlock error, string tip, Func<int, bool> save)
    {
        var box = new TextBox
        {
            Text = value.ToString(System.Globalization.CultureInfo.InvariantCulture),
            MaxLength = 3,
            Width = font * 2.8 / Scale,
            Background = GlassParts.PillBrush,
            Foreground = GlassParts.TextBrush,
            CaretBrush = GlassParts.TextBrush,
            BorderBrush = GlassParts.SecondaryBrush,
            BorderThickness = new Thickness(Math.Max(1, PanelLook.SelectedRingPx * Look)),
            FontFamily = OverlayFonts.Bold.FontFamily,
            FontWeight = FontWeights.Bold,
            FontSize = Math.Max(1, font * 0.85 / Scale),
            Padding = new Thickness(font * 0.2 / Scale, font * 0.25 / Scale, font * 0.2 / Scale, font * 0.25 / Scale),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = tip,
        };
        InputMethod.SetIsInputMethodEnabled(box, false);
        box.PreviewTextInput += (_, e) => e.Handled = !e.Text.All(char.IsAsciiDigit);
        box.TextChanged += (_, _) =>
        {
            var text = box.Text.Trim();
            var valid = text.Length is > 0 and <= 3 && text.All(char.IsAsciiDigit)
                && int.Parse(text, System.Globalization.CultureInfo.InvariantCulture) is var number && number >= min && number <= max;
            error.Visibility = valid ? Visibility.Collapsed : Visibility.Visible;
            if (valid)
                save(int.Parse(text, System.Globalization.CultureInfo.InvariantCulture));
        };
        return box;
    }

    private UIElement SettingsFooter(double font)
    {
        var footer = new StackPanel { Margin = new Thickness(font * 0.2 / Scale, font * 0.2 / Scale, 0, font * 0.4 / Scale) };
        var text = Text("Capture, update, cache, import/export, and mining database options are found in Tray Settings.", font * 0.8, GlassParts.SecondaryBrush, regular: true);
        text.TextWrapping = TextWrapping.Wrap;
        footer.Children.Add(text);
        var button = GlassButton("OPEN TRAY SETTINGS", font, _host.OpenTraySettings);
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.Margin = new Thickness(0, font * 0.6 / Scale, 0, 0);
        footer.Children.Add(button);
        return footer;
    }


    private Border SettingsBox(string title, double font, IEnumerable<UIElement> rows)
    {
        var stack = new StackPanel();
        var heading = GlassParts.SubHeading(title, Text(string.Empty, font * 0.85), Look, AccentBrush);
        heading.Margin = new Thickness(0, 0, 0, font * 0.5 / Scale);
        stack.Children.Add(heading);
        foreach (var row in rows)
        {
            if (row is FrameworkElement element)
                element.Margin = new Thickness(element.Margin.Left, element.Margin.Top, element.Margin.Right, element.Margin.Bottom + font * 0.55 / Scale);
            stack.Children.Add(row);
        }
        return new Border
        {
            Background = GlassParts.BoxBrush,
            CornerRadius = new CornerRadius(font * 0.8 / Scale),
            Padding = new Thickness(font * 0.9 / Scale),
            Margin = new Thickness(0, 0, 0, font * 0.8 / Scale),
            Child = stack,
        };
    }

    private UIElement Labelled(string label, UIElement control, double font)
    {
        var row = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(control, Dock.Right);
        row.Children.Add(control);
        var text = Text(label, font);
        text.VerticalAlignment = VerticalAlignment.Center;
        text.Margin = new Thickness(0, 0, font * 0.6 / Scale, 0);
        row.Children.Add(text);
        return row;
    }

    private TextBlock Hint(string text, double font)
    {
        var hint = Text(text, font * 0.8, GlassParts.SecondaryBrush, regular: true);
        hint.TextWrapping = TextWrapping.Wrap;
        return hint;
    }

    private UIElement Switch(string label, bool on, int level, bool enabled, double font, Action<bool> set)
    {
        var trackWidth = font * 2.4 / Scale;
        var trackHeight = font * 1.3 / Scale;
        var knob = new Ellipse
        {
            Width = trackHeight * 0.72,
            Height = trackHeight * 0.72,
            Fill = on ? Brushes.White : GlassParts.TextBrush,
            HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(trackHeight * 0.14, 0, trackHeight * 0.14, 0),
        };
        var track = new Border
        {
            Width = trackWidth,
            Height = trackHeight,
            CornerRadius = new CornerRadius(trackHeight / 2),
            Background = on ? AccentBrush : GlassParts.PillBrush,
            BorderBrush = on ? AccentBrush : GlassParts.SecondaryBrush,
            BorderThickness = new Thickness(Math.Max(1, PanelLook.SelectedRingPx * Look)),
            Child = new Grid { Children = { knob } },
            VerticalAlignment = VerticalAlignment.Center,
        };
        var row = (DockPanel)Labelled(label, track, font);
        row.Margin = new Thickness(level * font * 1.4 / Scale, 0, 0, 0);
        row.Background = Brushes.Transparent;
        row.ToolTip = on ? "On" : "Off";
        if (!enabled)
        {
            row.Opacity = 0.4;
            return row;
        }
        row.Cursor = Cursors.Hand;
        row.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            set(!on);
        };
        return row;
    }

    private UIElement Choice<T>(string label, IReadOnlyList<(string Text, T Value)> options, T current, double font, Action<T> set)
    {
        var pills = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (text, value) in options)
        {
            var picked = EqualityComparer<T>.Default.Equals(value, current);
            var pill = GlassButton(text, font, picked ? null : () => set(value));
            if (picked)
            {
                pill.Opacity = 1;
                pill.Background = GlassParts.AccentAt(_opened.UiAccentColor, PanelLook.SelectedFillOpacity);
                pill.BorderBrush = AccentBrush;
            }
            pill.Margin = new Thickness(font * 0.3 / Scale, 0, 0, 0);
            pills.Children.Add(pill);
        }
        return Labelled(label, pills, font);
    }

    private UIElement Stepper(string label, int value, int min, int max, int step, string unit, double font, Action<int> set) =>
        Labelled(label, StepperControls(value, min, max, step, unit, font, set), font);

    private StackPanel StepperControls(int value, int min, int max, int step, string unit, double font, Action<int> set)
    {
        var controls = new StackPanel { Orientation = Orientation.Horizontal };
        var minus = GlassButton("−", font, value - step >= min ? () => set(value - step) : null);
        var shown = Text($"{value} {unit}", font);
        shown.VerticalAlignment = VerticalAlignment.Center;
        shown.TextAlignment = TextAlignment.Center;
        shown.MinWidth = font * 5 / Scale;
        var plus = GlassButton("+", font, value + step <= max ? () => set(value + step) : null);
        controls.Children.Add(minus);
        controls.Children.Add(shown);
        controls.Children.Add(plus);
        return controls;
    }

    private UIElement Swatches(AccentColor current, double font)
    {
        var side = font * 1.3 / Scale;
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

    private Border GlassButton(string label, double font, Action? click)
    {
        var button = new Border
        {
            CornerRadius = new CornerRadius(font * 0.9 / Scale),
            Background = GlassParts.PillBrush,
            BorderBrush = GlassParts.SecondaryBrush,
            BorderThickness = new Thickness(Math.Max(1, PanelLook.SelectedRingPx * Look)),
            Padding = new Thickness(font * 0.7 / Scale, font * 0.3 / Scale, font * 0.7 / Scale, font * 0.3 / Scale),
            Child = Text(label, font * 0.8),
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (click is null)
        {
            button.Opacity = 0.4;
            return button;
        }
        button.Cursor = Cursors.Hand;
        var normal = button.Background;
        button.MouseEnter += (_, _) => button.Background = GlassParts.BoxHoverBrush;
        button.MouseLeave += (_, _) => button.Background = normal;
        button.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            click();
        };
        return button;
    }
}
