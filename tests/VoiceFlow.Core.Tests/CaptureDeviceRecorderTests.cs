using System.Runtime.InteropServices;
using VoiceFlow.Recognition;

namespace VoiceFlow.Core.Tests;

public class CaptureDeviceRecorderTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    private static CaptureDeviceRecorder Record(
        IAudioCaptureDevice device, TimeSpan? maxDuration = null, TimeSpan? stopTimeout = null)
    {
        var recorder = new CaptureDeviceRecorder(() => device, maxDuration ?? TimeSpan.FromMinutes(10), stopTimeout);
        recorder.Start();
        return recorder;
    }

    [Fact]
    public async Task Stop_returns_everything_the_device_delivered()
    {
        var device = new FakeCaptureDevice();
        var recorder = Record(device);
        device.Deliver(16384, -16384);
        device.Deliver(32767);

        var samples = await recorder.StopAsync();
        await recorder.DisposeAsync();

        Assert.Equal([0.5f, -0.5f, 32767 / 32768f], samples);

        // An ordinary stop is not an early end, and the device is stopped and closed exactly once.
        Assert.False(recorder.Ended.IsCompleted);
        Assert.Equal((1, 1), (device.StopCalls, device.DisposeCalls));
    }

    [Fact]
    public async Task Audio_is_kept_when_the_device_is_lost()
    {
        var device = new FakeCaptureDevice();
        await using var recorder = Record(device);
        device.Deliver(1000, 2000);

        device.Fail(new IOException("unplugged"));

        Assert.Equal(CaptureEndReason.DeviceLost, await recorder.Ended.WaitAsync(Limit));
        var samples = await recorder.StopAsync();
        Assert.Equal([1000 / 32768f, 2000 / 32768f], samples);
    }

    [Fact]
    public async Task Lost_device_is_reported_by_stop_when_nothing_was_recorded()
    {
        var device = new FakeCaptureDevice();
        await using var recorder = Record(device);

        device.Fail(new IOException("unplugged"));

        Assert.Equal(CaptureEndReason.DeviceLost, await recorder.Ended.WaitAsync(Limit));
        var failure = await Assert.ThrowsAsync<IOException>(recorder.StopAsync);
        Assert.Equal("unplugged", failure.Message);
    }

    [Fact]
    public async Task Audio_is_kept_when_the_device_cannot_be_stopped_or_closed()
    {
        var device = new FakeCaptureDevice
        {
            StopFailure = new IOException("cannot stop"),
            DisposeFailure = new IOException("cannot close"),
        };
        var recorder = Record(device);
        device.Deliver(1, 2, 3);

        Assert.Equal(3, (await recorder.StopAsync()).Length);
        await recorder.DisposeAsync();
        await recorder.DisposeAsync();

        // The device that refused to stop is not asked a second time, and is closed once.
        Assert.Equal((1, 1), (device.StopCalls, device.DisposeCalls));
        Assert.False(recorder.Ended.IsCompleted);
    }

    [Fact]
    public async Task Failure_to_stop_is_reported_when_nothing_was_recorded()
    {
        var device = new FakeCaptureDevice { StopFailure = new IOException("cannot stop") };
        var recorder = Record(device);

        var failure = await Assert.ThrowsAsync<IOException>(recorder.StopAsync);
        Assert.Equal("cannot stop", failure.Message);
        await recorder.DisposeAsync();

        Assert.Equal((1, 1), (device.StopCalls, device.DisposeCalls));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Device_that_never_confirms_the_stop_does_not_hold_the_recording_back(bool audioArrived)
    {
        var device = new FakeCaptureDevice { ReportsStop = false };
        await using var recorder = Record(device, stopTimeout: TimeSpan.FromMilliseconds(50));
        if (audioArrived)
            device.Deliver(7);

        var stop = recorder.StopAsync();
        Assert.Same(stop, await Task.WhenAny(stop, Task.Delay(Limit)));

        if (audioArrived)
            Assert.Equal(7 / 32768f, Assert.Single(await stop));
        else
            await Assert.ThrowsAsync<TimeoutException>(() => stop);
    }

    [Fact]
    public async Task Recording_ends_by_itself_at_the_longest_duration_and_keeps_the_audio()
    {
        var device = new FakeCaptureDevice();
        await using var recorder = Record(device, maxDuration: TimeSpan.FromMilliseconds(100));
        device.Deliver(Enumerable.Repeat((short)1, 1000).ToArray());
        Assert.False(recorder.Ended.IsCompleted);

        // 100 ms are 1600 samples, so this block crosses the limit.
        device.Deliver(Enumerable.Repeat((short)2, 1000).ToArray());

        Assert.Equal(CaptureEndReason.MaxDurationReached, await recorder.Ended.WaitAsync(Limit));
        device.Deliver(Enumerable.Repeat((short)3, 1000).ToArray());
        var samples = await recorder.StopAsync();
        Assert.Equal(1600, samples.Length);
        Assert.Equal((1 / 32768f, 2 / 32768f, 2 / 32768f), (samples[999], samples[1000], samples[1599]));
        Assert.Equal(1, device.StopCalls);
    }

    [Fact]
    public async Task Longest_duration_is_reported_even_when_the_device_cannot_be_stopped()
    {
        var device = new FakeCaptureDevice { StopFailure = new IOException("cannot stop") };
        await using var recorder = Record(device, maxDuration: TimeSpan.FromMilliseconds(100));

        device.Deliver(new short[2000]);

        Assert.Equal(CaptureEndReason.MaxDurationReached, await recorder.Ended.WaitAsync(Limit));
        Assert.Equal(1600, (await recorder.StopAsync()).Length);
        Assert.Equal(1, device.StopCalls);
    }

    [Fact]
    public async Task Input_level_is_the_peak_of_the_latest_block()
    {
        var device = new FakeCaptureDevice();
        var recorder = new CaptureDeviceRecorder(() => device, TimeSpan.FromMinutes(1));
        Assert.Equal(0f, recorder.InputLevel);

        recorder.Start();
        Assert.Equal(0f, recorder.InputLevel);
        device.Deliver(100, -16384, 200);
        Assert.Equal(0.5f, recorder.InputLevel);
        device.Deliver(8192);
        Assert.Equal(0.25f, recorder.InputLevel);
        device.Deliver(short.MinValue);
        Assert.Equal(1f, recorder.InputLevel);

        await recorder.StopAsync();
        Assert.Equal(0f, recorder.InputLevel);
        await recorder.DisposeAsync();
    }

    [Fact]
    public async Task Disposing_without_stopping_stops_and_closes_the_device()
    {
        var device = new FakeCaptureDevice();
        var recorder = Record(device);
        device.Deliver(1);

        await recorder.DisposeAsync();

        Assert.Equal((1, 1), (device.StopCalls, device.DisposeCalls));
        Assert.False(recorder.Ended.IsCompleted);
        Assert.Empty(await recorder.StopAsync());
    }

    [Fact]
    public async Task Device_that_cannot_be_started_is_closed_and_the_failure_is_passed_on()
    {
        var device = new FakeCaptureDevice { StartFailure = new IOException("no device") };
        var recorder = new CaptureDeviceRecorder(() => device, TimeSpan.FromMinutes(1));

        var failure = Assert.Throws<IOException>(recorder.Start);

        Assert.Equal("no device", failure.Message);
        Assert.Empty(await recorder.StopAsync());
        await recorder.DisposeAsync();
        Assert.Equal((0, 1), (device.StopCalls, device.DisposeCalls));
    }

    [Fact]
    public async Task Recorder_records_once()
    {
        await using var recorder = Record(new FakeCaptureDevice());

        Assert.Throws<InvalidOperationException>(recorder.Start);
    }

    [Fact]
    public async Task Blocks_that_arrive_while_stopping_are_kept_in_order()
    {
        using var device = new StreamingDevice();
        await using var recorder = Record(device);
        device.WaitUntilDelivered(50_000);

        var samples = await recorder.StopAsync().WaitAsync(Limit);

        // The device delivered a running count, so any lost, repeated or torn block would show.
        Assert.Equal(device.Delivered, samples.Length);
        Assert.Equal(-1, FirstSampleOutOfSequence(samples));
    }

    [Fact]
    public async Task Longest_duration_stops_a_device_that_keeps_delivering()
    {
        using var device = new StreamingDevice();
        await using var recorder = Record(device, maxDuration: TimeSpan.FromSeconds(1));

        Assert.Equal(CaptureEndReason.MaxDurationReached, await recorder.Ended.WaitAsync(Limit));
        var samples = await recorder.StopAsync().WaitAsync(Limit);

        Assert.Equal(16000, samples.Length);
        Assert.True(device.Delivered >= samples.Length);
        Assert.Equal(-1, FirstSampleOutOfSequence(samples));
    }

    private static int FirstSampleOutOfSequence(float[] samples)
    {
        for (var i = 0; i < samples.Length; i++)
        {
            if (samples[i] != StreamingDevice.ValueAt(i) / 32768f)
                return i;
        }

        return -1;
    }

    /// <summary>
    /// A device with its own capture thread, like a real one. It delivers a running count without
    /// pause until it is asked to stop, then flushes one more block and reports the end.
    /// </summary>
    private sealed class StreamingDevice : IAudioCaptureDevice
    {
        private const int BlockSamples = 160;

        // Far more than a test reads and far less than ten minutes of audio. A device that is not
        // stopped in time waits here, so that it cannot reach the recorder's own limit.
        private const int MostSamples = 2_000_000;
        private readonly Thread _capture;
        private volatile bool _stopRequested;
        private int _delivered;

        public StreamingDevice() => _capture = new Thread(Capture) { IsBackground = true };

        public event AudioBlockHandler? DataAvailable;
        public event Action<Exception?>? Stopped;

        public int Delivered => Volatile.Read(ref _delivered);

        public static short ValueAt(int sampleIndex) => (short)(sampleIndex % 30000);

        public void Start() => _capture.Start();

        public void Stop() => _stopRequested = true;

        public void Dispose()
        {
            _stopRequested = true;
            if (_capture.IsAlive)
                _capture.Join();
        }

        public void WaitUntilDelivered(int samples) =>
            Assert.True(SpinWait.SpinUntil(() => Delivered >= samples, TimeSpan.FromSeconds(10)));

        private void Capture()
        {
            var block = new short[BlockSamples];
            bool last;
            do
            {
                if (_delivered >= MostSamples)
                    SpinWait.SpinUntil(() => _stopRequested);

                last = _stopRequested;
                for (var i = 0; i < block.Length; i++)
                    block[i] = ValueAt(_delivered + i);
                DataAvailable?.Invoke(MemoryMarshal.AsBytes(block.AsSpan()));
                Volatile.Write(ref _delivered, _delivered + block.Length);
            }
            while (!last);

            Stopped?.Invoke(null);
        }
    }

    [Fact]
    public async Task Device_that_falls_silent_without_a_word_counts_as_lost()
    {
        var device = new FakeCaptureDevice();
        await using var recorder = new CaptureDeviceRecorder(
            () => device, TimeSpan.FromMinutes(10), stallTimeout: TimeSpan.FromMilliseconds(200));
        recorder.Start();
        device.Deliver(1000);

        Assert.Equal(CaptureEndReason.DeviceLost, await recorder.Ended.WaitAsync(Limit));
        Assert.Equal(0f, recorder.InputLevel);
        Assert.Single(await recorder.StopAsync());
    }

    [Fact]
    public async Task Device_that_has_not_begun_or_was_stopped_is_not_lost()
    {
        var timeout = TimeSpan.FromMilliseconds(50);
        var slow = new CaptureDeviceRecorder(() => new FakeCaptureDevice(), TimeSpan.FromMinutes(10), stallTimeout: timeout);
        slow.Start();

        var device = new FakeCaptureDevice();
        var stopped = new CaptureDeviceRecorder(() => device, TimeSpan.FromMinutes(10), stallTimeout: timeout);
        stopped.Start();
        device.Deliver(1);
        await stopped.StopAsync();

        await Task.Delay(timeout * 6);
        Assert.False(slow.Ended.IsCompleted);
        Assert.False(stopped.Ended.IsCompleted);
        await slow.DisposeAsync();
        await stopped.DisposeAsync();
        device.Deliver(2);
    }
}
