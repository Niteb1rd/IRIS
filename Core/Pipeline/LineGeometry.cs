using Iris.Core.Detection;
using Iris.Core.Overlay;

namespace Iris.Core.Pipeline;

public static class PartialLine
{
    public static double StoredWidth(MarkerRecord marker) => marker.DistanceWidth > 0.0 ? marker.DistanceWidth : marker.Width;
}
