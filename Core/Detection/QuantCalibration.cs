using System.Text.Json;

namespace Iris.Core.Detection;

public sealed record QuantCalibration(string FileName, IReadOnlyList<double> Clips)
{
    public const long MaxFileBytes = 1 << 20;

    public const double MinClip = 1e-3;

    public static string? NamedFile(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("file", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString() : null;
    }

    public static QuantCalibration Parse(string json, FinderFile finder) => Parse(json, finder.Layers.Select(l => l.Name).ToArray());

    public static QuantCalibration Parse(string json, IReadOnlyList<string> layers)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("layers", out var listed) || listed.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException("the calibration has no layers");
            var name = root.TryGetProperty("file", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString() ?? "" : "";
            var byIndex = new Dictionary<int, (string Name, double Max)>();
            foreach (var l in listed.EnumerateArray())
            {
                if (l.ValueKind != JsonValueKind.Object || !l.TryGetProperty("index", out var i) || i.ValueKind != JsonValueKind.Number || !i.TryGetInt32(out var index)
                    || !l.TryGetProperty("layer", out var n) || n.ValueKind != JsonValueKind.String
                    || !l.TryGetProperty("max", out var m) || m.ValueKind != JsonValueKind.Number || !m.TryGetDouble(out var max))
                    throw new InvalidDataException("a calibration layer lacks its index, name or max");
                if (!byIndex.TryAdd(index, (n.GetString() ?? "", max)))
                    throw new InvalidDataException("a calibration layer is listed twice");
            }

            if (layers.Count < 2)
                throw new InvalidDataException("the network has no layer to calibrate");
            var clips = new double[layers.Count - 1];
            for (var i = 0; i < clips.Length; i++)
            {
                if (!byIndex.TryGetValue(i, out var entry) || entry.Name != layers[i])
                    throw new InvalidDataException("the calibration does not match the network's layer " + layers[i]);
                if (!(entry.Max >= MinClip) || !double.IsFinite(entry.Max))
                    throw new InvalidDataException("the calibration's value for layer " + entry.Name + " is out of range");
                clips[i] = entry.Max;
            }

            return new QuantCalibration(name, clips);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("the calibration is not readable JSON", ex);
        }
    }
}
