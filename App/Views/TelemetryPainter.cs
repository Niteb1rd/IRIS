using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Iris.Core.Config;
using Iris.Core.Overlay;
using Iris.Core.Telemetry;

namespace Iris.App.Views;

internal sealed class TelemetryPainter : ITelemetryMeasure
{
    private static readonly Brush BarBrush = Frozen(Color.FromArgb((byte)(TelemetryLook.BarArgb >> 24), (byte)(TelemetryLook.BarArgb >> 16 & 0xFF), (byte)(TelemetryLook.BarArgb >> 8 & 0xFF), (byte)(TelemetryLook.BarArgb & 0xFF)));

    private readonly double _scale;

    public TelemetryPainter(double scale) => _scale = Math.Max(0.05, scale);

    public TelemetryBlock Compute(TelemetryView view, TelemetryGroup group, Func<TelemetryValue, TelemetryReading> read)
    {
        var values = new List<(TelemetryValue, TelemetryReading)>();
        foreach (var value in view.ShownOf(group))
            values.Add((value, read(value)));
        return TelemetryLayout.Compute(values, group.Flow, _scale, this);
    }

    public double Width(string text, TelemetryText style) => style == TelemetryText.Name
        ? Spaced(text, default, out var width) is null ? Format(text, style, GlassParts.TextBrush).WidthIncludingTrailingWhitespace : width
        : Format(text, style, GlassParts.TextBrush).WidthIncludingTrailingWhitespace;

    public double Height(TelemetryText style) => Format("0", style, GlassParts.TextBrush).Height;

    public double Baseline(TelemetryText style) => Format("0", style, GlassParts.TextBrush).Baseline;

    public void Paint(DrawingContext dc, TelemetryBlock block, TelemetryView view, AccentColor accent, TelemetryValue? faint = null)
    {
        var glass = view.Background == TelemetryBackground.Glass;
        if (glass)
            PanelFrame.DrawSmall(dc, new Rect(0, 0, block.Width, block.Height), _scale, PanelFrame.AccentColour(accent));
        foreach (var row in block.Rows)
        {
            if (row.Value == faint)
                dc.PushOpacity(0.35);
            if (!row.Bar.IsEmpty)
                PaintBar(dc, row, view.AmberWarnings && row.Bad ? GlassParts.WarningBrush : PanelFrame.AccentBrush(accent), glass);
            foreach (var piece in row.Pieces)
                PaintText(dc, piece, BrushOf(piece, glass, view.AmberWarnings), glass);
            if (row.Value == faint)
                dc.Pop();
        }
    }

    private static Brush BrushOf(TelemetryPiece piece, bool glass, bool amber) =>
        piece.Bad && amber ? GlassParts.WarningBrush : glass && piece.Style is TelemetryText.Name or TelemetryText.Unit ? GlassParts.OrgTextBrush : GlassParts.TextBrush;

    private static void PaintBar(DrawingContext dc, TelemetryRow row, Brush fill, bool glass)
    {
        var bar = new Rect(row.Bar.X, row.Bar.Y, row.Bar.Width, row.Bar.Height);
        var radius = bar.Height / 2;
        if (!glass)
        {
            var edge = Math.Max(1, bar.Height * 0.2);
            dc.DrawRoundedRectangle(EdgeBrushes[^1], null, Rect.Inflate(bar, edge, edge), radius + edge, radius + edge);
        }
        dc.DrawRoundedRectangle(BarBrush, null, bar, radius, radius);
        if (row.Share <= 0)
            return;
        dc.PushClip(new RectangleGeometry(new Rect(bar.X, bar.Y, bar.Width * row.Share, bar.Height)));
        dc.DrawRoundedRectangle(fill, null, bar, radius, radius);
        dc.Pop();
    }

    private void PaintText(DrawingContext dc, TelemetryPiece piece, Brush brush, bool glass)
    {
        if (piece.Text.Length == 0)
            return;
        var spaced = piece.Style == TelemetryText.Name ? Spaced(piece.Text, new Point(piece.X, piece.Top + Baseline(TelemetryText.Name)), out _) : null;
        var text = spaced is null ? Format(piece.Text, piece.Style, brush) : null;
        var at = new Point(piece.X, piece.Top);
        if (!glass)
        {
            var letters = spaced?.BuildGeometry() ?? text!.BuildGeometry(at);
            for (var i = 0; i < TelemetryLook.Edge.Count; i++)
                dc.DrawGeometry(null, new Pen(EdgeBrushes[i], TelemetryLook.Edge[i].Px * _scale) { LineJoin = PenLineJoin.Round }, letters);
        }
        if (spaced is not null)
            dc.DrawGlyphRun(brush, spaced);
        else
            dc.DrawText(text, at);
    }

    private GlyphRun? Spaced(string text, Point baseline, out double width)
    {
        width = 0;
        if (text.Length == 0 || !OverlayFonts.Bold.TryGetGlyphTypeface(out var font))
            return null;
        var size = TelemetryLayout.FontPx(TelemetryText.Name) * _scale;
        var letters = new ushort[text.Length];
        var widths = new double[text.Length];
        for (var i = 0; i < text.Length; i++)
        {
            if (!font.CharacterToGlyphMap.TryGetValue(text[i], out letters[i]))
                return null;
            widths[i] = (font.AdvanceWidths[letters[i]] + TelemetryLook.NameSpacing) * size;
            width += widths[i];
        }
        return new GlyphRun(font, 0, false, size, 1f, letters, baseline, widths, null, null, null, null, null, null);
    }

    private FormattedText Format(string text, TelemetryText style, Brush brush) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, style is TelemetryText.Unit or TelemetryText.Objective ? OverlayFonts.Regular : OverlayFonts.Bold,
            TelemetryLayout.FontPx(style) * _scale, brush, 1.0);

    private static readonly Brush[] EdgeBrushes = MakeEdgeBrushes();

    private static Brush[] MakeEdgeBrushes()
    {
        var brushes = new Brush[TelemetryLook.Edge.Count];
        for (var i = 0; i < brushes.Length; i++)
            brushes[i] = Frozen(Color.FromArgb((byte)Math.Round(255 * TelemetryLook.Edge[i].Opacity), 0, 0, 0));
        return brushes;
    }

    private static Brush Frozen(Color colour)
    {
        var brush = new SolidColorBrush(colour);
        brush.Freeze();
        return brush;
    }
}
