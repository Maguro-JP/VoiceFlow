using VoiceFlow.Recognition;

namespace VoiceFlow.Core.Tests;

public class SpeechDetectorTests
{
    private const int Rate = TestSignals.SampleRate;
    private const int Frame = Rate * 30 / 1000;
    private const int Margin = Rate / 2;

    private static bool HoldsSpeech(float[] samples) => SpeechDetector.TryFindSpeech(samples, Rate, out _, out _);

    [Fact]
    public void Silence_holds_no_speech() => Assert.False(HoldsSpeech(TestSignals.Silence(3)));

    // From about -64 dB to -40 dB: a quiet room up to a noisy one. A single sample of such noise is
    // often louder than quiet speech, which is why one loud sample says nothing.
    [Theory]
    [InlineData(0.0006)]
    [InlineData(0.001)]
    [InlineData(0.002)]
    [InlineData(0.003)]
    [InlineData(0.006)]
    [InlineData(0.01)]
    public void Steady_noise_holds_no_speech(double rms)
    {
        foreach (var seconds in new[] { 1, 4, 30 })
        {
            for (var seed = 1; seed <= 5; seed++)
            {
                Assert.False(HoldsSpeech(TestSignals.Noise(seconds, rms, seed)), $"hiss, {seconds} s, seed {seed}");
                Assert.False(HoldsSpeech(TestSignals.LowNoise(seconds, rms, seed)), $"low noise, {seconds} s, seed {seed}");
            }
        }
    }

    [Fact]
    public void Steady_hum_holds_no_speech() => Assert.False(HoldsSpeech(TestSignals.Hum(4, 0.0056)));

