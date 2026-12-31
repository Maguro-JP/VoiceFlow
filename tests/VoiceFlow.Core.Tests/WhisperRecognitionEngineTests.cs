using VoiceFlow.Recognition;

namespace VoiceFlow.Core.Tests;

public class WhisperRecognitionEngineTests
{
    [Fact]
    public async Task Silence_yields_no_text_without_running_the_model()
    {
        // The model file is deliberately invalid: loading it would throw.
        var model = Path.GetTempFileName();
        try
        {
            var recorder = new FakeRecorder(new float[32000]);
            await using var engine = new WhisperRecognitionEngine(model, () => recorder);
            await engine.StartAsync("ja-JP", null, default);
            Assert.Equal("", await engine.StopAsync(default));
            Assert.True(recorder.Disposed);
        }
        finally
        {
            File.Delete(model);
        }
    }

    [Fact]
    public async Task Missing_model_is_reported_before_recording()
    {
        await using var engine = new WhisperRecognitionEngine("missing.bin", () => throw new Exception("must not record"));
        Assert.False(engine.IsAvailable);
        await Assert.ThrowsAsync<FileNotFoundException>(() => engine.StartAsync("ja-JP", null, default));
    }

    // Real speech checks. They need the model and a 16 kHz mono 16-bit WAV, so they run only when configured.
    [RealSpeechFact]
    public async Task Transcribes_real_speech()
    {
        await using var engine = RealSpeechFactAttribute.CreateEngine();
        await engine.StartAsync("ja-JP", null, default);
        var text = await engine.StopAsync(default);
        Assert.Contains(RealSpeechFactAttribute.Expected, text);
    }

    [RealSpeechFact]
    public async Task Vocabulary_is_accepted_with_real_speech()
    {
        await using var engine = RealSpeechFactAttribute.CreateEngine();
        await engine.StartAsync("ja-JP", ["VoiceFlow", RealSpeechFactAttribute.Expected], default);
        Assert.Contains(RealSpeechFactAttribute.Expected, await engine.StopAsync(default));
    }

    [RealSpeechFact]
    public async Task Real_transcription_can_be_cancelled()
    {
        await using var engine = RealSpeechFactAttribute.CreateEngine();
        await engine.StartAsync("ja-JP", null, default);
        using var cancellation = new CancellationTokenSource(500);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => engine.StopAsync(cancellation.Token));
    }
}

public sealed class RealSpeechFactAttribute : FactAttribute
{
    private static string? Model => Environment.GetEnvironmentVariable("VOICEFLOW_WHISPER_MODEL_PATH");
    private static string? Wav => Environment.GetEnvironmentVariable("VOICEFLOW_TEST_WAV");
    public static string Expected => Environment.GetEnvironmentVariable("VOICEFLOW_TEST_EXPECTED") ?? "";

    public RealSpeechFactAttribute()
    {
        if (!File.Exists(Model) || !File.Exists(Wav) || Expected.Length == 0)
            Skip = "Set VOICEFLOW_WHISPER_MODEL_PATH, VOICEFLOW_TEST_WAV and VOICEFLOW_TEST_EXPECTED to run.";
    }

    internal static WhisperRecognitionEngine CreateEngine()
    {
        var pcm = File.ReadAllBytes(Wav!).AsSpan(44);
        var samples = new float[pcm.Length / 2];
        for (var i = 0; i < samples.Length; i++)
            samples[i] = BitConverter.ToInt16(pcm[(i * 2)..]) / 32768f;
        return new WhisperRecognitionEngine(Model!, () => new FakeRecorder(samples));
    }
}
