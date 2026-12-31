namespace VoiceFlow.Recognition;

/// <summary>
/// Captures one utterance as 16 kHz mono samples in the range [-1, 1].
/// Audio is held in memory only, so no recording is left on disk if the app crashes.
/// </summary>
public interface IAudioRecorder : IAsyncDisposable
{
    void Start();

    /// <summary>Stops capture and returns everything recorded since <see cref="Start"/>.</summary>
    Task<float[]> StopAsync();
}
