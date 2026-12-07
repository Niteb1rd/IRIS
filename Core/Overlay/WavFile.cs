using System.Buffers.Binary;

namespace Iris.Core.Overlay;

public sealed class WavFile
{
    public const double MaxSeconds = 5.0;

    public const long MaxBytes = 32L * 1024 * 1024;

    private WavFile(double[] samples, int sampleRate)
    {
        Samples = samples;
        SampleRate = sampleRate;
    }

    public double[] Samples { get; }

    public int SampleRate { get; }

    public double Seconds => Samples.Length / (double)SampleRate;

    public byte[] Wav(double gain) => UiSounds.Wav(Samples, gain, SampleRate);

    public static WavFile? Read(ReadOnlySpan<byte> bytes, string fileName, out string? problem)
    {
        problem = null;
        if (bytes.Length < 12 || !bytes[..4].SequenceEqual("RIFF"u8) || !bytes.Slice(8, 4).SequenceEqual("WAVE"u8))
        {
            problem = $"{fileName} was not added: it is not a WAV file.";
            return null;
        }

        int format = 0, channels = 0, sampleRate = 0, bits = 0, blockAlign = 0;
        ReadOnlySpan<byte> data = default;
        var haveFormat = false;
        var haveData = false;
        var at = 12;
        while (at + 8 <= bytes.Length)
        {
            var id = bytes.Slice(at, 4);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(at + 4, 4));
            var body = at + 8;
            var length = (int)Math.Min(size, (uint)(bytes.Length - body));
            if (id.SequenceEqual("fmt "u8) && length >= 16)
            {
                var fmt = bytes.Slice(body, length);
                format = BinaryPrimitives.ReadUInt16LittleEndian(fmt);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(fmt[2..]);
                sampleRate = (int)BinaryPrimitives.ReadUInt32LittleEndian(fmt[4..]);
                blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(fmt[12..]);
                bits = BinaryPrimitives.ReadUInt16LittleEndian(fmt[14..]);
                if (format == 0xFFFE && length >= 26)
                    format = BinaryPrimitives.ReadUInt16LittleEndian(fmt[24..]);
                haveFormat = true;
            }
            else if (id.SequenceEqual("data"u8))
            {
                data = bytes.Slice(body, length);
                haveData = true;
            }
            at = body + (int)Math.Min(size + (size & 1), (uint)(bytes.Length - body));
        }

        if (!haveFormat || !haveData)
        {
            problem = $"{fileName} was not added: it is not a complete WAV file.";
            return null;
        }
        if (format != 1 || bits is not (8 or 16 or 24 or 32) || channels is < 1 or > 8 || sampleRate is < 8000 or > 192000 || blockAlign != channels * bits / 8)
        {
            problem = $"{fileName} was not added: only uncompressed PCM WAV files can be used.";
            return null;
        }

        var frames = data.Length / blockAlign;
        var seconds = frames / (double)sampleRate;
        if (seconds > MaxSeconds)
        {
            problem = string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"{fileName} was not added: it is {seconds:0.0} s long, and sounds can be up to {MaxSeconds:0} s (WAV only).");
            return null;
        }
        if (frames == 0)
        {
            problem = $"{fileName} was not added: it holds no sound.";
            return null;
        }

        var bytesPer = bits / 8;
        var samples = new double[frames];
        for (var f = 0; f < frames; f++)
        {
            var sum = 0.0;
            for (var c = 0; c < channels; c++)
                sum += Sample(data.Slice(f * blockAlign + c * bytesPer, bytesPer), bits);
            samples[f] = sum / channels;
        }
        return new WavFile(samples, sampleRate);
    }

    private static double Sample(ReadOnlySpan<byte> b, int bits) => bits switch
    {
        8 => (b[0] - 128) / 128.0,
        16 => BinaryPrimitives.ReadInt16LittleEndian(b) / 32768.0,
        24 => ((b[0] | (b[1] << 8) | ((sbyte)b[2] << 16))) / 8388608.0,
        _ => BinaryPrimitives.ReadInt32LittleEndian(b) / 2147483648.0,
    };
}
