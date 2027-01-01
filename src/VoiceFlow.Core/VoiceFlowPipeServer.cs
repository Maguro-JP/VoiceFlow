using System.IO.Pipes;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using VoiceFlow.SDK.Protocol;
using VoiceFlow.Recognition;

namespace VoiceFlow;

/// <summary>
/// Local IPC endpoint hosted by the Windows desktop process. Provides host status,
/// transcription lifecycle commands, and polling for the current transcript.
/// </summary>
public sealed class VoiceFlowPipeServer
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private const int MaxConnections = 4;
    private readonly string _pipeName;
    private readonly SemaphoreSlim _connectionSlots = new(MaxConnections, MaxConnections);
    private readonly ConcurrentDictionary<Task, byte> _connections = new();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly VoiceFlowRecognitionService _recognitionService;
    private Task? _serverTask;

    public VoiceFlowPipeServer(
        VoiceFlowRecognitionService recognitionService,
        string pipeName = VoiceFlowProtocol.DefaultPipeName)
    {
        _recognitionService = recognitionService;
        _pipeName = pipeName;
    }

    public void Start()
    {
        if (_serverTask is not null)
            return;

        // Leave the UI thread. Otherwise every request would run on it, and waiting for
        // StopAsync during application exit would deadlock.
        _serverTask = Task.Run(() => RunAsync(_shutdown.Token));
    }

    public async Task StopAsync()
    {
        if (!_shutdown.IsCancellationRequested)
            await _shutdown.CancelAsync();

        if (_serverTask is not null)
        {
            try
            {
                await _serverTask;
            }
            catch (Exception)
            {
                // Either the listener was cancelled just now, or it had already failed, for example
                // because the pipe could not be created. Shutdown must finish in both cases.
            }
        }

        await Task.WhenAll(_connections.Keys);
        _shutdown.Dispose();
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        var listener = CreateListener();
        try
        {
            while (true)
            {
                try
                {
                    await listener.WaitForConnectionAsync(cancellationToken);
                }
                catch (IOException)
                {
                    // The client vanished while connecting. Replace the instance and keep listening.
                    await listener.DisposeAsync();
                    listener = CreateListener();
                    continue;
                }

                await _connectionSlots.WaitAsync(cancellationToken);

                // Open the next instance before serving this one. If no instance existed in between,
                // clients that are already waiting to connect would be dropped.
                var connected = listener;
                listener = CreateListener();

                // Serve clients side by side so polling and cancelling work during a long transcription.
                var connection = ServeAsync(connected, cancellationToken);
                _connections.TryAdd(connection, 0);
                _ = connection.ContinueWith(
                    finished => _connections.TryRemove(finished, out _), TaskScheduler.Default);
            }
        }
        finally
        {
            await listener.DisposeAsync();
        }
    }

    // The number of pipe instances is not limited here. An instance keeps counting until the client
    // has closed its end too, so a fixed limit could be reached by clients that were already answered,
    // and the listener would then fail for good. _connectionSlots limits how many are served at once.
    private NamedPipeServerStream CreateListener() => new(
        _pipeName,
        PipeDirection.InOut,
        NamedPipeServerStream.MaxAllowedServerInstances,
        PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken cancellationToken)
    {
        try
        {
            await using (pipe)
                await HandleClientAsync(pipe, _recognitionService, cancellationToken);
        }
        catch (Exception)
        {
            // A client that disconnects or misbehaves affects only its own connection.
        }
        finally
        {
            _connectionSlots.Release();
        }
    }

    private static async Task HandleClientAsync(Stream pipe, VoiceFlowRecognitionService recognitionService, CancellationToken cancellationToken)
    {
        // The timeout covers only reading the request: transcribing a long recording can take minutes.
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

        var response = await HandleRequestAsync(request, recognitionService, cancellationToken);
        var json = JsonSerializer.Serialize(response, JsonOptions);
        await writer.WriteLineAsync(json.AsMemory(), cancellationToken);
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
            if (request.ClientProcessId is { } processId)
                _ = CancelWhenClientExitsAsync(processId, session, service);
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

    /// <summary>Releases the microphone if the application that started recording crashes or closes.</summary>
    private static async Task CancelWhenClientExitsAsync(
        int processId, VoiceFlowRecognitionSession session, VoiceFlowRecognitionService service)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            await process.WaitForExitAsync(session.Ended);
        }
        catch (ArgumentException)
        {
            // The client has already exited.
        }
        catch (Exception ex) when (ex is OperationCanceledException or Win32Exception or InvalidOperationException)
        {
            return; // The session ended normally, or the client may not be observed (for example, it is elevated).
        }

        try
        {
            await service.CancelAsync(session.SessionId, CancellationToken.None);
        }
        catch (KeyNotFoundException)
        {
            // The session ended at the same moment.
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
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new VoiceFlowResponse(
                VoiceFlowProtocol.CurrentVersion,
                request.RequestId,
                false,
                SessionId: request.SessionId,
                Status: "cancelled",
                ErrorCode: "transcription_cancelled",
                ErrorMessage: "The transcription was cancelled.");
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
