
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Iris.App.Services;
using Iris.Core.Config;
using Iris.Core.Overlay;

namespace Iris.App.Views;

public sealed partial class InteractiveWindow
{
    private const double HandlePx = 22;

    private const double ToolbarMarginPx = 40;

    private const double ToolbarTextShare = 0.55;

    private const byte EditorDimAlpha = 140;

    private const byte EditorLayoutDimAlpha = 190;

    private static readonly (double X, double Y, string Name, OverlayColor Colour)[] SampleBrackets =
    [
        (0.31, 0.20, "Player1", OverlayColor.Green),
        (0.60, 0.39, "Player2", OverlayColor.Red),
        (0.44, 0.58, "Player3", OverlayColor.Blue),
        (0.77, 0.11, "Player4", OverlayColor.Grey),
    ];

    private readonly Canvas _editor = new() { Background = Brushes.Transparent, Focusable = true };
    private EditKind? _editKind;
    private AppSettings _edit = AppSettings.Defaults;
    private EditHandle _dragHandle = EditHandle.None;
    private EditHandle _nudgeHandle = EditHandle.None;
    private Point _dragFrom;
    private AppSettings _dragStart = AppSettings.Defaults;
    private readonly List<(UIElement Element, Visibility Was)> _hidden = new();
    private readonly List<Rect> _handleRects = new();
    private string _editorError = string.Empty;
    private Brush? _stageBackground;

    public bool IsEditing => _editKind is not null || _arranging;

    private void StartEditor(EditKind kind)
    {
        if (IsEditing)
            return;
        _editKind = kind;
        _edit = LayoutEdit.Begin(kind, _host.Settings);
        _nudgeHandle = LayoutEdit.DefaultHandle(kind);
        OpenEditorLayer();
        DrawEditor();
        _editor.Focus();
    }

    private void OpenEditorLayer()
    {
        FlushNotes();
        _editorError = string.Empty;
        _hidden.Clear();
        foreach (UIElement child in _stage.Children)
        {
            _hidden.Add((child, child.Visibility));
            child.Visibility = Visibility.Collapsed;
        }
        _stageBackground = _stage.Background;
        _stage.Background = Brushes.Transparent;
        if (_searchPopup is not null)
            _searchPopup.IsOpen = false;
        _editor.Width = _bounds.Width / Scale;
        _editor.Height = _bounds.Height / Scale;
        if (_editor.Parent is null)
        {
            _editor.MouseMove += OnEditorMouseMove;
            _editor.MouseLeftButtonUp += (_, _) => EndDrag();
            _editor.LostMouseCapture += (_, _) =>
            {
                _dragHandle = EditHandle.None;
                StopArrangeDrag();
            };
            _stage.Children.Add(_editor);
        }
        _editor.Visibility = Visibility.Visible;
    }

    public void CancelEditor() => CloseEditor();

    private void SaveEditor()
    {
        if (_editKind is not { } kind)
            return;
        var edited = _edit;
        if (!_host.ChangeSettings(s => LayoutEdit.Apply(kind, s, edited)))
        {
            if (_editorError.Length == 0)
                _editorError = "Not saved.";
            DrawEditor();
            return;
        }
        if (kind == EditKind.InteractiveOverlay)
        {
            _host.ReopenOnSettings();
            return;
        }
        CloseEditor();
    }

    private void CloseEditor()
    {
        if (!IsEditing)
            return;
        _editKind = null;
        _arranging = false;
        _arrangeDrag = null;
        _dragHandle = EditHandle.None;
        if (_editor.IsMouseCaptured)
            _editor.ReleaseMouseCapture();
        _editor.Children.Clear();
        _editor.Visibility = Visibility.Collapsed;
        foreach (var (element, was) in _hidden)
            element.Visibility = was;
        _hidden.Clear();
        if (_stageBackground is not null)
            _stage.Background = _stageBackground;
        _shownPage?.Rebuild();
    }

    private void ShowEditorError(string text)
    {
        _editorError = text;
        if (_arranging)
            DrawArranging();
        else
            DrawEditor();
    }

    private bool EditorKey(KeyEventArgs e)
    {
        if (_arranging)
            return ArrangeKey(e);
        if (_editKind is not { } kind)
            return false;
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
        _edit = LayoutEdit.Nudge(kind, _nudgeHandle, _edit, x, y, _bounds.Width, _bounds.Height);
        DrawEditor();
        return true;
    }

