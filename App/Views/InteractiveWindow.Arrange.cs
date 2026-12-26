
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Iris.Core.Config;
using Iris.Core.Overlay;
using Iris.Core.Telemetry;

namespace Iris.App.Views;

public sealed partial class InteractiveWindow
{
    private const byte ArrangeDimAlpha = 97;

    private const double RingGapPx = 7;
    private const double TabGapPx = 12;
    private const double TabHeightPx = 34;
    private const double TabGripPx = 44;

    private const double DragStartPx = 4;

    private bool _arranging;
    private TelemetryView _arranged = TelemetryView.Defaults;
    private TelemetrySnapshot? _arrangeFrame;
    private int _arrangeSelected = -1;
    private ArrangeDrag? _arrangeDrag;
    private readonly List<ArrangedGroup> _arrangedGroups = new();
    private readonly Dictionary<int, ArrangedTab> _arrangeTabs = new();
    private double? _arrangeToolbarTop;

    private sealed record ArrangedGroup(int Index, TelemetryBlock Block, PixelRect Place);

    private readonly record struct ArrangedTab(double X, double Y, double WideWidth, bool Before);

    private sealed record ArrangeDrag(int Group, TelemetryValue? Value, Point From, Vector Grab)
    {
        public Point At { get; init; } = From;

        public bool Moved { get; init; }

        public TelemetryDrop? Over { get; init; }

        public TelemetrySnap Snap { get; init; }
    }

    private void StartArranging()
    {
        if (IsEditing)
            return;
        _arranging = true;
        _arranged = _host.TelemetryView;
        _arrangeFrame = _host.Telemetry;
        _arrangeDrag = null;
        _arrangeToolbarTop = null;
        _arrangeSelected = _arranged.Groups.ToList().FindIndex(g => _arranged.ShownOf(g).Count > 0);
        OpenEditorLayer();
        DrawArranging();
        _editor.Focus();
    }

    private void SaveArranging()
    {
        var groups = _arranged.Groups;
        if (_host.ChangeTelemetryView(v => v with { Groups = groups }))
        {
            CloseEditor();
            return;
        }
        if (_editorError.Length == 0)
            _editorError = "Not saved.";
        DrawArranging();
    }

