namespace VoiceFlow.Recognition;

public sealed class VoiceFlowRecognitionSession : IAsyncDisposable
{
    private readonly IVoiceRecognitionEngine _engine;
    private readonly object _sync = new();
    private readonly List<string> _finalSegments = [];
    private readonly CancellationTokenSource _cancellation = new();
    private readonly CancellationTokenSource _ended = new();
    private readonly string _language;
    private string _partialText = "";

    public VoiceFlowRecognitionSession(IVoiceRecognitionEngine engine, string sessionId, string language, SessionOrigin origin = SessionOrigin.Host)
    {
        Origin = origin;
        _language = language;
        _engine = engine;
        SessionId = sessionId;
        _engine.PartialResult += OnPartialResult;
        _engine.FinalResult += OnFinalResult;
    }

    public string SessionId { get; }

    public SessionOrigin Origin { get; }

    /// <summary>Cancelled when the session is over, whatever the outcome.</summary>
    public CancellationToken Ended => _ended.Token;

    public string EngineId => _engine.EngineId;

    /// <summary>
    /// Completes when recording ends by itself, for example because the microphone was unplugged or the
    /// longest recording time was reached. Stopping the session afterwards still returns what was said.
    /// Never completes for engines that cannot tell.
    /// </summary>
    public Task<CaptureEndReason> CaptureEnded => _engine.CaptureEnded;

    /// <summary>Current input level from 0 to 1. 0 when nothing is being recorded or the engine does not know it.</summary>
    public float InputLevel => _engine.InputLevel;

    public string GetCurrentText()
    {
        lock (_sync)
        {
            return TranscriptText.Join(_language, _finalSegments.Append(_partialText));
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

    public Task StartAsync(IReadOnlyList<string>? vocabulary, CancellationToken cancellationToken) =>
        _engine.StartAsync(_language, vocabulary, cancellationToken);

    /// <summary>Aborts transcription that is in progress or about to begin.</summary>
    public void RequestCancellation() => _cancellation.Cancel();

    public async Task<string> StopAsync(CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _cancellation.Token);
        return await _engine.StopAsync(linked.Token);
    }

    public ValueTask DisposeAsync()
    {
        _ended.Cancel();
        _engine.PartialResult -= OnPartialResult;
        _engine.FinalResult -= OnFinalResult;
        return _engine.DisposeAsync();
    }
}
