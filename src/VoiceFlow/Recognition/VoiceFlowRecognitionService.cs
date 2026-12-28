namespace VoiceFlow.Recognition;

public sealed class VoiceFlowRecognitionService : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Func<IVoiceRecognitionEngine> _engineFactory;
    private VoiceFlowRecognitionSession? _activeSession;

    public VoiceFlowRecognitionService(Func<IVoiceRecognitionEngine>? engineFactory = null) =>
        _engineFactory = engineFactory ?? VoiceFlowEngineFactory.CreateDefault;

    public async Task<string> GetStatusAsync()
    {
        await using var engine = _engineFactory();
        return engine.IsAvailable
            ? $"host-ready;engine={engine.EngineId};languages={string.Join(",", engine.SupportedLanguages)}"
            : "host-ready;recognition-unavailable";
    }

    public async Task<VoiceFlowRecognitionSession> StartAsync(
        string language,
        IReadOnlyList<string>? vocabulary,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_activeSession is not null)
                throw new InvalidOperationException("A transcription session is already active.");

            var engine = _engineFactory();
            if (!engine.IsAvailable || !engine.SupportedLanguages.Contains(language, StringComparer.OrdinalIgnoreCase))
            {
                await engine.DisposeAsync();
                throw new InvalidOperationException($"The selected recognition engine is unavailable or does not support {language}. Check the engine configuration, model files, and installed speech resources.");
            }

            var session = new VoiceFlowRecognitionSession(engine, Guid.NewGuid().ToString("N"));
            try
            {
                await session.StartAsync(language, vocabulary, cancellationToken);
                _activeSession = session;
                return session;
            }
            catch
            {
                await session.DisposeAsync();
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public string GetCurrentText(string sessionId)
    {
        var session = _activeSession;
        if (session is null || !string.Equals(session.SessionId, sessionId, StringComparison.Ordinal))
            throw new KeyNotFoundException("The transcription session was not found.");
        return session.GetCurrentText();
    }

    public async Task CancelAsync(string sessionId, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_activeSession is null || !string.Equals(_activeSession.SessionId, sessionId, StringComparison.Ordinal))
                throw new KeyNotFoundException("The transcription session was not found.");

            var session = _activeSession;
            _activeSession = null;
            await session.DisposeAsync();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<string> StopAsync(string sessionId, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_activeSession is null || !string.Equals(_activeSession.SessionId, sessionId, StringComparison.Ordinal))
                throw new KeyNotFoundException("The transcription session was not found.");

            var session = _activeSession;
            _activeSession = null;
            try
            {
                return await session.StopAsync(cancellationToken);
            }
            finally
            {
                await session.DisposeAsync();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_activeSession is not null)
            {
                await _activeSession.DisposeAsync();
                _activeSession = null;
            }
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
        }
    }
}
