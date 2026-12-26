
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Iris.Core.Config;
using Iris.Core.Overlay;

namespace Iris.App.Views.Pages;

internal interface IIoPageSurface
{
    IInteractiveHost Host { get; }

    AppSettings Opened { get; }

    double Font { get; }

    double Scale { get; }

    double Look { get; }

    Brush AccentBrush { get; }

    double BoundsWidth { get; }

    double BoundsHeight { get; }

    DossierPlacement Place { get; }

    TextBlock Text(string text, double sizePx, Brush? brush = null, bool regular = false);

    Border Header(string title);

    FrameworkElement Frame(UIElement content);

    void ShowMenu(ContextMenu menu);

    void StartEditor(EditKind kind);

    void StartArranging();

    void OpenPage(string id);

    void RefreshRail();

    void RefreshList();

    bool Rebuild(IIoPage page);

    bool? ShowDialog(Microsoft.Win32.CommonDialog dialog);

    void RunLater(Action action);
}

internal sealed class IoPageKit
{
    public const double ColumnLines = 28;

    private readonly IIoPageSurface _surface;

    public IoPageKit(IIoPageSurface surface) => _surface = surface;

    public IInteractiveHost Host => _surface.Host;

    public AppSettings Opened => _surface.Opened;

    public double Font => _surface.Font;

    public double Scale => _surface.Scale;

    public double Look => _surface.Look;

    public double BoundsWidth => _surface.BoundsWidth;

    public double BoundsHeight => _surface.BoundsHeight;

    public Brush AccentBrush => _surface.AccentBrush;

    public TextBlock Text(string text, double sizePx, Brush? brush = null, bool regular = false) => _surface.Text(text, sizePx, brush, regular);

    public void ShowMenu(ContextMenu menu) => _surface.ShowMenu(menu);

    public void StartEditor(EditKind kind) => _surface.StartEditor(kind);

    public void StartArranging() => _surface.StartArranging();

    public void OpenPage(string id) => _surface.OpenPage(id);

    public void RefreshRail() => _surface.RefreshRail();

    public void RefreshList() => _surface.RefreshList();

    public bool Rebuild(IIoPage page) => _surface.Rebuild(page);

    public bool? ShowDialog(Microsoft.Win32.CommonDialog dialog) => _surface.ShowDialog(dialog);

    public void RunLater(Action action) => _surface.RunLater(action);


    public FrameworkElement Page(string title, UIElement body, out ScrollViewer scroll)
    {
        var font = Font;
        var content = new DockPanel { LastChildFill = true };
        var header = _surface.Header(title);
        header.Margin = new Thickness(0, 0, 0, font * 0.8 / Scale);
        DockPanel.SetDock(header, Dock.Top);
        content.Children.Add(header);
        scroll = new ScrollViewer
        {
            Content = body,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            PanningMode = PanningMode.VerticalOnly,
            Padding = new Thickness(0, 0, font * 0.5 / Scale, 0),
        };
        content.Children.Add(scroll);
        return _surface.Frame(content);
    }

    public bool FitsTwoColumns
    {
        get
        {
            var pad = PanelLook.FramePadPx * PanelLook.Scale(_surface.BoundsHeight);
            var inner = _surface.Place.Width - 2 * pad - Font;
            return inner >= 2 * Font * ColumnLines + Font * 0.8;
        }
    }

    public Grid TwoColumns(UIElement left, UIElement right)
    {
        var gap = Font * 0.8 / Scale;
        var columns = new Grid();
        if (FitsTwoColumns)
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
        return columns;
    }


    public Border Box(string title, double font, IEnumerable<UIElement> rows)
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

    public UIElement Labelled(string label, UIElement control, double font)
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

    public TextBlock Hint(string text, double font)
    {
        var hint = Text(text, font * 0.8, GlassParts.SecondaryBrush, regular: true);
        hint.TextWrapping = TextWrapping.Wrap;
        return hint;
    }

