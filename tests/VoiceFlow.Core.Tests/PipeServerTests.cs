using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using VoiceFlow.Recognition;
using VoiceFlow.SDK;
using VoiceFlow.SDK.Protocol;

namespace VoiceFlow.Core.Tests;

public class PipeServerTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);
    private readonly string _pipeName = $"VoiceFlow.Tests.{Guid.NewGuid():N}";

    [Fact]
    public async Task Client_can_poll_and_cancel_while_another_request_is_transcribing()
    {
        var engine = new FakeEngine
        {
            OnStop = async token =>
            {
                await Task.Delay(Timeout.Infinite, token);
                return "";
            }
        };
        await using var service = new VoiceFlowRecognitionService(() => engine);
        var server = new VoiceFlowPipeServer(service, _pipeName);
        server.Start();
        var client = new VoiceFlowClient(_pipeName);

        var started = await client.StartTranscriptionAsync().WaitAsync(Limit);
        Assert.True(started.Success, started.ErrorMessage);
        var stop = client.StopTranscriptionAsync(started.SessionId!);
        await engine.StopEntered.Task.WaitAsync(Limit);
        engine.EmitPartial("途中");

        Assert.Equal("途中", (await client.GetTranscriptionResultAsync(started.SessionId!).WaitAsync(Limit)).Text);
        Assert.True((await client.CancelTranscriptionAsync(started.SessionId!).WaitAsync(Limit)).Success);
        Assert.Equal("transcription_cancelled", (await stop.WaitAsync(Limit)).ErrorCode);
        await server.StopAsync().WaitAsync(Limit);
    }

    [Theory]
    [InlineData(true, "recognition_stop_timeout")]
    [InlineData(false, "recognition_stop_failed")]
    public async Task A_failed_stop_still_returns_the_text_recognized_so_far(bool timesOut, string errorCode)
    {
        var engine = new FakeEngine
        {
            OnStop = _ => Task.FromException<string>(timesOut ? new TimeoutException() : new InvalidOperationException())
        };
        await using var service = new VoiceFlowRecognitionService(() => engine);
        var server = new VoiceFlowPipeServer(service, _pipeName);
        server.Start();
        var client = new VoiceFlowClient(_pipeName);

        var started = await client.StartTranscriptionAsync().WaitAsync(Limit);
        engine.EmitFinal("ここまでの文章");
        var stopped = await client.StopTranscriptionAsync(started.SessionId!).WaitAsync(Limit);

        Assert.False(stopped.Success);
        Assert.Equal(errorCode, stopped.ErrorCode);
        Assert.Equal("ここまでの文章", stopped.Text);
        await server.StopAsync().WaitAsync(Limit);
    }

    [Fact]
    public async Task Stop_may_outlast_the_ordinary_request_timeout()
    {
        var engine = new FakeEngine
        {
            OnStop = async token =>
            {
                await Task.Delay(1500, token);
                return "長い録音";
            }
        };
        await using var service = new VoiceFlowRecognitionService(() => engine);
        var server = new VoiceFlowPipeServer(service, _pipeName);
        server.Start();
        var client = new VoiceFlowClient(_pipeName, timeout: TimeSpan.FromSeconds(1));

        var started = await client.StartTranscriptionAsync();
        Assert.Equal("長い録音", (await client.StopTranscriptionAsync(started.SessionId!)).Text);
        await server.StopAsync().WaitAsync(Limit);
    }

    [Fact]
    public async Task Clients_that_disconnect_do_not_stop_the_server()
    {
        await using var service = new VoiceFlowRecognitionService(() => new FakeEngine());
        var server = new VoiceFlowPipeServer(service, _pipeName);
        server.Start();
        for (var i = 0; i < 10; i++)
        {
            await using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(5000);
        }

        // Repeated because a host that closes first used to fail only some of the calls.
        var client = new VoiceFlowClient(_pipeName);
        for (var i = 0; i < 200; i++)
            Assert.True((await client.PingAsync()).Success);
        await server.StopAsync().WaitAsync(Limit);
    }

    [Fact]
    public async Task Recording_ends_when_the_client_process_exits()
    {
        var engine = new FakeEngine();
        await using var service = new VoiceFlowRecognitionService(() => engine);
        var server = new VoiceFlowPipeServer(service, _pipeName);
        server.Start();
        using var app = Process.Start(OperatingSystem.IsWindows()
            ? new ProcessStartInfo("ping", "-n 60 127.0.0.1") { RedirectStandardOutput = true }
            : new ProcessStartInfo("sleep", "60"))!;
        try
        {
            await using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(5000);
            var request = JsonSerializer.Serialize(
                new VoiceFlowRequest(VoiceFlowProtocol.CurrentVersion, "r", VoiceFlowCommands.StartTranscription,
                    Language: "ja-JP", ClientProcessId: app.Id),
                new JsonSerializerOptions(JsonSerializerDefaults.Web));
            await pipe.WriteAsync(Encoding.UTF8.GetBytes(request + "\n"));
            using var reader = new StreamReader(pipe);
            Assert.Contains("listening", await reader.ReadLineAsync().WaitAsync(Limit));

            await Task.Delay(300);
            Assert.False(engine.Disposed);
            app.Kill();
            for (var i = 0; i < 100 && !engine.Disposed; i++)
                await Task.Delay(50);
            Assert.True(engine.Disposed);
        }
        finally
        {
            if (!app.HasExited)
                app.Kill();
        }

        await server.StopAsync().WaitAsync(Limit);
    }

    [Fact]
    public async Task Start_that_is_refused_tells_the_client_why()
    {
        await using var service = new VoiceFlowRecognitionService(() => new FakeEngine());
        var server = new VoiceFlowPipeServer(service, _pipeName);
        server.Start();
        var client = new VoiceFlowClient(_pipeName);
        Assert.True((await client.StartTranscriptionAsync().WaitAsync(Limit)).Success);

        var refused = await client.StartTranscriptionAsync().WaitAsync(Limit);

        Assert.False(refused.Success);
        Assert.Equal("recognition_start_failed", refused.ErrorCode);
        Assert.Equal("A transcription session is already active.", refused.ErrorMessage);
        await server.StopAsync().WaitAsync(Limit);
    }

    [Fact]
    public async Task Server_stops_cleanly_when_the_pipe_could_not_be_created()
    {
        await using var service = new VoiceFlowRecognitionService(() => new FakeEngine());

        // "anonymous" is a reserved pipe name, so the listener cannot be created.
        var server = new VoiceFlowPipeServer(service, "anonymous");
        server.Start();

        await server.StopAsync().WaitAsync(Limit);
    }

    [Fact]
    public async Task Server_can_be_stopped_by_a_blocked_ui_thread()
    {
        await using var service = new VoiceFlowRecognitionService(() => new FakeEngine());
        var finished = new TaskCompletionSource<bool>();
        var thread = new Thread(() =>
        {
            // Continuations posted here never run, like a UI thread that is waiting for shutdown.
            SynchronizationContext.SetSynchronizationContext(new NeverRunsContext());
            var server = new VoiceFlowPipeServer(service, _pipeName);
            server.Start();
            finished.SetResult(Task.Run(server.StopAsync).Wait(Limit));
        }) { IsBackground = true };
        thread.Start();
        Assert.True(await finished.Task.WaitAsync(Limit * 2));
    }

    [Fact]
    public async Task Recording_ends_when_the_client_gives_up_before_it_has_begun()
    {
        var gate = new TaskCompletionSource();
        var engine = new FakeEngine { StartGate = gate.Task };
        await using var service = new VoiceFlowRecognitionService(() => engine);
        var server = new VoiceFlowPipeServer(service, _pipeName);
        server.Start();

        using var givesUp = new CancellationTokenSource();
        var start = new VoiceFlowClient(_pipeName).StartTranscriptionAsync(cancellationToken: givesUp.Token);
        await engine.StartEntered.Task.WaitAsync(Limit);
        givesUp.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start.WaitAsync(Limit));
        gate.SetResult();

        for (var i = 0; i < 100 && !engine.Disposed; i++)
            await Task.Delay(50);
        Assert.True(engine.Disposed);
        Assert.Null(service.ActiveSession);
        await server.StopAsync().WaitAsync(Limit);
    }

    [Fact]
    public async Task Request_without_an_end_is_dropped_instead_of_collected()
    {
        await using var service = new VoiceFlowRecognitionService(() => new FakeEngine());
        var server = new VoiceFlowPipeServer(service, _pipeName);
        server.Start();
        await using (var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            await pipe.ConnectAsync(5000);
            var flood = Task.Run(async () =>
            {
                var block = new byte[16 * 1024];
                Array.Fill(block, (byte)'a');
                while (true)
                    await pipe.WriteAsync(block);
            });

            // Writing fails once the server has closed its end, long before its 15 second limit.
            await Assert.ThrowsAnyAsync<IOException>(() => flood.WaitAsync(Limit));
        }

        Assert.True((await new VoiceFlowClient(_pipeName).PingAsync().WaitAsync(Limit)).Success);
        await server.StopAsync().WaitAsync(Limit);
    }

    [Fact]
    public async Task Host_can_tell_when_another_application_uses_the_microphone()
    {
        await using var service = new VoiceFlowRecognitionService(() => new FakeEngine());
        var changes = new List<SessionOrigin?>();
        service.ActiveSessionChanged += (_, _) => changes.Add(service.ActiveSession?.Origin);
        var server = new VoiceFlowPipeServer(service, _pipeName);
        server.Start();
        var client = new VoiceFlowClient(_pipeName);

        var started = await client.StartTranscriptionAsync().WaitAsync(Limit);
        await client.StopTranscriptionAsync(started.SessionId!).WaitAsync(Limit);
        var own = await service.StartAsync("ja-JP", null, default);
        await service.CancelAsync(own.SessionId, default);

        Assert.Equal([SessionOrigin.Sdk, null, SessionOrigin.Host, null], changes);
        await server.StopAsync().WaitAsync(Limit);
    }

    private sealed class NeverRunsContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback callback, object? state) { }
    }
}
