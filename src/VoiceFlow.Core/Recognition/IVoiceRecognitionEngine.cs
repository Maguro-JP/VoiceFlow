namespace VoiceFlow.Recognition;

public sealed class RecognitionTextEventArgs(string text, float confidence) : EventArgs
{
    public string Text { get; } = text;
    public float Confidence { get; } = confidence;
}

public sealed class RecognitionErrorEventArgs(string code, string message) : EventArgs
{
    public string Code { get; } = code;
    public string Message { get; } = message;
}

/// <summary>Engine-independent contract used by the VoiceFlow session layer.</summary>
public interface IVoiceRecognitionEngine : IAsyncDisposable
{
    event EventHandler<RecognitionTextEventArgs>? PartialResult;
    event EventHandler<RecognitionTextEventArgs>? FinalResult;
    event EventHandler<RecognitionErrorEventArgs>? Error;

    bool IsAvailable { get; }
    string EngineId { get; }
    IReadOnlyList<string> SupportedLanguages { get; }

    /// <summary>
    /// Completes when capture ends by itself while the engine is still recording, for example because the
    /// microphone was unplugged. Stopping afterwards returns what was recorded until then.
    /// Never completes for engines that cannot tell.
    /// </summary>
    Task<CaptureEndReason> CaptureEnded { get; }

    /// <summary>Current input level from 0 to 1. 0 when the engine is not recording or does not know it.</summary>
    float InputLevel { get; }

    Task StartAsync(string language, IReadOnlyList<string>? vocabulary, CancellationToken cancellationToken);
    Task<string> StopAsync(CancellationToken cancellationToken);
}
