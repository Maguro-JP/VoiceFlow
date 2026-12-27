namespace VoiceFlow.Recognition;

public sealed class VoiceFlowRecognitionSession : IAsyncDisposable
{
    private readonly IVoiceRecognitionEngine _engine;

    public VoiceFlowRecognitionSession(IVoiceRecognitionEngine engine, string sessionId)
    {
        _engine = engine;
        SessionId = sessionId;
    }

    public string SessionId { get; }
    public string EngineId => _engine.EngineId;
    public event EventHandler<RecognitionTextEventArgs>? PartialResult
    {
        add => _engine.PartialResult += value;
        remove => _engine.PartialResult -= value;
    }
    public event EventHandler<RecognitionTextEventArgs>? FinalResult
    {
        add => _engine.FinalResult += value;
        remove => _engine.FinalResult -= value;
    }

    public Task StartAsync(string language, IReadOnlyList<string>? vocabulary, CancellationToken cancellationToken) =>
        _engine.StartAsync(language, vocabulary, cancellationToken);

    public Task<string> StopAsync(CancellationToken cancellationToken) =>
        _engine.StopAsync(cancellationToken);

    public ValueTask DisposeAsync() => _engine.DisposeAsync();
}