    private static (int X, int Y) ArrowOf(Key key) => key switch
    {
        Key.Left => (-1, 0),
        Key.Right => (1, 0),
        Key.Up => (0, -1),
        Key.Down => (0, 1),
        _ => (0, 0),
    };

    private void StartDrag(EditHandle handle, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _editorError = string.Empty;
        _dragHandle = handle;
        _nudgeHandle = handle;
        _dragFrom = e.GetPosition(_editor);
        _dragStart = _edit;
        _editor.CaptureMouse();
        _editor.Focus();
    }

    private void OnEditorMouseMove(object sender, MouseEventArgs e)
    {
        if (_arranging)
        {
            ArrangeMove(e.GetPosition(_editor));
            return;
        }
        if (_editKind is not { } kind || _dragHandle == EditHandle.None)
            return;
        var at = e.GetPosition(_editor);
        var next = LayoutEdit.Drag(kind, _dragHandle, _dragStart, (at.X - _dragFrom.X) * Scale, (at.Y - _dragFrom.Y) * Scale, _bounds.Width, _bounds.Height);
        if (next == _edit)
            return;
        _edit = next;
        DrawEditor();
    }

    private void EndDrag()
    {
        if (_arranging)
            ArrangeDrop();
        _dragHandle = EditHandle.None;
        if (_editor.IsMouseCaptured)
            _editor.ReleaseMouseCapture();
    }


    private void DrawEditor()
    {
        if (_editKind is not { } kind)
            return;
        _editor.Children.Clear();
        _handleRects.Clear();
        var w = _bounds.Width;
        var h = _bounds.Height;
        var area = LayoutEdit.Area(kind, _edit, w, h);
        var look = PanelLook.Scale(h);

        if (kind == EditKind.InteractiveOverlay)
        {
            _editor.Children.Add(Dim(null, EditorLayoutDimAlpha));
            DrawLayout(_edit, w, h);
        }
        else
        {
            _editor.Children.Add(Dim(area, EditorDimAlpha));
            _editor.Children.Add(Outline(area, AccentBrush, Math.Max(1, 2 * look / Scale), radius: 0));
            switch (kind)
            {
                case EditKind.NameBoundary:
                    DrawCentreLine(area, look);
                    DrawSampleBrackets(area, h);
                    break;
                case EditKind.MiningBoundary:
                    DrawCentreLine(area, look);
                    DrawSampleSignal(area, h);
                    break;
                default:
                    DrawInfoPanelSample(area, w, look);
                    break;
            }
            if (kind != EditKind.InfoPanel)
                _editor.Children.Add(EditorTag(LayoutEdit.Title(kind), area.X + 14 * look, area.Y + 14 * look, center: false));
        }

        foreach (var handle in LayoutEdit.Handles(kind))
        {
            if (handle != EditHandle.Move)
                _editor.Children.Add(HandleFor(kind, handle, area, w, h, look));
        }
        PlaceToolbar(Toolbar(kind), area, w, h, look);
    }

    private Path Dim(PixelRect? hole, byte alpha)
    {
        var window = new RectangleGeometry(new Rect(0, 0, _bounds.Width / Scale, _bounds.Height / Scale));
        Geometry shape = window;
        if (hole is { } r)
            shape = new CombinedGeometry(GeometryCombineMode.Exclude, window, new RectangleGeometry(ToWpf(r)));
        return new Path { Data = shape, Fill = new SolidColorBrush(Color.FromArgb(alpha, 0, 0, 0)), IsHitTestVisible = false };
    }

    private Rect ToWpf(PixelRect r) => new(r.X / Scale, r.Y / Scale, Math.Max(0, r.Width / Scale), Math.Max(0, r.Height / Scale));

