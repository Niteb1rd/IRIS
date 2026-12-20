using System;
using SharpGen.Runtime;
using Vx = Vortice.DXGI;

namespace Iris.App.Services;

internal static class DisplayHdr
{
    private const int Unknown = -1;
    private const int Hdr10 = 12;

    public static int ColourSpaceOf(IntPtr gameWindow)
    {
        try
        {
            var monitor = NativeMethods.MonitorFromWindow(
                gameWindow, gameWindow == IntPtr.Zero ? NativeMethods.MonitorDefaultToPrimary : NativeMethods.MonitorDefaultToNearest);
            if (monitor == IntPtr.Zero)
                return Unknown;
            using var output = VBlankClock.FindOutput(monitor);
            if (output is null)
                return Unknown;
            using var output6 = output.QueryInterface<Vx.IDXGIOutput6>();
            return (int)output6.Description1.ColorSpace;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Unknown;
        }
    }

    public static string Text(int colourSpace) => colourSpace < 0 ? "unknown" : colourSpace == Hdr10 ? "on" : "off";
}