    [Fact]
    public void Rumble_that_comes_and_goes_holds_no_speech()
    {
        // 20 Hz swelling to about -47 dB every two seconds, like wind or a hand on the desk. Its
        // swells rise and fall as syllables do, but it lies below the frequencies of a voice.
        var samples = new float[6 * Rate];
        for (var i = 0; i < samples.Length; i++)
        {
            var time = (double)i / Rate;
            var swell = 0.5 * (1 - Math.Cos(2 * Math.PI * 0.5 * time));
            samples[i] = (float)(0.006 * swell * Math.Sin(2 * Math.PI * 20 * time));
        }

        Assert.False(HoldsSpeech(samples));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1.5)]
    [InlineData(2.99)]
    public void A_single_click_holds_no_speech(double atSeconds)
    {
        for (var seed = 1; seed <= 5; seed++)
        {
            Assert.False(HoldsSpeech(TestSignals.Silence(3).WithClick(atSeconds, seed)), $"in silence, seed {seed}");
            Assert.False(
                HoldsSpeech(TestSignals.Noise(3, 0.0013, seed).WithClick(atSeconds, seed + 100)),
                $"in room noise, seed {seed}");
        }
    }

    // The quietest case is about -44 dB over the hiss of a quiet room.
    [Theory]
    [InlineData(0.006)]
    [InlineData(0.02)]
    [InlineData(0.1)]
    public void Speech_like_sound_is_found_with_its_margin(double rms)
    {
        var samples = TestSignals.Noise(4, 0.001, seed: 7).WithSpeechLikeSound(atSeconds: 1.5, seconds: 0.6, rms);

        Assert.True(SpeechDetector.TryFindSpeech(samples, Rate, out var start, out var length));
        AssertSurrounds(start, length, fromSeconds: 1.5, toSeconds: 2.1);
    }

    [Fact]
    public void Clicks_before_and_after_the_speech_are_left_out()
    {
        var samples = TestSignals.Noise(15, 0.001, seed: 3)
            .WithClick(0.2, seed: 11)
            .WithSpeechLikeSound(atSeconds: 6, seconds: 1.2, rms: 0.03)
            .WithClick(13, seed: 12);

        Assert.True(SpeechDetector.TryFindSpeech(samples, Rate, out var start, out var length));
        AssertSurrounds(start, length, fromSeconds: 6, toSeconds: 7.2);
    }

    [Fact]
    public void A_long_noisy_tail_is_cut_off()
    {
        var samples = TestSignals.Noise(30, 0.003, seed: 5).WithSpeechLikeSound(atSeconds: 1, seconds: 2, rms: 0.05);

        Assert.True(SpeechDetector.TryFindSpeech(samples, Rate, out var start, out var length));
        AssertSurrounds(start, length, fromSeconds: 1, toSeconds: 3);
    }

    [Fact]
    public void Speech_without_any_pause_is_found()
    {
        // Every frame is loud, so the recording offers no quiet moment to measure its noise from.
        var samples = TestSignals.UnbrokenVoice(3, 0.1);

        Assert.True(SpeechDetector.TryFindSpeech(samples, Rate, out var start, out var length));
        Assert.Equal((0, samples.Length), (start, length));
    }

    [Fact]
    public void Sound_barely_above_digital_silence_is_not_speech()
    {
        // Four times louder than its surroundings, yet far below anything a voice produces.
        var samples = TestSignals.Noise(3, 0.0001, seed: 9).WithSpeechLikeSound(atSeconds: 1, seconds: 0.6, rms: 0.0004);

        Assert.False(HoldsSpeech(samples));
    }

    [Fact]
    public void Margin_stops_at_the_ends_of_the_recording()
    {
        var samples = TestSignals.Noise(1.2, 0.001, seed: 4).WithSpeechLikeSound(atSeconds: 0.1, seconds: 1, rms: 0.05);

        Assert.True(SpeechDetector.TryFindSpeech(samples, Rate, out var start, out var length));
        Assert.Equal((0, samples.Length), (start, length));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(Frame - 1)]
    public void Recording_shorter_than_one_frame_holds_no_speech(int sampleCount)
    {
        var samples = TestSignals.UnbrokenVoice(1, 0.1)[..sampleCount];

        Assert.False(HoldsSpeech(samples));
    }

    [Fact]
    public void Range_is_counted_in_samples_of_the_given_rate()
    {
        var samples = TestSignals.Noise(4, 0.001, seed: 7).WithSpeechLikeSound(atSeconds: 1.5, seconds: 0.6, rms: 0.05);
        var halfRate = samples.Where((_, index) => index % 2 == 0).ToArray();

        Assert.True(SpeechDetector.TryFindSpeech(halfRate, Rate / 2, out var start, out var length));
        AssertSurrounds(start * 2, length * 2, fromSeconds: 1.5, toSeconds: 2.1);
    }

    // The tests below fix the measured numbers of the detector. Each recording is built frame by
    // frame, so the level of every 30 ms frame is known exactly.

    [Theory]
    [InlineData(4, false)]
    [InlineData(5, true)]
    public void Speech_needs_five_loud_frames_within_a_second(int loudFrames, bool expected)
    {
        var levels = new double[100];
        for (var i = 0; i < loudFrames; i++)
            levels[20 + i * 7] = 0.03;

        Assert.Equal(expected, HoldsSpeech(Frames(levels)));
    }

    [Fact]
    public void Five_loud_frames_spread_over_more_than_a_second_are_not_speech()
    {
        var levels = new double[100];
        for (var i = 0; i < 5; i++)
            levels[20 + i * 9] = 0.03;

        Assert.False(HoldsSpeech(Frames(levels)));
    }

    [Theory]
    [InlineData(2.5, false)]
    [InlineData(3.5, true)]
    public void Speech_must_be_three_times_as_loud_as_the_background(double timesLouder, bool expected)
    {
        var levels = Enumerable.Repeat(0.002, 100).ToArray();
        Array.Fill(levels, 0.002 * timesLouder, 40, 10);

        Assert.Equal(expected, HoldsSpeech(Frames(levels)));
    }

    [Theory]
    [InlineData(0.0012, false)]
    [InlineData(0.0018, true)]
    public void Sound_in_silence_must_reach_the_lowest_level_that_counts(double level, bool expected)
    {
        var levels = new double[100];
        Array.Fill(levels, level, 40, 10);

        Assert.Equal(expected, HoldsSpeech(Frames(levels)));
    }

    [Theory]
    [InlineData(0.018, false)]
    [InlineData(0.022, true)]
    public void Loud_background_never_demands_more_than_the_highest_level(double level, bool expected)
    {
        // Three times this background would be 0.03, which even clear speech often does not reach.
        var levels = Enumerable.Repeat(0.01, 100).ToArray();
        Array.Fill(levels, level, 40, 10);

        Assert.Equal(expected, HoldsSpeech(Frames(levels)));
    }

    [Fact]
    public void Background_is_measured_from_the_quietest_tenth_of_the_recording()
    {
        // Quiet speech fills 85 of 100 frames. The 15 frames without it are enough to tell them apart.
        var speech = Enumerable.Repeat(0.008, 100).ToArray();
        Array.Fill(speech, 0.001, 0, 15);
        Assert.True(HoldsSpeech(Frames(speech)));

        // Five frames of digital silence, as some devices deliver when they start, are too few to
        // count as the background: the steady noise after them is not speech.
        var noise = Enumerable.Repeat(0.003, 100).ToArray();
        Array.Fill(noise, 0, 0, 5);
        Assert.False(HoldsSpeech(Frames(noise)));
    }

    [Fact]
    public void Range_reaches_half_a_second_beyond_the_first_and_the_last_loud_frame()
    {
        var levels = new double[200];
        Array.Fill(levels, 0.03, 80, 20);

        Assert.True(SpeechDetector.TryFindSpeech(Frames(levels), Rate, out var start, out var length));
        Assert.Equal((80 * Frame - Margin, 100 * Frame + Margin), (start, start + length));
    }

    [Fact]
    public void Sample_rate_must_be_positive() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => SpeechDetector.TryFindSpeech(new float[Rate], 0, out _, out _));

    /// <summary>
    /// A 1 kHz tone with the given RMS level in each 30 ms frame. A frame holds a whole number of
    /// cycles, so the tone passes through zero wherever its level changes.
    /// </summary>
    private static float[] Frames(double[] levels)
    {
        var samples = new float[levels.Length * Frame];
        for (var i = 0; i < samples.Length; i++)
            samples[i] = (float)(levels[i / Frame] * Math.Sqrt(2) * Math.Sin(2 * Math.PI * 1000 * i / Rate));
        return samples;
    }

    /// <summary>
    /// The range must hold the whole sound, and reach at most the margin beyond it. One frame of slack
    /// is allowed because the range begins and ends on frame boundaries.
    /// </summary>
    private static void AssertSurrounds(int start, int length, double fromSeconds, double toSeconds)
    {
        var soundStart = (int)Math.Round(fromSeconds * Rate);
        var soundEnd = (int)Math.Round(toSeconds * Rate);
        Assert.InRange(start, soundStart - Margin - Frame, soundStart);
        Assert.InRange(start + length, soundEnd, soundEnd + Margin + Frame);
    }
}
