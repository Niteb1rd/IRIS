namespace Iris.Core.Detection;

public static class ShippedModels
{
    public const string FinderName = "finder-R9f";

    public const string ReaderName = "B2-x1";

    public const string MiningFinderName = "finder-MS1";

    public const string MiningReaderName = "reader-MN1";

    private const string FinderResource = "Iris.Core.Detection.finder-R9f.bin";
    private const string FinderCalibrationResource = "Iris.Core.Detection.finder-R9f-calib.json";
    private const string ReaderResource = "Iris.Core.Detection.reader-B2-x1.bin";
    private const string ReaderCalibrationResource = "Iris.Core.Detection.reader-B2-x1-calib.json";
    private const string MiningFinderResource = "Iris.Core.Detection.finder-MS1.bin";
    private const string MiningFinderCalibrationResource = "Iris.Core.Detection.finder-MS1-calib.json";
    private const string MiningReaderResource = "Iris.Core.Detection.reader-MN1.bin";
    private const string MiningReaderCalibrationResource = "Iris.Core.Detection.reader-MN1-calib.json";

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

    public static byte[] MiningFinderBytes() => Bytes(MiningFinderResource);

    public static byte[] MiningReaderBytes() => Bytes(MiningReaderResource);

    public static (FinderFile File, QuantCalibration Calibration) LoadMiningFinder()
    {
        var file = FinderFile.Load(MiningFinderBytes());
        if (!Mining.MiningFinder.IsMiningFile(file))
            throw new InvalidDataException("the shipped mining finder is not a signal finder");
        var json = Text(MiningFinderCalibrationResource);
        if (QuantCalibration.NamedFile(json) != "finder-MS1.bin")
            throw new InvalidDataException("the shipped mining finder's calibration names another file");
        return (file, QuantCalibration.Parse(json, file) with { FileName = "finder-MS1-calib.json" });
    }

    public static (Mining.MiningReaderFile File, QuantCalibration Calibration) LoadMiningReaderParts()
    {
        var file = Mining.MiningReaderFile.Load(MiningReaderBytes());
        var json = Text(MiningReaderCalibrationResource);
        if (QuantCalibration.NamedFile(json) != "reader-MN1.bin")
            throw new InvalidDataException("the shipped mining reader's calibration names another file");
        return (file, QuantCalibration.Parse(json, file.Layers.Select(l => l.Name).ToArray()) with { FileName = "reader-MN1-calib.json" });
    }

    public static Mining.MiningBoxReader LoadMiningReader()
    {
        var (file, calibration) = LoadMiningReaderParts();
        return new Mining.MiningBoxReader(file, calibration);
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
