using System.Globalization;
using Iris.Core.Config;
using Iris.Core.Mining;

namespace Iris.Core.Overlay;

public enum EditKind
{
    NameBoundary,

    MiningBoundary,

    InteractiveOverlay,

    InfoPanel,
}

public enum EditHandle
{
    None,
    Left,
    Right,
    Top,
    Bottom,
    TopLeft,
    TopRight,
    BottomLeft,
    BottomRight,

    Move,

    DossierWidth,

    ListWidth,
}

public static class LayoutEdit
{
    public static IReadOnlyList<EditHandle> Handles(EditKind kind) => kind switch
    {
        EditKind.InteractiveOverlay => [EditHandle.Top, EditHandle.Bottom, EditHandle.DossierWidth, EditHandle.ListWidth],
        EditKind.InfoPanel => [.. Frame, EditHandle.Move],
        _ => Frame,
    };

    private static readonly EditHandle[] Frame =
    [
        EditHandle.TopLeft, EditHandle.Top, EditHandle.TopRight, EditHandle.Right,
        EditHandle.BottomRight, EditHandle.Bottom, EditHandle.BottomLeft, EditHandle.Left,
    ];

    public static AppSettings Begin(EditKind kind, AppSettings saved)
    {
        if (kind != EditKind.NameBoundary || saved.BoundaryLeft == saved.BoundaryRight)
            return saved;
        var side = (int)Math.Round((saved.BoundaryLeft + saved.BoundaryRight) / 2.0, MidpointRounding.AwayFromZero);
        return saved with { BoundaryLeft = side, BoundaryRight = side };
    }

    public static PixelRect Area(EditKind kind, AppSettings s, double width, double height)
    {
        switch (kind)
        {
            case EditKind.NameBoundary:
            {
                var left = width * s.BoundaryLeft / 100.0;
                var top = height * s.BoundaryTop / 100.0;
                return new PixelRect(left, top, Math.Max(0, width - left - width * s.BoundaryRight / 100.0), Math.Max(0, height - top - height * s.BoundaryBottom / 100.0));
            }
            case EditKind.MiningBoundary:
                return MiningSignalReader.BoundaryArea((int)Math.Round(width), (int)Math.Round(height), s.MiningBoundaryTopPx, s.MiningBoundaryBottomPx, s.MiningBoundaryWidthPx);
            case EditKind.InteractiveOverlay:
            {
                var io = DossierText.Io(s, width, height);
                return new PixelRect(io.RailLeft, io.Top, io.ListLeft + io.ListWidth - io.RailLeft, io.Bottom - io.Top);
            }
            default:
                return new PixelRect(width * s.InfoPanelLeftPercent / 100.0, height * s.InfoPanelTopPercent / 100.0,
                    width * s.InfoPanelWidthPercent / 100.0, height * s.InfoPanelHeightPercent / 100.0);
        }
    }

    public static PixelRect MoveRegion(PixelRect panel)
        => new(panel.X + panel.Width * 0.2, panel.Y + panel.Height * 0.2, panel.Width * 0.6, panel.Height * 0.6);

