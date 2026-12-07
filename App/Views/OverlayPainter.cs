using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Iris.Core.Config;
using Iris.Core.Mining;
using Iris.Core.Overlay;

namespace Iris.App.Views;

public sealed class OverlayPainter
{
    private PanelLayoutResult _panel = PanelLayoutResult.Empty;
    private PixelRect _origin;
    private double _screenHeight = BracketMetrics.ReferenceScreenHeight;

    static OverlayPainter()
    {
        foreach (var color in Enum.GetValues<OverlayColor>())
        {
            var (r, g, b) = OverlayPalette.Rgb(color);
            EdgeBrushes[(int)color] = Frozen(new SolidColorBrush(Color.FromRgb(r, g, b)));
        }
    }

    public void SetContent(PanelLayoutResult panel, PixelRect origin, double screenHeight)
    {
        _panel = panel;
        _origin = origin;
        _screenHeight = screenHeight;
    }

    public void Paint(DrawingContext dc)
    {
        if (_panel.IsEmpty)
            return;

        var shift = new TranslateTransform(-Math.Round(_origin.X), -Math.Round(_origin.Y));
        shift.Freeze();
        dc.PushTransform(shift);
        try
        {
            DrawPanel(dc);
        }
        finally
        {
            dc.Pop();
        }
    }

    public PanelEntryMotion? Motion { get; set; }

    public long NowMs { get; set; }

    public AccentColor Accent { get; set; } = AccentColor.Blue;

    private static readonly Brush TextBrush = Frozen(new SolidColorBrush(Argb(PanelLook.TextArgb)));
    private static readonly Brush OrgTextBrush = Frozen(new SolidColorBrush(Argb(PanelLook.OrgTextArgb)));
    private static readonly Brush SecondaryBrush = Frozen(new SolidColorBrush(Argb(PanelLook.SecondaryTextArgb)));
    private static readonly Brush WarningBrush = Frozen(new SolidColorBrush(Argb(PanelLook.WarningTextArgb)));
    private static readonly Brush BoxBrush = Frozen(new SolidColorBrush(Argb(PanelLook.BoxArgb)));
    private static readonly Brush HeaderBrush = Frozen(new SolidColorBrush(Argb(PanelLook.PillArgb)));
    private static readonly Brush[] EdgeBrushes = new Brush[Enum.GetValues<OverlayColor>().Length];

    private void DrawPanel(DrawingContext dc)
    {
        var panel = _panel;
        if (panel.IsEmpty)
            return;

        var scale = PanelLook.Scale(_screenHeight);
        PanelFrame.DrawDim(dc, panel.Frame, scale);
        PanelFrame.Draw(dc, panel.Frame, scale, PanelFrame.AccentColour(Accent));
        var accent = PanelFrame.AccentBrush(Accent);
        if (!panel.Header.IsEmpty)
            DrawHeader(dc, panel, scale);

        foreach (var message in panel.Messages)
        {
            var r = message.Rect;
            dc.DrawRoundedRectangle(BoxBrush, null, ToRect(r), panel.CornerRadius, panel.CornerRadius);
            var brush = message.Centered ? TextBrush : WarningBrush;
            for (var i = 0; i < message.Lines.Count; i++)
                DrawLine(dc, message.Lines[i], r.X + panel.PaddingX, r.Y + panel.PaddingY + i * panel.LineHeight, Math.Max(1.0, r.Width - 2 * panel.PaddingX), panel, OverlayFonts.Bold, brush, message.Centered);
        }

        foreach (var slot in panel.Slots)
        {
            var look = Motion?.LookOf(slot.Entry, NowMs) ?? EntryLook.Still;
            if (look.Opacity <= 0)
                continue;
            var r = look.DropPx == 0 ? slot.Rect : slot.Rect with { Y = slot.Rect.Y + look.DropPx * scale };
            var faded = look.Opacity < 1;
            if (faded)
                dc.PushOpacity(look.Opacity);
            var box = ToRect(r);
            dc.DrawRoundedRectangle(BoxBrush, null, box, panel.CornerRadius, panel.CornerRadius);
            dc.PushClip(new RectangleGeometry(box, panel.CornerRadius, panel.CornerRadius));
            dc.DrawRectangle(EdgeBrushes[(int)slot.Entry.Color], null, new Rect(r.X, r.Y, panel.EdgeWidth * (1 + look.EdgeGain), r.Height));
            dc.Pop();

            var (textX, textWidth) = panel.TextSpan(r);
            DrawLine(dc, slot.Entry.Handle, textX, r.Y + panel.PaddingY, textWidth, panel, OverlayFonts.Bold, TextBrush);
            for (var i = 0; i < slot.OrgLines.Count; i++)
            {
                var lineTop = r.Y + panel.PaddingY + (i + 1) * panel.LineHeight;
                var line = slot.OrgLines[i];
                if (line.StartsWith(PanelText.NotesPrefix, StringComparison.Ordinal) && slot.Entry.Note is { Length: > 0 } && i == slot.OrgLines.Count - 1)
                    DrawNoteLine(dc, line, textX, lineTop, textWidth, panel, accent);
                else
                    DrawLine(dc, line, textX, lineTop, textWidth, panel, OverlayFonts.Regular, OrgTextBrush);
            }

            if (faded)
                dc.Pop();
        }

        if (panel.MoreText is { } more)
        {
            var r = panel.MoreRect;
            DrawLine(dc, more, r.X + panel.PaddingX, r.Y, Math.Max(1.0, r.Width - 2 * panel.PaddingX), panel, OverlayFonts.Regular, SecondaryBrush);
        }
    }

