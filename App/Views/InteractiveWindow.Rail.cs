
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Iris.Core.Overlay;

namespace Iris.App.Views;

public sealed partial class InteractiveWindow
{
    private const string DossierButton = "dossier";

    private const double RailButtonLines = 2.6;

    private const double RailLabelScale = 0.65;

    private static readonly string[] DossierIcon = { "M 16 7.5 A 4 4 0 1 1 8 7.5 A 4 4 0 1 1 16 7.5 Z", "M 4.5 21 V 18.5 C 4.5 14.5 7.8 11.5 12 11.5 C 16.2 11.5 19.5 14.5 19.5 18.5 V 21" };

    private readonly HostCanvas _railHost = NewHost();
    private readonly Dictionary<string, (Border Circle, Path Icon, TextBlock Label)> _railButtons = new(StringComparer.Ordinal);
    private Rect _railArea;
    private FrameworkElement? _railFrame;

    private IoPlacement IoPx() => DossierText.Io(_opened, _bounds.Width, _bounds.Height);

    private double RailHostLeft(double windowLeft) => windowLeft - _railArea.X;

    private double RailHostTop(double windowTop) => windowTop - _railArea.Y;

    private void BuildRail()
    {
        var io = IoPx();
        var font = FontPx;
        var buttons = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        buttons.Children.Add(RailButton(DossierButton, "DOSSIER", DossierIcon, font, () => SwitchTo(null)));
        foreach (var page in Pages)
        {
            if (!page.IsAvailable(_host.Settings))
                continue;
            var target = page;
            buttons.Children.Add(RailButton(page.Id, page.Label, page.Icon, font, () => SwitchTo(target)));
        }
        var frame = GlassParts.Framed(buttons, Look, AccentColour);
        frame.Width = io.RailWidth / Scale;
        frame.Height = Math.Max(0, io.Bottom - io.Top) / Scale;
        Canvas.SetLeft(frame, RailHostLeft(io.RailLeft / Scale));
        Canvas.SetTop(frame, RailHostTop(io.Top / Scale));
        _railHost.Children.Add(frame);
        _railFrame = frame;
        PaintRail();
    }

    private void RefreshRail()
    {
        if (_railFrame is null)
            return;
        _railHost.Children.Remove(_railFrame);
        _railButtons.Clear();
        BuildRail();
    }

    private UIElement RailButton(string id, string label, IReadOnlyList<string> icon, double font, Action open)
    {
        var side = font * RailButtonLines / Scale;
        var geometry = new GeometryGroup();
        foreach (var part in icon)
            geometry.Children.Add(Geometry.Parse(part));
        geometry.Freeze();
        var path = new Path
        {
            Data = geometry,
            Stretch = Stretch.Uniform,
            Width = side * 0.5,
            Height = side * 0.5,
            StrokeThickness = Math.Max(1, side * 0.035),
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            IsHitTestVisible = false,
        };
        var circle = new Border
        {
            Width = side,
            Height = side,
            CornerRadius = new CornerRadius(side / 2),
            Child = path,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var text = Text(label, font * RailLabelScale);
        text.HorizontalAlignment = HorizontalAlignment.Center;
        text.Margin = new Thickness(0, font * 0.3 / Scale, 0, 0);
        var button = new StackPanel { Margin = new Thickness(0, 0, 0, font * 1.3 / Scale), Background = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = label[..1] + label[1..].ToLowerInvariant() };
        button.Children.Add(circle);
        button.Children.Add(text);
        button.MouseEnter += (_, _) => PaintRail();
        button.MouseLeave += (_, _) => PaintRail();
        button.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            open();
        };
        _railButtons[id] = (circle, path, text);
        return button;
    }

    private void PaintRail()
    {
        var settings = _opened;
        var ring = Math.Max(1, PanelLook.SelectedRingPx * Look);
        var shown = _shownPage?.Id ?? DossierButton;
        foreach (var (id, (circle, icon, label)) in _railButtons)
        {
            var open = id == shown;
            var hover = circle.Parent is UIElement { IsMouseOver: true };
            circle.Background = open ? GlassParts.AccentAt(settings.UiAccentColor, PanelLook.SelectedFillOpacity) : hover ? GlassParts.BoxHoverBrush : GlassParts.PillBrush;
            circle.BorderBrush = open ? AccentBrush : GlassParts.SecondaryBrush;
            circle.BorderThickness = new Thickness(open ? 2 * ring : ring);
            icon.Stroke = open ? AccentBrush : GlassParts.TextBrush;
            label.Foreground = open ? AccentBrush : GlassParts.SecondaryBrush;
        }
    }
}