    private Rectangle Outline(PixelRect r, Brush stroke, double thickness, double radius, Brush? fill = null, DoubleCollection? dashes = null)
    {
        var box = ToWpf(r);
        var shape = new Rectangle
        {
            Width = box.Width,
            Height = box.Height,
            Stroke = stroke,
            StrokeThickness = thickness,
            StrokeDashArray = dashes,
            Fill = fill,
            RadiusX = radius,
            RadiusY = radius,
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(shape, box.X);
        Canvas.SetTop(shape, box.Y);
        return shape;
    }

    private void DrawCentreLine(PixelRect area, double look)
    {
        var x = (area.X + area.Width / 2) / Scale;
        _editor.Children.Add(new Line
        {
            X1 = x,
            X2 = x,
            Y1 = area.Y / Scale,
            Y2 = area.Bottom / Scale,
            Stroke = GlassParts.AccentAt(_opened.UiAccentColor, 0.45),
            StrokeThickness = Math.Max(1, 2 * look / Scale),
            StrokeDashArray = new DoubleCollection { 4, 4 },
            IsHitTestVisible = false,
        });
    }

    private void DrawSampleBrackets(PixelRect area, double h)
    {
        var k = h / 1440.0;
        foreach (var (x, y, name, colour) in SampleBrackets)
        {
            var (r, g, b) = OverlayPalette.Rgb(colour);
            var stroke = new SolidColorBrush(Color.FromRgb(r, g, b));
            var box = new Rect((area.X + area.Width * x) / Scale, (area.Y + area.Height * y) / Scale, 135 * k / Scale, 36 * k / Scale);
            var arm = 12 * k / Scale;
            var off = 8 * k / Scale;
            var figure = new PathGeometry();
            foreach (var (cx, cy, sx, sy) in new[] { (box.Left - off, box.Top - off, 1, 1), (box.Right + off, box.Top - off, -1, 1), (box.Left - off, box.Bottom + off, 1, -1), (box.Right + off, box.Bottom + off, -1, -1) })
            {
                var corner = new PathFigure { StartPoint = new Point(cx + sx * arm, cy), IsClosed = false };
                corner.Segments.Add(new LineSegment(new Point(cx, cy), true));
                corner.Segments.Add(new LineSegment(new Point(cx, cy + sy * arm), true));
                figure.Figures.Add(corner);
            }
            _editor.Children.Add(new Path { Data = figure, Stroke = stroke, StrokeThickness = Math.Max(1, 3 * k / Scale), Opacity = 0.85, IsHitTestVisible = false });
            var label = Text(name, 22 * k);
            label.IsHitTestVisible = false;
            Canvas.SetLeft(label, box.Left + 8 * k / Scale);
            Canvas.SetTop(label, box.Top + 4 * k / Scale);
            _editor.Children.Add(label);
        }
    }

    private void DrawSampleSignal(PixelRect area, double h)
    {
        var k = h / 1440.0;
        var colour = new SolidColorBrush(Color.FromArgb(220, 160, 230, 255));
        var box = new Border
        {
            Width = 150 * k / Scale,
            Height = 58 * k / Scale,
            BorderBrush = colour,
            BorderThickness = new Thickness(Math.Max(1, 2 * k / Scale)),
            CornerRadius = new CornerRadius(4 * k / Scale),
            Child = new TextBlock { Text = "4 870", FontSize = Math.Max(1, 30 * k / Scale), Foreground = colour, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(box, (area.X + area.Width / 2) / Scale - box.Width / 2);
        Canvas.SetTop(box, (area.Y + area.Height / 2) / Scale - box.Height / 2);
        _editor.Children.Add(box);
    }

    private void DrawInfoPanelSample(PixelRect area, double w, double look)
    {
        var limit = w * AppSettings.InfoPanelLeftPercentMin / 100.0 / Scale;
        _editor.Children.Add(new Line
        {
            X1 = limit,
            X2 = limit,
            Y1 = 0,
            Y2 = _bounds.Height / Scale,
            Stroke = new SolidColorBrush(Color.FromArgb(180, 255, 176, 64)),
            StrokeThickness = Math.Max(1, 2 * look / Scale),
            StrokeDashArray = new DoubleCollection { 4, 4 },
            IsHitTestVisible = false,
        });
        var tag = EditorTag("LIMIT: RIGHT 25 % OF THE SCREEN", 0, 40 * look, center: false);
        tag.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(tag, limit - tag.DesiredSize.Width - 16 * look / Scale);
        _editor.Children.Add(tag);

        var font = FontPx;
        var rows = new StackPanel { ClipToBounds = true };
        var title = Text("IRIS", font * DossierTitleScale * 0.75);
        title.VerticalAlignment = VerticalAlignment.Center;
        var header = GlassParts.Pill(title, null, font * PanelLayout.HeaderLines / Scale, Look, AccentColour);
        header.Margin = new Thickness(0, 0, 0, font * 0.8 / Scale);
        rows.Children.Add(header);
        var colours = new[] { OverlayColor.Green, OverlayColor.Red, OverlayColor.Blue, OverlayColor.Grey };
        for (var i = 0; i < colours.Length; i++)
        {
            var lines = new StackPanel();
            lines.Children.Add(Text($"Player{i + 1}", font));
            lines.Children.Add(Text($"Org name {i + 1}", font, GlassParts.OrgTextBrush, regular: true));
            var radius = font * 0.5 / Scale;
            rows.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(radius),
                Background = GlassParts.EdgeFill(colours[i], radius, GlassParts.BoxBrush),
                Padding = new Thickness(font * 0.8 / Scale, font * 0.3 / Scale, font * 0.5 / Scale, font * 0.3 / Scale),
                Margin = new Thickness(0, 0, 0, font * 0.4 / Scale),
                Child = lines,
            });
        }
        var box = ToWpf(area);
        var framed = GlassParts.Framed(rows, Look, AccentColour);
        framed.Width = box.Width;
        framed.Height = box.Height;
        framed.ClipToBounds = true;
        framed.IsHitTestVisible = false;
        Canvas.SetLeft(framed, box.X);
        Canvas.SetTop(framed, box.Y);
        _editor.Children.Add(framed);
        _editor.Children.Add(Outline(area, AccentBrush, Math.Max(1, 2 * look / Scale), radius: 0));

        var middle = ToWpf(LayoutEdit.MoveRegion(area));
        var region = new Border
        {
            Width = middle.Width,
            Height = middle.Height,
            CornerRadius = new CornerRadius(12 * look / Scale),
            BorderBrush = GlassParts.AccentAt(_opened.UiAccentColor, 0.45),
            BorderThickness = new Thickness(Math.Max(1, 2 * look / Scale)),
            Background = GlassParts.AccentAt(_opened.UiAccentColor, 0.10),
            Cursor = Cursors.SizeAll,
            ToolTip = "Drag to move the Info Panel",
        };
        var side = 64 * look / Scale;
        var mark = new Border
        {
            Width = side,
            Height = side,
            CornerRadius = new CornerRadius(side / 2),
            BorderBrush = AccentBrush,
            BorderThickness = new Thickness(Math.Max(1, 2 * look / Scale)),
            Background = new SolidColorBrush(Color.FromArgb(217, 11, 14, 16)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new Path
            {
                Data = Geometry.Parse("M12 2 V22 M2 12 H22 M12 2 L9 5 M12 2 L15 5 M12 22 L9 19 M12 22 L15 19 M2 12 L5 9 M2 12 L5 15 M22 12 L19 9 M22 12 L19 15"),
                Stroke = AccentBrush,
                StrokeThickness = 2,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                Width = side * 0.53,
                Height = side * 0.53,
                Stretch = Stretch.Uniform,
            },
        };
        region.Child = mark;
        region.MouseLeftButtonDown += (_, e) => StartDrag(EditHandle.Move, e);
        Canvas.SetLeft(region, middle.X);
        Canvas.SetTop(region, middle.Y);
        _editor.Children.Add(region);
    }

    private void DrawLayout(AppSettings s, double w, double h)
    {
        var look = PanelLook.Scale(h);
        var io = DossierText.Io(s, w, h);
        var fill = GlassParts.AccentAt(_opened.UiAccentColor, 0.10);
        var soft = GlassParts.AccentAt(_opened.UiAccentColor, 0.45);
        var thick = Math.Max(1, 2 * look / Scale);
        var radius = 18 * look / Scale;
        var panels = new[]
        {
            (new PixelRect(io.RailLeft, io.Top, io.RailWidth, io.Bottom - io.Top), "RAIL"),
            (new PixelRect(io.Dossier.Left, io.Top, io.Dossier.Width, io.Bottom - io.Top), "DOSSIER"),
            (new PixelRect(io.ListLeft, io.Top, io.ListWidth, io.Bottom - io.Top), "IRIS LIST"),
        };
        foreach (var (rect, name) in panels)
        {
            _editor.Children.Add(Outline(rect, soft, thick, radius, fill));
            var label = Text(name, 26 * look, GlassParts.SecondaryBrush);
            label.IsHitTestVisible = false;
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(label, (rect.X + rect.Width / 2) / Scale - label.DesiredSize.Width / 2);
            Canvas.SetTop(label, (rect.Y + rect.Height / 2) / Scale - label.DesiredSize.Height / 2);
            _editor.Children.Add(label);
        }

        var groupLeft = io.RailLeft - 30 * look;
        var groupRight = io.ListLeft + io.ListWidth + 30 * look;
        foreach (var y in new[] { io.Top, io.Bottom })
        {
            _editor.Children.Add(new Line
            {
                X1 = groupLeft / Scale,
                X2 = groupRight / Scale,
                Y1 = y / Scale,
                Y2 = y / Scale,
                Stroke = AccentBrush,
                StrokeThickness = thick,
                IsHitTestVisible = false,
            });
        }

        var limit = h * AppSettings.IoTopPercentMin / 100.0 / Scale;
        _editor.Children.Add(new Line
        {
            X1 = 0,
            X2 = w / Scale,
            Y1 = limit,
            Y2 = limit,
            Stroke = new SolidColorBrush(Color.FromArgb(180, 255, 176, 64)),
            StrokeThickness = thick,
            StrokeDashArray = new DoubleCollection { 4, 4 },
            IsHitTestVisible = false,
        });
        _editor.Children.Add(EditorTag($"TOP LIMIT {AppSettings.IoTopPercentMin} %", 40 * look, Math.Max(0, limit * Scale - 52 * look), center: false));

        var gapLabelY = io.Top - 36 * look;
        foreach (var gapLeft in new[] { io.RailLeft + io.RailWidth, io.Dossier.Left + io.Dossier.Width })
            _editor.Children.Add(EditorTag($"{DossierText.GroupGapPercent:0} %", gapLeft + w * DossierText.GroupGapPercent / 200.0, Math.Max(0, gapLabelY), center: true, plain: true));
        _editor.Children.Add(EditorTag($"{s.DossierWidthPercent} %", io.Dossier.Left + io.Dossier.Width / 2, io.Top + 30 * look, center: true));
        _editor.Children.Add(EditorTag($"{s.IoListWidthPercent} %", io.ListLeft + io.ListWidth / 2, io.Top + 30 * look, center: true));
    }

    private Border EditorTag(string text, double x, double y, bool center, bool plain = false)
    {
        var look = PanelLook.Scale(_bounds.Height);
        var label = Text(text, (plain ? 16 : 17) * look, plain ? GlassParts.SecondaryBrush : null, regular: plain);
        var tag = new Border
        {
            Child = label,
            Padding = plain ? new Thickness(0) : new Thickness(14 * look / Scale, 6 * look / Scale, 14 * look / Scale, 6 * look / Scale),
            CornerRadius = new CornerRadius(14 * look / Scale),
            Background = plain ? Brushes.Transparent : new SolidColorBrush(Color.FromArgb(204, 8, 10, 12)),
            IsHitTestVisible = false,
        };
        tag.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(tag, x / Scale - (center ? tag.DesiredSize.Width / 2 : 0));
        Canvas.SetTop(tag, y / Scale);
        return tag;
    }

    private Border HandleFor(EditKind kind, EditHandle handle, PixelRect area, double w, double h, double look)
    {
        double x, y, width = HandlePx * look, height = HandlePx * look;
        Cursor cursor;
        if (kind == EditKind.InteractiveOverlay)
        {
            var io = DossierText.Io(_edit, w, h);
            var centre = io.Dossier.Left + io.Dossier.Width / 2;
            var middle = (io.Top + io.Bottom) / 2;
            (x, y, width, height, cursor) = handle switch
            {
                EditHandle.Top => (centre, io.Top, 160 * look, HandlePx * look, Cursors.SizeNS),
                EditHandle.Bottom => (centre, io.Bottom, 160 * look, HandlePx * look, Cursors.SizeNS),
                EditHandle.DossierWidth => (io.Dossier.Left + io.Dossier.Width, middle, HandlePx * look, 120 * look, Cursors.SizeWE),
                _ => (io.ListLeft + io.ListWidth, middle, HandlePx * look, 120 * look, Cursors.SizeWE),
            };
        }
        else
        {
            x = handle switch
            {
                EditHandle.Left or EditHandle.TopLeft or EditHandle.BottomLeft => area.X,
                EditHandle.Right or EditHandle.TopRight or EditHandle.BottomRight => area.Right,
                _ => area.X + area.Width / 2,
            };
            y = handle switch
            {
                EditHandle.Top or EditHandle.TopLeft or EditHandle.TopRight => area.Y,
                EditHandle.Bottom or EditHandle.BottomLeft or EditHandle.BottomRight => area.Y + area.Height,
                _ => area.Y + area.Height / 2,
            };
            cursor = handle switch
            {
                EditHandle.Left or EditHandle.Right => Cursors.SizeWE,
                EditHandle.Top or EditHandle.Bottom => Cursors.SizeNS,
                EditHandle.TopLeft or EditHandle.BottomRight => Cursors.SizeNWSE,
                _ => Cursors.SizeNESW,
            };
        }
        var mark = new Border
        {
            Width = width / Scale,
            Height = height / Scale,
            CornerRadius = new CornerRadius((kind == EditKind.InteractiveOverlay ? 6 : 4) * look / Scale),
            BorderBrush = AccentBrush,
            BorderThickness = new Thickness(Math.Max(1, 2 * look / Scale)),
            Background = new SolidColorBrush(Color.FromRgb(11, 14, 16)),
            Cursor = cursor,
        };
        mark.MouseLeftButtonDown += (_, e) => StartDrag(handle, e);
        Canvas.SetLeft(mark, x / Scale - mark.Width / 2);
        Canvas.SetTop(mark, y / Scale - mark.Height / 2);
        _handleRects.Add(new Rect(x / Scale - mark.Width / 2, y / Scale - mark.Height / 2, mark.Width, mark.Height));
        return mark;
    }

    private Border Toolbar(EditKind kind) => Toolbar(LayoutEdit.Title(kind), LayoutEdit.Summary(kind, _edit), () =>
    {
        _edit = LayoutEdit.Reset(kind, _edit);
        DrawEditor();
    }, SaveEditor);

    private Border Toolbar(string name, string text, Action reset, Action save)
    {
        var look = PanelLook.Scale(_bounds.Height);
        var font = 17 * look;
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var title = Text(name, 18 * look);
        title.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(title);
        var words = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16 * look / Scale, 0, 16 * look / Scale, 0),
            MaxWidth = _bounds.Width * ToolbarTextShare / Scale,
        };
        void Say(string line, Brush brush)
        {
            var block = Text(line, font, brush, regular: true);
            block.TextWrapping = TextWrapping.Wrap;
            words.Children.Add(block);
        }
        Say(text, GlassParts.SecondaryBrush);
        if (_editorError.Length > 0)
            Say(_editorError, GlassParts.WarningBrush);
        row.Children.Add(words);
        row.Children.Add(new Rectangle { Width = 1, Height = 26 * look / Scale, Fill = GlassParts.SecondaryBrush, Opacity = 0.4, Margin = new Thickness(0, 0, 16 * look / Scale, 0) });
        foreach (var button in new[] { Kit.GlassButton("RESET", font / 0.8, reset), Kit.GlassButton("CANCEL", font / 0.8, CancelEditor), Kit.AccentButton("SAVE", font / 0.8, save) })
        {
            button.Margin = new Thickness(0, 0, 10 * look / Scale, 0);
            row.Children.Add(button);
        }
        return new Border
        {
            Child = row,
            Padding = new Thickness(22 * look / Scale, 10 * look / Scale, 2 * look / Scale, 10 * look / Scale),
            CornerRadius = new CornerRadius(30 * look / Scale),
            Background = new SolidColorBrush(Color.FromArgb(217, 8, 10, 12)),
            BorderBrush = GlassParts.SecondaryBrush,
            BorderThickness = new Thickness(Math.Max(1, look / Scale)),
        };
    }

    private void PlaceToolbar(Border toolbar, PixelRect area, double w, double h, double look)
    {
        toolbar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = toolbar.DesiredSize;
        var left = (w / Scale - size.Width) / 2;
        var margin = ToolbarMarginPx * look / Scale;
        var height = h / Scale;
        var bottom = height - margin - size.Height;
        bool Free(double y)
        {
            var place = new Rect(left, y, size.Width, size.Height);
            place.Inflate(margin / 4, margin / 4);
            foreach (var handle in _handleRects)
            {
                if (place.IntersectsWith(handle))
                    return false;
            }
            return true;
        }
        var top = !new Rect(left, bottom, size.Width, size.Height).IntersectsWith(ToWpf(area)) && Free(bottom) ? bottom
            : Free(margin) ? margin
            : Free(height * 0.5 - size.Height / 2) ? height * 0.5 - size.Height / 2
            : Free(height * 0.3) ? height * 0.3
            : margin;
        Canvas.SetLeft(toolbar, left);
        Canvas.SetTop(toolbar, top);
        _editor.Children.Add(toolbar);
    }
}
