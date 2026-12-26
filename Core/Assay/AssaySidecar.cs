using System.Globalization;
using System.Text;

namespace Iris.Core.Assay;

public static class AssaySidecar
{
    public static string Json(AssayState state, AssayPanelRead read, int windowWidth, int windowHeight)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder(1024);
        sb.Append(inv, $"{{\"quality\":{state.Quality},\"window\":[{windowWidth},{windowHeight}]");
        sb.Append(inv, $",\"find\":{{\"score\":{Number(read.Find.Score)},\"cx\":{Number(read.Find.CentreX)},\"cy\":{Number(read.Find.CentreY)},\"bar\":{Number(read.Find.Bar)}}}");
        sb.Append(inv, $",\"pointScore\":{Number(read.PointScore)},\"residual\":{Number(read.Residual)}");
        if (read.Panel is { } panel)
        {
            sb.Append(inv, $",\"panel\":{{\"width\":{panel.Width},\"height\":{panel.Height},\"scale\":{Number(panel.Scale)},\"bar\":{Number(panel.Bar)},\"toScreen\":[");
            for (var i = 0; i < panel.ToScreen.Length; i++)
                sb.Append(i == 0 ? string.Empty : ",").Append(double.IsFinite(panel.ToScreen[i]) ? panel.ToScreen[i].ToString("R", inv) : "null");
            sb.Append("]}");
        }

        sb.Append(",\"fields\":[");
        for (var i = 0; i < read.Fields.Count; i++)
        {
            var field = read.Fields[i];
            sb.Append(i == 0 ? string.Empty : ",");
            sb.Append(inv, $"{{\"class\":{field.Box.Class},\"score\":{Number(field.Box.Score)},\"cx\":{Number(field.Box.CentreX)},\"cy\":{Number(field.Box.CentreY)}");
            sb.Append(inv, $",\"w\":{Number(field.Box.Width)},\"h\":{Number(field.Box.Height)}");
            if (field.Text is { } text)
                sb.Append(inv, $",\"text\":{Quoted(text)},\"margin\":{Number(field.Margin)}");
            sb.Append('}');
        }

        return sb.Append("]}").ToString();
    }

    private static string Number(double value) => double.IsFinite(value) ? value.ToString("0.###", CultureInfo.InvariantCulture) : "null";

    private static string Quoted(string text)
    {
        var sb = new StringBuilder(text.Length + 2).Append('"');
        foreach (var c in text)
        {
            if (c is '"' or '\\')
                sb.Append('\\').Append(c);
            else if (c < ' ')
                sb.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:x4}");
            else
                sb.Append(c);
        }

        return sb.Append('"').ToString();
    }
}
