namespace Iris.Core.Detection;

public static class ShippedModels
{
    public const string FinderName = "finder-R9f";

    public const string ReaderName = "B2-x1";

    public const string MiningFinderName = "finder-MF1";

    public const string MiningReaderName = "MB3-mining";

    public const string MiningCharset = "0123456789,";

    private const string FinderResource = "Iris.Core.Detection.finder-R9f.bin";
    private const string FinderCalibrationResource = "Iris.Core.Detection.finder-R9f-calib.json";
    private const string ReaderResource = "Iris.Core.Detection.reader-B2-x1.bin";
    private const string ReaderCalibrationResource = "Iris.Core.Detection.reader-B2-x1-calib.json";
    private const string MiningFinderResource = "Iris.Core.Detection.finder-MF1.bin";
    private const string MiningFinderCalibrationResource = "Iris.Core.Detection.finder-MF1-calib.json";
    private const string MiningReaderResource = "Iris.Core.Detection.reader-MB3-mining.bin";
    private const string MiningReaderCalibrationResource = "Iris.Core.Detection.reader-MB3-mining-calib.json";

    public static byte[] FinderBytes() => Bytes(FinderResource);

    public static (FinderFile File, string Name, QuantCalibration Calibration) LoadFinder()
    {
        var file = FinderFile.Load(FinderBytes());
        var json = Text(FinderCalibrationResource);
        if (QuantCalibration.NamedFile(json) != "finder-R9f.bin")
            throw new InvalidDataException("the shipped finder's calibration names another file");
        var calibration = QuantCalibration.Parse(json, file) with { FileName = "finder-R9f-calib.json" };
        return (file, FinderName, calibration);
    }

    public static PixelReader LoadReader()
    {
        var (file, calibration) = ReaderParts();
        var reader = new PixelReader(file, calibration);
        if (!reader.ReadsNames || !reader.ReadsDistances || !reader.Arithmetic.StartsWith("8-bit", StringComparison.Ordinal))
        {
            reader.Dispose();
            throw new InvalidDataException("the shipped reader does not read names and distances in 8-bit");
        }

        return reader;
    }

    public static void CheckReader() => ReaderParts();

    private static (PixelReaderFile File, QuantCalibration Calibration) ReaderParts()
    {
        var file = PixelReaderFile.Load(Bytes(ReaderResource));
        var json = Text(ReaderCalibrationResource);
        if (QuantCalibration.NamedFile(json) != "reader-B2-x1.bin")
            throw new InvalidDataException("the shipped reader's calibration names another file");
        return (file, QuantCalibration.Parse(json, file.Layers.Select(l => l.Name).ToArray()) with { FileName = "reader-B2-x1-calib.json" });
    }

    public static (FinderFile File, QuantCalibration Calibration) LoadMiningFinder()
    {
        var file = FinderFile.Load(Bytes(MiningFinderResource));
        if (!Mining.MiningFinder.IsMiningFile(file))
            throw new InvalidDataException("the shipped mining finder does not have the mining heads");
        var json = Text(MiningFinderCalibrationResource);
        if (QuantCalibration.NamedFile(json) != "finder-MF1.bin")
            throw new InvalidDataException("the shipped mining finder's calibration names another file");
        return (file, QuantCalibration.Parse(json, file) with { FileName = "finder-MF1-calib.json" });
    }

    public static PixelReader LoadMiningReader()
    {
        var file = PixelReaderFile.Load(Bytes(MiningReaderResource));
        if (file.Charset != MiningCharset)
            throw new InvalidDataException("the shipped mining reader does not read digits and commas");
        var json = Text(MiningReaderCalibrationResource);
        if (QuantCalibration.NamedFile(json) != "MB3-mining.bin")
            throw new InvalidDataException("the shipped mining reader's calibration names another file");
        var calibration = QuantCalibration.Parse(json, file.Layers.Select(l => l.Name).ToArray()) with { FileName = "reader-MB3-mining-calib.json" };
        return new PixelReader(file, calibration);
    }

    private static Stream Open(string name) =>
        typeof(ShippedModels).Assembly.GetManifestResourceStream(name) ?? throw new InvalidDataException("Embedded resource " + name + " is missing.");

    private static byte[] Bytes(string name)
    {
        using var stream = Open(name);
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    private static string Text(string name)
    {
        using var reader = new StreamReader(Open(name));
        return reader.ReadToEnd();
    }
}
