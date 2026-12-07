namespace Iris.Core.Overlay;

public enum UiSound
{
    InteractiveOverlayOpen,

    InteractiveOverlayClose,

    DossierOpen,
}

public enum AlertSound
{
    Blip,
    DoubleBlip,
    LowPulse,
    Alert,
    Sonar,
    RadarContact,
    RadarSweep,
    AndroidBeep,
    ComputerBleep,
    TerminalAck,
    CommsHail,
    Proximity,
    MasterCaution,
    Klaxon,
    GeneralQuarters,
    RedAlert,
    SirenWail,
    Buzzer,
}

public static class UiSounds
{
    public const int SampleRate = 48000;

    public const double FullVolumePeak = 0.25;

    public const double CloseShare = 0.7;

    public static double[] Samples(UiSound sound) => sound switch
    {
        UiSound.InteractiveOverlayOpen => OverlayOpen(),
        UiSound.InteractiveOverlayClose => OverlayClose(),
        UiSound.DossierOpen => DossierOpen(),
        _ => throw new ArgumentOutOfRangeException(nameof(sound), sound, null),
    };

    public static byte[] Wav(UiSound sound, int volumePercent) => Wav(Samples(sound), Math.Clamp(volumePercent, 0, 100) / 100.0);

    public static double[] Samples(AlertSound sound)
    {
        var samples = sound switch
        {
            AlertSound.Blip => Blip(),
            AlertSound.DoubleBlip => DoubleBlip(),
            AlertSound.LowPulse => LowPulse(),
            AlertSound.Alert => AlertTone(),
            AlertSound.Sonar => Sonar(),
            AlertSound.RadarContact => RadarContact(),
            AlertSound.RadarSweep => RadarSweep(),
            AlertSound.AndroidBeep => AndroidBeep(),
            AlertSound.ComputerBleep => ComputerBleep(),
            AlertSound.TerminalAck => TerminalAck(),
            AlertSound.CommsHail => CommsHail(),
            AlertSound.Proximity => Proximity(),
            AlertSound.MasterCaution => MasterCaution(),
            AlertSound.Klaxon => Klaxon(),
            AlertSound.GeneralQuarters => GeneralQuarters(),
            AlertSound.RedAlert => RedAlert(),
            AlertSound.SirenWail => SirenWail(),
            AlertSound.Buzzer => Buzzer(),
            _ => throw new ArgumentOutOfRangeException(nameof(sound), sound, null),
        };
        var gain = FullVolumePeak / Peak(samples);
        for (var i = 0; i < samples.Length; i++)
            samples[i] *= gain;
        return samples;
    }

    public static string NameOf(AlertSound sound) => sound switch
    {
        AlertSound.DoubleBlip => "Double Blip",
        AlertSound.LowPulse => "Low Pulse",
        AlertSound.RadarContact => "Radar Contact",
        AlertSound.RadarSweep => "Radar Sweep",
        AlertSound.AndroidBeep => "Android Beep",
        AlertSound.ComputerBleep => "Computer Bleep",
        AlertSound.TerminalAck => "Terminal Ack",
        AlertSound.CommsHail => "Comms Hail",
        AlertSound.MasterCaution => "Master Caution",
        AlertSound.GeneralQuarters => "General Quarters",
        AlertSound.RedAlert => "Red Alert",
        AlertSound.SirenWail => "Siren Wail",
        _ => sound.ToString(),
    };

    public static double DurationMs(AlertSound sound) => Samples(sound).Length * 1000.0 / SampleRate;

