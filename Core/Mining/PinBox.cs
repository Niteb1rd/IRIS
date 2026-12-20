using OpenCvSharp;

namespace Iris.Core.Mining;

public static class PinBox
{
    public static BoxCorners Box(MiningPin pin, MiningSettings settings)
    {
        var height = pin.Height / settings.PinBoxShare;
        var top = pin.Centre.Y - height / 2.0;
        return Level(pin.Left - settings.PinBoxLeftPins * pin.Height, top, pin.Right + settings.PinBoxRightPins * pin.Height, top + height);
    }

    public static double DigitHeight(MiningPin pin, MiningSettings settings) => pin.Height / settings.PinBoxShare * MiningBoxReader.CapShare;

    private static BoxCorners Level(double left, double top, double right, double bottom) =>
        new(new Point2d(left, top), new Point2d(right, top), new Point2d(right, bottom), new Point2d(left, bottom));
}
