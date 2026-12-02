using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using OpenCvSharp;

namespace Iris.Core.Detection;

public readonly record struct FinderCandidate(float Score, int CellY, int CellX, double X, double Y, double W, double H, bool SpeedGroup, int Rows, double NameTop, double DistRight,
    FinderRow[]? RowEdges = null)
{
    public FinderCandidate Offset(double dx, double dy) => this with
    {
        X = X + dx, Y = Y + dy, NameTop = NameTop + dy, DistRight = DistRight + dx,
        RowEdges = RowEdges?.Select(r => r with { Left = r.Left + dx, Right = r.Right + dx, Cap = r.Cap + dy }).ToArray(),
    };
}

public readonly record struct FinderRow(double Left, double Right, double Cap, bool LeftFound, bool RightFound);

public sealed class PlateFinder : IDisposable
{
    private readonly int _workWidth;
    private readonly int _workHeight;
    private readonly int _paddedWidth;
    private readonly int _paddedHeight;
    private readonly double _scaleX;
    private readonly double _scaleY;
    private readonly double _lineWork;
    private readonly PixelTensor _input;
    private readonly List<PixelConv> _layers = new();
    private readonly float[] _lut = new float[256];
    private readonly int[] _channels;
    private readonly int _headSpeed;
    private readonly int _headRows;
    private readonly int _headTop;
    private readonly int _headRight;
    private readonly int _headEdge;
    private readonly int _headEnd;
    private readonly Mat _small;
    private readonly FinderQuant? _quant;
    private byte[] _row = Array.Empty<byte>();

    public PlateFinder(FinderFile file, int width, int height, int windowHeight, QuantCalibration? calibration = null)
    {
        if (!Fits(file, width, height, windowHeight))
            throw new ArgumentException("the finder cannot read a picture of this size");
        _small = new Mat();
        Source = file;
        Width = width;
        Height = height;
        (_workWidth, _workHeight) = WorkSize(file, width, height, windowHeight);
        _paddedWidth = (_workWidth + file.PadMultiple - 1) / file.PadMultiple * file.PadMultiple;
        _paddedHeight = (_workHeight + file.PadMultiple - 1) / file.PadMultiple * file.PadMultiple;
        _scaleX = (double)width / _workWidth;
        _scaleY = (double)height / _workHeight;
        _lineWork = file.LineAt1440 * file.WorkScale;
        _input = new PixelTensor(file.Channels.Length, _paddedHeight, _paddedWidth, _paddedWidth);
        _channels = file.Channels.Select(c => Array.IndexOf(FinderFile.KnownChannels, c)).ToArray();
        _headSpeed = file.Head("sg");
        _headRows = file.Head("rows0");
        _headTop = file.Head("ntop");
        _headRight = file.Head("dright");
        _headEdge = file.Version == 3 ? file.Head("r1l") : -1;
        _headEnd = file.Version == 3 ? file.Head("endl") : -1;
        for (var v = 0; v < 256; v++)
            _lut[v] = (float)v * (float)file.InScale + (float)file.InOffset;
        foreach (var l in file.Layers)
            _layers.Add(new PixelConv(l.W, l.O, l.I, l.Kh, l.Kw, l.B, l.StrideY, l.StrideX, l.PadY, l.PadX, l.DilY, l.DilX, l.Relu, l.Residual));
        if (calibration is null)
            QuantNote = "no calibration";
        else if (!Avx2.IsSupported)
            QuantNote = "no AVX2";
        else
        {
            try
            {
                _quant = new FinderQuant(file, _paddedHeight, _paddedWidth, calibration.Clips, vector: true);
                QuantNote = "8-bit";
            }
            catch (ArgumentException ex)
            {
                QuantNote = ex.Message;
            }
        }
    }

    public bool Quantised => _quant is not null;

    public string QuantNote { get; } = "";

    public FinderFile Source { get; }

    public int Width { get; }

    public int Height { get; }

    public int LastPeaks { get; private set; }

