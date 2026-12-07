using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using Iris.Core.Detection;
using OpenCvSharp;

namespace Iris.Core.Mining;

public readonly record struct MiningCandidate(double Score, int CellY, int CellX, BoxCorners Corners, bool Off);

public sealed class MiningFinder : IDisposable
{
    public const string HeadList = "heat,log_w,log_h,dx,dy,c0x,c0y,c1x,c1y,c2x,c2y,c3x,c3y,off";

    public static bool IsMiningFile(FinderFile file) => file.Heads.Split(',').Select(h => h.Trim()).SequenceEqual(HeadList.Split(','));

    private readonly int _workWidth, _workHeight, _paddedWidth, _paddedHeight, _stride, _reach;
    private readonly double _scaleX, _scaleY, _lineWork;
    private readonly Mat _small = new();
    private readonly PixelTensor _input;
    private readonly List<PixelConv> _layers = new();
    private readonly float[] _lut = new float[256];
    private readonly FinderQuant? _quant;
    private byte[] _row = Array.Empty<byte>();
    private float[] _score = Array.Empty<float>();

    public MiningFinder(FinderFile file, int width, int height, int windowHeight, QuantCalibration? calibration)
    {
        if (!IsMiningFile(file))
            throw new ArgumentException("not a mining finder file (heads " + file.Heads + ")");
        if (!PlateFinder.Fits(file, width, height, windowHeight))
            throw new ArgumentException("the mining finder cannot read a picture of this size");
        Width = width;
        Height = height;
        WindowHeight = windowHeight;
        var factor = file.WorkScale * 1440.0 / windowHeight;
        _workWidth = (int)Math.Round(width * factor, MidpointRounding.ToEven);
        _workHeight = (int)Math.Round(height * factor, MidpointRounding.ToEven);
        _paddedWidth = (_workWidth + file.PadMultiple - 1) / file.PadMultiple * file.PadMultiple;
        _paddedHeight = (_workHeight + file.PadMultiple - 1) / file.PadMultiple * file.PadMultiple;
        _scaleX = (double)width / _workWidth;
        _scaleY = (double)height / _workHeight;
        _lineWork = file.LineAt1440 * file.WorkScale;
        _stride = file.Stride;
        _reach = file.PeakKernel / 2;
        _input = new PixelTensor(3, _paddedHeight, _paddedWidth, _paddedWidth);
        for (var v = 0; v < 256; v++)
            _lut[v] = (float)v * (float)file.InScale + (float)file.InOffset;
        foreach (var l in file.Layers)
            _layers.Add(new PixelConv(l.W, l.O, l.I, l.Kh, l.Kw, l.B, l.StrideY, l.StrideX, l.PadY, l.PadX, l.DilY, l.DilX, l.Relu, l.Residual));
        if (calibration is null)
            Arithmetic = "no calibration";
        else if (!Avx2.IsSupported)
            Arithmetic = "no AVX2";
        else
        {
            try
            {
                _quant = new FinderQuant(file, _paddedHeight, _paddedWidth, calibration.Clips, vector: true);
                Arithmetic = "8-bit";
            }
            catch (ArgumentException ex)
            {
                Arithmetic = ex.Message;
            }
        }
    }

    public int Width { get; }

    public int Height { get; }

    public int WindowHeight { get; }

    public int WorkWidth => _workWidth;

    public int WorkHeight => _workHeight;

    public string Arithmetic { get; }

    public List<MiningCandidate> Find(Mat image, double tau)
    {
        if (image.Cols != Width || image.Rows != Height || image.Channels() is not (3 or 4) || image.Depth() != MatType.CV_8U)
            throw new ArgumentException("the picture does not match the mining finder");
        var work = image;
        if (_workWidth != Width || _workHeight != Height)
        {
            Cv2.Resize(image, _small, new Size(_workWidth, _workHeight), 0, 0, InterpolationFlags.Area);
            work = _small;
        }

        var step = work.Channels();
        if (_row.Length < _workWidth * step)
            _row = new byte[_workWidth * step];
        PixelTensor head;
        if (_quant is not null)
        {
            FillQuantInput(work, step);
            head = _quant.Run();
        }
        else
        {
            FillInput(work, step);
            head = _input;
            foreach (var layer in _layers)
                head = layer.Run(head);
        }

        return Decode(head, tau);
    }

