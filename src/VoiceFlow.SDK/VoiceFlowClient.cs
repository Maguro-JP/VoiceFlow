using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using VoiceFlow.SDK.Protocol;

namespace VoiceFlow.SDK;

/// <summary>
/// Client for the local VoiceFlow host. Each operation uses a short-lived,
/// local named-pipe connection. This client never falls back to network transport.
/// </summary>
public sealed class VoiceFlowClient
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly string _pipeName;
    private readonly TimeSpan _timeout;

    public VoiceFlowClient(string pipeName = VoiceFlowProtocol.DefaultPipeName, TimeSpan? timeout = null)
    {
        if (string.IsNullOrWhiteSpace(pipeName))
            throw new ArgumentException("Pipe name is required.", nameof(pipeName));

        _pipeName = pipeName;
        _timeout = timeout ?? TimeSpan.FromSeconds(20);
    }

    public Task<VoiceFlowResponse> PingAsync(CancellationToken cancellationToken = default) =>
        SendAsync(new VoiceFlowRequest(VoiceFlowProtocol.CurrentVersion, Guid.NewGuid().ToString("N"), VoiceFlowCommands.Ping), cancellationToken);

    public Task<VoiceFlowResponse> GetStatusAsync(CancellationToken cancellationToken = default) =>
        SendAsync(new VoiceFlowRequest(VoiceFlowProtocol.CurrentVersion, Guid.NewGuid().ToString("N"), VoiceFlowCommands.GetStatus), cancellationToken);

    public Task<VoiceFlowResponse> StartTranscriptionAsync(
        string language = "ja-JP",
        IReadOnlyList<string>? vocabulary = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(language))
            throw new ArgumentException("Language is required.", nameof(language));

        return SendAsync(new VoiceFlowRequest(
            VoiceFlowProtocol.CurrentVersion,
            Guid.NewGuid().ToString("N"),
            VoiceFlowCommands.StartTranscription,
            Language: language,
            Vocabulary: vocabulary), cancellationToken);
    }

    public Task<VoiceFlowResponse> GetTranscriptionResultAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
            throw new ArgumentException("Session ID is required.", nameof(sessionId));

        return SendAsync(new VoiceFlowRequest(
            VoiceFlowProtocol.CurrentVersion,
            Guid.NewGuid().ToString("N"),
            VoiceFlowCommands.GetTranscriptionResult,
            SessionId: sessionId), cancellationToken);
    }

    public Task<VoiceFlowResponse> CancelTranscriptionAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
            throw new ArgumentException("Session ID is required.", nameof(sessionId));

        return SendAsync(new VoiceFlowRequest(
            VoiceFlowProtocol.CurrentVersion,
            Guid.NewGuid().ToString("N"),
            VoiceFlowCommands.CancelTranscription,
            SessionId: sessionId), cancellationToken);
    }

    public Task<VoiceFlowResponse> StopTranscriptionAsync(
        string sessionId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
            throw new ArgumentException("Session ID is required.", nameof(sessionId));

        return SendAsync(new VoiceFlowRequest(
            VoiceFlowProtocol.CurrentVersion,
            Guid.NewGuid().ToString("N"),
            VoiceFlowCommands.StopTranscription,
            SessionId: sessionId), cancellationToken);
    }

    private async Task<VoiceFlowResponse> SendAsync(VoiceFlowRequest request, CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_timeout);
        await using var pipe = new NamedPipeClientStream(
            ".",
            _pipeName,
            PipeDirection.InOut,
            PipeOptions.Asynchronous);

        await pipe.ConnectAsync(timeoutCts.Token).ConfigureAwait(false);

        await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };
        using var reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);

        var json = JsonSerializer.Serialize(request, JsonOptions);
        await writer.WriteLineAsync(json.AsMemory(), timeoutCts.Token).ConfigureAwait(false);

        var responseLine = await reader.ReadLineAsync(timeoutCts.Token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(responseLine))
            throw new IOException("VoiceFlow host closed the connection without a response.");

        var response = JsonSerializer.Deserialize<VoiceFlowResponse>(responseLine, JsonOptions)
            ?? throw new InvalidDataException("VoiceFlow host returned an invalid response.");

        if (response.Version != VoiceFlowProtocol.CurrentVersion)
            throw new InvalidDataException($"Unsupported VoiceFlow protocol version: {response.Version}.");

        if (!string.Equals(response.RequestId, request.RequestId, StringComparison.Ordinal))
            throw new InvalidDataException("VoiceFlow response request ID did not match.");

        return response;
    }
}