    public static AppSettings Drag(EditKind kind, EditHandle handle, AppSettings start, double dx, double dy, double width, double height)
    {
        if (handle == EditHandle.None || width <= 0 || height <= 0)
            return start;
        var px = dx / width * 100;
        var py = dy / height * 100;
        var left = handle is EditHandle.Left or EditHandle.TopLeft or EditHandle.BottomLeft;
        var right = handle is EditHandle.Right or EditHandle.TopRight or EditHandle.BottomRight;
        var top = handle is EditHandle.Top or EditHandle.TopLeft or EditHandle.TopRight;
        var bottom = handle is EditHandle.Bottom or EditHandle.BottomLeft or EditHandle.BottomRight;

        switch (kind)
        {
            case EditKind.NameBoundary:
            {
                var s = start;
                if (left || right)
                {
                    var side = Clamp(Round(start.BoundaryLeft + (left ? px : -px)), AppSettings.BoundaryPercentMin, AppSettings.BoundaryPercentMax);
                    s = s with { BoundaryLeft = side, BoundaryRight = side };
                }
                if (top)
                    s = s with { BoundaryTop = Clamp(Round(start.BoundaryTop + py), AppSettings.BoundaryPercentMin, AppSettings.BoundaryPercentMax) };
                if (bottom)
                    s = s with { BoundaryBottom = Clamp(Round(start.BoundaryBottom - py), AppSettings.BoundaryPercentMin, AppSettings.BoundaryPercentMax) };
                return s;
            }
            case EditKind.MiningBoundary:
            {
                var k = AppSettings.MiningBoundaryPxMax / height;
                var s = start;
                if (left || right)
                {
                    var widest = Math.Min(AppSettings.MiningBoundaryWidthPxMax, (int)Math.Floor(width * k));
                    var grown = start.MiningBoundaryWidthPx + 2 * (right ? dx : -dx) * k;
                    s = s with { MiningBoundaryWidthPx = Clamp(Round(grown), AppSettings.MiningBoundaryWidthPxMin, Math.Max(AppSettings.MiningBoundaryWidthPxMin, widest)) };
                }
                if (top)
                    s = s with { MiningBoundaryTopPx = Clamp(Round(start.MiningBoundaryTopPx + dy * k), 0, start.MiningBoundaryBottomPx - AppSettings.MiningBoundaryHeightPxMin) };
                if (bottom)
                    s = s with { MiningBoundaryBottomPx = Clamp(Round(start.MiningBoundaryBottomPx + dy * k), start.MiningBoundaryTopPx + AppSettings.MiningBoundaryHeightPxMin, AppSettings.MiningBoundaryPxMax) };
                return s;
            }
            case EditKind.InteractiveOverlay:
                return handle switch
                {
                    EditHandle.Top => start with { IoTopPercent = Clamp(Round(start.IoTopPercent + py), AppSettings.IoTopPercentMin, AppSettings.IoTopPercentMax) },
                    EditHandle.Bottom => start with { IoBottomPercent = Clamp(Round(start.IoBottomPercent - py), AppSettings.IoBottomPercentMin, AppSettings.IoBottomPercentMax) },
                    EditHandle.DossierWidth => start with
                    {
                        DossierWidthPercent = Clamp(Round(start.DossierWidthPercent + 2 * px), AppSettings.DossierWidthPercentMin, DossierText.MaxDossierPercent(start.IoListWidthPercent)),
                    },
                    EditHandle.ListWidth => start with
                    {
                        IoListWidthPercent = Clamp(Round(start.IoListWidthPercent + 2 * px), AppSettings.IoListWidthPercentMin, DossierText.MaxPanelPercent(start.DossierWidthPercent)),
                    },
                    _ => start,
                };
            default:
            {
                int l = start.InfoPanelLeftPercent, t = start.InfoPanelTopPercent, w = start.InfoPanelWidthPercent, h = start.InfoPanelHeightPercent;
                if (handle == EditHandle.Move)
                {
                    l = Clamp(Round(l + px), AppSettings.InfoPanelLeftPercentMin, 100 - w);
                    t = Clamp(Round(t + py), 0, 100 - h);
                }
                else
                {
                    if (left)
                    {
                        var r = l + w;
                        l = Clamp(Round(l + px), Math.Max(AppSettings.InfoPanelLeftPercentMin, r - AppSettings.InfoPanelWidthPercentMax), r - AppSettings.InfoPanelWidthPercentMin);
                        w = r - l;
                    }
                    if (right)
                        w = Clamp(Round(l + w + px), l + AppSettings.InfoPanelWidthPercentMin, Math.Min(100, l + AppSettings.InfoPanelWidthPercentMax)) - l;
                    if (top)
                    {
                        var b = t + h;
                        t = Clamp(Round(t + py), 0, b - AppSettings.InfoPanelHeightPercentMin);
                        h = b - t;
                    }
                    if (bottom)
                        h = Clamp(Round(t + h + py), t + AppSettings.InfoPanelHeightPercentMin, 100) - t;
                }
                var fit = AppSettingsToml.FitInfoPanel(l, t, w, h);
                return start with { InfoPanelLeftPercent = fit.Left, InfoPanelTopPercent = fit.Top, InfoPanelWidthPercent = fit.Width, InfoPanelHeightPercent = fit.Height };
            }
        }
    }

