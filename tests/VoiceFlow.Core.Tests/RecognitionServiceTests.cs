using VoiceFlow.Recognition;

namespace VoiceFlow.Core.Tests;

public class RecognitionServiceTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);
    private static Task<string> WaitForever(CancellationToken token) =>
        Task.Delay(Timeout.Infinite, token).ContinueWith<string>(_ => throw new OperationCanceledException(token));

    [Fact]
    public async Task Stop_returns_text_and_allows_the_next_session()
    {
        await using var service = new VoiceFlowRecognitionService(() => new FakeEngine());
        for (var i = 0; i < 2; i++)
        {
            var session = await service.StartAsync("ja-JP", null, default);
            Assert.Equal("結果", await service.StopAsync(session.SessionId, default));
        }
    }

    [Fact]
    public async Task Only_one_session_can_record_at_a_time()
    {
        await using var service = new VoiceFlowRecognitionService(() => new FakeEngine());
        await service.StartAsync("ja-JP", null, default);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.StartAsync("ja-JP", null, default));
    }

    [Fact]
    public async Task Failures_release_the_engine_and_allow_a_retry()
    {
        var engines = new Queue<FakeEngine>([
            new() { StartFailure = new IOException("no microphone") },
            new() { OnStop = _ => throw new IOException("device lost") },
            new()]);
        var used = engines.ToArray();
        await using var service = new VoiceFlowRecognitionService(engines.Dequeue);

        await Assert.ThrowsAsync<IOException>(() => service.StartAsync("ja-JP", null, default));
        var failing = await service.StartAsync("ja-JP", null, default);
        await Assert.ThrowsAsync<IOException>(() => service.StopAsync(failing.SessionId, default));
        var working = await service.StartAsync("ja-JP", null, default);

        Assert.True(used[0].Disposed && used[1].Disposed);
        Assert.Equal("結果", await service.StopAsync(working.SessionId, default));
    }

    [Fact]
    public async Task Unsupported_language_is_rejected()
    {
        var engine = new FakeEngine();
        await using var service = new VoiceFlowRecognitionService(() => engine);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.StartAsync("xx-XX", null, default));
        Assert.True(engine.Disposed);
    }

    [Fact]
    public async Task Text_is_readable_while_transcribing_and_cancel_aborts_it()
    {
        var engine = new FakeEngine { OnStop = WaitForever };
        await using var service = new VoiceFlowRecognitionService(() => engine);
        var session = await service.StartAsync("ja-JP", null, default);
        var stop = service.StopAsync(session.SessionId, default);
        await engine.StopEntered.Task.WaitAsync(Limit);
        engine.EmitPartial("途中");

        Assert.Equal("途中", service.GetCurrentText(session.SessionId));
        await service.CancelAsync(session.SessionId, default).WaitAsync(Limit);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stop.WaitAsync(Limit));
        Assert.True(engine.Disposed);
    }

    [Fact]
    public async Task Disposing_the_service_aborts_a_running_transcription()
    {
        var engine = new FakeEngine { OnStop = WaitForever };
        var service = new VoiceFlowRecognitionService(() => engine);
        var session = await service.StartAsync("ja-JP", null, default);
        var stop = service.StopAsync(session.SessionId, default);
        await engine.StopEntered.Task.WaitAsync(Limit);

        await service.DisposeAsync().AsTask().WaitAsync(Limit);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stop);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => service.StartAsync("ja-JP", null, default));
    }

    [Theory]
    [InlineData("ja-JP", "今日は晴れ。明日は雨。")]
    [InlineData("en-US", "今日は晴れ。 明日は雨。")]
    public async Task Segments_are_joined_for_the_session_language(string language, string expected)
    {
        var engine = new FakeEngine();
        await using var session = new VoiceFlowRecognitionSession(engine, "id", language);
        engine.EmitFinal("今日は晴れ。");
        engine.EmitPartial("明日は雨。");
        Assert.Equal(expected, session.GetCurrentText());
    }

    [Theory]
    [InlineData("ja-JP", "ab")]
    [InlineData("zh-CN", "ab")]
    [InlineData("ko-KR", "a b")]
    [InlineData("en-US", "a b")]
    public void Separator_depends_on_the_language(string language, string expected) =>
        Assert.Equal(expected, TranscriptText.Join(language, ["a ", "", " b"]));
}
