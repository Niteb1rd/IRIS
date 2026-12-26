using System.Runtime.InteropServices;
using OpenCvSharp;

namespace Iris.Core.Assay;

public sealed class AssayMatPictures : IAssayPictures, IDisposable
{
    private readonly Mat _made = new(), _bordered = new();
    private Mat? _image;
    private byte[] _bytes = Array.Empty<byte>();

    public void Use(Mat image)
    {
        if (image.Empty() || image.Depth() != MatType.CV_8U || image.Channels() is not (3 or 4))
            throw new ArgumentException("the assay chain reads a BGR or BGRA picture of bytes");
        _image = image;
    }

    public int Width => Image.Cols;

    public int Height => Image.Rows;

    private Mat Image => _image ?? throw new InvalidOperationException("no picture was given");

    public AssayPicture Reduced(int height)
    {
        var width = Math.Max((int)Math.Round(Width * (double)height / Height, MidpointRounding.ToEven), 1);
        Cv2.Resize(Image, _made, new Size(width, height), 0, 0, InterpolationFlags.Area);
        return Bytes(_made);
    }

    public AssayPicture Resized((int X, int Y, int Width, int Height) rect, int width, int height)
    {
        var image = Image;
        int x0 = Math.Clamp(rect.X, 0, image.Cols - 1), x1 = Math.Clamp(rect.X + rect.Width - 1, 0, image.Cols - 1);
        int y0 = Math.Clamp(rect.Y, 0, image.Rows - 1), y1 = Math.Clamp(rect.Y + rect.Height - 1, 0, image.Rows - 1);
        int innerWidth = x1 - x0 + 1, innerHeight = y1 - y0 + 1;
        int left = Math.Clamp(x0 - rect.X, 0, rect.Width - innerWidth), top = Math.Clamp(y0 - rect.Y, 0, rect.Height - innerHeight);
        using var part = new Mat(image, new Rect(x0, y0, innerWidth, innerHeight));
        var source = part;
        if (innerWidth != rect.Width || innerHeight != rect.Height)
        {
            Cv2.CopyMakeBorder(part, _bordered, top, rect.Height - innerHeight - top, left, rect.Width - innerWidth - left, BorderTypes.Replicate | BorderTypes.Isolated);
            source = _bordered;
        }

        Cv2.Resize(source, _made, new Size(width, height), 0, 0, rect.Width > width ? InterpolationFlags.Area : InterpolationFlags.Linear);
        return Bytes(_made);
    }

    public AssayPicture Warped(double[] toScreen, int width, int height) => Bytes(WarpedMat(toScreen, width, height));

    public Mat WarpedMat(double[] toScreen, int width, int height)
    {
        using var map = new Mat(3, 3, MatType.CV_64FC1);
        for (var r = 0; r < 3; r++)
        {
            for (var c = 0; c < 3; c++)
                map.Set(r, c, toScreen[3 * r + c]);
        }

        Cv2.WarpPerspective(Image, _made, map, new Size(width, height), InterpolationFlags.Linear | InterpolationFlags.WarpInverseMap, BorderTypes.Replicate);
        return _made;
    }

    public void Dispose()
    {
        _made.Dispose();
        _bordered.Dispose();
    }

    private AssayPicture Bytes(Mat made)
    {
        int width = made.Cols, height = made.Rows, channels = made.Channels();
        var rowBytes = width * channels;
        if (_bytes.Length < rowBytes * height)
            _bytes = new byte[rowBytes * height];
        for (var y = 0; y < height; y++)
            Marshal.Copy(made.Ptr(y), _bytes, y * rowBytes, rowBytes);
        return new AssayPicture(_bytes, rowBytes, channels, width, height);
    }
}
