using System.Globalization;
using System.Text;
using Whisper.net;

namespace VoiceFlow.Recognition;

/// <summary>
/// Local Whisper backend. Audio is recorded until the session is stopped and then
/// transcribed on this machine. No audio is uploaded or written to disk.
/// </summary>
public sealed class WhisperRecognitionEngine : IVoiceRecognitionEngine
{
    private const int SampleRate = 16000;

    // Whisper invents stock phrases when given silence, so near-silent input is never sent to it.
    private const float SilencePeak = 0.005f;

    // Inputs shorter than about a second are rejected or badly recognized; pad them with silence.
    private const int MinimumSamples = SampleRate * 3 / 2;

    private readonly string _modelPath;
    private readonly Func<IAudioRecorder> _recorderFactory;
    private readonly bool _isRuntimeSupported;
    private IAudioRecorder? _recorder;
    private string _language = "ja";
    private string? _prompt;
    private bool _disposed;

    public WhisperRecognitionEngine(string modelPath, Func<IAudioRecorder> recorderFactory, bool isRuntimeSupported = true)
    {
        _modelPath = modelPath;
        _recorderFactory = recorderFactory;
        _isRuntimeSupported = isRuntimeSupported;
    }

    public event EventHandler<RecognitionTextEventArgs>? PartialResult;
    public event EventHandler<RecognitionTextEventArgs>? FinalResult;
    public event EventHandler<RecognitionErrorEventArgs>? Error;

    public bool IsAvailable => _isRuntimeSupported && File.Exists(_modelPath);
    public string EngineId => "whisper.cpp-local";
    public IReadOnlyList<string> SupportedLanguages =>
        ["ja-JP", "en-US", "zh-CN", "zh-TW", "ko-KR", "fr-FR", "de-DE", "es-ES", "it-IT", "pt-BR", "ru-RU", "ar-SA", "hi-IN", "auto"];

    public async Task StartAsync(string language, IReadOnlyList<string>? vocabulary, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_recorder is not null)
            throw new InvalidOperationException("Recognition is already running.");
        if (!File.Exists(_modelPath))
            throw new FileNotFoundException($"Whisper model was not found at '{_modelPath}'.", _modelPath);
        if (!_isRuntimeSupported)
            throw new PlatformNotSupportedException(
                "The bundled Whisper CPU runtime requires Windows 11 or Windows Server 2022 or later. On x64, AVX, AVX2, FMA and F16C CPU support is also required.");

        _language = NormalizeLanguage(language);
        _prompt = BuildPrompt(vocabulary);

        var recorder = _recorderFactory();
        try
        {
            recorder.Start();
        }
        catch
        {
            await recorder.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        _recorder = recorder;
    }

    public async Task<string> StopAsync(CancellationToken cancellationToken)
    {
        var recorder = Interlocked.Exchange(ref _recorder, null);
        if (recorder is null)
            return string.Empty;

        try
        {
            float[] samples;
            await using (recorder.ConfigureAwait(false))
                samples = await recorder.StopAsync().ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();
            if (!samples.Any(sample => Math.Abs(sample) >= SilencePeak))
                return string.Empty;

            if (samples.Length < MinimumSamples)
                Array.Resize(ref samples, MinimumSamples);

            var transcript = await TranscribeAsync(samples, cancellationToken).ConfigureAwait(false);
            if (transcript.Length > 0)
                FinalResult?.Invoke(this, new RecognitionTextEventArgs(transcript, 0f));
            return transcript;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Error?.Invoke(this, new RecognitionErrorEventArgs("whisper_transcription_failed", ex.Message));
            throw;
        }
    }

    private async Task<string> TranscribeAsync(float[] samples, CancellationToken cancellationToken)
    {
        using var factory = WhisperFactory.FromPath(_modelPath);
        var builder = factory.CreateBuilder().WithLanguage(_language);
        if (_prompt is not null)
            builder.WithPrompt(_prompt);

        // Async disposal waits for native processing to end, which matters when cancelled midway.
        var processor = builder.Build();
        await using (processor.ConfigureAwait(false))
        {
            // Whisper segments already carry leading spaces in languages that use them.
            var transcript = new StringBuilder();
            await foreach (var segment in processor.ProcessAsync(samples, cancellationToken).ConfigureAwait(false))
            {
                transcript.Append(segment.Text);
                var text = transcript.ToString().Trim();
                if (text.Length > 0)
                    PartialResult?.Invoke(this, new RecognitionTextEventArgs(text, 0f));
            }

            cancellationToken.ThrowIfCancellationRequested();
            return transcript.ToString().Trim();
        }
    }

    private static string? BuildPrompt(IReadOnlyList<string>? vocabulary)
    {
        var terms = vocabulary?.Where(term => !string.IsNullOrWhiteSpace(term)).Distinct().ToArray();
        return terms is { Length: > 0 } ? string.Join(", ", terms) : null;
    }

    private static string NormalizeLanguage(string language) =>
        string.IsNullOrWhiteSpace(language) || language.Equals("auto", StringComparison.OrdinalIgnoreCase)
            ? "auto"
            : CultureInfo.GetCultureInfo(language).TwoLetterISOLanguageName;

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        if (Interlocked.Exchange(ref _recorder, null) is { } recorder)
            await recorder.DisposeAsync().ConfigureAwait(false);
    }
}
