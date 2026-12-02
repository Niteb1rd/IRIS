
namespace Iris.Core.Detection;

public enum PlateColor
{
    White,
    Blue,
    Green,
    Red,
}

public sealed record PlateColorSettings
{
    public double WhiteSaturation { get; init; } = 0.15;

    public double GreenSaturation { get; init; } = 0.45;

    public double GreenHueFrom { get; init; } = 40.0;

    public double GreenHueTo { get; init; } = 165.0;

    public double RedHueFrom { get; init; } = 330.0;

    public double RedHueTo { get; init; } = 40.0;

    public double BlueHueFrom { get; init; } = 195.0;

    public double BlueHueTo { get; init; } = 270.0;

    public double BlueSaturation { get; init; } = 0.25;

    public static PlateColorSettings Default { get; } = new();
}

public static class PlateColors
{
    public static bool SameTint((double B, double G, double R) a, (double B, double G, double R) b, double tolerance) =>
        Math.Abs(a.B - b.B) <= tolerance && Math.Abs(a.G - b.G) <= tolerance && Math.Abs(a.R - b.R) <= tolerance;

    public static PlateColor Classify(double hue, double saturation, PlateColorSettings? settings = null)
    {
        var p = settings ?? PlateColorSettings.Default;
        if (saturation < p.WhiteSaturation)
            return PlateColor.White;
        if (saturation >= p.GreenSaturation)
        {
            if (p.GreenHueFrom <= hue && hue < p.GreenHueTo)
                return PlateColor.Green;
            if (hue >= p.RedHueFrom || hue < p.RedHueTo)
                return PlateColor.Red;
        }

        if (p.BlueHueFrom <= hue && hue < p.BlueHueTo && saturation >= p.BlueSaturation)
            return PlateColor.Blue;
        return PlateColor.White;
    }
}
