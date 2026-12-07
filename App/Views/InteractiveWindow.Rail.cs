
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
    private enum IoPage
    {
        Dossier,
        Settings,
        Sound,
    }

    private const double RailButtonLines = 2.6;

    private const double RailLabelScale = 0.65;

    private static readonly string[] DossierIcon = { "M 16 7.5 A 4 4 0 1 1 8 7.5 A 4 4 0 1 1 16 7.5 Z", "M 4.5 21 V 18.5 C 4.5 14.5 7.8 11.5 12 11.5 C 16.2 11.5 19.5 14.5 19.5 18.5 V 21" };
    private static readonly string[] SettingsIcon =
    {
        "M 10.3 2.5 H 13.7 L 14.2 5.1 A 7.5 7.5 0 0 1 16.1 6.2 L 18.6 5.3 L 20.3 8.2 L 18.3 9.9 A 7.5 7.5 0 0 1 18.3 12.1 L 20.3 13.8 L 18.6 16.7 L 16.1 15.8 A 7.5 7.5 0 0 1 14.2 16.9 " +
        "L 13.7 19.5 H 10.3 L 9.8 16.9 A 7.5 7.5 0 0 1 7.9 15.8 L 5.4 16.7 L 3.7 13.8 L 5.7 12.1 A 7.5 7.5 0 0 1 5.7 9.9 L 3.7 8.2 L 5.4 5.3 L 7.9 6.2 A 7.5 7.5 0 0 1 9.8 5.1 Z",
        "M 15 11 A 3 3 0 1 1 9 11 A 3 3 0 1 1 15 11 Z",
    };
    private static readonly string[] SoundIcon = { "M 3.5 9.5 H 7 L 12 5 V 19 L 7 14.5 H 3.5 Z", "M 15.5 9 A 4 4 0 0 1 15.5 15", "M 18 6.5 A 7.5 7.5 0 0 1 18 17.5" };

    private readonly HostCanvas _railHost = NewHost();
    private readonly Dictionary<IoPage, (Border Circle, Path Icon, TextBlock Label)> _railButtons = new();
    private Rect _railArea;
    private IoPage _page = IoPage.Dossier;
    private FrameworkElement? _railFrame;
    private FrameworkElement? _pageFrame;

    private IoPlacement IoPx() => DossierText.Io(_opened, _bounds.Width, _bounds.Height);

    private double RailHostLeft(double windowLeft) => windowLeft - _railArea.X;

    private double RailHostTop(double windowTop) => windowTop - _railArea.Y;

    private void BuildRail()
    {
        var io = IoPx();
        var font = FontPx;
        var buttons = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        buttons.Children.Add(RailButton(IoPage.Dossier, "DOSSIER", DossierIcon, font));
        buttons.Children.Add(RailButton(IoPage.Settings, "SETTINGS", SettingsIcon, font));
        buttons.Children.Add(RailButton(IoPage.Sound, "SOUND", SoundIcon, font));
        var frame = GlassParts.Framed(buttons, Look, AccentColour);
        frame.Width = io.RailWidth / Scale;
        frame.Height = Math.Max(0, io.Bottom - io.Top) / Scale;
        Canvas.SetLeft(frame, RailHostLeft(io.RailLeft / Scale));
        Canvas.SetTop(frame, RailHostTop(io.Top / Scale));
        _railHost.Children.Add(frame);
        _railFrame = frame;
        PaintRail();
    }

    private UIElement RailButton(IoPage page, string label, string[] icon, double font)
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
            ShowPage(page);
        };
        _railButtons[page] = (circle, path, text);
        return button;
    }

    private void PaintRail()
    {
        var settings = _opened;
        var ring = Math.Max(1, PanelLook.SelectedRingPx * Look);
        foreach (var (page, (circle, icon, label)) in _railButtons)
        {
            var open = page == _page;
            var hover = circle.Parent is UIElement { IsMouseOver: true };
            circle.Background = open ? GlassParts.AccentAt(settings.UiAccentColor, PanelLook.SelectedFillOpacity) : hover ? GlassParts.BoxHoverBrush : GlassParts.PillBrush;
            circle.BorderBrush = open ? AccentBrush : GlassParts.SecondaryBrush;
            circle.BorderThickness = new Thickness(open ? 2 * ring : ring);
            icon.Stroke = open ? AccentBrush : GlassParts.TextBrush;
            label.Foreground = open ? AccentBrush : GlassParts.SecondaryBrush;
        }
    }

    public void ShowSettingsPage() => ShowPage(IoPage.Settings);

    private void ShowPage(IoPage page)
    {
        if (page == _page && (page == IoPage.Dossier || _pageFrame is not null))
            return;
        if (_page == IoPage.Dossier)
            FlushNotes();
        _page = page;
        if (_pageFrame is not null)
        {
            _dossierHost.Children.Remove(_pageFrame);
            _pageFrame = null;
        }
        if (_dossier is not null)
            _dossier.Visibility = page == IoPage.Dossier ? Visibility.Visible : Visibility.Collapsed;
        if (_searchPopup is not null)
            _searchPopup.IsOpen = false;
        if (page != IoPage.Dossier)
        {
            _pageFrame = MakePage(page);
            _dossierHost.Children.Add(_pageFrame);
            FadeRise(_pageFrame, 0, PanelMotion.DossierMs, 0);
        }
        PaintRail();
    }

    private FrameworkElement MakePage(IoPage page) => page == IoPage.Settings ? MakeSettingsPage() : MakeSoundPage();
}
