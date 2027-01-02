namespace VoiceFlow.Recognition;

/// <summary>
/// Decides whether a recording holds speech and where it is. Whisper invents stock phrases when it is
/// given silence or steady noise, so a recording without speech must never reach it, and long quiet
/// stretches around the speech are cut off for the same reason.
/// </summary>
public static class SpeechDetector
{
    private const int FrameMilliseconds = 30;

    // Speech is a burst of energy inside about one second: at least 5 loud frames (150 ms) out of 33.
    // A single click fills one or two frames, and steady noise never rises above its own level.
    private const int WindowFrames = 33;
    private const int MinimumLoudFrames = 5;

    // A frame is loud when it reaches three times the recording's own noise floor, taken as its
    // 10th-percentile frame. The floor keeps an almost silent recording from promoting its own hiss,
    // and the cap keeps a recording without any pause from hiding its speech.
    private const int NoiseFloorPercentile = 10;
    private const double NoiseFloorRatio = 3;
    private const double LowestThreshold = 0.0015;
    private const double HighestThreshold = 0.02;

    // Kept on both sides of the speech so that soft word beginnings and endings survive.
    private const int MarginMilliseconds = 500;

    /// <summary>
    /// Returns false when the recording holds no speech. On true, [start, start + length) is the speech
    /// with a 500 ms margin on both sides.
    /// </summary>
    public static bool TryFindSpeech(ReadOnlySpan<float> samples, int sampleRate, out int start, out int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        start = 0;
        length = 0;

        var frameLength = (int)Math.Max(1, (long)sampleRate * FrameMilliseconds / 1000);
        var levels = MeasureFrames(samples, sampleRate, frameLength);
        if (levels.Length == 0)
            return false;

        var sorted = (double[])levels.Clone();
        Array.Sort(sorted);
        var noiseFloor = sorted[levels.Length * NoiseFloorPercentile / 100];
        var threshold = Math.Min(Math.Max(LowestThreshold, NoiseFloorRatio * noiseFloor), HighestThreshold);

        // loudBefore[i] is the number of loud frames among the first i frames.
        var loudBefore = new int[levels.Length + 1];
        for (var i = 0; i < levels.Length; i++)
            loudBefore[i + 1] = loudBefore[i] + (levels[i] >= threshold ? 1 : 0);

        // Speech begins at the first loud frame that opens a window with enough loud frames, and ends
        // at the last loud frame that closes one. Isolated clicks before or after it are left out.
        var first = -1;
        for (var i = 0; i < levels.Length && first < 0; i++)
        {
            var windowEnd = Math.Min(levels.Length, i + WindowFrames);
            if (levels[i] >= threshold && loudBefore[windowEnd] - loudBefore[i] >= MinimumLoudFrames)
                first = i;
        }

        if (first < 0)
            return false;

        var last = first;
        for (var i = levels.Length - 1; i > first; i--)
        {
            var windowStart = Math.Max(0, i + 1 - WindowFrames);
            if (levels[i] >= threshold && loudBefore[i + 1] - loudBefore[windowStart] >= MinimumLoudFrames)
            {
                last = i;
                break;
            }
        }

        var margin = (long)sampleRate * MarginMilliseconds / 1000;
        start = (int)Math.Max(0, (long)first * frameLength - margin);
        var end = (int)Math.Min(samples.Length, (long)(last + 1) * frameLength + margin);
        length = end - start;
        return true;
    }

    /// <summary>Root-mean-square level of each complete frame, after removing hum and rumble.</summary>
    private static double[] MeasureFrames(ReadOnlySpan<float> samples, int sampleRate, int frameLength)
    {
        // A first-order high-pass with a 1.5 ms time constant, about 100 Hz: y = k * (y + x - previous x).
        // k is 0.96 at 16 kHz, the rate the thresholds above were measured at.
        var timeConstant = sampleRate * 3.0 / 2000;
        var k = timeConstant / (timeConstant + 1);

        var levels = new double[samples.Length / frameLength];
        double filtered = 0;
        double previous = 0;
        for (var frame = 0; frame < levels.Length; frame++)
        {
            double energy = 0;
            foreach (var sample in samples.Slice(frame * frameLength, frameLength))
            {
                filtered = k * (filtered + sample - previous);
                previous = sample;
                energy += filtered * filtered;
            }

            levels[frame] = Math.Sqrt(energy / frameLength);
        }

        return levels;
    }
}