    public UIElement Switch(string label, bool on, int level, bool enabled, double font, Action<bool> set, FrameworkElement? detail = null)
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
        UIElement control = track;
        if (detail is not null)
        {
            detail.Margin = new Thickness(0, 0, font * 0.8 / Scale, 0);
            detail.VerticalAlignment = VerticalAlignment.Center;
            control = new StackPanel { Orientation = Orientation.Horizontal, Children = { detail, track } };
        }
        var row = (DockPanel)Labelled(label, control, font);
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

    public UIElement Choice<T>(string label, IReadOnlyList<(string Text, T Value)> options, T current, double font, Action<T> set)
    {
        var pills = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (text, value) in options)
        {
            var picked = EqualityComparer<T>.Default.Equals(value, current);
            var pill = GlassButton(text, font, picked ? null : () => set(value));
            if (picked)
            {
                pill.Opacity = 1;
                pill.Background = GlassParts.AccentAt(Opened.UiAccentColor, PanelLook.SelectedFillOpacity);
                pill.BorderBrush = AccentBrush;
            }
            pill.Margin = new Thickness(font * 0.3 / Scale, 0, 0, 0);
            pills.Children.Add(pill);
        }
        return Labelled(label, pills, font);
    }

    public UIElement Stepper(string label, int value, int min, int max, int step, string unit, double font, Action<int> set) =>
        Labelled(label, StepperControls(value, min, max, step, unit, font, set), font);

    public StackPanel StepperControls(int value, int min, int max, int step, string unit, double font, Action<int> set)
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

    public TextBox NumberBox(int value, int min, int max, double font, TextBlock error, string tip, Func<int, bool> save, Action? invalid = null)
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
            else
                invalid?.Invoke();
        };
        return box;
    }

    public Border GlassButton(string label, double font, Action? click)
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

    public Border AccentButton(string label, double font, Action click)
    {
        var button = GlassButton(label, font, click);
        button.Background = AccentBrush;
        button.BorderBrush = AccentBrush;
        if (button.Child is TextBlock text)
            text.Foreground = AccentText;
        button.MouseEnter += (_, _) => button.Background = AccentBrush;
        button.MouseLeave += (_, _) => button.Background = AccentBrush;
        return button;
    }

    private static readonly Brush AccentText = MakeAccentText();

    private static Brush MakeAccentText()
    {
        var brush = new SolidColorBrush(Color.FromRgb(11, 14, 16));
        brush.Freeze();
        return brush;
    }

    public static Grid Columns(string group, params FrameworkElement[] cells)
    {
        var grid = new Grid();
        for (var c = 0; c < cells.Length; c++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, SharedSizeGroup = group + c.ToString(System.Globalization.CultureInfo.InvariantCulture) });
            cells[c].HorizontalAlignment = HorizontalAlignment.Left;
            cells[c].VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(cells[c], c);
            grid.Children.Add(cells[c]);
        }
        return grid;
    }

    public static Border Aligned(Border box)
    {
        Grid.SetIsSharedSizeScope(box, true);
        return box;
    }

    public Border Picker(string current, double font, Func<IEnumerable<ColourMenus.Choice>> choices)
    {
        Border? button = null;
        button = GlassButton(current + "  ▾", font, () =>
        {
            var menu = ColourMenus.Choices(choices(), "No other choice");
            menu.PlacementTarget = button;
            menu.Placement = PlacementMode.MousePoint;
            ShowMenu(menu);
        });
        button.Margin = new Thickness(0, 0, font * 0.3 / Scale, 0);
        return button;
    }

    public Border RemoveButton(double font, string tip, Action remove)
    {
        var button = GlassParts.CloseButton(font * 1.5 / Scale, tip, remove);
        button.Margin = new Thickness(font * 0.3 / Scale, 0, 0, 0);
        button.VerticalAlignment = VerticalAlignment.Center;
        return button;
    }
}
