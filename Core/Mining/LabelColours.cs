namespace Iris.Core.Mining;

public sealed class LabelColours
{
    private readonly MiningSettings _settings;
    private double _tb, _tg, _tr, _bb, _bg, _br;
    private double _publishedMs = double.NegativeInfinity;

    public LabelColours(MiningSettings settings, Bgr text, Bgr back)
    {
        _settings = settings;
        (_tb, _tg, _tr) = (text.B, text.G, text.R);
        (_bb, _bg, _br) = (back.B, back.G, back.R);
        Text = text;
        Back = back;
    }

    public Bgr Text { get; private set; }

    public Bgr Back { get; private set; }

    public bool Add(Bgr text, Bgr back, double nowMs)
    {
        var a = _settings.ColourBlend;
        _tb += a * (text.B - _tb);
        _tg += a * (text.G - _tg);
        _tr += a * (text.R - _tr);
        _bb += a * (back.B - _bb);
        _bg += a * (back.G - _bg);
        _br += a * (back.R - _br);
        if (nowMs - _publishedMs < _settings.ColourUpdateMs)
            return false;
        var newText = new Bgr(Byte(_tb), Byte(_tg), Byte(_tr));
        var newBack = Readable(newText, new Bgr(Byte(_bb), Byte(_bg), Byte(_br)), _settings.MinContrast);
        if (Distance(newText, Text) < _settings.ColourStep && Distance(newBack, Back) < _settings.ColourStep)
            return false;
        Text = newText;
        Back = newBack;
        _publishedMs = nowMs;
        return true;
    }

    public static Bgr Readable(Bgr text, Bgr back, double minRatio)
    {
        var lt = Luminance(text);
        for (var i = 0; i < 20; i++)
        {
            var lb = Luminance(back);
            if ((Math.Max(lt, lb) + 0.05) / (Math.Min(lt, lb) + 0.05) >= minRatio)
                return back;
            back = new Bgr((byte)(back.B * 0.8), (byte)(back.G * 0.8), (byte)(back.R * 0.8));
        }

        return back;
    }

    private static double Luminance(Bgr c)
    {
        static double Lin(byte v)
        {
            var s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
    }

    private static int Distance(Bgr a, Bgr b) => Math.Max(Math.Abs(a.B - b.B), Math.Max(Math.Abs(a.G - b.G), Math.Abs(a.R - b.R)));

    private static byte Byte(double v) => (byte)Math.Clamp(Math.Round(v), 0, 255);
}
