namespace VoiceFlow.Recognition;

/// <summary>Who started a session.</summary>
public enum SessionOrigin
{
    /// <summary>The VoiceFlow app itself.</summary>
    Host,

    /// <summary>Another application, through the SDK.</summary>
    Sdk,
}

/// <summary>
/// Owns the single active recording session shared by the desktop UI and SDK clients.
/// Engine work always runs on the thread pool so callers on a UI thread never freeze.
/// </summary>
public sealed class VoiceFlowRecognitionService : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Func<IVoiceRecognitionEngine> _engineFactory;
    private volatile VoiceFlowRecognitionSession? _activeSession;

    public VoiceFlowRecognitionService(Func<IVoiceRecognitionEngine> engineFactory) =>
        _engineFactory = engineFactory;

    /// <summary>The session that is recording or being transcribed, or null.</summary>
    public VoiceFlowRecognitionSession? ActiveSession => _activeSession;

    /// <summary>
    /// Raised on a worker thread whenever <see cref="ActiveSession"/> changes, so that the app can show that the
    /// microphone is in use. Handlers must return at once and must not call back into the service.
    /// </summary>
    public event EventHandler? ActiveSessionChanged;

    private void SetActiveSession(VoiceFlowRecognitionSession? session)
    {
        _activeSession = session;
        ActiveSessionChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task<string> GetStatusAsync()
    {
        await using var engine = _engineFactory();
        return engine.IsAvailable
            ? $"host-ready;engine={engine.EngineId};languages={string.Join(",", engine.SupportedLanguages)}"
            : "host-ready;recognition-unavailable";
    }

    public Task<VoiceFlowRecognitionSession> StartAsync(
        string language, IReadOnlyList<string>? vocabulary, CancellationToken cancellationToken,
        SessionOrigin origin = SessionOrigin.Host) =>
        Task.Run(() => StartCoreAsync(language, vocabulary, origin, cancellationToken), cancellationToken);

    private async Task<VoiceFlowRecognitionSession> StartCoreAsync(
        string language, IReadOnlyList<string>? vocabulary, SessionOrigin origin, CancellationToken cancellationToken)
    {
        if (_activeSession is not null)
            throw new VoiceFlowRecognitionException(
                VoiceFlowErrorReason.SessionBusy, "A transcription session is already active.");

        await _gate.WaitAsync(cancellationToken);
        try
        {
            ObjectDisposedException.ThrowIf(_shutdown.IsCancellationRequested, this);
            if (_activeSession is not null)
                throw new VoiceFlowRecognitionException(
                    VoiceFlowErrorReason.SessionBusy, "A transcription session is already active.");

            var engine = _engineFactory();
            if (!engine.IsAvailable || !engine.SupportedLanguages.Contains(language, StringComparer.OrdinalIgnoreCase))
            {
                await engine.DisposeAsync();
                throw new VoiceFlowRecognitionException(
                    VoiceFlowErrorReason.EngineUnavailable,
                    $"The selected recognition engine is unavailable or does not support {language}. Check the engine configuration, model files, and installed speech resources.");
            }

            var session = new VoiceFlowRecognitionSession(engine, Guid.NewGuid().ToString("N"), language, origin);
            try
            {
                await session.StartAsync(vocabulary, cancellationToken);
                SetActiveSession(session);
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

    public string GetCurrentText(string sessionId) => FindSession(sessionId).GetCurrentText();

    /// <summary>Discards the session. If it is being transcribed, that work is aborted first.</summary>
    public Task CancelAsync(string sessionId, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        FindSession(sessionId).RequestCancellation();
        await _gate.WaitAsync(cancellationToken);
        try
        {
            // An aborted StopAsync has already cleaned the session up by the time the gate opens.
            if (_activeSession is { } session && session.SessionId == sessionId)
            {
                SetActiveSession(null);
                await session.DisposeAsync();
            }
        }
        finally
        {
            _gate.Release();
        }
    }, cancellationToken);

    /// <summary>
    /// Stops recording and returns the transcript. The session stays readable through
    /// <see cref="GetCurrentText"/> while transcription is running.
    /// </summary>
    public Task<string> StopAsync(string sessionId, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var session = FindSession(sessionId);
            try
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _shutdown.Token);
                return await session.StopAsync(linked.Token);
            }
            finally
            {
                SetActiveSession(null);
                await session.DisposeAsync();
            }
        }
        finally
        {
            _gate.Release();
        }
    }, cancellationToken);

    private VoiceFlowRecognitionSession FindSession(string sessionId) =>
        _activeSession is { } session && string.Equals(session.SessionId, sessionId, StringComparison.Ordinal)
            ? session
            : throw new KeyNotFoundException("The transcription session was not found.");

    public async ValueTask DisposeAsync()
    {
        // Abort a running transcription so the application can exit promptly.
        await _shutdown.CancelAsync();
        await _gate.WaitAsync();
        try
        {
            if (_activeSession is { } session)
            {
                SetActiveSession(null);
                await session.DisposeAsync();
            }
        }
        finally
        {
            _gate.Release();
        }
    }
}
