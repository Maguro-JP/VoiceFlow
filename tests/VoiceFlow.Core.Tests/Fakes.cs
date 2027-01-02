using System.Runtime.InteropServices;
using VoiceFlow.Recognition;

namespace VoiceFlow.Core.Tests;

internal sealed class FakeEngine : IVoiceRecognitionEngine
{
    private readonly TaskCompletionSource<CaptureEndReason> _captureEnded =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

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

    /// <summary>Start does not finish before this does.</summary>
    public Task StartGate { get; init; } = Task.CompletedTask;
    public TaskCompletionSource StartEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool Disposed { get; private set; }
    public TaskCompletionSource StopEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<CaptureEndReason> CaptureEnded => _captureEnded.Task;
    public float InputLevel { get; set; }

    public Task StartAsync(string language, IReadOnlyList<string>? vocabulary, CancellationToken cancellationToken)
    {
        StartEntered.TrySetResult();
        return StartFailure is null ? StartGate : Task.FromException(StartFailure);
    }

    public Task<string> StopAsync(CancellationToken cancellationToken)
    {
        StopEntered.TrySetResult();
        return OnStop(cancellationToken);
    }

    public void EmitPartial(string text) => PartialResult?.Invoke(this, new(text, 0));
    public void EmitFinal(string text) => FinalResult?.Invoke(this, new(text, 0));
    public void EndCapture(CaptureEndReason reason) => _captureEnded.TrySetResult(reason);

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}

internal sealed class FakeRecorder(float[] samples) : IAudioRecorder
{
    private readonly TaskCompletionSource<CaptureEndReason> _ended =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Runs when recording starts, in place of opening a device.</summary>
    public Action? OnStart { get; init; }
    public bool Disposed { get; private set; }

    public Task<CaptureEndReason> Ended => _ended.Task;
    public float InputLevel { get; set; }

    public void Start() => OnStart?.Invoke();
    public Task<float[]> StopAsync() => Task.FromResult(samples);
    public void EndCapture(CaptureEndReason reason) => _ended.TrySetResult(reason);

    public ValueTask DisposeAsync()
    {
        Disposed = true;
        return ValueTask.CompletedTask;
    }
}

/// <summary>A sound input that is driven by the test: it delivers and fails exactly when told to.</summary>
internal sealed class FakeCaptureDevice : IAudioCaptureDevice
{
    private int _stopCalls;
    private int _disposeCalls;
    private int _ended;

    public event AudioBlockHandler? DataAvailable;
    public event Action<Exception?>? Stopped;

    public Exception? StartFailure { get; init; }
    public Exception? StopFailure { get; init; }
    public Exception? DisposeFailure { get; init; }

    /// <summary>False for a device that accepts the request to stop but never reports that capture ended.</summary>
    public bool ReportsStop { get; init; } = true;

    public bool Started { get; private set; }
    public int StopCalls => Volatile.Read(ref _stopCalls);
    public int DisposeCalls => Volatile.Read(ref _disposeCalls);

    public void Start()
    {
        if (StartFailure is not null)
            throw StartFailure;
        Started = true;
    }

    public void Deliver(params short[] samples) => DataAvailable?.Invoke(MemoryMarshal.AsBytes(samples.AsSpan()));

    /// <summary>Ends capture the way a device does when it is unplugged.</summary>
    public void Fail(Exception failure) => End(failure);

    public void Stop()
    {
        Interlocked.Increment(ref _stopCalls);
        if (StopFailure is not null)
            throw StopFailure;
        if (ReportsStop)
            End(null);
    }

    /// <summary>Reports the end of capture once, as a real device does.</summary>
    private void End(Exception? failure)
    {
        if (Interlocked.Exchange(ref _ended, 1) == 0)
            Stopped?.Invoke(failure);
    }

    public void Dispose()
    {
        Interlocked.Increment(ref _disposeCalls);
        if (DisposeFailure is not null)
            throw DisposeFailure;
    }
}
