namespace VoiceFlow.Core.Tests;

/// <summary>
/// Synthetic 16 kHz recordings for tests. Everything is computed from fixed seeds, so a test sees the
/// same samples on every run.
/// </summary>
internal static class TestSignals
{
    public const int SampleRate = 16000;

    public static float[] Silence(double seconds) => new float[Count(seconds)];

    /// <summary>Hiss with the given RMS level, like a quiet room or the microphone's own noise.</summary>
    public static float[] Noise(double seconds, double rms, int seed)
    {
        var random = new Random(seed);
        var samples = new float[Count(seconds)];
        for (var i = 0; i < samples.Length; i++)
            samples[i] = (float)(rms * Gaussian(random));
        return samples;
    }

    /// <summary>Noise with its energy in the low frequencies, like ventilation or traffic.</summary>
    public static float[] LowNoise(double seconds, double rms, int seed)
    {
        var samples = Noise(seconds, 1, seed);
        double smoothed = 0;
        double energy = 0;
        for (var i = 0; i < samples.Length; i++)
        {
            smoothed += 0.05 * (samples[i] - smoothed);
            samples[i] = (float)smoothed;
            energy += smoothed * smoothed;
        }

        var gain = rms / Math.Sqrt(energy / samples.Length);
        for (var i = 0; i < samples.Length; i++)
            samples[i] = (float)(samples[i] * gain);
        return samples;
    }

    /// <summary>Mains hum: 50 Hz and its first harmonics at a constant level.</summary>
    public static float[] Hum(double seconds, double rms)
    {
        var samples = new float[Count(seconds)];
        var scale = rms / Math.Sqrt((1 + 0.25 + 0.09) / 2);
        for (var i = 0; i < samples.Length; i++)
        {
            var angle = 2 * Math.PI * 50 * i / SampleRate;
            samples[i] = (float)(scale * (Math.Sin(angle) + 0.5 * Math.Sin(2 * angle) + 0.3 * Math.Sin(3 * angle)));
        }

        return samples;
    }

    /// <summary>Adds a 25 ms burst that dies away at once, like a key press or a bump against the desk.</summary>
    public static float[] WithClick(this float[] samples, double atSeconds, int seed, double peak = 0.1)
    {
        var random = new Random(seed);
        var start = Count(atSeconds);
        for (var i = 0; i < 400 && start + i < samples.Length; i++)
            samples[start + i] += (float)(peak * Math.Exp(-i / 60.0) * Gaussian(random));
        return samples;
    }

    /// <summary>
    /// Adds a voiced sound that rises and falls five times a second, as syllables do: the harmonics of
    /// a 140 Hz tone. <paramref name="rms"/> is its level over the whole stretch.
    /// </summary>
    public static float[] WithSpeechLikeSound(this float[] samples, double atSeconds, double seconds, double rms)
    {
        var start = Count(atSeconds);
        var sound = new double[Math.Min(Count(seconds), samples.Length - start)];
        double energy = 0;
        for (var i = 0; i < sound.Length; i++)
        {
            var time = (double)i / SampleRate;
            sound[i] = Voice(time) * 0.5 * (1 - Math.Cos(2 * Math.PI * 5 * time));
            energy += sound[i] * sound[i];
        }

        var gain = rms / Math.Sqrt(energy / sound.Length);
        for (var i = 0; i < sound.Length; i++)
            samples[start + i] += (float)(gain * sound[i]);
        return samples;
    }

    /// <summary>A voiced sound that never pauses, at a constant level, for the whole duration.</summary>
    public static float[] UnbrokenVoice(double seconds, double rms)
    {
        var samples = new float[Count(seconds)];
        double energy = 0;
        for (var i = 0; i < samples.Length; i++)
        {
            samples[i] = (float)Voice((double)i / SampleRate);
            energy += samples[i] * samples[i];
        }

        var gain = rms / Math.Sqrt(energy / samples.Length);
        for (var i = 0; i < samples.Length; i++)
            samples[i] = (float)(samples[i] * gain);
        return samples;
    }

    private static int Count(double seconds) => (int)Math.Round(seconds * SampleRate);

    private static double Voice(double time)
    {
        var voice = 0.0;
        for (var harmonic = 1; harmonic <= 8; harmonic++)
            voice += Math.Sin(2 * Math.PI * 140 * harmonic * time) / harmonic;
        return voice;
    }

    private static double Gaussian(Random random) =>
        Math.Sqrt(-2 * Math.Log(1 - random.NextDouble())) * Math.Cos(2 * Math.PI * random.NextDouble());
}
