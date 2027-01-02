using NAudio;
using NAudio.Wave;

namespace VoiceFlow.Recognition;

/// <summary>
/// Records the microphone that Windows uses by default. The rules for keeping the audio, the time limit
/// and the reporting of a lost device live in <see cref="CaptureDeviceRecorder"/>; this class only
/// connects it to the Windows wave input API.
/// </summary>
public sealed class MicrophoneRecorder : IAudioRecorder
{
    /// <summary>The longest recording that is kept. Capture stops by itself when it is reached.</summary>
    public static readonly TimeSpan MaxDuration = TimeSpan.FromMinutes(10);

    private readonly CaptureDeviceRecorder _recorder = new(() => new WaveInDevice(), MaxDuration);

    public Task<CaptureEndReason> Ended => _recorder.Ended;

    public float InputLevel => _recorder.InputLevel;

    /// <exception cref="VoiceFlowRecognitionException">No microphone is connected, or it could not be opened.</exception>
    public void Start() => _recorder.Start();

    public async Task<float[]> StopAsync()
    {
        try
        {
            return await _recorder.StopAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is MmException or TimeoutException)
        {
            // The recorder reports a device failure only when it left nothing to transcribe.
            throw new VoiceFlowRecognitionException(
                VoiceFlowErrorReason.MicrophoneUnavailable,
                $"The microphone stopped working before any audio was recorded ({ex.Message}).",
                ex);
        }
    }

    public ValueTask DisposeAsync() => _recorder.DisposeAsync();

    /// <summary>The Windows wave input device, delivering 16 kHz mono 16-bit audio in 100 ms blocks.</summary>
    private sealed class WaveInDevice : IAudioCaptureDevice
    {
        // WAVE_MAPPER: Windows chooses the input device, normally the one selected as default in its
        // sound settings. Device 0 would merely be the first one in the list.
        private const int DefaultDevice = -1;

        private readonly WaveInEvent _capture = new()
        {
            DeviceNumber = DefaultDevice,
            WaveFormat = new WaveFormat(16000, 16, 1),
            BufferMilliseconds = 100,
        };

        public WaveInDevice()
        {
            _capture.DataAvailable += (_, args) => DataAvailable?.Invoke(args.Buffer.AsSpan(0, args.BytesRecorded));
            _capture.RecordingStopped += (_, args) => Stopped?.Invoke(args.Exception);
        }

        public event AudioBlockHandler? DataAvailable;
        public event Action<Exception?>? Stopped;

        public void Start()
        {
            if (WaveInEvent.DeviceCount == 0)
                throw new VoiceFlowRecognitionException(
                    VoiceFlowErrorReason.MicrophoneUnavailable, "No microphone is connected to this computer.");

            try
            {
                _capture.StartRecording();
            }
            catch (MmException ex)
            {
                throw new VoiceFlowRecognitionException(
                    VoiceFlowErrorReason.MicrophoneUnavailable,
                    $"The microphone could not be opened ({ex.Message}). Check that it is connected and that Windows allows desktop apps to use the microphone (Settings > Privacy & security > Microphone).",
                    ex);
            }
        }

        public void Stop() => _capture.StopRecording();

        public void Dispose() => _capture.Dispose();
    }
}
