namespace VoiceFlow.Recognition;

/// <summary>Why a recognition request could not be carried out.</summary>
public enum VoiceFlowErrorReason
{
    /// <summary>Another session is already recording or being transcribed.</summary>
    SessionBusy,

    /// <summary>The selected engine cannot run on this machine or does not support the requested language.</summary>
    EngineUnavailable,

    /// <summary>The native Whisper library could not be loaded.</summary>
    WhisperRuntimeMissing,

    /// <summary>The Whisper model file is damaged, incomplete or not a model.</summary>
    ModelInvalid,

    /// <summary>No microphone could be used.</summary>
    MicrophoneUnavailable,
}

/// <summary>
/// A recognition failure with a known cause. The message is English because SDK clients receive it
/// through the pipe; a user interface chooses its own wording from <see cref="Reason"/>.
/// It is an <see cref="InvalidOperationException"/>, so code that does not look at the reason can
/// handle it like any other request that cannot be carried out in the current state.
/// </summary>
public sealed class VoiceFlowRecognitionException : InvalidOperationException
{
    public VoiceFlowRecognitionException(VoiceFlowErrorReason reason, string message, Exception? innerException = null)
        : base(message, innerException) =>
        Reason = reason;

    public VoiceFlowErrorReason Reason { get; }
}
