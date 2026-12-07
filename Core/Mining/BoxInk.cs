using System.Runtime.InteropServices;
using OpenCvSharp;

namespace Iris.Core.Mining;

public sealed class BoxInk(MiningSettings settings) : IDisposable
{
    private readonly Mat _canvas = new();
    private readonly Mat _grey = new();
    private byte[] _row = [];
    private readonly int[] _levels = new int[256];
    private int _refLooks;
    private double _refU, _refV, _refWeight, _refLength;
    private int? _refValue;

    public void Reset()
    {
        Relearn();
        _refValue = null;
    }

    private void Relearn()
    {
        _refLooks = 0;
        _refU = _refV = _refWeight = _refLength = 0.0;
    }

    public Point2d? Refine(Mat image, Rect region, BoxCorners corners, int? value)
    {
        if (value is { } v && v != _refValue)
        {
            if (_refValue is not null)
                Relearn();
            _refValue = v;
        }

        var box = corners.Offset(-region.X, -region.Y);
        var height = box.Height;
        var length = box.Length;
        if (image.Empty() || !(height >= 4.0) || !(length >= height) || !box.Inside(image.Cols, image.Rows))
            return null;

        const double unit = MiningBoxReader.LineUnit;
        const double margin = MiningBoxReader.CanvasMargin;
        var boxHeight = unit / MiningBoxReader.CapShare;
        var boxLength = boxHeight * length / height;
        if (_refLooks > 0 && Math.Abs(length / _refLength - 1.0) > settings.InkLengthChangeShare)
            Relearn();
        var centre0 = box.Centre;
        var lengthVector = new Point2d((box.TopRight.X + box.BottomRight.X - box.TopLeft.X - box.BottomLeft.X) / 2.0,
            (box.TopRight.Y + box.BottomRight.Y - box.TopLeft.Y - box.BottomLeft.Y) / 2.0);
        var heightVector = new Point2d((box.BottomLeft.X + box.BottomRight.X - box.TopLeft.X - box.TopRight.X) / 2.0,
            (box.BottomLeft.Y + box.BottomRight.Y - box.TopLeft.Y - box.TopRight.Y) / 2.0);
        var (cx, cy) = (margin + boxLength / 2.0, margin + boxHeight / 2.0);
        var (ax, ay) = (lengthVector.X / boxLength, lengthVector.Y / boxLength);
        var (bx, by) = (heightVector.X / boxHeight, heightVector.Y / boxHeight);
        Point2d ToImage(double x, double y) => new(centre0.X + (x - cx) * ax + (y - cy) * bx, centre0.Y + (x - cx) * ay + (y - cy) * by);
        using (var toImage = new Mat(2, 3, MatType.CV_64FC1))
        {
            toImage.Set(0, 0, ax);
            toImage.Set(0, 1, bx);
            toImage.Set(0, 2, centre0.X - cx * ax - cy * bx);
            toImage.Set(1, 0, ay);
            toImage.Set(1, 1, by);
            toImage.Set(1, 2, centre0.Y - cx * ay - cy * by);
            Cv2.WarpAffine(image, _canvas, toImage, new Size((int)Math.Ceiling(boxLength + 2 * margin), (int)Math.Ceiling(boxHeight + 2 * margin)),
                InterpolationFlags.Linear | InterpolationFlags.WarpInverseMap, BorderTypes.Replicate);
        }

        switch (_canvas.Channels())
        {
            case 4:
                Cv2.CvtColor(_canvas, _grey, ColorConversionCodes.BGRA2GRAY);
                break;
            case 3:
                Cv2.CvtColor(_canvas, _grey, ColorConversionCodes.BGR2GRAY);
                break;
            default:
                _canvas.CopyTo(_grey);
                break;
        }

        var capTop = margin + MiningBoxReader.CapTopShare * boxHeight;
        var x0 = Math.Max(0, (int)Math.Floor(margin + MiningBoxReader.InkLeftShare * boxHeight - 0.5 * unit));
        var x1 = Math.Min(_grey.Cols, (int)Math.Ceiling(margin + boxLength));
        var y0 = Math.Max(0, (int)Math.Floor(capTop - 0.5 * unit));
        var y1 = Math.Min(_grey.Rows, (int)Math.Ceiling(capTop + 1.5 * unit));
        if (x1 - x0 < 2 || y1 - y0 < 2)
            return null;
        if (_row.Length < _grey.Cols)
            _row = new byte[_grey.Cols];

        Array.Clear(_levels);
        for (var y = y0; y < y1; y++)
        {
            Marshal.Copy(_grey.Ptr(y), _row, 0, _grey.Cols);
            for (var x = x0; x < x1; x++)
                _levels[_row[x]]++;
        }

        var count = (x1 - x0) * (y1 - y0);
        double back = Level(count / 2);
        double text = Level(Math.Min(count - 1, (int)(count * 0.95)));
        if (text - back < settings.InkMinContrast)
            return null;
        var cut = (text + back) / 2.0;
        double sum = 0, su = 0, sv = 0;
        for (var y = y0; y < y1; y++)
        {
            Marshal.Copy(_grey.Ptr(y), _row, 0, _grey.Cols);
            for (var x = x0; x < x1; x++)
            {
                var w = Math.Clamp((_row[x] - cut) / (text - cut), 0.0, 1.0);
                if (w <= 0.0)
                    continue;
                sum += w;
                su += w * x;
                sv += w * y;
            }
        }

        if (!(sum > 0.0))
            return null;
        var u = su / sum;
        var v2 = sv / sum;
        var shareU = (u - margin) / boxLength;
        var shareV = (v2 - margin) / boxHeight;
        if (_refLooks < Math.Max(1, settings.InkRefLooks))
        {
            _refLooks++;
            _refU += (shareU - _refU) / _refLooks;
            _refV += (shareV - _refV) / _refLooks;
            _refWeight += (sum - _refWeight) / _refLooks;
            _refLength += (length - _refLength) / _refLooks;
            return null;
        }

        var share = sum / _refWeight;
        var limit = settings.InkMaxShiftLines * unit;
        var expectedU = margin + _refU * boxLength;
        var expectedV = margin + _refV * boxHeight;
        if (share < settings.InkWeightMinShare || share > settings.InkWeightMaxShare || Math.Abs(u - expectedU) > limit || Math.Abs(v2 - expectedV) > limit)
            return null;
        var found = ToImage(u, v2);
        var expected = ToImage(expectedU, expectedV);
        var centre = corners.Centre;
        return new Point2d(centre.X + found.X - expected.X, centre.Y + found.Y - expected.Y);
    }

    private int Level(int rank)
    {
        var seen = 0;
        for (var level = 0; level < _levels.Length; level++)
        {
            seen += _levels[level];
            if (seen > rank)
                return level;
        }

        return _levels.Length - 1;
    }

    public void Dispose()
    {
        _canvas.Dispose();
        _grey.Dispose();
    }
}
