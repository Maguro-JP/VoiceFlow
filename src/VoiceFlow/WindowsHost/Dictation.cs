using VoiceFlow.Recognition;

namespace VoiceFlow.WindowsHost;

/// <summary>Where a dictation was started. Only the main window is known to have taken the focus itself.</summary>
public enum DictationSource
{
    Hotkey,
    Tray,
    Main
}

internal enum DictationPhase
{
    Starting,
    Recording,
    Cancelling,
    Transcribing,

    /// <summary>The transcript exists and is being inserted or copied. It can no longer be cancelled.</summary>
    Delivering
}

/// <summary>State of one dictation, from the shortcut to its result.</summary>
internal sealed class Dictation(DictationSource source)
{
    public DictationSource Source { get; } = source;
    public DictationPhase Phase { get; set; } = DictationPhase.Starting;
    public VoiceFlowRecognitionSession? Session { get; set; }

    /// <summary>The focused control when the dictation started; null when it began in the main window.</summary>
    public Task<TargetCaptureResult>? Capture { get; set; }

    /// <summary>Set when the user cancels while the transcription is running.</summary>
    public bool CancelRequested { get; set; }

    /// <summary>Set when the user presses the shortcut again before the microphone is open.</summary>
    public bool WithdrawnWhileStarting { get; set; }

    /// <summary>Why the recording ended without the user stopping it, or null.</summary>
    public string? EndNotice { get; set; }
}
