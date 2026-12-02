using Iris.Core.Overlay;
using OpenCvSharp;

namespace Iris.Core.Pipeline;

public sealed record BirthCrop(Mat Image, Rect Region, PixelRect Line, double FrameMs, long Sequence, int Epoch, int WindowWidth, int WindowHeight, double HandedMs);

public sealed class BirthCrops : IDisposable
{
    private readonly Lock _gate = new();
    private List<BirthCrop> _items = new();

    public bool Offer(BirthCrop crop)
    {
        lock (_gate)
        {
            if (_items.Count < LiveSettings.BirthCropsMax)
            {
                _items.Add(crop);
                return true;
            }
        }

        crop.Image.Dispose();
        return false;
    }

    public List<BirthCrop> TakeAll()
    {
        lock (_gate)
        {
            var taken = _items;
            _items = new List<BirthCrop>();
            return taken;
        }
    }

    public void Clear()
    {
        foreach (var crop in TakeAll())
            crop.Image.Dispose();
    }

    public void Dispose() => Clear();
}
