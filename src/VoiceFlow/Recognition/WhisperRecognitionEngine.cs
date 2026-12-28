using System.Globalization;
using NAudio.Wave;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using Whisper.net;

namespace VoiceFlow.Recognition;

/// <summary>
/// Local Whisper backend. Audio is captured as 16 kHz mono PCM WAV and processed
/// locally when the session is stopped. No audio is uploaded.
/// </summary>
public sealed class WhisperRecognitionEngine : IVoiceRecognitionEngine
{
    private const int SampleRate = 16000;
    private readonly object _sync = new();
    private readonly string _modelPath;
    private WaveInEvent? _capture;
    private WaveFileWriter? _waveWriter;
    private string? _audioFilePath;
    private TaskCompletionSource<bool>? _recordingStopped;
    private string _language = "ja";
    private bool _started;
    private bool _disposed;

    public WhisperRecognitionEngine(string? modelPath = null)
    {
        _modelPath = modelPath ?? Environment.GetEnvironmentVariable("VOICEFLOW_WHISPER_MODEL_PATH")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MaguroJP", "VoiceFlow", "models", "ggml-small.bin");
    }

    public event EventHandler<RecognitionTextEventArgs>? PartialResult;
    public event EventHandler<RecognitionTextEventArgs>? FinalResult;
    public event EventHandler<RecognitionErrorEventArgs>? Error;

    public bool IsAvailable => File.Exists(_modelPath) && IsRuntimeSupported;
    public string EngineId => "whisper.cpp-local";
    public IReadOnlyList<string> SupportedLanguages =>
        ["ja-JP", "en-US", "zh-CN", "zh-TW", "ko-KR", "fr-FR", "de-DE", "es-ES", "it-IT", "pt-BR", "ru-RU", "ar-SA", "hi-IN", "auto"];

    private static bool IsRuntimeSupported
    {
        get
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348))
                return false;

            var architecture = RuntimeInformation.ProcessArchitecture;
            return architecture is not (Architecture.X64 or Architecture.X86)
                || (Avx.IsSupported && Avx2.IsSupported && Fma.IsSupported && F16c.IsSupported);
        }
    }

    public Task StartAsync(string language, IReadOnlyList<string>? vocabulary, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started)
            throw new InvalidOperationException("Recognition is already running.");
        if (!File.Exists(_modelPath))
            throw new FileNotFoundException(
                $"Whisper model was not found. Place a GGML model at '{_modelPath}' or set VOICEFLOW_WHISPER_MODEL_PATH.",
                _modelPath);
        if (!IsRuntimeSupported)
            throw new PlatformNotSupportedException(
                "The bundled Whisper CPU runtime requires Windows 11 or Windows Server 2022 or later. On x64, AVX, AVX2, FMA and F16C CPU support is also required.");

        _language = NormalizeLanguage(language);
        var audioFilePath = Path.Combine(Path.GetTempPath(), $"VoiceFlow-{Guid.NewGuid():N}.wav");
        var format = new WaveFormat(SampleRate, 16, 1);
        var writer = new WaveFileWriter(audioFilePath, format);
        var capture = new WaveInEvent
        {
            WaveFormat = format,
            BufferMilliseconds = 100
        };
        var stopped = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        capture.DataAvailable += (_, args) =>
        {
            lock (_sync)
            {
                if (_waveWriter is not null && args.BytesRecorded > 0)
                    _waveWriter.Write(args.Buffer, 0, args.BytesRecorded);
            }
        };
        capture.RecordingStopped += (_, args) =>
        {
            if (args.Exception is not null)
                stopped.TrySetException(args.Exception);
            else
                stopped.TrySetResult(true);
        };

        lock (_sync)
        {
            _audioFilePath = audioFilePath;
            _waveWriter = writer;
            _capture = capture;
            _recordingStopped = stopped;
            _started = true;
        }

        try
        {
            capture.StartRecording();
            return Task.CompletedTask;
        }
        catch
        {
            CleanupCapture();
            throw;
        }
    }

    public async Task<string> StopAsync(CancellationToken cancellationToken)
    {
        WaveInEvent? capture;
        TaskCompletionSource<bool>? stopped;
        lock (_sync)
        {
            capture = _capture;
            stopped = _recordingStopped;
        }

        if (capture is null || stopped is null)
            return string.Empty;

        try
        {
            capture.StopRecording();
            await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
            cancellationToken.ThrowIfCancellationRequested();

            string audioFilePath;
            lock (_sync)
            {
                _waveWriter?.Flush();
                _waveWriter?.Dispose();
                _waveWriter = null;
                audioFilePath = _audioFilePath ?? throw new InvalidOperationException("Audio capture file is unavailable.");
            }

            using var audio = File.OpenRead(audioFilePath);
            using var factory = WhisperFactory.FromPath(_modelPath);
            using var processor = factory.CreateBuilder()
                .WithLanguage(_language)
                .Build();

            var segments = new List<string>();
            await foreach (var result in processor.ProcessAsync(audio).WithCancellation(cancellationToken))
            {
                var text = result.Text?.Trim();
                if (string.IsNullOrWhiteSpace(text))
                    continue;

                segments.Add(text);
                var separator = _language is "ja" or "zh" or "ko" ? "" : " ";
                PartialResult?.Invoke(this, new RecognitionTextEventArgs(string.Join(separator, segments), 0f));
            }

            var finalSeparator = _language is "ja" or "zh" or "ko" ? "" : " ";
            var transcript = string.Join(finalSeparator, segments);
            if (!string.IsNullOrWhiteSpace(transcript))
                FinalResult?.Invoke(this, new RecognitionTextEventArgs(transcript, 0f));

            return transcript;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Error?.Invoke(this, new RecognitionErrorEventArgs("whisper_transcription_failed", ex.Message));
            throw;
        }
        finally
        {
            CleanupCapture();
        }
    }

    private static string NormalizeLanguage(string language)
    {
        if (string.IsNullOrWhiteSpace(language) || language.Equals("auto", StringComparison.OrdinalIgnoreCase))
            return "auto";

        var culture = CultureInfo.GetCultureInfo(language);
        return culture.TwoLetterISOLanguageName;
    }

    private void CleanupCapture()
    {
        WaveInEvent? capture;
        string? audioFilePath;
        lock (_sync)
        {
            capture = _capture;
            _capture = null;
            _recordingStopped = null;
            _waveWriter?.Dispose();
            _waveWriter = null;
            audioFilePath = _audioFilePath;
            _audioFilePath = null;
            _started = false;
        }

        if (capture is not null)
        {
            capture.Dispose();
        }

        if (audioFilePath is not null)
        {
            try { File.Delete(audioFilePath); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;

        _disposed = true;
        WaveInEvent? capture;
        lock (_sync)
            capture = _capture;

        if (capture is not null)
        {
            try
            {
                capture.StopRecording();
                TaskCompletionSource<bool>? stopped;
                lock (_sync)
                    stopped = _recordingStopped;
                if (stopped is not null)
                    await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (Exception)
            {
                // Disposal must continue even if the device has already stopped or reports an error.
            }
        }

        CleanupCapture();
    }
}
