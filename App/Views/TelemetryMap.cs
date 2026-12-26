using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Iris.Core.Config;
using Iris.Core.Overlay;
using Iris.Core.Telemetry;

namespace Iris.App.Views;

internal sealed class TelemetryMap : FrameworkElement
{
    private static readonly Brush Sky = MakeSky();
    private static readonly Brush GroupBrush = Frozen(Color.FromArgb(140, 0, 0, 0));

    private readonly double _width;
    private readonly double _height;
    private readonly AccentColor _accent;
    private readonly double _textHeight;
    private readonly PixelRect _infoPanel;
    private readonly List<(PixelRect Place, TelemetryBlock Block)> _groups = new();

    public TelemetryMap(TelemetryView view, AppSettings settings, AccentColor accent, TelemetrySnapshot? frame, double windowWidth, double windowHeight)
    {
        _width = Math.Max(1, windowWidth);
        _height = Math.Max(1, windowHeight);
        _accent = accent;
        _infoPanel = settings.InfoPanelDisabled || settings.NameTrackingDisabled ? default : LayoutEdit.Area(EditKind.InfoPanel, settings, _width, _height);
        var painter = new TelemetryPainter(TelemetryLayout.Scale(_height, view.TextSizePercent));
        _textHeight = Math.Max(1, painter.Height(TelemetryText.Value));
        foreach (var group in view.Groups)
        {
            var block = painter.Compute(view, group, value => TelemetryValues.ReadOrExample(value, frame));
            if (block.Rows.Count > 0)
                _groups.Add((TelemetryArrange.Place(group, block.Width, block.Height, _width, _height), block));
        }
        IsHitTestVisible = false;
        ClipToBounds = true;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : 0;
        return new Size(width, width * _height / _width);
    }

    protected override Size ArrangeOverride(Size finalSize) => new(finalSize.Width, finalSize.Width * _height / _width);

    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        if (width <= 0)
            return;
        var k = width / _width;
        var height = width * _height / _width;
        var unit = width / 700;
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, width, height), 8 * unit, 8 * unit));
        dc.DrawRectangle(Sky, null, new Rect(0, 0, width, height));

        if (!_infoPanel.IsEmpty)
        {
            var panel = Scaled(_infoPanel, k);
            var pen = new Pen(GlassParts.SecondaryBrush, Math.Max(1, unit)) { DashStyle = new DashStyle(new double[] { 4, 3 }, 0) };
            dc.DrawRoundedRectangle(null, pen, panel, 5 * unit, 5 * unit);
            var label = new FormattedText("Info Panel", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, OverlayFonts.Regular, Math.Max(1, 13 * unit), GlassParts.OrgTextBrush, 1.0);
            if (label.Width < panel.Width)
                dc.DrawText(label, new Point(panel.X + (panel.Width - label.Width) / 2, panel.Y + (panel.Height - label.Height) / 2));
        }

        var soft = new Pen(GlassParts.AccentAt(_accent, 0.45), Math.Max(1, unit));
        var line = PanelFrame.AccentBrush(_accent);
        foreach (var (place, block) in _groups)
        {
            dc.DrawRoundedRectangle(GroupBrush, soft, Scaled(place, k), 3 * unit, 3 * unit);
            foreach (var row in block.Rows)
            {
                var texts = Math.Clamp((int)Math.Round(row.Rect.Height / _textHeight), 1, 3);
                for (var i = 0; i < texts; i++)
                {
                    var thick = Math.Max(1.5, 3 * unit);
                    var y = (place.Y + row.Rect.Y + row.Rect.Height * (i + 0.5) / texts) * k - thick / 2;
                    dc.DrawRectangle(line, null, new Rect((place.X + row.Rect.X) * k, y, Math.Max(2, row.Rect.Width * k * (1 - 0.2 * i)), thick));
                }
            }
        }
        dc.Pop();
    }

    private static Rect Scaled(PixelRect r, double k) => new(r.X * k, r.Y * k, r.Width * k, r.Height * k);

    private static Brush MakeSky()
    {
        var sky = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        foreach (var (r, g, b, at) in new[] { (0x0A, 0x0F, 0x15, 0.0), (0x1A, 0x27, 0x31, 0.55), (0x4D, 0x5F, 0x69, 0.66), (0x3F, 0x4A, 0x47, 1.0) })
            sky.GradientStops.Add(new GradientStop(Color.FromRgb((byte)r, (byte)g, (byte)b), at));
        sky.Freeze();
        return sky;
    }

    private static Brush Frozen(Color colour)
    {
        var brush = new SolidColorBrush(colour);
        brush.Freeze();
        return brush;
    }
}