    public static bool Fits(FinderFile file, int width, int height, int windowHeight)
    {
        if (width < 1 || height < 1 || windowHeight < 1)
            return false;
        var (workWidth, workHeight) = WorkSize(file, width, height, windowHeight);
        return workWidth >= 1 && workHeight >= 1 && workWidth <= width && workHeight <= height;
    }

    private static (int Width, int Height) WorkSize(FinderFile file, int width, int height, int windowHeight)
    {
        var factor = file.WorkScale * 1440.0 / windowHeight;
        return ((int)Math.Round(width * factor, MidpointRounding.ToEven), (int)Math.Round(height * factor, MidpointRounding.ToEven));
    }

    public List<FinderCandidate> Run(Mat image, double tau)
    {
        if (image.Cols != Width || image.Rows != Height || image.Channels() is not (3 or 4) || image.Depth() != MatType.CV_8U)
            throw new ArgumentException("the picture does not match the finder's size");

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

        return ReadOut(head, tau);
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
                byte b = _row[s], g = _row[s + 1], r = _row[s + 2];
                for (var k = 0; k < _channels.Length; k++)
                {
                    var value = _channels[k] switch
                    {
                        0 => b,
                        1 => g,
                        2 => r,
                        3 => Math.Max(b, Math.Max(g, r)),
                        _ => (byte)(Math.Max(b, Math.Max(g, r)) - Math.Min(b, Math.Min(g, r))),
                    };
                    data[_input.Idx(k, y, x)] = _lut[value];
                }
            }
        }
    }

    private List<FinderCandidate> ReadOut(PixelTensor head, double tau)
    {
        var file = Source;
        var peaks = new List<FinderCandidate>();
        int cellRows = head.H, cellColumns = head.W, reach = file.PeakKernel / 2;
        var threshold = (float)tau;
        for (var y = 0; y < cellRows; y++)
        {
            for (var x = 0; x < cellColumns; x++)
            {
                var score = Sigmoid(head.At(0, y, x));
                if (!(score >= threshold))
                    continue;
                var peak = true;
                for (var yy = Math.Max(0, y - reach); yy <= Math.Min(cellRows - 1, y + reach) && peak; yy++)
                {
                    for (var xx = Math.Max(0, x - reach); xx <= Math.Min(cellColumns - 1, x + reach); xx++)
                    {
                        if (Sigmoid(head.At(0, yy, xx)) > score)
                        {
                            peak = false;
                            break;
                        }
                    }
                }

                if (!peak)
                    continue;
                double w = Math.Exp(head.At(1, y, x)) * _lineWork, h = Math.Exp(head.At(2, y, x)) * _lineWork;
                double cx = (x + 0.5 + head.At(3, y, x)) * file.Stride, cy = (y + 0.5 + head.At(4, y, x)) * file.Stride;
                peaks.Add(new FinderCandidate(score, y, x, (cx - w / 2) * _scaleX, (cy - h / 2) * _scaleY, w * _scaleX, h * _scaleY, false, 0, double.NaN, double.NaN));
            }
        }

        LastPeaks = peaks.Count;

        peaks.Sort((p, q) => p.Score != q.Score ? q.Score.CompareTo(p.Score) : p.CellY != q.CellY ? p.CellY.CompareTo(q.CellY) : p.CellX.CompareTo(q.CellX));
        var kept = new List<FinderCandidate>();
        foreach (var c in peaks)
        {
            var drop = false;
            foreach (var k in kept)
            {
                if (Math.Abs((c.Y + c.H / 2) - (k.Y + k.H / 2)) - file.MergeDyLines * Math.Min(c.H, k.H) > 0)
                    continue;
                var overlap = Math.Min(c.X + c.W, k.X + k.W) - Math.Max(c.X, k.X);
                if (overlap >= file.MergeOverlap * Math.Min(c.W, k.W))
                {
                    drop = true;
                    break;
                }
            }

            if (!drop)
                kept.Add(c);
        }

        var hasHeads = _headSpeed >= 0 && _headRows >= 0 && _headTop >= 0 && _headRight >= 0;
        for (var i = 0; i < kept.Count; i++)
        {
            var c = kept[i];
            if (!hasHeads)
            {
                kept[i] = c with { SpeedGroup = c.W / c.H >= file.SgAspect };
                continue;
            }

            int cellY = c.CellY, cellX = c.CellX, rows = 0;
            for (var k = 1; k < 4; k++)
            {
                if (head.At(_headRows + k, cellY, cellX) > head.At(_headRows + rows, cellY, cellX))
                    rows = k;
            }

            var nameTop = rows > 0 ? c.Y - head.At(_headTop, cellY, cellX) * _lineWork * _scaleY : double.NaN;
            var distRight = c.X + c.W - Math.Max(0f, head.At(_headRight, cellY, cellX)) * _lineWork * _scaleX;
            kept[i] = c with { SpeedGroup = Sigmoid(head.At(_headSpeed, cellY, cellX)) >= (float)file.SgThreshold, Rows = rows, NameTop = nameTop, DistRight = distRight };
        }

        if (_headEdge >= 0 && _headEnd >= 0)
        {
            for (var i = 0; i < kept.Count; i++)
                kept[i] = kept[i] with { RowEdges = RowEdges(head, kept[i]) };
        }

        return kept;
    }

    private FinderRow[] RowEdges(PixelTensor head, FinderCandidate c)
    {
        int cellY = c.CellY, cellX = c.CellX;
        var line = _lineWork;
        var height = Math.Exp(head.At(2, cellY, cellX)) * line;
        double centre = (cellX + 0.5 + head.At(3, cellY, cellX)) * Source.Stride, top = (cellY + 0.5 + head.At(4, cellY, cellX)) * Source.Stride - height / 2;
        var rows = new FinderRow[c.Rows];
        for (var k = 0; k < c.Rows; k++)
        {
            var h0 = _headEdge + 3 * k;
            double left = centre - head.At(h0, cellY, cellX) * line, right = centre + head.At(h0 + 1, cellY, cellX) * line, cap = top - head.At(h0 + 2, cellY, cellX) * line;
            var (leftX, leftFound, leftCap) = EndSearch(head, _headEnd, _headEnd + 2, left, cap);
            var (rightX, rightFound, rightCap) = EndSearch(head, _headEnd + 1, _headEnd + 3, right, cap);
            var capTop = leftFound && rightFound ? (leftCap + rightCap) / 2 : leftFound ? leftCap : rightFound ? rightCap : cap;
            rows[k] = new FinderRow(leftX * _scaleX, rightX * _scaleX, capTop * _scaleY, leftFound, rightFound);
        }

        return rows;
    }

    private (double X, bool Found, double Cap) EndSearch(PixelTensor head, int headScore, int headDx, double x, double cap)
    {
        var file = Source;
        double line = _lineWork, stride = file.Stride, reachX = file.EndWinX * line, reachY = file.EndWinY * line, middle = cap + file.EndMid * line;
        int y0 = Math.Max(0, (int)Math.Floor((middle - reachY) / stride)), y1 = Math.Min(head.H - 1, (int)Math.Floor((middle + reachY) / stride));
        int x0 = Math.Max(0, (int)Math.Floor((x - reachX) / stride)), x1 = Math.Min(head.W - 1, (int)Math.Floor((x + reachX) / stride));
        var best = float.NaN;
        int bestY = -1, bestX = -1;
        for (var yy = y0; yy <= y1; yy++)
        {
            if (Math.Abs((yy + 0.5) * stride - middle) > reachY)
                continue;
            for (var xx = x0; xx <= x1; xx++)
            {
                if (Math.Abs((xx + 0.5) * stride - x) > reachX)
                    continue;
                var score = Sigmoid(head.At(headScore, yy, xx));
                if (bestY < 0 || score > best)
                {
                    best = score;
                    bestY = yy;
                    bestX = xx;
                }
            }
        }

        if (bestY < 0 || !((double)best >= file.EndTau))
            return (x, false, double.NaN);
        return ((bestX + 0.5) * stride + head.At(headDx, bestY, bestX) * line, true, (bestY + 0.5) * stride - head.At(_headEnd + 4, bestY, bestX) * line);
    }

    private static float Sigmoid(float logit) => 1f / (1f + MathF.Exp(-logit));

    public void Dispose() => _small.Dispose();
}
