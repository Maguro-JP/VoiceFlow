using System.Buffers.Binary;

namespace VoiceFlow.Recognition;

/// <summary>
/// Plays the role of the microphone with a 16 kHz mono 16-bit PCM WAV file, so the whole dictation flow
/// can be exercised on a machine without a microphone. Stopping returns the entire file, however soon
/// it is stopped, and the input level follows the file as time passes, as a live signal would.
/// </summary>
public sealed class WaveFileAudioRecorder : IAudioRecorder
{
    private const int SampleRate = 16000;
    private const int PcmFormatTag = 1;

    // The level is reported per 100 ms block, the rhythm in which a microphone delivers audio.
    private const int BlocksPerSecond = 10;
    private const int BlockSamples = SampleRate / BlocksPerSecond;

    // Never completed: a file is not unplugged and has no time limit.
    private readonly TaskCompletionSource<CaptureEndReason> _ended = new();
    private readonly string _path;
    private readonly TimeProvider _clock;
    private volatile Recording? _recording;

    /// <param name="path">The WAV file to use as the recording.</param>
    /// <param name="clock">Measures the time since <see cref="Start"/>. The system clock when omitted.</param>
    public WaveFileAudioRecorder(string path, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(path);
        _path = path;
        _clock = clock ?? TimeProvider.System;
    }

    public Task<CaptureEndReason> Ended => _ended.Task;

    public float InputLevel
    {
        get
        {
            if (_recording is not { } recording)
                return 0;

            // The most recent block that has fully "played". Past the end of the file there is silence.
            var elapsed = _clock.GetElapsedTime(recording.StartedAt);
            var block = elapsed.Ticks * BlocksPerSecond / TimeSpan.TicksPerSecond - 1;
            return block >= 0 && block < recording.BlockPeaks.Length ? recording.BlockPeaks[block] : 0;
        }
    }

    /// <exception cref="VoiceFlowRecognitionException">The file is missing or is not in the expected format.</exception>
    public void Start()
    {
        var samples = Read(_path);
        _recording = new Recording(samples, MeasureBlocks(samples), _clock.GetTimestamp());
    }

    public Task<float[]> StopAsync() =>
        Task.FromResult(Interlocked.Exchange(ref _recording, null)?.Samples ?? []);

    public ValueTask DisposeAsync()
    {
        _recording = null;
        return ValueTask.CompletedTask;
    }

    private static float[] Read(string path)
    {
        byte[] file;
        try
        {
            file = File.ReadAllBytes(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new VoiceFlowRecognitionException(
                VoiceFlowErrorReason.MicrophoneUnavailable,
                $"The audio file '{path}' that stands in for the microphone could not be read: {ex.Message}",
                ex);
        }

        return TryParse(file, out var samples, out var problem)
            ? samples
            : throw new VoiceFlowRecognitionException(
                VoiceFlowErrorReason.MicrophoneUnavailable,
                $"The audio file '{path}' that stands in for the microphone must be a 16 kHz mono 16-bit PCM WAV file, but {problem}.");
    }

    /// <summary>Reads the RIFF chunks needed here: the format, which must match exactly, and the samples.</summary>
    private static bool TryParse(ReadOnlySpan<byte> file, out float[] samples, out string problem)
    {
        samples = [];
        if (file.Length < 12 || !file[..4].SequenceEqual("RIFF"u8) || !file.Slice(8, 4).SequenceEqual("WAVE"u8))
        {
            problem = "it is not a WAV file";
            return false;
        }

        var formatFound = false;
        var offset = 12;
        while (file.Length - offset >= 8)
        {
            var id = file.Slice(offset, 4);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(file.Slice(offset + 4, 4));
            var body = file[(offset + 8)..];

            if (id.SequenceEqual("fmt "u8))
            {
                if (size < 16 || body.Length < 16)
                {
                    problem = "its format description is incomplete";
                    return false;
                }

                var formatTag = BinaryPrimitives.ReadUInt16LittleEndian(body);
                var channels = BinaryPrimitives.ReadUInt16LittleEndian(body[2..]);
                var sampleRate = BinaryPrimitives.ReadUInt32LittleEndian(body[4..]);
                var bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(body[14..]);
                if (formatTag != PcmFormatTag || channels != 1 || sampleRate != SampleRate || bitsPerSample != 16)
                {
                    problem = $"it holds {sampleRate} Hz, {channels}-channel, {bitsPerSample}-bit audio with format tag {formatTag} (PCM is {PcmFormatTag})";
                    return false;
                }

                formatFound = true;
            }
            else if (id.SequenceEqual("data"u8))
            {
                if (!formatFound)
                {
                    problem = "its format description does not come before the audio";
                    return false;
                }

                // Programs that write a WAV while recording can leave a size that runs past the end of the file.
                var pcm = body[..(int)Math.Min(size, (uint)body.Length)];
                samples = new float[pcm.Length / sizeof(short)];
                for (var i = 0; i < samples.Length; i++)
                    samples[i] = BinaryPrimitives.ReadInt16LittleEndian(pcm[(i * sizeof(short))..]) / 32768f;
                problem = "";
                return true;
            }

            // Chunks are padded to an even length.
            var next = offset + 8L + size + (size & 1);
            if (next > file.Length)
                break;
            offset = (int)next;
        }

        problem = "it contains no audio";
        return false;
    }

    private static float[] MeasureBlocks(float[] samples)
    {
        var peaks = new float[(samples.Length + BlockSamples - 1) / BlockSamples];
        for (var i = 0; i < samples.Length; i++)
        {
            var block = i / BlockSamples;
            peaks[block] = Math.Max(peaks[block], Math.Min(1f, Math.Abs(samples[i])));
        }

        return peaks;
    }

    private sealed record Recording(float[] Samples, float[] BlockPeaks, long StartedAt);
}
