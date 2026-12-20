using System;
using System.Globalization;
using System.Threading;
using Iris.Core.Pipeline;
using Windows.Foundation.Metadata;
using Wgc = Windows.Graphics.Capture;

namespace Iris.App.Services;

internal static class CapturePacing
{
    private const string SessionType = "Windows.Graphics.Capture.GraphicsCaptureSession";

    private static readonly Lazy<bool> Supported = new(DetectSupport, LazyThreadSafetyMode.ExecutionAndPublication);
    private static string? s_logged;

    public static bool IsSupported => Supported.Value;

    public static double Apply(Wgc.GraphicsCaptureSession session, bool settingOn, Action<string>? log)
    {
        var asked = double.NaN;
        string line;
        if (!settingOn)
        {
            line = "Capture pacing: left to Windows (capture_every_frame is off)";
        }
        else if (!Supported.Value)
        {
            line = "Capture pacing: left to Windows (this Windows cannot set it; Windows 11 24H2 and later can)";
        }
        else
        {
            try
            {
                session.MinUpdateInterval = TimeSpan.FromMilliseconds(LiveSettings.CaptureMinUpdateMs);
                asked = LiveSettings.CaptureMinUpdateMs;
                line = "Capture pacing: every frame of the game (shortest interval " + LiveSettings.CaptureMinUpdateMs.ToString("0.#", CultureInfo.InvariantCulture) + " ms)";
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                line = "Capture pacing: left to Windows (it refused the interval: " + ex.GetType().Name + ")";
            }
        }

        if (line != s_logged)
        {
            s_logged = line;
            log?.Invoke(line);
        }

        return asked;
    }

    private static bool DetectSupport()
    {
        try
        {
            return ApiInformation.IsPropertyPresent(SessionType, "MinUpdateInterval");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
    }
}
