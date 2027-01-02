namespace VoiceFlow.SDK.Protocol;

/// <summary>Stable wire contract between applications and the local VoiceFlow host.</summary>
public static class VoiceFlowProtocol
{
    public const int CurrentVersion = 1;
    public const string DefaultPipeName = "MaguroJP.VoiceFlow";
}

public sealed record VoiceFlowRequest(
    int Version,
    string RequestId,
    string Command,
    string? SessionId = null,
    string? Language = null,
    string? Text = null,
    IReadOnlyList<string>? Vocabulary = null,
    int? ClientProcessId = null);

public sealed record VoiceFlowResponse(
    int Version,
    string RequestId,
    bool Success,
    string? SessionId = null,
    string? Status = null,
    string? Text = null,
    string? ErrorCode = null,
    string? ErrorMessage = null);

public static class VoiceFlowCommands
{
    public const string Ping = "ping";
    public const string StartTranscription = "transcription.start";
    public const string StopTranscription = "transcription.stop";
    public const string GetTranscriptionResult = "transcription.get";
    public const string CancelTranscription = "transcription.cancel";
    public const string GetStatus = "status.get";
}
