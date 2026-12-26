using Iris.Core.Detection;

namespace Iris.Core.Assay;

public readonly record struct AssayPicture(byte[] Pixels, int Stride, int Channels, int Width, int Height);

public interface IAssayPictures
{
    int Width { get; }

    int Height { get; }

    AssayPicture Reduced(int height);

    AssayPicture Resized((int X, int Y, int Width, int Height) rect, int width, int height);

    AssayPicture Warped(double[] toScreen, int width, int height);
}

public enum AssayReads
{
    Alarm,
    All,
}

public sealed record AssayPanelRead(
    AssayFind Find, IReadOnlyList<AssayKeypoint> Points, double PointScore, AssayPanel? Panel, double Residual, IReadOnlyList<AssayField> Fields)
{
    public double Bar => (Side(Points[5], Points[4]) + Side(Points[6], Points[7])) / 2.0;

    private static double Side(AssayKeypoint a, AssayKeypoint b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}

public sealed class AssayChain
{
    private readonly AssayNet _finder, _points, _fields;
    private readonly AssayReader _text, _first, _second;
    private byte[] _crop = Array.Empty<byte>();

    public AssayChain(AssayNet finder, AssayNet points, AssayNet fields, AssayReader text, AssayReader firstNumbers, AssayReader secondNumbers, AssaySettings? settings = null)
    {
        if (!finder.File.Heads.Split(',').SequenceEqual(FinderFile.AssayFinderHeads) || !points.File.Heads.Split(',').SequenceEqual(FinderFile.AssayPointHeads)
            || !fields.File.Heads.Split(',').SequenceEqual(FinderFile.AssayFieldHeads))
            throw new ArgumentException("the assay chain's networks are not the finder, the point finder and the field finder");
        (_finder, _points, _fields, _text, _first, _second) = (finder, points, fields, text, firstNumbers, secondNumbers);
        Settings = settings ?? AssaySettings.Default;
    }

    public const double LeastFindBar = 1.0;

    public AssaySettings Settings { get; }

    public List<AssayPanelRead> Look(IAssayPictures pictures, AssayReads reads, double leastBar = 0.0)
    {
        var panels = new List<AssayPanelRead>();
        var s = Settings;
        if (pictures.Height < s.FinderHeight || pictures.Width < 1)
            return panels;
        var small = pictures.Reduced(s.FinderHeight);
        var head = _finder.Run(small.Pixels, small.Stride, small.Channels, small.Width, small.Height);
        var finds = AssayDecode.Finds(head, _finder.StrideY, _finder.StrideX, _finder.File.LineAt1440, pictures.Height / (double)s.FinderHeight, s.FinderTau, s.MostFinds);
        foreach (var find in finds)
        {
            if (!(find.Bar >= LeastFindBar && find.Bar <= s.MostBarShare * pictures.Height))
                continue;
            var rect = AssayFrame.PointRect(find.CentreX, find.CentreY, find.Bar);
            var crop = pictures.Resized(rect, AssayFrame.PointCropWidth, AssayFrame.PointCropHeight);
            var inCrop = AssayDecode.Points(_points.Run(crop.Pixels, crop.Stride, crop.Channels, crop.Width, crop.Height), _points.StrideY, _points.StrideX);
            var points = new AssayKeypoint[inCrop.Length];
            var screen = new AssayPoint[inCrop.Length];
            var least = double.PositiveInfinity;
            for (var i = 0; i < inCrop.Length; i++)
            {
                screen[i] = AssayFrame.FromPointCrop(inCrop[i].X, inCrop[i].Y, rect);
                points[i] = new AssayKeypoint(screen[i].X, screen[i].Y, inCrop[i].Score);
                least = Math.Min(least, inCrop[i].Score);
            }

            var panel = AssayFrame.Fit(screen);
            var residual = panel is null ? double.NaN : AssayFrame.Residual(screen, panel);
            if (panel is not null && (long)panel.Width * panel.Height > s.MostPanelPixels)
                panel = null;
            var fields = panel is not null && least >= s.PointTau && panel.Bar >= leastBar ? Fields(pictures, panel, reads) : new List<AssayField>();
            panels.Add(new AssayPanelRead(find, points, least, panel, residual, fields));
        }

        return panels;
    }

    private List<AssayField> Fields(IAssayPictures pictures, AssayPanel panel, AssayReads reads)
    {
        var s = Settings;
        var straight = pictures.Warped(panel.ToScreen, panel.Width, panel.Height);
        var head = _fields.Run(straight.Pixels, straight.Stride, straight.Channels, straight.Width, straight.Height);
        var boxes = AssayDecode.Fields(head, _fields.StrideY, _fields.StrideX, _fields.File.LineAt1440, s.FieldTau);
        var order = new int[boxes.Count];
        for (var i = 0; i < order.Length; i++)
            order[i] = i;
        Array.Sort(order, (a, b) =>
        {
            var by = boxes[a].CentreY.CompareTo(boxes[b].CentreY);
            return by != 0 ? by : a.CompareTo(b);
        });
        var fields = new List<AssayField>(boxes.Count);
        foreach (var i in order)
        {
            var box = boxes[i];
            var quality = box.Class == AssayDecode.Quality;
            if (!quality && reads == AssayReads.Alarm && box.Class != AssayDecode.Heading)
            {
                fields.Add(new AssayField(box, null, 0.0));
                continue;
            }

            var crop = AssayFrame.CropOf(panel, box.CentreX, box.CentreY, box.Width, box.Height);
            if (!double.IsFinite(crop.Unit) || !(crop.Unit > 0) || crop.Width > s.MostCropWidth || crop.Height > s.MostCropHeight)
            {
                fields.Add(new AssayField(box, null, 0.0));
                continue;
            }

            var cut = pictures.Warped(crop.ToScreen, crop.Width, crop.Height);
            var bytes = Tight(cut);
            AssayRead? read;
            if (quality)
            {
                var a = _first.ReadDigits(bytes, cut.Channels, cut.Width, cut.Height, crop.Start, crop.Line, crop.Unit);
                var b = _second.ReadDigits(bytes, cut.Channels, cut.Width, cut.Height, crop.Start, crop.Line, crop.Unit);
                read = a is null || b is null ? null : AssayRules.Merge(a.Value, b.Value);
            }
            else
                read = _text.Read(bytes, cut.Channels, cut.Width, cut.Height, crop.Start, crop.Line, crop.Unit);

            fields.Add(read is { } r ? new AssayField(box, r.Text, r.Margin) : new AssayField(box, null, 0.0));
        }

        return fields;
    }

    private byte[] Tight(AssayPicture picture)
    {
        var rowBytes = picture.Width * picture.Channels;
        if (picture.Stride == rowBytes)
            return picture.Pixels;
        if (_crop.Length < rowBytes * picture.Height)
            _crop = new byte[rowBytes * picture.Height];
        for (var y = 0; y < picture.Height; y++)
            Buffer.BlockCopy(picture.Pixels, y * picture.Stride, _crop, y * rowBytes, rowBytes);
        return _crop;
    }
}
