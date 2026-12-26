using System.Runtime.Intrinsics.X86;
using Iris.Core.Detection;
using Iris.Core.Mining;

namespace Iris.Core.Assay;

public sealed class AssayReader
{
    private readonly MiningReaderQuant _net;
    private readonly int[] _digits;

    public AssayReader(MiningReaderFile file, QuantCalibration calibration, bool? vector = null)
    {
        if (file.Version != 2)
            throw new ArgumentException("not an assay reader's file (version " + file.Version + ")");
        Characters = file.Characters;
        _digits = AssayText.DigitClasses(Characters);
        _net = new MiningReaderQuant(file, calibration.Clips, vector ?? Avx2.IsSupported);
    }

    public string Characters { get; }

    public PixelTensor? Logits(byte[] pixels, int channels, int width, int height, double start, double line, double unit) =>
        _net.Run(pixels, channels, width, height, start, line, unit);

    public AssayRead? Read(byte[] pixels, int channels, int width, int height, double start, double line, double unit) =>
        Logits(pixels, channels, width, height, start, line, unit) is { } logits ? AssayText.Read(AssayText.Decode(logits, default), Characters) : null;

    public AssayRead? ReadDigits(byte[] pixels, int channels, int width, int height, double start, double line, double unit) =>
        Logits(pixels, channels, width, height, start, line, unit) is { } logits ? AssayText.Read(AssayText.Decode(logits, _digits), Characters) : null;
}
