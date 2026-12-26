using System.Runtime.Intrinsics.X86;
using Iris.Core.Detection;

namespace Iris.Core.Assay;

public sealed class AssayNet
{
    public const int KeptSizes = 3;

    private readonly FinderFile _file;
    private readonly IReadOnlyList<double> _clips;
    private readonly bool _vector;
    private readonly List<(int Height, int Width, FinderQuant Net)> _nets = new();

    public AssayNet(FinderFile file, QuantCalibration calibration, bool? vector = null)
    {
        if (file.Version != 4)
            throw new ArgumentException("not an assay network's file (version " + file.Version + ")");
        if (calibration.Clips.Count != file.Layers.Count - 1)
            throw new ArgumentException("the calibration does not match the assay network's layers");
        _file = file;
        _clips = calibration.Clips;
        _vector = vector ?? Avx2.IsSupported;
        _ = Net(file.Stride, file.StrideX);
        _nets.Clear();
    }

    public FinderFile File => _file;

    public int StrideY => _file.Stride;

    public int StrideX => _file.StrideX;

    public PixelTensor Run(ReadOnlySpan<byte> pixels, int stride, int channels, int width, int height)
    {
        if (channels < 3 || width < 1 || height < 1 || stride < width * channels || pixels.Length < (long)(height - 1) * stride + (long)width * channels)
            throw new ArgumentException("the picture is smaller than its rows and width");
        int paddedHeight = (height + StrideY - 1) / StrideY * StrideY, paddedWidth = (width + StrideX - 1) / StrideX * StrideX;
        var net = Net(paddedHeight, paddedWidth);
        var buffer = net.Input;
        const int bytes = FinderQuant.InputChannels;
        for (var y = 0; y < height; y++)
        {
            var row = pixels.Slice(y * stride, width * channels);
            var at = net.InputOffset(y);
            for (var x = 0; x < width; x++)
            {
                buffer[at + x * bytes] = row[x * channels];
                buffer[at + x * bytes + 1] = row[x * channels + 1];
                buffer[at + x * bytes + 2] = row[x * channels + 2];
            }

            var last = at + (width - 1) * bytes;
            for (var x = width; x < paddedWidth; x++)
                Buffer.BlockCopy(buffer, last, buffer, at + x * bytes, bytes);
        }

        var rowBytes = paddedWidth * bytes;
        for (var y = height; y < paddedHeight; y++)
            Buffer.BlockCopy(buffer, net.InputOffset(height - 1), buffer, net.InputOffset(y), rowBytes);
        return net.Run();
    }

    private FinderQuant Net(int paddedHeight, int paddedWidth)
    {
        for (var i = 0; i < _nets.Count; i++)
        {
            if (_nets[i].Height != paddedHeight || _nets[i].Width != paddedWidth)
                continue;
            var found = _nets[i];
            if (i > 0)
            {
                _nets.RemoveAt(i);
                _nets.Insert(0, found);
            }

            return found.Net;
        }

        var net = new FinderQuant(_file, paddedHeight, paddedWidth, _clips, _vector);
        if (_nets.Count >= KeptSizes)
            _nets.RemoveAt(_nets.Count - 1);
        _nets.Insert(0, (paddedHeight, paddedWidth, net));
        return net;
    }
}
