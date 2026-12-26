using System.Globalization;
using Iris.Core.Config;
using Iris.Core.Telemetry;

namespace Iris.Core.Overlay;

public enum TelemetryText
{
    Name,
    Value,

    Unit,

    Objective,

    Side,
}

public interface ITelemetryMeasure
{
    double Width(string text, TelemetryText style);

    double Height(TelemetryText style);

    double Baseline(TelemetryText style);
}

public readonly record struct TelemetryPiece(string Text, TelemetryText Style, double X, double Top, bool Bad);

public sealed record TelemetryRow(TelemetryValue Value, PixelRect Rect, IReadOnlyList<TelemetryPiece> Pieces, PixelRect Bar, double Share, bool Bad);

public sealed record TelemetryBlock(double Width, double Height, IReadOnlyList<TelemetryRow> Rows)
{
    public static readonly TelemetryBlock Empty = new(0, 0, []);
}

public static class TelemetryLook
{
    public const uint BackArgb = 0x9E000000;

    public const double AccentLinePx = 2;
    public const double AccentSolidPx = 9;
    public const double AccentReachPx = 22;

    public const uint BarArgb = 0x47E8ECEF;

    public const double NameSpacing = 0.06;

    public static readonly IReadOnlyList<(double Px, double Opacity)> Edge = [(8, 0.18), (5, 0.35), (2.5, 0.85)];
}

public static class TelemetryLayout
{
    public const double PadXPx = 16;
    public const double PadYPx = 11;

    public const double RowGapPx = 5;
    public const double LineGapPx = 30;

    public const double NameGapPx = 22;
    public const double LineNameGapPx = 10;

    public const double UnitGapPx = 6;

    public const double BarWidthPx = 90;
    public const double BarHeightPx = 8;
    public const double BarGapPx = 12;
    public const double BarRoomPx = 62;

    public const double SideGapPx = 14;
    public const double SideLetterGapPx = 5;

    public const double ContractWidthPx = 330;
    public const double ContractGapPx = 3;
    public const int ContractTitleLines = 2;
    public const int ContractObjectiveLines = 3;

    public const double MaxValuePx = 420;

    public const double RadiusPx = 10;

    public static double FontPx(TelemetryText style) => style switch
    {
        TelemetryText.Value => 20,
        TelemetryText.Objective or TelemetryText.Side => 17,
        _ => 15,
    };

    public static double Scale(double windowHeight, int textSizePercent) => PanelLook.Scale(windowHeight) * textSizePercent / 100.0;

    public static TelemetryBlock Compute(IReadOnlyList<(TelemetryValue Value, TelemetryReading Reading)> values, TelemetryFlow flow, double scale, ITelemetryMeasure measure)
    {
        if (values.Count == 0)
            return TelemetryBlock.Empty;
        var padX = PadXPx * scale;
        var padY = PadYPx * scale;
        var parts = values.Select(v => Part.Of(v.Value, v.Reading, flow, scale, measure)).ToArray();
        var rows = new List<TelemetryRow>(parts.Length);
        if (flow == TelemetryFlow.Column)
        {
            var width = parts.Max(p => p.Width);
            var top = padY;
            foreach (var part in parts)
            {
                rows.Add(part.At(padX, top, width));
                top += part.Height + RowGapPx * scale;
            }
            return new TelemetryBlock(width + 2 * padX, top - RowGapPx * scale + padY, rows);
        }

        var height = parts.Max(p => p.Height);
        var left = padX;
        foreach (var part in parts)
        {
            rows.Add(part.At(left, padY, part.Width));
            left += part.Width + LineGapPx * scale;
        }
        return new TelemetryBlock(left - LineGapPx * scale + padX, height + 2 * padY, rows);
    }

    public static IReadOnlyList<string> Wrap(string text, double width, int maxLines, Func<string, double> measure)
    {
        var lines = new List<string>();
        var rest = text.Trim();
        while (rest.Length > 0)
        {
            if (lines.Count == maxLines - 1 || measure(rest) <= width)
            {
                lines.Add(TextCut.ToWidth(rest, width, measure));
                break;
            }
            var end = 0;
            for (var at = rest.IndexOf(' '); at > 0 && measure(rest[..at]) <= width; at = rest.IndexOf(' ', at + 1))
                end = at;
            if (end == 0)
            {
                end = 1;
                while (end < rest.Length && measure(rest[..(end + 1)]) <= width)
                    end++;
            }
            lines.Add(rest[..end].TrimEnd());
            rest = rest[end..].TrimStart();
        }
        return lines;
    }

    private sealed record Part(double Width, double Height, Func<double, double, double, TelemetryRow> At)
    {
        public static Part Of(TelemetryValue value, TelemetryReading reading, TelemetryFlow flow, double scale, ITelemetryMeasure measure)
        {
            var info = TelemetryValues.Of(value);
            return info.Kind == TelemetryValueKind.Contract && reading.Detail.Length + reading.Unit.Length > 0
                ? Contract(info, reading, scale, measure)
                : Text(info, reading, flow, scale, measure);
        }