    public static AppSettings Nudge(EditKind kind, EditHandle handle, AppSettings start, int stepX, int stepY, double width, double height)
    {
        var (unitX, unitY) = kind == EditKind.MiningBoundary
            ? (height / AppSettings.MiningBoundaryPxMax, height / AppSettings.MiningBoundaryPxMax)
            : (width / 100.0, height / 100.0);
        if (kind == EditKind.InteractiveOverlay && handle is EditHandle.DossierWidth or EditHandle.ListWidth)
            unitX /= 2;
        return Drag(kind, handle, start, stepX * unitX, stepY * unitY, width, height);
    }

    public static EditHandle DefaultHandle(EditKind kind) => kind == EditKind.InfoPanel ? EditHandle.Move : EditHandle.Top;

    public static AppSettings Apply(EditKind kind, AppSettings current, AppSettings edited) => kind switch
    {
        EditKind.NameBoundary => current with
        {
            BoundaryTop = edited.BoundaryTop,
            BoundaryBottom = edited.BoundaryBottom,
            BoundaryLeft = edited.BoundaryLeft,
            BoundaryRight = edited.BoundaryRight,
        },
        EditKind.MiningBoundary => current with
        {
            MiningBoundaryTopPx = edited.MiningBoundaryTopPx,
            MiningBoundaryBottomPx = edited.MiningBoundaryBottomPx,
            MiningBoundaryWidthPx = edited.MiningBoundaryWidthPx,
        },
        EditKind.InteractiveOverlay => current with
        {
            IoTopPercent = edited.IoTopPercent,
            IoBottomPercent = edited.IoBottomPercent,
            DossierWidthPercent = edited.DossierWidthPercent,
            IoListWidthPercent = edited.IoListWidthPercent,
        },
        _ => current with
        {
            InfoPanelLeftPercent = edited.InfoPanelLeftPercent,
            InfoPanelTopPercent = edited.InfoPanelTopPercent,
            InfoPanelWidthPercent = edited.InfoPanelWidthPercent,
            InfoPanelHeightPercent = edited.InfoPanelHeightPercent,
        },
    };

    public static AppSettings Reset(EditKind kind, AppSettings edited) => Begin(kind, Apply(kind, edited, AppSettings.Defaults));

    public static string Title(EditKind kind) => kind switch
    {
        EditKind.NameBoundary => "NAME TRACKING BOUNDARY",
        EditKind.MiningBoundary => "MINING TRACKING BOUNDARY",
        EditKind.InteractiveOverlay => "INTERACTIVE OVERLAY",
        _ => "INFO PANEL",
    };

    public static string Summary(EditKind kind, AppSettings s) => kind switch
    {
        EditKind.NameBoundary => Invariant($"x {s.BoundaryLeft} - {100 - s.BoundaryRight} %   y {s.BoundaryTop} - {100 - s.BoundaryBottom} %"),
        EditKind.MiningBoundary => Invariant($"{s.MiningBoundaryWidthPx} x {s.MiningBoundaryBottomPx - s.MiningBoundaryTopPx} px at 1440, y {s.MiningBoundaryTopPx} - {s.MiningBoundaryBottomPx}"),
        EditKind.InteractiveOverlay => Invariant($"dossier {s.DossierWidthPercent} %   list {s.IoListWidthPercent} %   top {s.IoTopPercent} %{(s.IoTopPercent == AppSettings.IoTopPercentMin ? " (limit)" : "")}   bottom {s.IoBottomPercent} %"),
        _ => Invariant($"x {s.InfoPanelLeftPercent} - {s.InfoPanelLeftPercent + s.InfoPanelWidthPercent} %   y {s.InfoPanelTopPercent} - {s.InfoPanelTopPercent + s.InfoPanelHeightPercent} %"),
    };

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    private static int Round(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);

    private static int Clamp(int value, int min, int max) => Math.Min(Math.Max(value, min), Math.Max(min, max));
}
