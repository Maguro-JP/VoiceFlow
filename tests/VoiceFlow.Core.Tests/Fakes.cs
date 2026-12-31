using VoiceFlow.Recognition;

namespace VoiceFlow.Core.Tests;

internal sealed class FakeEngine : IVoiceRecognitionEngine
{
    public event EventHandler<RecognitionTextEventArgs>? PartialResult;
    public event EventHandler<RecognitionTextEventArgs>? FinalResult;
#pragma warning disable CS0067 // Required by the interface, unused by the fake.
    public event EventHandler<RecognitionErrorEventArgs>? Error;
#pragma warning restore CS0067

    public bool IsAvailable { get; init; } = true;
    public string EngineId => "fake";
    public IReadOnlyList<string> SupportedLanguages => ["ja-JP", "en-US"];
    public Func<CancellationToken, Task<string>> OnStop { get; init; } = _ => Task.FromResult("結果");
    public Exception? StartFailure { get; init; }
    public bool Disposed { get; private set; }
    public TaskCompletionSource StopEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task StartAsync(string language, IReadOnlyList<string>? vocabulary, CancellationToken cancellationToken) =>
        StartFailure is null ? Task.CompletedTask : Task.FromException(StartFailure);

    public Task<string> StopAsync(CancellationToken cancellationToken)
    {
        StopEntered.TrySetResult();
        return OnStop(cancellationToken);
    }

    public void EmitPartial(string text) => PartialResult?.Invoke(this, new(text, 0));
    public void EmitFinal(string text) => FinalResult?.Invoke(this, new(text, 0));

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}

internal sealed class FakeRecorder(float[] samples) : IAudioRecorder
{
    public bool Disposed { get; private set; }
    public void Start() { }
    public Task<float[]> StopAsync() => Task.FromResult(samples);
    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}
