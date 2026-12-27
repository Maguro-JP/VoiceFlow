namespace VoiceFlow.Recognition;

public sealed class VoiceFlowRecognitionSession : IAsyncDisposable
{
    private readonly IVoiceRecognitionEngine _engine;
    private readonly object _sync = new();
    private readonly List<string> _finalSegments = [];
    private string _partialText = "";

    public VoiceFlowRecognitionSession(IVoiceRecognitionEngine engine, string sessionId)
    {
        _engine = engine;
        SessionId = sessionId;
        _engine.PartialResult += OnPartialResult;
        _engine.FinalResult += OnFinalResult;
    }

    public string SessionId { get; }
    public string EngineId => _engine.EngineId;

    public string GetCurrentText()
    {
        lock (_sync)
        {
            var finalText = string.Join(" ", _finalSegments);
            return string.IsNullOrWhiteSpace(_partialText)
                ? finalText
                : string.Join(" ", new[] { finalText, _partialText }.Where(s => !string.IsNullOrWhiteSpace(s)));
        }
    }

    private void OnPartialResult(object? sender, RecognitionTextEventArgs e)
    {
        lock (_sync) _partialText = e.Text;
    }

    private void OnFinalResult(object? sender, RecognitionTextEventArgs e)
    {
        lock (_sync)
        {
            _finalSegments.Add(e.Text);
            _partialText = "";
        }
    }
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

    public ValueTask DisposeAsync()
    {
        _engine.PartialResult -= OnPartialResult;
        _engine.FinalResult -= OnFinalResult;
        return _engine.DisposeAsync();
    }
}
