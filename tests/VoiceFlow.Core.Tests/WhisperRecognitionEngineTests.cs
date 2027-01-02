using VoiceFlow.Recognition;

namespace VoiceFlow.Core.Tests;

public class WhisperRecognitionEngineTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Silence_yields_no_text_without_running_the_model()
    {
        // The model file is deliberately invalid: transcribing with it would throw.
        // No probe is passed, so the Whisper library that ships with the tests is loaded here as well.
        var model = CreateUnusableModel();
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
    public async Task Steady_noise_yields_no_text_without_running_the_model()
    {
        // About -50 dB. Nearly every block of it holds samples above the level of quiet speech.
        var noise = TestSignals.Noise(8, 0.003, seed: 21);
        Assert.Contains(noise, sample => Math.Abs(sample) >= 0.005f);

        Assert.Equal("", await TranscribeWithUnusableModelAsync(noise));
    }

    [Fact]
    public async Task Single_click_yields_no_text_without_running_the_model()
    {
        var click = TestSignals.Noise(3, 0.0013, seed: 22).WithClick(1.5, seed: 23);

        Assert.Equal("", await TranscribeWithUnusableModelAsync(click));
    }

    [Fact]
    public async Task Missing_model_is_reported_before_recording()
    {
        await using var engine = new WhisperRecognitionEngine("missing.bin", () => throw new Exception("must not record"));
        Assert.False(engine.IsAvailable);
        await Assert.ThrowsAsync<FileNotFoundException>(() => engine.StartAsync("ja-JP", null, default));
    }

    [Fact]
    public async Task Native_library_that_cannot_be_loaded_is_reported_before_recording()
    {
        var model = CreateUnusableModel();
        try
        {
            await using var engine = new WhisperRecognitionEngine(
                model,
                () => throw new Exception("must not record"),
                runtimeProbe: () => throw new DllNotFoundException("VCRUNTIME140.dll was not found."));

            var failure = await Assert.ThrowsAsync<VoiceFlowRecognitionException>(
                () => engine.StartAsync("ja-JP", null, default));

            Assert.Equal(VoiceFlowErrorReason.WhisperRuntimeMissing, failure.Reason);
            Assert.IsType<DllNotFoundException>(failure.InnerException);
            Assert.Contains("VCRUNTIME140.dll was not found.", failure.Message);
        }
        finally
        {
            File.Delete(model);
        }
    }

    [Fact]
    public async Task Native_library_is_probed_before_every_recording()
    {
        var model = CreateUnusableModel();
        try
        {
            var probes = 0;
            await using var engine = new WhisperRecognitionEngine(
                model, () => new FakeRecorder(new float[16000]), runtimeProbe: () => probes++);

            for (var recording = 1; recording <= 2; recording++)
            {
                await engine.StartAsync("ja-JP", null, default);
                Assert.Equal(recording, probes);
                Assert.Equal("", await engine.StopAsync(default));
            }
        }
        finally
        {
            File.Delete(model);
        }
    }

    [Fact]
    public async Task Model_that_cannot_be_loaded_does_not_fail_a_recording_without_speech()
    {
        var model = CreateUnusableModel();

        // The model disappears once recording has begun, so loading it in the background fails.
        var recorder = new FakeRecorder(TestSignals.Noise(2, 0.001, seed: 24)) { OnStart = () => File.Delete(model) };
        var engine = new WhisperRecognitionEngine(model, () => recorder, runtimeProbe: () => { });
        var errors = 0;
        engine.Error += (_, _) => errors++;

        await engine.StartAsync("ja-JP", null, default);
        Assert.False(File.Exists(model));
        Assert.Equal("", await engine.StopAsync(default).WaitAsync(Limit));
        await engine.DisposeAsync().AsTask().WaitAsync(Limit);

        Assert.Equal(0, errors);
        Assert.True(recorder.Disposed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Model_that_cannot_be_loaded_is_reported_when_there_is_speech(bool modelDisappears)
    {
        // Either the file vanishes while recording, or it stays and is not a model at all.
        var model = CreateUnusableModel();
        try
        {
            var speech = TestSignals.Noise(3, 0.001, seed: 25).WithSpeechLikeSound(atSeconds: 1, seconds: 1, rms: 0.05);
            var recorder = new FakeRecorder(speech)
            {
                OnStart = () =>
                {
                    if (modelDisappears)
                        File.Delete(model);
                },
            };
            await using var engine = new WhisperRecognitionEngine(model, () => recorder, runtimeProbe: () => { });
            var errors = new List<string>();
            var results = 0;
            engine.Error += (_, e) => errors.Add(e.Code);
            engine.FinalResult += (_, _) => results++;

            await engine.StartAsync("ja-JP", null, default);
            var failure = await Assert.ThrowsAnyAsync<Exception>(() => engine.StopAsync(default).WaitAsync(Limit));

            Assert.IsNotAssignableFrom<OperationCanceledException>(failure);
            Assert.IsNotType<TimeoutException>(failure);
            Assert.Equal(["whisper_transcription_failed"], errors);
            Assert.Equal(0, results);
            Assert.True(recorder.Disposed);
        }
        finally
        {
            File.Delete(model);
        }
    }

    [Fact]
    public async Task Capture_end_and_input_level_come_from_the_recorder()
    {
        var model = CreateUnusableModel();
        try
        {
            var recorder = new FakeRecorder(new float[16000]) { InputLevel = 0.25f };
            await using var engine = new WhisperRecognitionEngine(model, () => recorder, runtimeProbe: () => { });
            Assert.Equal(0f, engine.InputLevel);
            Assert.False(engine.CaptureEnded.IsCompleted);

            await engine.StartAsync("ja-JP", null, default);
            Assert.Equal(0.25f, engine.InputLevel);
            Assert.False(engine.CaptureEnded.IsCompleted);

            recorder.EndCapture(CaptureEndReason.DeviceLost);
            Assert.Equal(CaptureEndReason.DeviceLost, await engine.CaptureEnded.WaitAsync(Limit));

            // Stopping afterwards is the ordinary stop: it returns what the recorder kept.
            Assert.Equal("", await engine.StopAsync(default));
            Assert.Equal(0f, engine.InputLevel);
        }
        finally
        {
            File.Delete(model);
        }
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

    [RealSpeechFact]
    public async Task Transcribes_real_speech_from_a_wave_file_in_place_of_the_microphone()
    {
        await using var engine = new WhisperRecognitionEngine(
            RealSpeechFactAttribute.ModelPath, () => new WaveFileAudioRecorder(RealSpeechFactAttribute.WavPath));
        await engine.StartAsync("ja-JP", null, default);
        Assert.Contains(RealSpeechFactAttribute.Expected, await engine.StopAsync(default));
    }

    [RealSpeechFact]
    public async Task Noise_around_real_speech_adds_nothing_to_the_transcript()
    {
        var speech = RealSpeechFactAttribute.ReadSamples();
        var lead = TestSignals.Noise(5, 0.003, seed: 26);
        var tail = TestSignals.Noise(25, 0.003, seed: 27);

        var alone = await TranscribeAsync(speech);
        var surrounded = await TranscribeAsync([.. lead, .. speech, .. tail]);

        Assert.Contains(RealSpeechFactAttribute.Expected, alone);
        Assert.Equal(alone, surrounded);

        static async Task<string> TranscribeAsync(float[] samples)
        {
            await using var engine = new WhisperRecognitionEngine(
                RealSpeechFactAttribute.ModelPath, () => new FakeRecorder(samples));
            await engine.StartAsync("ja-JP", null, default);
            return await engine.StopAsync(default);
        }
    }

    [RealSpeechFact]
    public async Task Sounds_that_the_model_only_describes_yield_no_text()
    {
        // Key presses six times a second. So many in a row pass for speech, and the model answers
        // with a description in brackets, such as (拍手), instead of words.
        var typing = TestSignals.Noise(5, 0.0013, seed: 28);
        for (var press = 0; press < 29; press++)
            typing.WithClick(0.1 + press / 6.0, seed: 100 + press);
        Assert.True(SpeechDetector.TryFindSpeech(typing, TestSignals.SampleRate, out _, out _));

        await using var engine = new WhisperRecognitionEngine(
            RealSpeechFactAttribute.ModelPath, () => new FakeRecorder(typing));
        var shown = new List<string>();
        engine.PartialResult += (_, e) => shown.Add(e.Text);
        engine.FinalResult += (_, e) => shown.Add(e.Text);
        await engine.StartAsync("ja-JP", null, default);
        var text = await engine.StopAsync(default);

        // Whatever the model makes of the noise, a description alone is never passed on as dictation.
        Assert.False(TranscriptText.IsAnnotationOnly(text));
        Assert.DoesNotContain(shown, TranscriptText.IsAnnotationOnly);
    }

    /// <summary>
    /// Records the given samples with a model file that cannot transcribe. Any attempt to use the
    /// model throws, so a returned text proves that the recording never reached it.
    /// </summary>
    private static async Task<string> TranscribeWithUnusableModelAsync(float[] samples)
    {
        var model = CreateUnusableModel();
        try
        {
            var recorder = new FakeRecorder(samples);
            await using var engine = new WhisperRecognitionEngine(model, () => recorder, runtimeProbe: () => { });
            await engine.StartAsync("ja-JP", null, default);
            return await engine.StopAsync(default).WaitAsync(Limit);
        }
        finally
        {
            File.Delete(model);
        }
    }

    /// <summary>A file that begins like a model, so that recording starts, but holds nothing that can be loaded.</summary>
    internal static string CreateUnusableModel()
    {
        var path = Path.GetTempFileName();
        var content = new byte[1024 * 1024];
        "lmgg"u8.CopyTo(content);
        File.WriteAllBytes(path, content);
        return path;
    }

    [Fact]
    public async Task Model_of_another_size_than_expected_is_reported_before_recording()
    {
        var model = CreateUnusableModel();
        try
        {
            await using var engine = new WhisperRecognitionEngine(
                model,
                () => throw new Exception("must not record"),
                runtimeProbe: () => { },
                expectedModelSize: new FileInfo(model).Length + 1);

            var failure = await Assert.ThrowsAsync<VoiceFlowRecognitionException>(
                () => engine.StartAsync("ja-JP", null, default));

            Assert.Equal(VoiceFlowErrorReason.ModelInvalid, failure.Reason);
        }
        finally
        {
            File.Delete(model);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("lmg")]
    [InlineData("<html>")]
    [InlineData("lmgg and then cut off")]
    public async Task Damaged_model_is_reported_before_recording(string content)
    {
        var model = Path.GetTempFileName();
        try
        {
            File.WriteAllText(model, content);
            await using var engine = new WhisperRecognitionEngine(
                model,
                () => throw new Exception("must not record"),
                runtimeProbe: () => { });

            var failure = await Assert.ThrowsAsync<VoiceFlowRecognitionException>(
                () => engine.StartAsync("ja-JP", null, default));

            Assert.Equal(VoiceFlowErrorReason.ModelInvalid, failure.Reason);
        }
        finally
        {
            File.Delete(model);
        }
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

    internal static string ModelPath => Model!;
    internal static string WavPath => Wav!;

    internal static float[] ReadSamples()
    {
        var pcm = File.ReadAllBytes(Wav!).AsSpan(44);
        var samples = new float[pcm.Length / 2];
        for (var i = 0; i < samples.Length; i++)
            samples[i] = BitConverter.ToInt16(pcm[(i * 2)..]) / 32768f;
        return samples;
    }

    internal static WhisperRecognitionEngine CreateEngine()
    {
        var samples = ReadSamples();
        return new WhisperRecognitionEngine(Model!, () => new FakeRecorder(samples));
    }
}
