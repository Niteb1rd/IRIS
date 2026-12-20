namespace Iris.Core.Config;

public readonly record struct CaptureChoice(CaptureMethod Method, CaptureReason Reason, bool MaySwitch)
{
    public static CaptureChoice Of(AppSettings settings, bool everyFrameWindows)
    {
        if (settings.CaptureMethodOverride is { } forced)
            return new CaptureChoice(forced, CaptureReason.Override, false);
        var overlay = settings.ShowOverlayInRecordings;
        if (everyFrameWindows)
            return new CaptureChoice(CaptureMethod.WindowCapture, CaptureReason.EveryFrame, !overlay);
        return overlay
            ? new CaptureChoice(CaptureMethod.WindowCapture, CaptureReason.OverlayInRecordings, false)
            : new CaptureChoice(CaptureMethod.DesktopDuplication, CaptureReason.OlderWindows, true);
    }

    public CaptureChoice Switched() => new(Other(Method), CaptureReason.Switched, false);

    public static CaptureMethod Other(CaptureMethod method) =>
        method == CaptureMethod.WindowCapture ? CaptureMethod.DesktopDuplication : CaptureMethod.WindowCapture;

    public static string MethodName(CaptureMethod method) => method == CaptureMethod.WindowCapture ? "Windows Graphics Capture" : "Desktop Duplication";

    public string Why => Reason switch
    {
        CaptureReason.Override => "capture_method_override in settings.txt",
        CaptureReason.EveryFrame => "this Windows lets it take every frame of the game: Windows 11 24H2 or later",
        CaptureReason.OverlayInRecordings => "\"Show overlay in screenshots and recordings\" is on; this Windows paces it at about 50 frames a second",
        CaptureReason.Switched => MethodName(Other(Method)) + " gave no picture",
        _ => "this Windows cannot let Windows Graphics Capture take every frame of the game; Windows 11 24H2 and later can",
    };

    public string ReasonText => Reason switch
    {
        CaptureReason.Override => "override",
        CaptureReason.EveryFrame => "every_frame",
        CaptureReason.OverlayInRecordings => "overlay_in_recordings",
        CaptureReason.Switched => "switched",
        _ => "older_windows",
    };
}

public enum CaptureReason
{
    OlderWindows,

    EveryFrame,

    OverlayInRecordings,

    Override,

    Switched,
}
