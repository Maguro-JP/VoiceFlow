using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using VoiceFlow.SDK.Protocol;
using VoiceFlow.Recognition;

namespace VoiceFlow;

/// <summary>
/// Local IPC endpoint hosted by the Windows desktop process. Provides host status,
/// transcription lifecycle commands, and polling for the current transcript.
/// </summary>
internal sealed class VoiceFlowPipeServer
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly VoiceFlowRecognitionService _recognitionService;
    private Task? _serverTask;

    public VoiceFlowPipeServer(VoiceFlowRecognitionService recognitionService) =>
        _recognitionService = recognitionService;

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

    private async Task RunAsync(CancellationToken cancellationToken)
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
            try
            {
                await HandleClientAsync(pipe, _recognitionService, cancellationToken);
            }
            catch (IOException) when (!cancellationToken.IsCancellationRequested)
            {
                // A client may disconnect while sending a request or receiving a response.
                // Isolate that connection failure so the host keeps accepting later clients.
            }
            catch (ObjectDisposedException) when (!cancellationToken.IsCancellationRequested)
            {
                // A disposed client stream must not terminate the long-lived IPC listener.
            }
            catch (UnauthorizedAccessException) when (!cancellationToken.IsCancellationRequested)
            {
                // Reject the affected connection and continue serving the current user.
            }
        }
    }

    private static async Task HandleClientAsync(Stream pipe, VoiceFlowRecognitionService recognitionService, CancellationToken cancellationToken)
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

        var response = await HandleRequestAsync(request, recognitionService, requestTimeout.Token);
        var json = JsonSerializer.Serialize(response, JsonOptions);
        await writer.WriteLineAsync(json.AsMemory(), requestTimeout.Token);
    }

    private static async Task<VoiceFlowResponse> HandleRequestAsync(VoiceFlowRequest request, VoiceFlowRecognitionService recognitionService, CancellationToken cancellationToken)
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
                VoiceFlowProtocol.CurrentVersion, request.RequestId, true, Status: await recognitionService.GetStatusAsync()),

            VoiceFlowCommands.StartTranscription => await StartSessionAsync(request, recognitionService, cancellationToken),
            VoiceFlowCommands.StopTranscription => await StopSessionAsync(request, recognitionService, cancellationToken),
            VoiceFlowCommands.GetTranscriptionResult => GetTranscriptionResult(request, recognitionService),
            VoiceFlowCommands.CancelTranscription => await CancelSessionAsync(request, recognitionService, cancellationToken),

            _ => new VoiceFlowResponse(
                VoiceFlowProtocol.CurrentVersion,
                request.RequestId,
                false,
                ErrorCode: "unknown_command",
                ErrorMessage: "The requested VoiceFlow command is not supported.")
        };
    }

    private static async Task<VoiceFlowResponse> StartSessionAsync(
        VoiceFlowRequest request,
        VoiceFlowRecognitionService service,
        CancellationToken cancellationToken)
    {
        try
        {
            var session = await service.StartAsync(
                request.Language ?? "ja-JP",
                request.Vocabulary,
                cancellationToken);
            return new VoiceFlowResponse(
                VoiceFlowProtocol.CurrentVersion,
                request.RequestId,
                true,
                SessionId: session.SessionId,
                Status: "listening");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new VoiceFlowResponse(
                VoiceFlowProtocol.CurrentVersion,
                request.RequestId,
                false,
                ErrorCode: "recognition_start_failed",
                ErrorMessage: ex.Message);
        }
    }

    private static VoiceFlowResponse GetTranscriptionResult(VoiceFlowRequest request, VoiceFlowRecognitionService service)
    {
        if (string.IsNullOrWhiteSpace(request.SessionId))
            return new VoiceFlowResponse(VoiceFlowProtocol.CurrentVersion, request.RequestId, false,
                ErrorCode: "session_id_required", ErrorMessage: "A session ID is required.");

        try
        {
            return new VoiceFlowResponse(VoiceFlowProtocol.CurrentVersion, request.RequestId, true,
                SessionId: request.SessionId, Status: "listening", Text: service.GetCurrentText(request.SessionId));
        }
        catch (KeyNotFoundException ex)
        {
            return new VoiceFlowResponse(VoiceFlowProtocol.CurrentVersion, request.RequestId, false,
                ErrorCode: "session_not_found", ErrorMessage: ex.Message);
        }
    }

    private static async Task<VoiceFlowResponse> CancelSessionAsync(
        VoiceFlowRequest request,
        VoiceFlowRecognitionService service,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.SessionId))
            return new VoiceFlowResponse(VoiceFlowProtocol.CurrentVersion, request.RequestId, false,
                ErrorCode: "session_id_required", ErrorMessage: "A session ID is required.");

        try
        {
            await service.CancelAsync(request.SessionId, cancellationToken);
            return new VoiceFlowResponse(VoiceFlowProtocol.CurrentVersion, request.RequestId, true,
                SessionId: request.SessionId, Status: "cancelled");
        }
        catch (KeyNotFoundException ex)
        {
            return new VoiceFlowResponse(VoiceFlowProtocol.CurrentVersion, request.RequestId, false,
                ErrorCode: "session_not_found", ErrorMessage: ex.Message);
        }
    }

    private static async Task<VoiceFlowResponse> StopSessionAsync(
        VoiceFlowRequest request,
        VoiceFlowRecognitionService service,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.SessionId))
        {
            return new VoiceFlowResponse(
                VoiceFlowProtocol.CurrentVersion,
                request.RequestId,
                false,
                ErrorCode: "session_id_required",
                ErrorMessage: "A session ID is required.");
        }

        try
        {
            var text = await service.StopAsync(request.SessionId, cancellationToken);
            return new VoiceFlowResponse(
                VoiceFlowProtocol.CurrentVersion,
                request.RequestId,
                true,
                SessionId: request.SessionId,
                Status: "completed",
                Text: text);
        }
        catch (KeyNotFoundException ex)
        {
            return new VoiceFlowResponse(
                VoiceFlowProtocol.CurrentVersion,
                request.RequestId,
                false,
                ErrorCode: "session_not_found",
                ErrorMessage: ex.Message);
        }
        catch (TimeoutException ex)
        {
            return new VoiceFlowResponse(
                VoiceFlowProtocol.CurrentVersion,
                request.RequestId,
                false,
                ErrorCode: "recognition_stop_timeout",
                ErrorMessage: ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new VoiceFlowResponse(
                VoiceFlowProtocol.CurrentVersion,
                request.RequestId,
                false,
                ErrorCode: "recognition_stop_failed",
                ErrorMessage: ex.Message);
        }
    }
}
