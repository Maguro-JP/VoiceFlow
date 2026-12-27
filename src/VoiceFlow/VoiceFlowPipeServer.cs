using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using VoiceFlow.SDK.Protocol;

namespace VoiceFlow;

/// <summary>
/// Local IPC endpoint hosted by the Windows desktop process.
/// Recognition commands remain unavailable until the engine/session layer is connected.
/// </summary>
internal sealed class VoiceFlowPipeServer
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly CancellationTokenSource _shutdown = new();
    private Task? _serverTask;

    public void Start()
    {
        if (_serverTask is not null)
            return;

        _serverTask = RunAsync(_shutdown.Token);
    }

    public async Task StopAsync()
    {
        if (!_shutdown.IsCancellationRequested)
            await _shutdown.CancelAsync();

        if (_serverTask is not null)
        {
            try { await _serverTask; }
            catch (OperationCanceledException) { }
        }

        _shutdown.Dispose();
    }

    private static async Task RunAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            await using var pipe = new NamedPipeServerStream(
                VoiceFlowProtocol.DefaultPipeName,
                PipeDirection.InOut,
                maxNumberOfServerInstances: 4,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

            await pipe.WaitForConnectionAsync(cancellationToken);
            await HandleClientAsync(pipe, cancellationToken);
        }
    }

    private static async Task HandleClientAsync(Stream pipe, CancellationToken cancellationToken)
    {
        using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        requestTimeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var reader = new StreamReader(pipe, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);
        await using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, leaveOpen: true) { AutoFlush = true };

        string? line;
        try
        {
            line = await reader.ReadLineAsync(requestTimeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return; // A local client connected but did not complete a request.
        }

        if (string.IsNullOrWhiteSpace(line) || line.Length > 64 * 1024)
            return;

        VoiceFlowRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<VoiceFlowRequest>(line, JsonOptions);
        }
        catch (JsonException)
        {
            return;
        }

        if (request is null || string.IsNullOrWhiteSpace(request.RequestId))
            return;

        var response = HandleRequest(request);
        var json = JsonSerializer.Serialize(response, JsonOptions);
        await writer.WriteLineAsync(json.AsMemory(), requestTimeout.Token);
    }

    private static VoiceFlowResponse HandleRequest(VoiceFlowRequest request)
    {
        if (request.Version != VoiceFlowProtocol.CurrentVersion)
        {
            return new VoiceFlowResponse(
                VoiceFlowProtocol.CurrentVersion,
                request.RequestId,
                false,
                ErrorCode: "protocol_version_unsupported",
                ErrorMessage: $"Supported protocol version: {VoiceFlowProtocol.CurrentVersion}.");
        }

        return request.Command switch
        {
            VoiceFlowCommands.Ping => new VoiceFlowResponse(
                VoiceFlowProtocol.CurrentVersion, request.RequestId, true, Status: "host-ready"),

            VoiceFlowCommands.GetStatus => new VoiceFlowResponse(
                VoiceFlowProtocol.CurrentVersion, request.RequestId, true, Status: "host-ready;recognition-engine-unavailable"),

            VoiceFlowCommands.StartTranscription => new VoiceFlowResponse(
                VoiceFlowProtocol.CurrentVersion,
                request.RequestId,
                false,
                ErrorCode: "recognition_engine_unavailable",
                ErrorMessage: "The VoiceFlow IPC host is running, but a streaming recognition engine is not connected yet."),

            VoiceFlowCommands.StopTranscription => new VoiceFlowResponse(
                VoiceFlowProtocol.CurrentVersion,
                request.RequestId,
                false,
                ErrorCode: "session_not_found",
                ErrorMessage: "No active transcription session was found."),

            _ => new VoiceFlowResponse(
                VoiceFlowProtocol.CurrentVersion,
                request.RequestId,
                false,
                ErrorCode: "unknown_command",
                ErrorMessage: "The requested VoiceFlow command is not supported.")
        };
    }
}
