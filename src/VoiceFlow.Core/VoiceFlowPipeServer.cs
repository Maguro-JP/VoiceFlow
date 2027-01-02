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
    private const int MaxRequestLength = 64 * 1024;
    private static readonly TimeSpan ListenerRetryDelay = TimeSpan.FromSeconds(5);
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

    /// <summary>
    /// Raised on a worker thread when the pipe cannot be opened, for example because another signed-in user
    /// runs VoiceFlow. The server keeps trying; a continuing problem is reported once.
    /// </summary>
    public event Action<Exception>? ListenerFailed;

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
        var listener = await OpenListenerAsync(cancellationToken);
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
                    listener = await OpenListenerAsync(cancellationToken);
                    continue;
                }

                await _connectionSlots.WaitAsync(cancellationToken);

                // Open the next instance before serving this one. If no instance existed in between,
                // clients that are already waiting to connect would be dropped.
                var connected = listener;
                var next = OpenListenerAsync(cancellationToken);

                // Serve clients side by side so polling and cancelling work during a long transcription.
                var connection = ServeAsync(connected, cancellationToken);
                _connections.TryAdd(connection, 0);
                _ = connection.ContinueWith(
                    finished => _connections.TryRemove(finished, out _), TaskScheduler.Default);
                listener = await next;
            }
        }
        finally
        {
            await listener.DisposeAsync();
        }
    }

    /// <summary>Creates the next pipe instance, at once in the normal case, and otherwise as soon as that is possible.</summary>
    private async Task<NamedPipeServerStream> OpenListenerAsync(CancellationToken cancellationToken)
    {
        var reported = false;
        while (true)
        {
            try
            {
                return CreateListener();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (!reported)
                    ListenerFailed?.Invoke(ex);
                reported = true;
            }

            await Task.Delay(ListenerRetryDelay, cancellationToken);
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
            line = await ReadRequestLineAsync(reader, requestTimeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return; // A local client connected but did not complete a request.
        }

        if (string.IsNullOrWhiteSpace(line))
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
        try
        {
            await writer.WriteLineAsync(json.AsMemory(), cancellationToken);
        }
        catch (Exception) when (request.Command == VoiceFlowCommands.StartTranscription && response.SessionId is not null)
        {
            // The client gave up while the microphone was being opened. It never learned the session ID, so
            // nobody else could end this recording.
            await CancelQuietlyAsync(recognitionService, response.SessionId);
            throw;
        }
    }

    /// <summary>
    /// Reads one line. Returns null when the client closes its end first or sends more than any valid request
    /// holds, so that a faulty client cannot make the app keep an endless line in memory.
    /// </summary>
    private static async Task<string?> ReadRequestLineAsync(StreamReader reader, CancellationToken cancellationToken)
    {
        var line = new StringBuilder();
        var buffer = new char[1024];
        while (true)
        {
            var count = await reader.ReadAsync(buffer, cancellationToken);
            if (count == 0)
                return null;

            var end = Array.IndexOf(buffer, '\n', 0, count);
            line.Append(buffer, 0, end < 0 ? count : end);
            if (line.Length > MaxRequestLength)
                return null;
            if (end >= 0)
                return line.ToString();
        }
    }

    private static async Task CancelQuietlyAsync(VoiceFlowRecognitionService service, string sessionId)
    {
        try
        {
            await service.CancelAsync(sessionId, CancellationToken.None);
        }
        catch (KeyNotFoundException)
        {
            // The session ended at the same moment.
        }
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
                cancellationToken,
                SessionOrigin.Sdk);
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

        await CancelQuietlyAsync(service, session.SessionId);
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

        // Kept because a failed stop ends the session, and the client could not ask for the text afterwards.
        var session = service.ActiveSession is { } active && active.SessionId == request.SessionId ? active : null;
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
                ErrorMessage: ex.Message,
                Text: session?.GetCurrentText());
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new VoiceFlowResponse(
                VoiceFlowProtocol.CurrentVersion,
                request.RequestId,
                false,
                ErrorCode: "recognition_stop_failed",
                ErrorMessage: ex.Message,
                Text: session?.GetCurrentText());
        }
    }
}
