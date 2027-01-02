using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace VoiceFlow.Recognition;

/// <summary>
/// Records one utterance from a capture device into memory. Audio that was captured is kept when the
/// device fails, and capture stops by itself at the time limit; both are reported through <see cref="Ended"/>.
/// The device raises its events on its own thread, so every field shared with it is guarded.
/// </summary>
public sealed class CaptureDeviceRecorder : IAudioRecorder
{
    private const int SampleRate = 16000;
    private static readonly TimeSpan DefaultStopTimeout = TimeSpan.FromSeconds(5);

    // Audio arrives every 100 ms. The limit is far above that so that a busy computer does not trigger it.
    private static readonly TimeSpan DefaultStallTimeout = TimeSpan.FromSeconds(3);

    private readonly object _sync = new();
    private readonly MemoryStream _pcm = new();
    private readonly TaskCompletionSource _captureStopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<CaptureEndReason> _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Func<IAudioCaptureDevice> _deviceFactory;
    private readonly long _maxBytes;
    private readonly TimeSpan _stopTimeout;
    private readonly TimeSpan _stallTimeout;
    private readonly Timer _stallTimer;

    // Guarded by _sync.
    private IAudioCaptureDevice? _device;
    private Task? _stopping;
    private Exception? _captureFailure;
    private bool _started;
    private bool _stopRequested;
    private bool _limitReached;
    private bool _finished;

    private volatile float _inputLevel;

    /// <param name="deviceFactory">Creates the device to record from. Called once, by <see cref="Start"/>.</param>
    /// <param name="maxDuration">Audio beyond this duration is not kept; capture stops when it is reached.</param>
    /// <param name="stopTimeout">How long to wait for the device to finish after asking it to stop.</param>
    /// <param name="stallTimeout">
    /// How long the device may deliver nothing, once it has begun to, before it counts as lost. A driver does not
    /// always report that a microphone is gone. Waiting for the first audio is not limited, because a wireless
    /// headset can take seconds to begin.
    /// </param>
    public CaptureDeviceRecorder(
        Func<IAudioCaptureDevice> deviceFactory, TimeSpan maxDuration,
        TimeSpan? stopTimeout = null, TimeSpan? stallTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(deviceFactory);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(maxDuration, TimeSpan.Zero);
        _deviceFactory = deviceFactory;
        _maxBytes = (long)(maxDuration.TotalSeconds * SampleRate) * sizeof(short);
        _stopTimeout = stopTimeout ?? DefaultStopTimeout;
        _stallTimeout = stallTimeout ?? DefaultStallTimeout;
        _stallTimer = new Timer(_ => OnStalled());
    }

    public Task<CaptureEndReason> Ended => _ended.Task;

    public float InputLevel => _inputLevel;

    public void Start()
    {
        lock (_sync)
        {
            if (_started)
                throw new InvalidOperationException("The recorder has already been started.");
            _started = true;
        }

        var device = _deviceFactory();
        device.DataAvailable += pcm => OnDataAvailable(device, pcm);
        device.Stopped += OnStopped;
        try
        {
            device.Start();
        }
        catch
        {
            Release(device);
            throw;
        }

        lock (_sync)
            _device = device;
    }

    public async Task<float[]> StopAsync()
    {
        IAudioCaptureDevice? device;
        lock (_sync)
        {
            _stopRequested = true;
            StopWatchingForStall();
            device = _device;
        }

        if (device is null)
            return [];

        Exception? failure = null;
        try
        {
            await StopCaptureAsync(device).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            failure = ex;
        }

        float[] samples;
        lock (_sync)
        {
            samples = ToSamples();
            failure ??= _captureFailure;
        }

        // What was said before the device failed is still worth transcribing.
        // The failure is reported only when it left nothing to transcribe.
        if (samples.Length == 0 && failure is not null)
            ExceptionDispatchInfo.Throw(failure);

        return samples;
    }

