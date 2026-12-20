using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using Iris.Core.Detection;
using OpenCvSharp;

namespace Iris.Core.Mining;

public readonly record struct MiningPin(Point2d Centre, double Width, double Height)
{
    public double Left => Centre.X - Width / 2.0;

    public double Right => Centre.X + Width / 2.0;

    public MiningPin Offset(double dx, double dy) => this with { Centre = new Point2d(Centre.X + dx, Centre.Y + dy) };
}

public enum SignalKind
{
    Pin,
    Em,
    Ir,
    Cs,
}

public readonly record struct MiningCandidate(double Score, int CellY, int CellX, MiningPin Pin, SignalKind Kind = SignalKind.Pin, double HasNumber = 1.0, Point2d End = default);

public readonly record struct MiningEndPeak(double Score, int CellY, int CellX, Point2d At);

public sealed record MiningFind(IReadOnlyList<MiningCandidate> Candidates, IReadOnlyList<MiningEndPeak> Ends)
{
    public static readonly MiningFind Nothing = new(Array.Empty<MiningCandidate>(), Array.Empty<MiningEndPeak>());
}

public sealed class MiningFinder : IDisposable
{
    public const double MergeShare = 0.5;

    public static bool IsMiningFile(FinderFile file) =>
        file.Heads.Split(',').Select(h => h.Trim()).SequenceEqual(FinderFile.SignalHeads) && file.WorkScale == 1.0;

    public static int Halvings(int windowHeight, int halveFrom)
    {
        var halvings = 0;
        var height = (double)windowHeight;
        while (halveFrom >= 1 && height >= halveFrom)
        {
            height /= 2.0;
            halvings++;
        }

        return halvings;
    }

    public static bool Fits(int width, int height, int halvings) =>
        width >= 1 && height >= 1 && halvings >= 0 && halvings < 30 && (width >> halvings) >= 1 && (height >> halvings) >= 1;

    private readonly int _workWidth, _workHeight, _paddedWidth, _paddedHeight, _pad, _stride, _reach;
    private readonly double _lineWork;
    private readonly Mat _halfA = new(), _halfB = new();
    private readonly PixelTensor _input;
    private readonly List<PixelConv> _layers = new();
    private readonly float[] _lut = new float[256];
    private readonly FinderQuant? _quant;
    private byte[] _row = Array.Empty<byte>();
    private byte[] _row2 = Array.Empty<byte>();
    private byte[] _out = Array.Empty<byte>();
    private float[] _score = Array.Empty<float>();
    private byte[] _kind = Array.Empty<byte>();
    private readonly int _logW, _logH, _dx, _dy, _hasNumber, _endDx, _endDy, _endHeat, _endOx, _endOy;

