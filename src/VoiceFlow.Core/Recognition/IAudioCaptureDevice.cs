namespace VoiceFlow.Recognition;

/// <summary>Receives one block of 16 kHz mono 16-bit PCM. The block is valid only during the call.</summary>
public delegate void AudioBlockHandler(ReadOnlySpan<byte> pcm);

/// <summary>
/// A sound input that delivers 16 kHz mono 16-bit PCM from its own capture thread.
/// The platform API stays behind this interface so the recording rules can be tested on any OS.
/// </summary>
public interface IAudioCaptureDevice : IDisposable
{
    /// <summary>Raised on the capture thread for every block of audio.</summary>
    event AudioBlockHandler? DataAvailable;

    /// <summary>
    /// Raised once, on the capture thread, when capture has ended and no more audio will arrive.
    /// The argument is the failure that ended it, or null after an ordinary stop.
    /// </summary>
    event Action<Exception?>? Stopped;

    void Start();

    /// <summary>Asks the device to stop. Audio it still holds is delivered before <see cref="Stopped"/>.</summary>
    void Stop();
}