        private static Part Text(TelemetryValueInfo info, TelemetryReading reading, TelemetryFlow flow, double scale, ITelemetryMeasure measure)
        {
            var column = flow == TelemetryFlow.Column;
            var bar = info.Kind == TelemetryValueKind.Bar;
            var nameWidth = measure.Width(info.ScreenName, TelemetryText.Name);
            var text = TextCut.ToWidth(reading.Text, MaxValuePx * scale, part => measure.Width(part, TelemetryText.Value));
            var textWidth = measure.Width(text, TelemetryText.Value);
            var unitGap = reading.Unit.Length == 0 ? 0 : UnitGapPx * scale;
            var unitWidth = reading.Unit.Length == 0 ? 0 : measure.Width(reading.Unit, TelemetryText.Unit);
            var own = textWidth + unitGap + unitWidth;
            var unitRoom = info.UnitRoom.Length == 0 ? unitGap + unitWidth : UnitGapPx * scale + Math.Max(unitWidth, measure.Width(info.UnitRoom, TelemetryText.Unit));
            var room = Math.Max(own, info.Room.Length == 0 ? 0 : measure.Width(info.Room, TelemetryText.Value) + unitRoom);
            if (bar)
                room = Math.Max(room, BarRoomPx * scale);
            var gap = (bar ? BarGapPx : column ? NameGapPx : LineNameGapPx) * scale;
            var drawn = bar && !reading.Off;
            var barWidth = bar ? BarWidthPx * scale : 0;
            var barRoom = bar && (column || drawn) ? barWidth + BarGapPx * scale : 0;
            var height = Math.Max(measure.Height(TelemetryText.Value), measure.Height(TelemetryText.Name));
            var ownHeight = height;
            var ownWidth = nameWidth + gap + barRoom + room;
            var sides = reading.Sides.Count;
            var letterRoom = sides == 0 ? 0 : TelemetrySides.Letters.Max(letter => measure.Width(letter.ToString(), TelemetryText.Unit)) + SideLetterGapPx * scale;
            var sideWidth = sides == 0 ? 0 : letterRoom + measure.Width(reading.Sides.MayHoldMore ? "100+" : "400", TelemetryText.Side);
            var sidesWidth = sides == 0 ? 0 : sides * sideWidth + (sides - 1) * SideGapPx * scale;
            var allWidth = ownWidth;
            if (sides > 0 && column)
            {
                height += RowGapPx * scale + measure.Height(TelemetryText.Side);
                allWidth = Math.Max(ownWidth, sidesWidth);
            }
            else if (sides > 0)
            {
                allWidth += SideGapPx * scale + sidesWidth;
            }
            return new Part(allWidth, height, (x, y, width) =>
            {
                var foot = y + measure.Baseline(TelemetryText.Value);
                var valueX = column ? x + width - own : x + nameWidth + gap + barRoom;
                var pieces = new List<TelemetryPiece>
                {
                    new(info.ScreenName, TelemetryText.Name, x, foot - measure.Baseline(TelemetryText.Name), false),
                    new(text, TelemetryText.Value, valueX, y, reading.Bad),
                };
                if (reading.Unit.Length > 0)
                    pieces.Add(new(reading.Unit, TelemetryText.Unit, valueX + textWidth + unitGap, foot - measure.Baseline(TelemetryText.Unit), reading.Bad));
                var sideX = column ? x + width - sidesWidth : x + ownWidth + SideGapPx * scale;
                var sideFoot = column ? y + ownHeight + RowGapPx * scale + measure.Baseline(TelemetryText.Side) : foot;
                for (var side = 0; side < sides; side++, sideX += sideWidth + SideGapPx * scale)
                {
                    pieces.Add(new(TelemetrySides.Letters[side].ToString(), TelemetryText.Unit, sideX, sideFoot - measure.Baseline(TelemetryText.Unit), false));
                    pieces.Add(new(reading.Sides.Text(side), TelemetryText.Side, sideX + letterRoom, sideFoot - measure.Baseline(TelemetryText.Side), reading.Sides[side] < TelemetryValues.BadPercent));
                }
                var barHeight = BarHeightPx * scale;
                var barX = column ? x + width - room - barRoom : x + nameWidth + gap;
                return new TelemetryRow(info.Value, new PixelRect(x, y, width, height), pieces,
                    drawn ? new PixelRect(barX, y + (ownHeight - barHeight) / 2, barWidth, barHeight) : default, Math.Clamp(reading.Share, 0, 1), reading.Bad);
            });
        }

        private static Part Contract(TelemetryValueInfo info, TelemetryReading reading, double scale, ITelemetryMeasure measure)
        {
            var width = ContractWidthPx * scale;
            var gap = ContractGapPx * scale;
            var titles = Wrap(reading.Text, width, ContractTitleLines, part => measure.Width(part, TelemetryText.Value));
            var objectives = Wrap(reading.Detail, width, ContractObjectiveLines, part => measure.Width(part, TelemetryText.Objective));
            var nameHeight = measure.Height(TelemetryText.Name);
            var titleHeight = measure.Height(TelemetryText.Value);
            var objectiveHeight = measure.Height(TelemetryText.Objective);
            var height = nameHeight + gap + titles.Count * titleHeight + (objectives.Count == 0 ? 0 : gap + objectives.Count * objectiveHeight);
            return new Part(width, height, (x, y, groupWidth) =>
            {
                var pieces = new List<TelemetryPiece> { new(info.ScreenName, TelemetryText.Name, x, y, false) };
                if (reading.Unit.Length > 0)
                {
                    var foot = y + measure.Baseline(TelemetryText.Name);
                    pieces.Add(new(reading.Unit, TelemetryText.Unit, x + width - measure.Width(reading.Unit, TelemetryText.Unit), foot - measure.Baseline(TelemetryText.Unit), false));
                }
                var top = y + nameHeight + gap;
                foreach (var line in titles)
                {
                    pieces.Add(new(line, TelemetryText.Value, x, top, false));
                    top += titleHeight;
                }
                top += gap;
                foreach (var line in objectives)
                {
                    pieces.Add(new(line, TelemetryText.Objective, x, top, false));
                    top += objectiveHeight;
                }
                return new TelemetryRow(info.Value, new PixelRect(x, y, Math.Max(width, groupWidth), height), pieces, default, 0, false);
            });
        }
    }
}