    public MiningFinder(FinderFile file, int width, int height, int halvings, int pad, QuantCalibration? calibration)
    {
        if (!IsMiningFile(file))
            throw new ArgumentException("not a signal finder file (heads " + file.Heads + ", work scale " + file.WorkScale + ")");
        _logW = file.Head("log_w");
        _logH = file.Head("log_h");
        _dx = file.Head("dx");
        _dy = file.Head("dy");
        _hasNumber = file.Head("has_num");
        _endDx = file.Head("end_dx");
        _endDy = file.Head("end_dy");
        _endHeat = file.Head("heat_end");
        _endOx = file.Head("end_ox");
        _endOy = file.Head("end_oy");
        if (pad < 0 || !Fits(width, height, halvings))
            throw new ArgumentException("the mining finder cannot read a picture of this size");
        Width = width;
        Height = height;
        Halved = halvings;
        _pad = pad;
        _workWidth = width >> Halved;
        _workHeight = height >> Halved;
        _paddedWidth = (_workWidth + 2 * pad + file.PadMultiple - 1) / file.PadMultiple * file.PadMultiple;
        _paddedHeight = (_workHeight + 2 * pad + file.PadMultiple - 1) / file.PadMultiple * file.PadMultiple;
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

    public int Halved { get; }

    public int Pad => _pad;

    public int WorkWidth => _workWidth;

    public int WorkHeight => _workHeight;

    public string Arithmetic { get; }

    public MiningFind Find(Mat image, double tau, double endTau)
    {
        if (image.Cols != Width || image.Rows != Height || image.Channels() is not (3 or 4) || image.Depth() != MatType.CV_8U)
            throw new ArgumentException("the picture does not match the mining finder");
        var work = image;
        for (var i = 0; i < Halved; i++)
        {
            var into = i % 2 == 0 ? _halfA : _halfB;
            Halve(work, into);
            work = into;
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

        return new MiningFind(Symbols(head, tau), Ends(head, endTau));
    }

    private void Halve(Mat source, Mat into)
    {
        int width = source.Cols / 2, height = source.Rows / 2, step = source.Channels();
        into.Create(height, width, MatType.CV_8UC3);
        var span = source.Cols * step;
        if (_row.Length < span)
            _row = new byte[span];
        if (_row2.Length < span)
            _row2 = new byte[span];
        if (_out.Length < width * 3)
            _out = new byte[width * 3];
        for (var y = 0; y < height; y++)
        {
            Marshal.Copy(source.Ptr(2 * y), _row, 0, span);
            Marshal.Copy(source.Ptr(2 * y + 1), _row2, 0, span);
            for (var x = 0; x < width; x++)
            {
                int a = 2 * x * step, b = a + step;
                for (var c = 0; c < 3; c++)
                    _out[x * 3 + c] = (byte)((_row[a + c] + _row[b + c] + _row2[a + c] + _row2[b + c] + 2) >> 2);
            }

            Marshal.Copy(_out, 0, into.Ptr(y), width * 3);
        }
    }

    private void FillQuantInput(Mat work, int step)
    {
        var quant = _quant!;
        var buffer = quant.Input;
        const int channels = FinderQuant.InputChannels;
        for (var y = 0; y < _workHeight; y++)
        {
            var at = quant.InputOffset(y + _pad);
            var first = at + _pad * channels;
            if (step == channels)
                Marshal.Copy(work.Ptr(y), buffer, first, _workWidth * channels);
            else
            {
                Marshal.Copy(work.Ptr(y), _row, 0, _workWidth * step);
                for (var x = 0; x < _workWidth; x++)
                {
                    buffer[first + x * channels] = _row[x * step];
                    buffer[first + x * channels + 1] = _row[x * step + 1];
                    buffer[first + x * channels + 2] = _row[x * step + 2];
                }
            }

            for (var x = 0; x < _pad; x++)
                Buffer.BlockCopy(buffer, first, buffer, at + x * channels, channels);
            var last = first + (_workWidth - 1) * channels;
            for (var x = _pad + _workWidth; x < _paddedWidth; x++)
                Buffer.BlockCopy(buffer, last, buffer, at + x * channels, channels);
        }

        var rowBytes = _paddedWidth * channels;
        for (var y = 0; y < _pad; y++)
            Buffer.BlockCopy(buffer, quant.InputOffset(_pad), buffer, quant.InputOffset(y), rowBytes);
        for (var y = _pad + _workHeight; y < _paddedHeight; y++)
            Buffer.BlockCopy(buffer, quant.InputOffset(_pad + _workHeight - 1), buffer, quant.InputOffset(y), rowBytes);
    }

    private void FillInput(Mat work, int step)
    {
        var data = _input.D;
        for (var y = 0; y < _paddedHeight; y++)
        {
            Marshal.Copy(work.Ptr(Math.Clamp(y - _pad, 0, _workHeight - 1)), _row, 0, _workWidth * step);
            for (var x = 0; x < _paddedWidth; x++)
            {
                var s = Math.Clamp(x - _pad, 0, _workWidth - 1) * step;
                data[_input.Idx(0, y, x)] = _lut[_row[s]];
                data[_input.Idx(1, y, x)] = _lut[_row[s + 1]];
                data[_input.Idx(2, y, x)] = _lut[_row[s + 2]];
            }
        }
    }

    private static float Sigmoid(float v) => 1f / (1f + MathF.Exp(-v));

    private const int Classes = 4;

    private List<(float Score, int Y, int X)> Peaks(int rows, int cols, double tau)
    {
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
        return peaks;
    }

    private Point2d ToPicture(double x, double y)
    {
        var scale = (double)(1 << Halved);
        return new Point2d((x + 0.5) * scale - 0.5, (y + 0.5) * scale - 0.5);
    }

    private List<MiningCandidate> Symbols(PixelTensor head, double tau)
    {
        int rows = head.H, cols = head.W;
        if (_score.Length < rows * cols)
        {
            _score = new float[rows * cols];
            _kind = new byte[rows * cols];
        }

        for (var y = 0; y < rows; y++)
        {
            for (var x = 0; x < cols; x++)
            {
                var best = Sigmoid(head.At(0, y, x));
                var kind = 0;
                for (var k = 1; k < Classes; k++)
                {
                    var s = Sigmoid(head.At(k, y, x));
                    if (s > best)
                    {
                        best = s;
                        kind = k;
                    }
                }

                _score[y * cols + x] = best;
                _kind[y * cols + x] = (byte)kind;
            }
        }

        var scale = (double)(1 << Halved);
        var peaks = Peaks(rows, cols, tau);
        var found = new List<MiningCandidate>(peaks.Count);
        foreach (var (s, cy, cx) in peaks)
        {
            var x = (cx + 0.5 + head.At(_dx, cy, cx)) * _stride - _pad;
            var y = (cy + 0.5 + head.At(_dy, cy, cx)) * _stride - _pad;
            var height = Math.Exp(head.At(_logH, cy, cx)) * _lineWork;
            var pin = new MiningPin(ToPicture(x, y), Math.Exp(head.At(_logW, cy, cx)) * _lineWork * scale, height * scale);
            if (found.Exists(kept => Distance(kept.Pin.Centre, pin.Centre) <= MergeShare * kept.Pin.Height))
                continue;
            var hasNumber = 1.0 / (1.0 + Math.Exp(-(double)head.At(_hasNumber, cy, cx)));
            var end = ToPicture(x + head.At(_endDx, cy, cx) * height, y + head.At(_endDy, cy, cx) * height);
            found.Add(new MiningCandidate(s, cy, cx, pin, (SignalKind)_kind[cy * cols + cx], hasNumber, end));
        }

        return found;
    }

    private List<MiningEndPeak> Ends(PixelTensor head, double tau)
    {
        int rows = head.H, cols = head.W;
        for (var y = 0; y < rows; y++)
            for (var x = 0; x < cols; x++)
                _score[y * cols + x] = Sigmoid(head.At(_endHeat, y, x));
        var peaks = Peaks(rows, cols, tau);
        var ends = new List<MiningEndPeak>(peaks.Count);
        foreach (var (s, cy, cx) in peaks)
            ends.Add(new MiningEndPeak(s, cy, cx, ToPicture((cx + 0.5 + head.At(_endOx, cy, cx)) * _stride - _pad, (cy + 0.5 + head.At(_endOy, cy, cx)) * _stride - _pad)));
        return ends;
    }

    private static double Distance(Point2d a, Point2d b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    public void Dispose()
    {
        _halfA.Dispose();
        _halfB.Dispose();
    }
}