    private void DrawHeader(DrawingContext dc, PanelLayoutResult panel, double scale)
    {
        var r = panel.Header;
        var radius = r.Height / 2;
        dc.DrawRoundedRectangle(HeaderBrush, null, ToRect(r), radius, radius);
        var titleX = r.X + r.Height * 0.45;
        var title = Format("IRIS", panel.FontSize * 1.5, OverlayFonts.Bold, TextBrush);
        var room = r.Right - r.Height * 0.14 - titleX;
        if (title.WidthIncludingTrailingWhitespace > room && room > 0)
            title = Format("IRIS", Math.Max(1.0, panel.FontSize * 1.5 * room / title.WidthIncludingTrailingWhitespace), OverlayFonts.Bold, TextBrush);
        dc.DrawText(title, new Point(titleX, r.Y + (r.Height - title.Height) / 2));

        var band = r.Height * 0.45;
        var start = titleX + title.WidthIncludingTrailingWhitespace + band * 0.6;
        var end = r.Right - r.Height * 0.14 - band * 0.6;
        if (end - start < band)
            return;
        var dots = new Rect(start, r.Y + (r.Height - band) / 2, end - start, band);
        dc.PushOpacityMask(GlassParts.DotFade);
        dc.DrawRectangle(DotTile(Accent, scale), null, dots);
        dc.Pop();
    }

    private static (AccentColor Accent, double Scale, Brush Tile)? _dotTile;

    private static Brush DotTile(AccentColor accent, double scale)
    {
        if (_dotTile is { } known && known.Accent == accent && known.Scale == scale)
            return known.Tile;
        var (red, green, blue) = PanelLook.AccentRgb(accent);
        var tile = GlassParts.DotTile(scale, Color.FromRgb(red, green, blue));
        _dotTile = (accent, scale, tile);
        return tile;
    }

    private static void DrawNoteLine(DrawingContext dc, string line, double x, double lineTop, double maxWidth, PanelLayoutResult panel, Brush accent)
    {
        var label = PanelText.NotesPrefix.TrimEnd().TrimEnd(':').ToUpperInvariant() + " ";
        var labelText = Format(label, panel.FontSize * 0.8, OverlayFonts.Bold, accent);
        var labelWidth = labelText.WidthIncludingTrailingWhitespace;
        dc.DrawText(labelText, new Point(x, lineTop + (panel.LineHeight - labelText.Height) / 2));
        DrawLine(dc, line.Substring(PanelText.NotesPrefix.Length), x + labelWidth, lineTop, Math.Max(1.0, maxWidth - labelWidth), panel, OverlayFonts.Regular, SecondaryBrush);
    }

    private static void DrawLine(
        DrawingContext dc, string text, double x, double lineTop, double maxWidth, PanelLayoutResult panel, Typeface typeface, Brush brush, bool center = false)
    {
        var size = panel.FontSize;
        var formatted = Format(text, size, typeface, brush);
        if (formatted.Width > maxWidth && formatted.Width > 0)
        {
            size *= Math.Max(0.7, maxWidth / formatted.Width);
            formatted = Format(text, size, typeface, brush);
        }
        if (formatted.Width > maxWidth)
        {
            var cut = TextCut.ToWidth(text, maxWidth, part => Format(part, size, typeface, brush).WidthIncludingTrailingWhitespace);
            formatted = Format(cut, size, typeface, brush);
        }

        if (center)
            x += Math.Max(0, maxWidth - formatted.WidthIncludingTrailingWhitespace) / 2;
        dc.DrawText(formatted, new Point(x, lineTop + (panel.LineHeight - formatted.Height) / 2));
    }

    private static Rect ToRect(PixelRect r) => new(r.X, r.Y, r.Width, r.Height);

    private static Color Argb(uint argb) => Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);

    public static MiningLabelSprite? MiningSprite(MiningLabelItem label, double zoom)
    {
        var settings = MiningSettings.Default;
        var h = Math.Max(6.0, label.DigitHeight * zoom);
        var text = new FormattedText(label.Text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, OverlayFonts.Bold, h / CapHeightEm,
            MiningBrush(label.TextColour, 0xFF), 1.0);
        var padX = settings.LabelPadXLines * h;
        var padY = settings.LabelPadYLines * h;
        var width = (int)Math.Ceiling(text.WidthIncludingTrailingWhitespace + 2 * padX);
        var height = (int)Math.Ceiling(text.Height + 2 * padY);
        if (width <= 0 || height <= 0 || width > 4096 || height > 1024)
            return null;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var box = new Rect(0, 0, width, height);
            var radius = Math.Max(2.0, height * 0.25);
            dc.DrawRoundedRectangle(MiningBrush(label.BackColour, settings.LabelBackAlpha), null, box, radius, radius);
            dc.DrawText(text, new Point(padX, padY));
        }

        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var pixels = new byte[width * height * 4];
        bitmap.CopyPixels(pixels, width * 4, 0);
        return new MiningLabelSprite(label, pixels, width, height, h, zoom);
    }

    private const double CapHeightEm = 0.7;

    private static Brush MiningBrush(Bgr colour, byte alpha) => Frozen(new SolidColorBrush(Color.FromArgb(alpha, colour.R, colour.G, colour.B)));


    private static FormattedText Format(string text, double size, Typeface typeface, Brush brush) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, typeface, size, brush, 1.0);

    private static Brush Frozen(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }
}