    private bool ArrangeKey(KeyEventArgs e)
    {
        e.Handled = true;
        if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            CancelEditor();
            return true;
        }
        var (x, y) = ArrowOf(e.Key);
        if (x == 0 && y == 0)
        {
            e.Handled = false;
            return true;
        }
        if (_arrangeDrag is null && _arrangedGroups.Find(g => g.Index == _arrangeSelected) is { } group)
        {
            var step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
            MoveGroup(group, group.Place.X + x * step, group.Place.Y + y * step);
            DrawArranging();
        }
        return true;
    }

    private void MoveGroup(ArrangedGroup group, double x, double y, TelemetrySnap snap = default)
        => _arranged = TelemetryArrange.WithGroup(_arranged, group.Index,
            TelemetryArrange.At(_arranged.Groups[group.Index], group.Place with { X = x, Y = y }, _bounds.Width, _bounds.Height, snap.Across, snap.Down));


    private void BeginArrangeDrag(int index, TelemetryValue? value, MouseButtonEventArgs e)
    {
        e.Handled = true;
        if (_arrangedGroups.Find(g => g.Index == index) is not { } group)
            return;
        _editorError = string.Empty;
        _arrangeSelected = index;
        var at = InPixels(e.GetPosition(_editor));
        _arrangeDrag = new ArrangeDrag(index, value, at, new Vector(at.X - group.Place.X, at.Y - group.Place.Y));
        _editor.CaptureMouse();
        _editor.Focus();
        DrawArranging();
    }

    private void ArrangeMove(Point mouse)
    {
        if (_arrangeDrag is not { } drag || _arrangedGroups.Find(g => g.Index == drag.Group) is not { } group)
            return;
        var at = InPixels(mouse);
        if (!drag.Moved && (at - drag.From).Length < DragStartPx * PanelLook.Scale(_bounds.Height))
            return;
        drag = drag with { At = at, Moved = true };
        if (drag.Value is null)
        {
            var others = _arrangedGroups.Where(g => g.Index != drag.Group).Select(g => g.Place);
            var snap = TelemetryArrange.Snap(group.Place with { X = at.X - drag.Grab.X, Y = at.Y - drag.Grab.Y }, others, _bounds.Width, _bounds.Height);
            MoveGroup(group, snap.X, snap.Y, snap);
            drag = drag with { Snap = snap };
        }
        else
        {
            drag = drag with { Over = TelemetryArrange.DropAt(at.X, at.Y, _arrangedGroups.Select(g => (g.Index, g.Place, RowPlaces(g), _arranged.Groups[g.Index].Flow)), _bounds.Height) };
        }
        _arrangeDrag = drag;
        DrawArranging();
    }

    private void ArrangeDrop()
    {
        if (_arrangeDrag is not { } drag)
            return;
        _arrangeDrag = null;
        if (drag is { Moved: true, Value: { } value })
        {
            if (drag.Over is { } over)
            {
                (_arranged, _arrangeSelected) = TelemetryArrange.Join(_arranged, value, over);
            }
            else
            {
                var look = PanelLook.Scale(_bounds.Height);
                var alone = Painter().Compute(_arranged, new TelemetryGroup(TelemetrySide.Start, TelemetrySide.Start, 0, 0, TelemetryFlow.Column, [value]), ArrangeReading);
                var place = new PixelRect(drag.At.X - 60 * look, drag.At.Y - 22 * look, alone.Width, alone.Height);
                (_arranged, _arrangeSelected) = TelemetryArrange.TakeOut(_arranged, value, place, _bounds.Width, _bounds.Height);
            }
        }
        DrawArranging();
    }

    private void StopArrangeDrag()
    {
        if (_arrangeDrag is null)
            return;
        _arrangeDrag = null;
        if (_arranging)
            DrawArranging();
    }

    private Point InPixels(Point mouse) => new(mouse.X * Scale, mouse.Y * Scale);

    private static IReadOnlyList<PixelRect> RowPlaces(ArrangedGroup group) =>
        group.Block.Rows.Select(row => row.Rect with { X = group.Place.X + row.Rect.X, Y = group.Place.Y + row.Rect.Y }).ToArray();


    private TelemetryPainter Painter() => new(TelemetryLayout.Scale(_bounds.Height, _arranged.TextSizePercent));

    private TelemetryReading ArrangeReading(TelemetryValue value) => TelemetryValues.ReadOrExample(value, _arrangeFrame);

    private void DrawArranging()
    {
        var (w, h) = (_bounds.Width, _bounds.Height);
        var look = PanelLook.Scale(h);
        var painter = Painter();
        _editor.Children.Clear();
        _handleRects.Clear();
        _arrangedGroups.Clear();
        for (var i = 0; i < _arranged.Groups.Count; i++)
        {
            var block = painter.Compute(_arranged, _arranged.Groups[i], ArrangeReading);
            if (block.Rows.Count > 0)
                _arrangedGroups.Add(new ArrangedGroup(i, block, TelemetryArrange.Place(_arranged.Groups[i], block.Width, block.Height, w, h)));
        }

        _editor.Children.Add(Dim(null, ArrangeDimAlpha));
        DrawInfoPanelPlace(w, h, look);
        if (_arrangeDrag is { Value: null } moving)
            DrawGuides(moving.Snap, look);
        if (_arrangeDrag is not { Moved: true })
            PlaceTabs(look);
        foreach (var group in _arrangedGroups)
            DrawArrangedGroup(group, painter, look);
        if (_arrangeDrag is { Moved: true, Over: { } over })
            DrawDropMark(over, look);
        PlaceArrangeToolbar(w, h, look);
        if (_arrangeDrag is { Moved: true, Value: { } value } dragged)
            DrawDraggedValue(value, dragged.At, look);
    }

    private void DrawInfoPanelPlace(double w, double h, double look)
    {
        var settings = _host.Settings;
        if (settings.InfoPanelDisabled || settings.NameTrackingDisabled)
            return;
        var area = LayoutEdit.Area(EditKind.InfoPanel, settings, w, h);
        _editor.Children.Add(Outline(area, GlassParts.SecondaryBrush, Math.Max(1, 2 * look / Scale), 18 * look / Scale, new SolidColorBrush(Color.FromArgb(89, 8, 12, 16)), new DoubleCollection { 4, 3 }));
        var label = Text("INFO PANEL", 26 * look, GlassParts.OrgTextBrush);
        label.IsHitTestVisible = false;
        label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(label, (area.X + area.Width / 2) / Scale - label.DesiredSize.Width / 2);
        Canvas.SetTop(label, (area.Y + area.Height / 2) / Scale - label.DesiredSize.Height / 2);
        _editor.Children.Add(label);
    }

    private void DrawGuides(TelemetrySnap snap, double look)
    {
        void Guide(double x1, double y1, double x2, double y2) => _editor.Children.Add(new Line
        {
            X1 = x1 / Scale,
            Y1 = y1 / Scale,
            X2 = x2 / Scale,
            Y2 = y2 / Scale,
            Stroke = AccentBrush,
            StrokeThickness = Math.Max(1, 2 * look / Scale),
            IsHitTestVisible = false,
        });
        if (snap.GuideX is { } x)
            Guide(x, 0, x, _bounds.Height);
        if (snap.GuideY is { } y)
            Guide(0, y, _bounds.Width, y);
    }

    private void DrawArrangedGroup(ArrangedGroup group, TelemetryPainter painter, double look)
    {
        var place = group.Place;
        var selected = group.Index == _arrangeSelected;
        var faint = _arrangeDrag is { Moved: true } drag && drag.Group == group.Index ? drag.Value : null;
        var picture = new DrawnElement(dc => painter.Paint(dc, group.Block, _arranged, _opened.UiAccentColor, faint), 1 / Scale) { IsHitTestVisible = false };
        Place(picture, place);
        _editor.Children.Add(picture);

        var ring = new PixelRect(place.X - RingGapPx * look, place.Y - RingGapPx * look, place.Width + 2 * RingGapPx * look, place.Height + 2 * RingGapPx * look);
        _editor.Children.Add(Outline(ring, selected ? AccentBrush : GlassParts.AccentAt(_opened.UiAccentColor, 0.6), Math.Max(1, 2 * look / Scale), 14 * look / Scale, dashes: selected ? null : new DoubleCollection { 4, 3 }));

        AddGrip(ring, group.Index, null);
        for (var i = 0; i < group.Block.Rows.Count; i++)
            AddGrip(RowPlaces(group)[i], group.Index, group.Block.Rows[i].Value);

        var tab = Tab(group.Index, selected, look);
        var size = SizeOf(tab);
        var from = _arrangeTabs.GetValueOrDefault(group.Index);
        var x = place.X + from.X + (from.Before ? from.WideWidth - size.Width : 0);
        var at = ToWpf(TelemetryArrange.Within(new PixelRect(x, place.Y + from.Y, size.Width, size.Height), _bounds.Width, _bounds.Height));
        Canvas.SetLeft(tab, at.X);
        Canvas.SetTop(tab, at.Y);
        _editor.Children.Add(tab);
        _handleRects.Add(ToWpf(ring));
        _handleRects.Add(at);
    }

    private void PlaceTabs(double look)
    {
        _arrangeTabs.Clear();
        if (_arrangedGroups.Count == 0)
            return;
        var ring = RingGapPx * look;
        var wide = SizeOf(Tab(_arrangedGroups[0].Index, selected: true, look));
        var taken = _arrangedGroups.ToDictionary(g => g.Index, g => new PixelRect(g.Place.X - ring, g.Place.Y - ring, g.Place.Width + 2 * ring, g.Place.Height + 2 * ring));
        var tabs = new List<PixelRect>();
        foreach (var group in _arrangedGroups)
        {
            var tab = TelemetryArrange.TabAt(group.Place, wide.Width, wide.Height, TabGapPx * look, ring, [.. taken.Where(g => g.Key != group.Index).Select(g => g.Value), .. tabs], _bounds.Width, _bounds.Height);
            tabs.Add(tab);
            _arrangeTabs[group.Index] = new ArrangedTab(tab.X - group.Place.X, tab.Y - group.Place.Y, tab.Width, tab.Right <= group.Place.X);
        }
    }

    private Size SizeOf(FrameworkElement element)
    {
        element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return new Size(element.DesiredSize.Width * Scale, element.DesiredSize.Height * Scale);
    }

    private void AddGrip(PixelRect area, int index, TelemetryValue? value)
    {
        var grip = new Border { Background = Brushes.Transparent, Cursor = value is null ? Cursors.SizeAll : Cursors.Hand };
        Place(grip, area);
        grip.MouseLeftButtonDown += (_, e) => BeginArrangeDrag(index, value, e);
        _editor.Children.Add(grip);
    }

    private Border Tab(int index, bool selected, double look)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var dots = new GeometryGroup();
        foreach (var x in new[] { 4.5, 11.5 })
        {
            foreach (var y in new[] { 4.0, 10.0, 16.0 })
                dots.Children.Add(new EllipseGeometry(new Point(x, y), 2, 2));
        }
        dots.Freeze();
        var grip = new Border
        {
            Width = TabGripPx * look / Scale,
            Height = TabHeightPx * look / Scale,
            Background = Brushes.Transparent,
            Cursor = Cursors.SizeAll,
            ToolTip = "Drag to move the group",
            Child = new Path
            {
                Data = dots,
                Fill = AccentBrush,
                Stretch = Stretch.Uniform,
                Height = 16 * look / Scale,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        grip.MouseLeftButtonDown += (_, e) => BeginArrangeDrag(index, null, e);
        row.Children.Add(grip);
        if (selected)
        {
            row.Children.Add(FlowButton(index, TelemetryFlow.Column, look));
            row.Children.Add(FlowButton(index, TelemetryFlow.Line, look));
        }
        return new Border
        {
            Child = row,
            Padding = new Thickness(0, 0, selected ? 4 * look / Scale : 0, 0),
            CornerRadius = new CornerRadius(TabHeightPx / 2 * look / Scale),
            Background = new SolidColorBrush(Color.FromArgb(230, 8, 10, 12)),
            BorderBrush = GlassParts.AccentAt(_opened.UiAccentColor, 0.45),
            BorderThickness = new Thickness(Math.Max(1, look / Scale)),
        };
    }

    private Border FlowButton(int index, TelemetryFlow flow, double look)
    {
        var picked = _arranged.Groups[index].Flow == flow;
        var button = new Border
        {
            Child = Text(flow.ToString().ToUpperInvariant(), 15 * look, picked ? AccentBrush : GlassParts.OrgTextBrush),
            Padding = new Thickness(12 * look / Scale, 3 * look / Scale, 12 * look / Scale, 3 * look / Scale),
            Margin = new Thickness(0, 0, 2 * look / Scale, 0),
            CornerRadius = new CornerRadius(14 * look / Scale),
            Background = picked ? GlassParts.AccentAt(_opened.UiAccentColor, PanelLook.SelectedFillOpacity) : Brushes.Transparent,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
            ToolTip = flow == TelemetryFlow.Column ? "Its values under each other" : "Its values side by side",
        };
        button.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            _arranged = TelemetryArrange.WithGroup(_arranged, index, _arranged.Groups[index] with { Flow = flow });
            DrawArranging();
        };
        return button;
    }

    private void DrawDropMark(TelemetryDrop over, double look)
    {
        if (_arrangedGroups.Find(g => g.Index == over.Group) is not { } group)
            return;
        var rows = RowPlaces(group);
        var last = over.Index >= rows.Count;
        var row = last ? rows[^1] : rows[over.Index];
        var thick = 4 * look;
        var mark = _arranged.Groups[over.Group].Flow == TelemetryFlow.Line
            ? new PixelRect((last ? row.Right + 15 * look : row.X - 15 * look) - thick / 2, row.Y - 3 * look, thick, row.Height + 6 * look)
            : new PixelRect(row.X, (last ? row.Bottom + 3 * look : row.Y - 2.5 * look) - thick / 2, row.Width, thick);
        _editor.Children.Add(Outline(mark, Brushes.Transparent, 0, thick / 2 / Scale, AccentBrush));
    }

    private void DrawDraggedValue(TelemetryValue value, Point at, double look)
    {
        var reading = ArrangeReading(value);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        void Add(string text, TelemetryText style, Brush brush)
        {
            var block = Text(text, TelemetryLayout.FontPx(style) * look, brush, regular: style == TelemetryText.Unit);
            block.VerticalAlignment = VerticalAlignment.Center;
            block.Margin = new Thickness(row.Children.Count == 0 ? 0 : 12 * look / Scale, 0, 0, 0);
            row.Children.Add(block);
        }
        Add(TelemetryValues.Of(value).ScreenName, TelemetryText.Name, GlassParts.OrgTextBrush);
        Add(reading.Text, TelemetryText.Value, GlassParts.TextBrush);
        if (reading.Unit.Length > 0)
            Add(reading.Unit, TelemetryText.Unit, GlassParts.OrgTextBrush);
        var card = new Border
        {
            Child = row,
            Padding = new Thickness(16 * look / Scale, 9 * look / Scale, 16 * look / Scale, 9 * look / Scale),
            CornerRadius = new CornerRadius(10 * look / Scale),
            BorderBrush = AccentBrush,
            BorderThickness = new Thickness(Math.Max(1, 2 * look / Scale)),
            Background = new SolidColorBrush(Color.FromArgb(235, 8, 12, 16)),
            IsHitTestVisible = false,
        };
        card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(card, Math.Max(0, Math.Min((at.X + 14 * look) / Scale, _bounds.Width / Scale - card.DesiredSize.Width)));
        Canvas.SetTop(card, Math.Max(0, (at.Y - 20 * look) / Scale));
        _editor.Children.Add(card);
    }

    private void PlaceArrangeToolbar(double w, double h, double look)
    {
        var text = _arrangedGroups.Count == 0 ? "No value is shown yet. Turn some on, on the Telemetry page." : "Drag a group by its dots. Drag a value to another group, or out on its own.";
        if (_arrangedGroups.Any(g => g.Block.Rows.Any(row => TelemetryValues.Read(row.Value, _arrangeFrame) == TelemetryReading.None)))
            text += " Values the game is not sending show an example.";
        var toolbar = Toolbar("ARRANGE TELEMETRY", text, () =>
        {
            _arranged = TelemetryArrange.Reset(_arranged);
            _arrangeSelected = _arranged.Groups.ToList().FindIndex(g => _arranged.ShownOf(g).Count > 0);
            DrawArranging();
        }, SaveArranging);
        PlaceToolbar(toolbar, default, w, h, look);
        if (_arrangeDrag is not null && _arrangeToolbarTop is { } top)
            Canvas.SetTop(toolbar, top);
        else
            _arrangeToolbarTop = Canvas.GetTop(toolbar);
    }

    private void Place(FrameworkElement element, PixelRect area)
    {
        var box = ToWpf(area);
        element.Width = box.Width;
        element.Height = box.Height;
        Canvas.SetLeft(element, box.X);
        Canvas.SetTop(element, box.Y);
    }

    private sealed class DrawnElement(Action<DrawingContext> draw, double scale) : FrameworkElement
    {
        protected override void OnRender(DrawingContext dc)
        {
            dc.PushTransform(new ScaleTransform(scale, scale));
            draw(dc);
            dc.Pop();
        }
    }
}