    public static byte[] Wav(double[] samples, double gain, int sampleRate = SampleRate)
    {
        var dataBytes = samples.Length * 2;
        var wav = new byte[44 + dataBytes];
        using var stream = new MemoryStream(wav);
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(36 + dataBytes);
        writer.Write("WAVE"u8);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(sampleRate);
        writer.Write(sampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(dataBytes);
        foreach (var sample in samples)
            writer.Write((short)Math.Round(Math.Clamp(sample * gain, -1.0, 1.0) * short.MaxValue));
        return wav;
    }

    private static double[] OverlayOpen()
    {
        const double Whistle = 0.6;
        var whistle = new double[Count(0.55)];
        var rest = new double[whistle.Length];
        AddTo(whistle, 0, Times(Sweep(1500, 4200, 0.09), Envelope(Count(0.09), 0.003, 0.05)), 1);
        AddTo(whistle, Count(0.025), Times(Sweep(2250, 6300, 0.07), Envelope(Count(0.07), 0.003, 0.04)), 0.45);
        AddTo(rest, 0, Times(Tone(3700, rest.Length), Envelope(rest.Length, 0.02, 0.12)), 0.18);
        AddTo(rest, Count(0.04), Times(Shimmer(0.5, seed: 1, rate: 90), Envelope(Count(0.5), 0.05, 0.15)), 0.25);

        var full = new double[whistle.Length];
        for (var i = 0; i < full.Length; i++)
            full[i] = whistle[i] + rest[i];
        var gain = FullVolumePeak / Peak(full);
        var result = new double[whistle.Length];
        for (var i = 0; i < result.Length; i++)
            result[i] = (whistle[i] * Whistle + rest[i]) * gain;
        return result;
    }

    private static double[] OverlayClose()
    {
        var sound = new double[Count(0.42)];
        AddTo(sound, 0, Times(Sweep(1950, 1750, 0.08), Envelope(Count(0.08), 0.003, 0.03)), 1);
        AddTo(sound, 0, Times(Sweep(3900, 3500, 0.08), Envelope(Count(0.08), 0.003, 0.02)), 0.25);
        AddTo(sound, Count(0.075), Times(Sweep(1450, 1250, 0.16), Envelope(Count(0.16), 0.003, 0.06)), 0.85);
        AddTo(sound, Count(0.02), Times(Shimmer(0.3, seed: 3, rate: 50), Envelope(Count(0.3), 0.02, 0.08)), 0.06);
        var gain = CloseShare * Peak(OverlayOpen()) / Peak(sound);
        for (var i = 0; i < sound.Length; i++)
            sound[i] *= gain;
        return sound;
    }

    private static double[] DossierOpen()
    {
        var sound = new double[Count(0.3)];
        AddTo(sound, 0, Times(Tone(2600, Count(0.06)), Envelope(Count(0.06), 0.003, 0.025)), 1);
        AddTo(sound, Count(0.06), Times(Tone(3900, Count(0.09)), Envelope(Count(0.09), 0.003, 0.025)), 0.8);
        AddTo(sound, Count(0.07), Times(Shimmer(0.13, seed: 2, rate: 60), Envelope(Count(0.13), 0.01, 0.04)), 0.08);
        var gain = FullVolumePeak / Peak(sound);
        for (var i = 0; i < sound.Length; i++)
            sound[i] *= gain;
        return sound;
    }

    private static double[] Blip()
    {
        var sound = new double[Count(0.3)];
        AddTo(sound, 0, Times(Tone(1800, sound.Length), Envelope(sound.Length, 0.002, 0.06)), 1);
        AddTo(sound, 0, Times(Tone(3600, sound.Length), Envelope(sound.Length, 0.002, 0.03)), 0.3);
        return sound;
    }

    private static double[] DoubleBlip()
    {
        var sound = new double[Count(0.4)];
        foreach (var start in new[] { 0, Count(0.12) })
        {
            var length = sound.Length - start;
            AddTo(sound, start, Times(Tone(2200, length), Envelope(length, 0.002, 0.045)), 1);
            AddTo(sound, start, Times(Tone(4400, length), Envelope(length, 0.002, 0.02)), 0.25);
        }
        return sound;
    }

    private static double[] LowPulse()
    {
        var sound = new double[Count(0.5)];
        for (var n = 0; n < 3; n++)
        {
            var start = Count(0.15 * n);
            var length = Count(0.12);
            AddTo(sound, start, Times(Tone(320, length), Envelope(length, 0.006, 0.05)), 1);
            AddTo(sound, start, Times(Tone(640, length), Envelope(length, 0.006, 0.03)), 0.35);
        }
        return sound;
    }

    private static double[] AlertTone()
    {
        var sound = new double[Count(0.6)];
        for (var n = 0; n < 4; n++)
        {
            var length = Count(0.13);
            AddTo(sound, Count(0.15 * n), Times(Tone(n % 2 == 0 ? 1400 : 1000, length), Envelope(length, 0.004, 0.25)), 1);
        }
        return sound;
    }

    private static double[] Sonar()
    {
        var sound = new double[Count(1.4)];
        var pulse = Times(Wave(_ => 1200, 1.4, [1, 0.08]), Envelope(Count(1.4), 0.004, 0.3));
        AddTo(sound, 0, pulse, 1);
        AddTo(sound, Count(0.32), Times(Wave(_ => 1195, 1.0, [1]), Envelope(Count(1.0), 0.01, 0.22)), 0.22);
        return sound;
    }

    private static double[] RadarContact()
    {
        var sound = new double[Count(0.4)];
        AddTo(sound, 0, Times(Wave(_ => 2400, 0.12, [1, 0.2]), Envelope(Count(0.12), 0.002, 0.03)), 1);
        AddTo(sound, Count(0.12), Times(Wave(_ => 1800, 0.25, [1, 0.15]), Envelope(Count(0.25), 0.002, 0.05)), 0.45);
        return sound;
    }

    private static double[] RadarSweep()
    {
        var sound = new double[Count(0.7)];
        AddTo(sound, 0, Times(Sweep(300, 1500, 0.42), Gate(Count(0.42), 0.15, 0.08)), 0.35);
        AddTo(sound, Count(0.4), Times(Wave(_ => 2600, 0.3, [1, 0.2]), Envelope(Count(0.3), 0.002, 0.05)), 1);
        return sound;
    }

    private static double[] AndroidBeep()
    {
        var sound = new double[Count(0.5)];
        var starts = new[] { 700.0, 820, 760, 880, 800 };
        for (var n = 0; n < starts.Length; n++)
        {
            var f0 = starts[n];
            AddTo(sound, Count(0.1 * n), Times(Wave(t => f0 + 1500 * t, 0.06, Squareish), Gate(Count(0.06), 0.003, 0.01)), 1);
        }
        return sound;
    }

    private static double[] ComputerBleep()
    {
        var sound = new double[Count(0.4)];
        var notes = new[] { 880.0, 1320, 990, 1760, 1175, 1480 };
        for (var n = 0; n < notes.Length; n++)
        {
            var f = notes[n];
            AddTo(sound, Count(0.06 * n), Times(Wave(_ => f, 0.055, [1, 0, 0.3, 0, 0.15]), Gate(Count(0.055), 0.002, 0.008)), 1);
        }
        return sound;
    }

    private static double[] TerminalAck()
    {
        var sound = new double[Count(0.33)];
        var notes = new[] { 660.0, 880, 1320 };
        for (var n = 0; n < notes.Length; n++)
        {
            var f = notes[n];
            AddTo(sound, Count(0.1 * n), Times(Wave(_ => f, 0.07, Squareish), Gate(Count(0.07), 0.002, 0.01)), 1);
        }
        return sound;
    }

    private static double[] CommsHail()
    {
        var sound = new double[Count(0.45)];
        for (var n = 0; n < 4; n++)
        {
            var f = n % 2 == 0 ? 1600.0 : 1200.0;
            AddTo(sound, Count(0.11 * n), Times(Wave(_ => f, 0.09, [1, 0.25]), Gate(Count(0.09), 0.004, 0.015)), 1);
        }
        return sound;
    }

    private static double[] Proximity()
    {
        var sound = new double[Count(1.0)];
        foreach (var start in new[] { 0.0, 0.25, 0.45, 0.6, 0.72, 0.82, 0.9 })
            AddTo(sound, Count(start), Times(Wave(_ => 1000, 0.05, [1, 0.3]), Gate(Count(0.05), 0.003, 0.01)), 1);
        return sound;
    }

    private static double[] MasterCaution()
    {
        var sound = new double[Count(0.55)];
        for (var n = 0; n < 2; n++)
            AddTo(sound, Count(0.3 * n), Times(Wave(_ => 800, 0.2, Squareish), Gate(Count(0.2), 0.003, 0.01)), 1);
        return sound;
    }

    private static double[] Klaxon()
    {
        var sound = new double[Count(1.0)];
        AddTo(sound, 0, Times(Wave(t => 520 - 140 * Math.Min(1, t / 0.9), 0.95, Sawish), Gate(Count(0.95), 0.03, 0.08)), 1);
        return sound;
    }

    private static double[] GeneralQuarters()
    {
        var sound = new double[Count(1.2)];
        for (var n = 0; n < 4; n++)
        {
            var length = sound.Length - Count(0.22 * n);
            var strike = new double[length];
            foreach (var (ratio, level, decay) in new[] { (1.0, 1.0, 0.25), (2.76, 0.5, 0.12), (5.4, 0.3, 0.06), (8.93, 0.15, 0.03) })
                AddTo(strike, 0, Times(Tone(330 * ratio, length), Envelope(length, 0.001, decay)), level);
            AddTo(sound, Count(0.22 * n), strike, 1);
        }
        return sound;
    }

    private static double[] RedAlert()
    {
        var sound = new double[Count(0.9)];
        for (var n = 0; n < 2; n++)
            AddTo(sound, Count(0.45 * n), Times(Wave(t => 400 * Math.Pow(3, t / 0.4), 0.4, Squareish), Gate(Count(0.4), 0.02, 0.04)), 1);
        return sound;
    }

    private static double[] SirenWail()
    {
        var sound = new double[Count(1.3)];
        AddTo(sound, 0, Times(Wave(t => t < 0.6 ? 500 + 1000 * t : 1100 - 500 * Math.Min(1, (t - 0.6) / 0.6), 1.25, [1, 0.3, 0.1]), Gate(Count(1.25), 0.05, 0.15)), 1);
        return sound;
    }

    private static double[] Buzzer()
    {
        var sound = new double[Count(0.65)];
        for (var n = 0; n < 3; n++)
            AddTo(sound, Count(0.23 * n), Times(Wave(_ => 150, 0.15, Sawish), Gate(Count(0.15), 0.004, 0.01)), 1);
        return sound;
    }

    private static readonly double[] Squareish = [1, 0, 1 / 3.0, 0, 1 / 5.0, 0, 1 / 7.0, 0, 1 / 9.0];

    private static readonly double[] Sawish = [1, 1 / 2.0, 1 / 3.0, 1 / 4.0, 1 / 5.0, 1 / 6.0, 1 / 7.0, 1 / 8.0, 1 / 9.0, 1 / 10.0, 1 / 11.0, 1 / 12.0];

    private static double[] Wave(Func<double, double> frequency, double seconds, double[] harmonics)
    {
        var wave = new double[Count(seconds)];
        var phase = 0.0;
        for (var i = 0; i < wave.Length; i++)
        {
            var f = frequency(i / (double)SampleRate);
            phase += f / SampleRate;
            var value = 0.0;
            for (var h = 0; h < harmonics.Length; h++)
            {
                if (harmonics[h] != 0 && f * (h + 1) < 16000)
                    value += harmonics[h] * Math.Sin(2 * Math.PI * phase * (h + 1));
            }
            wave[i] = value;
        }
        return wave;
    }

    private static double[] Gate(int count, double attack, double release)
    {
        var gate = new double[count];
        for (var i = 0; i < count; i++)
        {
            var t = i / (double)SampleRate;
            var left = (count - i) / (double)SampleRate;
            gate[i] = Math.Min(1, Math.Min(t / attack, left / release));
        }
        return gate;
    }

    private static int Count(double seconds) => (int)(SampleRate * seconds);

    private static double[] Envelope(int count, double attack, double decay)
    {
        var envelope = new double[count];
        for (var i = 0; i < count; i++)
        {
            var t = i / (double)SampleRate;
            envelope[i] = Math.Min(1, t / attack) * Math.Exp(-t / decay);
        }
        return envelope;
    }

    private static double[] Sweep(double f0, double f1, double seconds)
    {
        var sweep = new double[Count(seconds)];
        var phase = 0.0;
        for (var i = 0; i < sweep.Length; i++)
        {
            phase += f0 * Math.Pow(f1 / f0, i / (double)SampleRate / seconds) / SampleRate;
            sweep[i] = Math.Sin(2 * Math.PI * phase);
        }
        return sweep;
    }

    private static double[] Tone(double frequency, int count)
    {
        var tone = new double[count];
        for (var i = 0; i < count; i++)
            tone[i] = Math.Sin(2 * Math.PI * frequency * i / SampleRate);
        return tone;
    }

    private static double[] Shimmer(double seconds, ulong seed, int rate)
    {
        var random = new SplitMix(seed);
        var shimmer = new double[Count(seconds)];
        var blip = Count(0.012);
        for (var k = 0; k < (int)(seconds * rate); k++)
        {
            var start = (int)random.Between(0, shimmer.Length - 2000);
            var frequency = random.Between(6000, 11000);
            var strength = random.Between(0.3, 1);
            for (var i = 0; i < blip && start + i < shimmer.Length; i++)
            {
                var t = i / (double)SampleRate;
                shimmer[start + i] += Math.Sin(2 * Math.PI * frequency * t) * Math.Exp(-t / 0.004) * strength;
            }
        }
        return shimmer;
    }

    private static double[] Times(double[] a, double[] b)
    {
        var product = new double[Math.Min(a.Length, b.Length)];
        for (var i = 0; i < product.Length; i++)
            product[i] = a[i] * b[i];
        return product;
    }

    private static void AddTo(double[] target, int offset, double[] part, double scale)
    {
        for (var i = 0; i < part.Length && offset + i < target.Length; i++)
            target[offset + i] += part[i] * scale;
    }

    private static double Peak(double[] samples)
    {
        var peak = 0.0;
        foreach (var sample in samples)
            peak = Math.Max(peak, Math.Abs(sample));
        return peak;
    }

    private struct SplitMix(ulong seed)
    {
        private ulong _state = seed;

        public double Between(double low, double high)
        {
            _state += 0x9E3779B97F4A7C15UL;
            var z = _state;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            z ^= z >> 31;
            return low + (z >> 11) * (1.0 / (1UL << 53)) * (high - low);
        }
    }
}
