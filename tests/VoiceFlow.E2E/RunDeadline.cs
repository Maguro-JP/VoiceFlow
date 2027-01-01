namespace VoiceFlow.E2E;

/// <summary>
/// Ends a run that takes longer than any healthy run can, so that the report is still written.
/// A surrounding job that simply cuts the process off would leave nothing to read.
/// Exactly one side gets to finish the run: the run itself, or the deadline.
/// </summary>
internal sealed class RunDeadline : IDisposable
{
    private readonly Timer _timer;
    private int _settled;

    public RunDeadline(TimeSpan limit, Action onExpired)
    {
        _timer = new Timer(
            _ =>
            {
                if (Interlocked.Exchange(ref _settled, 1) == 0)
                    onExpired();
            },
            null,
            limit,
            Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// Called by the run when it is over. True means the run finishes normally;
    /// false means the deadline fired first and is finishing the run.
    /// </summary>
    public bool TryFinish() => Interlocked.Exchange(ref _settled, 1) == 0;

    public void Dispose() => _timer.Dispose();
}
