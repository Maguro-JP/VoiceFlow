namespace VoiceFlow.Recognition;

/// <summary>Why capture ended before anyone asked it to stop.</summary>
public enum CaptureEndReason
{
    /// <summary>The input device stopped delivering audio, for example because it was unplugged.</summary>
    DeviceLost,

    /// <summary>The recording reached the longest duration the recorder keeps.</summary>
    MaxDurationReached,
}

/// <summary>
/// Captures one utterance as 16 kHz mono samples in the range [-1, 1].
/// Audio is held in memory only, so no recording is left on disk if the app crashes.
/// </summary>
public interface IAudioRecorder : IAsyncDisposable
{
    void Start();

    /// <summary>Stops capture and returns everything recorded since <see cref="Start"/>.</summary>
    Task<float[]> StopAsync();

    /// <summary>
    /// Completes only when capture ends by itself before <see cref="StopAsync"/> is called.
    /// The audio recorded until then is still returned by <see cref="StopAsync"/>. Never faults.
    /// </summary>
    Task<CaptureEndReason> Ended { get; }

    /// <summary>Peak level, from 0 to 1, of the most recent block of audio. 0 until audio arrives.</summary>
    float InputLevel { get; }
}
