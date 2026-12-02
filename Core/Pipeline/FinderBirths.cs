using Iris.Core.Detection;
using Iris.Core.Overlay;
using OpenCvSharp;

namespace Iris.Core.Pipeline;

public interface IFinderPass : IDisposable
{
    FinderFile? File { get; }

    string Name { get; }

    bool Fits(int width, int height, int windowHeight);

    IReadOnlyList<FinderCandidate> Run(Mat image, int windowHeight);

    string Arithmetic => "float";
}

public sealed class FinderPass : IFinderPass
{
    private readonly List<PlateFinder> _finders = new();
    private readonly QuantCalibration? _calibration;
    private int _windowHeight;
    private PlateFinder? _last;

    public FinderPass(FinderFile file, string name, QuantCalibration? calibration = null)
    {
        File = file;
        Name = name;
        _calibration = calibration;
    }

    public string Arithmetic => _last is null || _last.Quantised || _calibration is null ? (_last?.Quantised == true ? "8-bit" : "float") : "float (" + _last.QuantNote + ")";

    public FinderFile? File { get; }

    public string Name { get; }

    public bool Fits(int width, int height, int windowHeight) => PlateFinder.Fits(File!, width, height, windowHeight);

    public IReadOnlyList<FinderCandidate> Run(Mat image, int windowHeight)
    {
        if (_windowHeight != windowHeight)
        {
            Dispose();
            _windowHeight = windowHeight;
        }

        var finder = _finders.Find(f => f.Width == image.Cols && f.Height == image.Rows);
        if (finder is null)
        {
            finder = new PlateFinder(File!, image.Cols, image.Rows, windowHeight, _calibration);
            _finders.Add(finder);
            if (_finders.Count > 2)
            {
                _finders[0].Dispose();
                _finders.RemoveAt(0);
            }
        }

        _last = finder;
        return finder.Run(image, File!.Tau);
    }

    public void Dispose()
    {
        foreach (var f in _finders)
            f.Dispose();
        _finders.Clear();
        _last = null;
    }
}

public static class FinderArea
{
    public static (int X, int Y, int Width, int Height) Of(int width, int height, bool shrunk)
    {
        if (width < 2 || height < 2)
            return (0, 0, width, height);
        if (!shrunk)
            return (0, 0, width & ~1, height & ~1);
        var k = Math.Sqrt(LiveSettings.ScanShrinkAreaShare);
        int w = Math.Max(2, (int)(width * k) & ~1), h = Math.Max(2, (int)(height * k) & ~1);
        return (((width - w) / 2) & ~1, ((height - h) / 2) & ~1, w, h);
    }

    public static bool Busy(IndexSnapshot snapshot, double frameMs, double freshMs)
    {
        var markers = snapshot.Markers;
        if (markers.Count >= LiveSettings.ScanShrinkMarkers)
            return true;
        var plates = 0;
        foreach (var m in markers)
        {
            if (m.Status == PlateStatus.Confirmed && frameMs - m.LastFoundMs <= freshMs && ++plates >= LiveSettings.ScanShrinkPlates)
                return true;
        }

        return false;
    }
}

public sealed class FinderPlaces
{
    private readonly Queue<HashSet<(int X, int Y)>> _recent = new();
    private int _windowHeight;

    public static (int X, int Y) PlaceOf(PixelRect box, int windowHeight)
    {
        var scale = windowHeight / 1440.0;
        return ((int)Math.Floor((box.X + box.Width / 2.0) / (LiveSettings.FinderPlaceWidthPx * scale)), (int)Math.Floor(box.Y / (LiveSettings.FinderPlaceHeightPx * scale)));
    }

    public void Clear() => _recent.Clear();

    public void UseWindowHeight(int windowHeight)
    {
        if (_windowHeight == windowHeight)
            return;
        _recent.Clear();
        _windowHeight = windowHeight;
    }

    public int Still((int X, int Y) place)
    {
        var count = 0;
        foreach (var pass in _recent)
        {
            var seen = false;
            for (var dy = -1; dy <= 1 && !seen; dy++)
            {
                for (var dx = -1; dx <= 1 && !seen; dx++)
                    seen = pass.Contains((place.X + dx, place.Y + dy));
            }

            if (seen)
                count++;
        }

        return count;
    }

    public void Add(IEnumerable<(int X, int Y)> places)
    {
        _recent.Enqueue(new HashSet<(int X, int Y)>(places));
        while (_recent.Count > LiveSettings.FinderPlacePasses)
            _recent.Dequeue();
    }
}