    public async ValueTask DisposeAsync()
    {
        IAudioCaptureDevice? device;
        lock (_sync)
        {
            _stopRequested = true;
            StopWatchingForStall();
            device = _device;
            _device = null;
        }

        await _stallTimer.DisposeAsync().ConfigureAwait(false);

        if (device is null)
            return;

        try
        {
            await StopCaptureAsync(device).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The device may already be gone. Releasing it must continue regardless.
        }

        Release(device);
    }

    /// <summary>
    /// Asks the device to stop and waits until its capture thread has delivered the remaining audio.
    /// This runs once; later callers observe the same outcome, so a device that failed to stop is not
    /// asked again and is not waited for twice.
    /// </summary>
    private Task StopCaptureAsync(IAudioCaptureDevice device)
    {
        lock (_sync)
        {
            // Started on the thread pool: the device must not be called while _sync is held,
            // and never from inside its own data callback.
            return _stopping ??= Task.Run(async () =>
            {
                device.Stop();
                await _captureStopped.Task.WaitAsync(_stopTimeout).ConfigureAwait(false);
            });
        }
    }

    private void OnDataAvailable(IAudioCaptureDevice device, ReadOnlySpan<byte> pcm)
    {
        var reachedLimit = false;
        lock (_sync)
        {
            var room = _maxBytes - _pcm.Length;
            if (room > 0)
            {
                _pcm.Write(pcm[..(int)Math.Min(pcm.Length, room)]);
                reachedLimit = _pcm.Length >= _maxBytes;
                _limitReached = reachedLimit;
            }

            if (!_finished)
                _stallTimer.Change(_stallTimeout, Timeout.InfiniteTimeSpan);
        }

        _inputLevel = PeakLevel(pcm);
        if (reachedLimit)
            _ = StopAtLimitAsync(device);
    }

    private async Task StopAtLimitAsync(IAudioCaptureDevice device)
    {
        try
        {
            await StopCaptureAsync(device).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The device could not be stopped cleanly, so its own notification may never arrive.
            // The recording is complete all the same.
            ReportEnd(CaptureEndReason.MaxDurationReached);
        }
    }

    private void OnStopped(Exception? failure)
    {
        bool limitReached;
        lock (_sync)
        {
            _captureFailure ??= failure;
            limitReached = _limitReached;
            StopWatchingForStall();
        }

        _inputLevel = 0;
        _captureStopped.TrySetResult();
        ReportEnd(limitReached ? CaptureEndReason.MaxDurationReached : CaptureEndReason.DeviceLost);
    }

    private void OnStalled()
    {
        lock (_sync)
        {
            if (_finished)
                return;
        }

        _inputLevel = 0;
        ReportEnd(CaptureEndReason.DeviceLost);
    }

    /// <summary>After this, late audio no longer restarts the timer. The caller holds _sync.</summary>
    private void StopWatchingForStall()
    {
        if (_finished)
            return;

        _finished = true;
        _stallTimer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Reports that capture ended by itself. A stop the caller asked for is not reported.</summary>
    private void ReportEnd(CaptureEndReason reason)
    {
        lock (_sync)
        {
            if (_stopRequested)
                return;
        }

        _ended.TrySetResult(reason);
    }

    /// <summary>Converts what has been captured. The caller holds _sync.</summary>
    private float[] ToSamples()
    {
        var pcm = MemoryMarshal.Cast<byte, short>(_pcm.GetBuffer().AsSpan(0, (int)_pcm.Length));
        var samples = new float[pcm.Length];
        for (var i = 0; i < pcm.Length; i++)
            samples[i] = pcm[i] / 32768f;
        return samples;
    }

    private static float PeakLevel(ReadOnlySpan<byte> pcm)
    {
        var peak = 0;
        foreach (var sample in MemoryMarshal.Cast<byte, short>(pcm))
            peak = Math.Max(peak, Math.Abs((int)sample));
        return Math.Min(1f, peak / 32768f);
    }

    private static void Release(IAudioCaptureDevice device)
    {
        try
        {
            device.Dispose();
        }
        catch (Exception)
        {
            // A device that failed to stop can fail again while closing. Nothing else can release it,
            // and the audio already captured must not be lost over it.
        }
    }
}