    private void FillQuantInput(Mat work, int step)
    {
        var quant = _quant!;
        var buffer = quant.Input;
        const int channels = FinderQuant.InputChannels;
        for (var y = 0; y < _paddedHeight; y++)
        {
            var at = quant.InputOffset(y);
            if (y < _workHeight)
            {
                if (step == channels)
                    Marshal.Copy(work.Ptr(y), buffer, at, _workWidth * channels);
                else
                {
                    Marshal.Copy(work.Ptr(y), _row, 0, _workWidth * step);
                    for (var x = 0; x < _workWidth; x++)
                    {
                        buffer[at + x * channels] = _row[x * step];
                        buffer[at + x * channels + 1] = _row[x * step + 1];
                        buffer[at + x * channels + 2] = _row[x * step + 2];
                    }
                }

                var last = at + (_workWidth - 1) * channels;
                for (var x = _workWidth; x < _paddedWidth; x++)
                    Buffer.BlockCopy(buffer, last, buffer, at + x * channels, channels);
            }
            else
                Buffer.BlockCopy(buffer, quant.InputOffset(_workHeight - 1), buffer, at, _paddedWidth * channels);
        }
    }

    private void FillInput(Mat work, int step)
    {
        var data = _input.D;
        for (var y = 0; y < _paddedHeight; y++)
        {
            if (y < _workHeight)
                Marshal.Copy(work.Ptr(y), _row, 0, _workWidth * step);
            for (var x = 0; x < _paddedWidth; x++)
            {
                var s = Math.Min(x, _workWidth - 1) * step;
                data[_input.Idx(0, y, x)] = _lut[_row[s]];
                data[_input.Idx(1, y, x)] = _lut[_row[s + 1]];
                data[_input.Idx(2, y, x)] = _lut[_row[s + 2]];
            }
        }
    }

    private static float Sigmoid(float v) => 1f / (1f + MathF.Exp(-v));

    private List<MiningCandidate> Decode(PixelTensor head, double tau)
    {
        int rows = head.H, cols = head.W;
        if (_score.Length < rows * cols)
            _score = new float[rows * cols];
        for (var y = 0; y < rows; y++)
            for (var x = 0; x < cols; x++)
                _score[y * cols + x] = Sigmoid(head.At(0, y, x));
        var threshold = (float)tau;
        var peaks = new List<(float Score, int Y, int X)>();
        for (var y = 0; y < rows; y++)
        {
            for (var x = 0; x < cols; x++)
            {
                var s = _score[y * cols + x];
                if (!(s >= threshold))
                    continue;
                var peak = true;
                for (var yy = Math.Max(0, y - _reach); yy <= Math.Min(rows - 1, y + _reach) && peak; yy++)
                {
                    for (var xx = Math.Max(0, x - _reach); xx <= Math.Min(cols - 1, x + _reach); xx++)
                    {
                        if (_score[yy * cols + xx] > s)
                        {
                            peak = false;
                            break;
                        }
                    }
                }

                if (peak)
                    peaks.Add((s, y, x));
            }
        }

        peaks.Sort((a, b) => a.Score != b.Score ? b.Score.CompareTo(a.Score) : a.Y != b.Y ? a.Y.CompareTo(b.Y) : a.X.CompareTo(b.X));
        var found = new List<MiningCandidate>(peaks.Count);
        foreach (var (s, cy, cx) in peaks)
        {
            var x = (cx + 0.5 + head.At(3, cy, cx)) * _stride;
            var y = (cy + 0.5 + head.At(4, cy, cx)) * _stride;
            Point2d Corner(int k) => new(
                (x + head.At(5 + 2 * k, cy, cx) * _lineWork + 0.5) * _scaleX - 0.5,
                (y + head.At(6 + 2 * k, cy, cx) * _lineWork + 0.5) * _scaleY - 0.5);
            var off = 1.0 / (1.0 + Math.Exp(-(double)head.At(13, cy, cx))) >= 0.5;
            found.Add(new MiningCandidate(s, cy, cx, new BoxCorners(Corner(0), Corner(1), Corner(2), Corner(3)), off));
        }

        return found;
    }

    public void Dispose() => _small.Dispose();
}
