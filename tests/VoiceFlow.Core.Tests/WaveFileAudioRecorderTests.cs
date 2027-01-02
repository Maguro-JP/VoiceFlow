using System.Buffers.Binary;
using System.Text;
using VoiceFlow.Recognition;

namespace VoiceFlow.Core.Tests;

public sealed class WaveFileAudioRecorderTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("VoiceFlow.Tests.").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task Stop_returns_the_whole_file_however_soon_it_is_called()
    {
        var path = Write(Wave([0, 16384, -32768, 32767, -1]));
        await using var recorder = new WaveFileAudioRecorder(path);

        recorder.Start();
        var samples = await recorder.StopAsync();

        Assert.Equal([0f, 0.5f, -1f, 32767 / 32768f, -1 / 32768f], samples);
    }

    [Fact]
    public async Task Chunks_other_than_the_format_and_the_audio_are_skipped()
    {
        // The first extra chunk has an odd length, so one padding byte follows it.
        var path = Write(Wave([100, -200, 300], beforeFormat: Chunk("LIST", new byte[5]), beforeData: Chunk("fact", new byte[4])));
        await using var recorder = new WaveFileAudioRecorder(path);

        recorder.Start();
        var samples = await recorder.StopAsync();

        Assert.Equal([100 / 32768f, -200 / 32768f, 300 / 32768f], samples);
    }

    [Fact]
    public async Task Audio_length_that_runs_past_the_end_of_the_file_is_read_as_far_as_it_goes()
    {
        var path = Write(Wave([1000, 2000], declaredAudioBytes: uint.MaxValue));
        await using var recorder = new WaveFileAudioRecorder(path);

        recorder.Start();
        var samples = await recorder.StopAsync();

        Assert.Equal([1000 / 32768f, 2000 / 32768f], samples);
    }

    [Fact]
    public async Task Input_level_follows_the_file_as_time_passes()
    {
        // 100 ms at a quarter of full scale, 100 ms at half, then 50 ms at full scale.
        var audio = new short[1600 + 1600 + 800];
        audio.AsSpan(0, 1600).Fill(8192);
        audio.AsSpan(1600, 1600).Fill(-16384);
        audio.AsSpan(3200, 800).Fill(-32768);
        var clock = new ManualClock();
        await using var recorder = new WaveFileAudioRecorder(Write(Wave(audio)), clock);
        Assert.Equal(0f, recorder.InputLevel);

        recorder.Start();
        Assert.Equal(0f, recorder.InputLevel);
        clock.Advance(TimeSpan.FromMilliseconds(99));
        Assert.Equal(0f, recorder.InputLevel);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(0.25f, recorder.InputLevel);
        clock.Advance(TimeSpan.FromMilliseconds(150));
        Assert.Equal(0.5f, recorder.InputLevel);
        clock.Advance(TimeSpan.FromMilliseconds(50));
        Assert.Equal(1f, recorder.InputLevel);

        // The file has been played to its end, but nothing ends the recording except the caller.
        clock.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(0f, recorder.InputLevel);
        Assert.False(recorder.Ended.IsCompleted);
        Assert.Equal(audio.Length, (await recorder.StopAsync()).Length);
        Assert.Equal(0f, recorder.InputLevel);
        Assert.False(recorder.Ended.IsCompleted);
    }

    [Fact]
    public async Task Missing_file_is_reported_as_an_unusable_microphone()
    {
        var path = Path.Combine(_directory, "missing.wav");
        await using var recorder = new WaveFileAudioRecorder(path);

        var failure = Assert.Throws<VoiceFlowRecognitionException>(recorder.Start);

        Assert.Equal(VoiceFlowErrorReason.MicrophoneUnavailable, failure.Reason);
        Assert.Contains(path, failure.Message);
        Assert.IsType<FileNotFoundException>(failure.InnerException);
        Assert.Empty(await recorder.StopAsync());
    }

    [Theory]
    [InlineData(44100, 1, 16, 1, "44100 Hz")]
    [InlineData(16000, 2, 16, 1, "2-channel")]
    [InlineData(16000, 1, 8, 1, "8-bit")]
    [InlineData(16000, 1, 32, 3, "format tag 3")]
    public void File_in_another_format_is_rejected(int sampleRate, short channels, short bitsPerSample, short formatTag, string named)
    {
        var path = Write(Wave([1, 2, 3, 4], sampleRate, channels, bitsPerSample, formatTag));
        var recorder = new WaveFileAudioRecorder(path);

        var failure = Assert.Throws<VoiceFlowRecognitionException>(recorder.Start);

        Assert.Equal(VoiceFlowErrorReason.MicrophoneUnavailable, failure.Reason);
        Assert.Contains("16 kHz mono 16-bit PCM", failure.Message);
        Assert.Contains(named, failure.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("RIFF")]
    [InlineData("This is a text file, not a recording.")]
    [InlineData("RIFF0000AVI LIST")]
    public void File_that_is_not_a_wave_file_is_rejected(string content)
    {
        var recorder = new WaveFileAudioRecorder(Write(Encoding.ASCII.GetBytes(content)));

        var failure = Assert.Throws<VoiceFlowRecognitionException>(recorder.Start);

        Assert.Equal(VoiceFlowErrorReason.MicrophoneUnavailable, failure.Reason);
        Assert.Contains("not a WAV file", failure.Message);
    }

    [Fact]
    public void File_without_audio_is_rejected()
    {
        var complete = Wave([1, 2]);
        var withoutAudio = complete[..^(8 + 4)];
        var recorder = new WaveFileAudioRecorder(Write(withoutAudio));

        var failure = Assert.Throws<VoiceFlowRecognitionException>(recorder.Start);

        Assert.Equal(VoiceFlowErrorReason.MicrophoneUnavailable, failure.Reason);
        Assert.Contains("no audio", failure.Message);
    }

    [Fact]
    public void File_with_a_cut_off_format_description_is_rejected()
    {
        var complete = Wave([1, 2]);
        var cutOff = complete[..(12 + 8 + 10)];
        var recorder = new WaveFileAudioRecorder(Write(cutOff));

        var failure = Assert.Throws<VoiceFlowRecognitionException>(recorder.Start);

        Assert.Equal(VoiceFlowErrorReason.MicrophoneUnavailable, failure.Reason);
    }

    [Fact]
    public async Task File_takes_the_place_of_the_microphone_in_the_engine()
    {
        // A recording without speech, so the deliberately invalid model is never used.
        var model = Write([.. "lmgg"u8, .. new byte[1024 * 1024]]);
        var recording = Write(Wave(new short[16000]));
        await using var engine = new WhisperRecognitionEngine(
            model, () => new WaveFileAudioRecorder(recording), runtimeProbe: () => { });

        await engine.StartAsync("ja-JP", null, default);

        Assert.False(engine.CaptureEnded.IsCompleted);
        Assert.Equal("", await engine.StopAsync(default));
    }

    [Fact]
    public async Task Unreadable_file_stops_the_engine_before_anything_is_recorded()
    {
        var model = Write([.. "lmgg"u8, .. new byte[1024 * 1024]]);
        await using var engine = new WhisperRecognitionEngine(
            model, () => new WaveFileAudioRecorder(Path.Combine(_directory, "missing.wav")), runtimeProbe: () => { });

        var failure = await Assert.ThrowsAsync<VoiceFlowRecognitionException>(
            () => engine.StartAsync("ja-JP", null, default));

        Assert.Equal(VoiceFlowErrorReason.MicrophoneUnavailable, failure.Reason);
        Assert.Equal("", await engine.StopAsync(default));
    }

    private string Write(byte[] content)
    {
        var path = Path.Combine(_directory, $"{Guid.NewGuid():N}.wav");
        File.WriteAllBytes(path, content);
        return path;
    }

    /// <summary>Builds a WAV file. The defaults describe the only format the recorder accepts.</summary>
    private static byte[] Wave(
        short[] samples,
        int sampleRate = 16000,
        short channels = 1,
        short bitsPerSample = 16,
        short formatTag = 1,
        byte[]? beforeFormat = null,
        byte[]? beforeData = null,
        uint? declaredAudioBytes = null)
    {
        var format = new byte[16];
        var blockAlign = (short)(channels * bitsPerSample / 8);
        BinaryPrimitives.WriteInt16LittleEndian(format, formatTag);
        BinaryPrimitives.WriteInt16LittleEndian(format.AsSpan(2), channels);
        BinaryPrimitives.WriteInt32LittleEndian(format.AsSpan(4), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(format.AsSpan(8), sampleRate * blockAlign);
        BinaryPrimitives.WriteInt16LittleEndian(format.AsSpan(12), blockAlign);
        BinaryPrimitives.WriteInt16LittleEndian(format.AsSpan(14), bitsPerSample);

        var audio = new byte[samples.Length * sizeof(short)];
        for (var i = 0; i < samples.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(audio.AsSpan(i * sizeof(short)), samples[i]);

        byte[] body =
        [
            .. "WAVE"u8,
            .. beforeFormat ?? [],
            .. Chunk("fmt ", format),
            .. beforeData ?? [],
            .. Chunk("data", audio, declaredAudioBytes),
        ];
        return [.. Chunk("RIFF", body)];
    }

    /// <summary>One RIFF chunk: its name, its length and its content, padded to an even length.</summary>
    private static byte[] Chunk(string name, byte[] content, uint? declaredLength = null)
    {
        var length = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(length, declaredLength ?? (uint)content.Length);
        return [.. Encoding.ASCII.GetBytes(name), .. length, .. content, .. new byte[content.Length % 2]];
    }

    private sealed class ManualClock : TimeProvider
    {
        private long _ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _ticks;

        public void Advance(TimeSpan time) => _ticks += time.Ticks;
    }
}
