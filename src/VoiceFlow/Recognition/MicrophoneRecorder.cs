using System.Runtime.InteropServices;
using NAudio.Wave;

namespace VoiceFlow.Recognition;

/// <summary>Records the default Windows microphone.</summary>
public sealed class MicrophoneRecorder : IAudioRecorder
{
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(5);
    private readonly object _sync = new();
    private readonly MemoryStream _pcm = new();
    private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private WaveInEvent? _capture;

    public void Start()
    {
        var capture = new WaveInEvent { WaveFormat = new WaveFormat(16000, 16, 1), BufferMilliseconds = 100 };
        capture.DataAvailable += (_, args) =>
        {
            lock (_sync)
                _pcm.Write(args.Buffer, 0, args.BytesRecorded);
        };
        capture.RecordingStopped += (_, args) =>
        {
            if (args.Exception is not null)
                _stopped.TrySetException(args.Exception);
            else
                _stopped.TrySetResult();
        };

        try
        {
            capture.StartRecording();
        }
        catch
        {
            capture.Dispose();
            throw;
        }

        _capture = capture;
    }

    public async Task<float[]> StopAsync()
    {
        if (_capture is null)
            return [];

        _capture.StopRecording();
        await _stopped.Task.WaitAsync(StopTimeout).ConfigureAwait(false);

        return ToSamples();
    }

    private float[] ToSamples()
    {
        lock (_sync)
        {
            var pcm = MemoryMarshal.Cast<byte, short>(_pcm.GetBuffer().AsSpan(0, (int)_pcm.Length));
            var samples = new float[pcm.Length];
            for (var i = 0; i < pcm.Length; i++)
                samples[i] = pcm[i] / 32768f;
            return samples;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _capture, null) is not { } capture)
            return;

        try
        {
            capture.StopRecording();
            await _stopped.Task.WaitAsync(StopTimeout).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The device may already be gone. Releasing it must continue regardless.
        }

        capture.Dispose();
    }
}
