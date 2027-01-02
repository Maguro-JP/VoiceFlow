using System.Globalization;
using System.Runtime.InteropServices;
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

    // Inputs shorter than about a second are rejected or badly recognized; pad them with silence.
    private const int MinimumSamples = SampleRate * 3 / 2;

    // whisper.cpp uses at most 4 threads unless told otherwise. Threads beyond the physical cores make
    // it slower, so the count follows half of the logical processors, is limited to 8, and never falls
    // below that default.
    private static readonly int TranscriptionThreads = Math.Max(
        Math.Min(4, Environment.ProcessorCount),
        Math.Min(8, Environment.ProcessorCount / 2));

    // The native library is loaded once per process. Whisper.net never retries a failed load, and Lazy
    // keeps a failure as well as a success, so every later session sees the same outcome without delay.
    private static readonly Lazy<string?> BundledRuntime = new(WhisperFactory.GetRuntimeInfo);

    // The smallest whisper.cpp model has more than 30 MB, and the part before its weights less than 1 MB.
    private const long MinimumModelSize = 1024 * 1024;

    private readonly string _modelPath;
    private readonly Func<IAudioRecorder> _recorderFactory;
    private readonly bool _isRuntimeSupported;
    private readonly Action _runtimeProbe;
    private readonly long? _expectedModelSize;
    private Recording? _recording;
    private volatile Task<CaptureEndReason> _captureEnded = new TaskCompletionSource<CaptureEndReason>().Task;
    private string _language = "ja";
    private string? _prompt;
    private bool _disposed;

    /// <param name="modelPath">The Whisper model file to transcribe with.</param>
    /// <param name="recorderFactory">Creates the recorder for one recording.</param>
    /// <param name="isRuntimeSupported">False when the operating system or CPU cannot run the bundled library.</param>
    /// <param name="runtimeProbe">
    /// Loads the native Whisper library and throws when that is not possible. It runs before anything is
    /// recorded. When omitted, the bundled library is loaded, once per process.
    /// </param>
    /// <param name="expectedModelSize">Size of the model file in bytes, when it is known.</param>
    public WhisperRecognitionEngine(
        string modelPath,
        Func<IAudioRecorder> recorderFactory,
        bool isRuntimeSupported = true,
        Action? runtimeProbe = null,
        long? expectedModelSize = null)
    {
        _expectedModelSize = expectedModelSize;
        _modelPath = modelPath;
        _recorderFactory = recorderFactory;
        _isRuntimeSupported = isRuntimeSupported;
        _runtimeProbe = runtimeProbe ?? (static () => _ = BundledRuntime.Value);
    }

    public event EventHandler<RecognitionTextEventArgs>? PartialResult;
    public event EventHandler<RecognitionTextEventArgs>? FinalResult;
    public event EventHandler<RecognitionErrorEventArgs>? Error;

    public bool IsAvailable => _isRuntimeSupported && File.Exists(_modelPath);
    public string EngineId => "whisper.cpp-local";
    public IReadOnlyList<string> SupportedLanguages =>
        ["ja-JP", "en-US", "zh-CN", "zh-TW", "ko-KR", "fr-FR", "de-DE", "es-ES", "it-IT", "pt-BR", "ru-RU", "ar-SA", "hi-IN", "auto"];

    public Task<CaptureEndReason> CaptureEnded => _captureEnded;

    public float InputLevel => Volatile.Read(ref _recording)?.Recorder.InputLevel ?? 0f;

    public async Task StartAsync(string language, IReadOnlyList<string>? vocabulary, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_recording is not null)
            throw new InvalidOperationException("Recognition is already running.");
        if (!File.Exists(_modelPath))
            throw new FileNotFoundException($"Whisper model was not found at '{_modelPath}'.", _modelPath);
        if (!_isRuntimeSupported)
            throw new PlatformNotSupportedException(
                "The bundled Whisper CPU runtime requires Windows 11 or Windows Server 2022 or later. On x64, AVX, AVX2, FMA and F16C CPU support is also required.");

        CheckModelFile();

        // Checked before recording: otherwise a library that cannot be loaded would be discovered only
        // after the user has finished speaking, and what was said would be lost.
        try
        {
            _runtimeProbe();
        }
        catch (Exception ex)
        {
            var architecture = RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
            throw new VoiceFlowRecognitionException(
                VoiceFlowErrorReason.WhisperRuntimeMissing,
                $"The native Whisper library could not be loaded. On Windows this usually means that the Microsoft Visual C++ Redistributable ({architecture}) is missing: install the latest version, then restart VoiceFlow. Loader error: {ex.Message}",
                ex);
        }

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

        // The model is read while the user speaks, so stopping does not have to wait for it.
        var model = Task.Run(() => WhisperFactory.FromPath(_modelPath));
        _captureEnded = recorder.Ended;
        _recording = new Recording(recorder, model);
    }

    public async Task<string> StopAsync(CancellationToken cancellationToken)
    {
        // Whoever takes the recording out of the field owns it, the model included. The model is
        // therefore never released by DisposeAsync while a transcription is still using it.
        var recording = Interlocked.Exchange(ref _recording, null);
        if (recording is null)
            return string.Empty;

        try
        {
            float[] samples;
            await using (recording.Recorder.ConfigureAwait(false))
                samples = await recording.Recorder.StopAsync().ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();

            // Whisper invents stock phrases for silence and steady noise, so only the part of the
            // recording that holds speech is given to it. Without speech the model is not used at all.
            if (!SpeechDetector.TryFindSpeech(samples, SampleRate, out var start, out var length))
                return string.Empty;

            ReadOnlyMemory<float> speech = samples.AsMemory(start, length);
            if (length < MinimumSamples)
            {
                var padded = new float[MinimumSamples];
                speech.CopyTo(padded);
                speech = padded;
            }

            var transcript = await TranscribeAsync(recording.Model, speech, cancellationToken).ConfigureAwait(false);
            if (transcript.Length > 0)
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
            await ReleaseModelAsync(recording.Model).ConfigureAwait(false);
        }
    }

    private async Task<string> TranscribeAsync(
        Task<WhisperFactory> model, ReadOnlyMemory<float> samples, CancellationToken cancellationToken)
    {
        WhisperFactory factory;
        try
        {
            factory = await model.ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            throw InvalidModel($"it could not be loaded ({ex.Message})", ex);
        }

        cancellationToken.ThrowIfCancellationRequested();

        var builder = factory.CreateBuilder().WithLanguage(_language).WithThreads(TranscriptionThreads);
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
                if (text.Length > 0 && !TranscriptText.IsAnnotationOnly(text))
                    PartialResult?.Invoke(this, new RecognitionTextEventArgs(text, 0f));
            }

            cancellationToken.ThrowIfCancellationRequested();

            // Whisper describes sounds that are not speech in brackets. Nothing was dictated then.
            var result = transcript.ToString().Trim();
            return TranscriptText.IsAnnotationOnly(result) ? string.Empty : result;
        }
    }

    /// <summary>Frees the model once it has finished loading.</summary>
    private static async ValueTask ReleaseModelAsync(Task<WhisperFactory> model)
    {
        try
        {
            (await model.ConfigureAwait(false)).Dispose();
        }
        catch (Exception)
        {
            // The model could not be loaded, so there is nothing to free. That failure is reported by
            // the transcription that needed the model, and not at all when the recording held no speech.
        }
    }

    /// <summary>
    /// Finds a truncated or foreign model file before the user has spoken. This costs one short read; the
    /// complete check against the published hash belongs to the download.
    /// </summary>
    /// <remarks>
    /// whisper.cpp ends the whole process, without an exception that could be caught, when a file stops within
    /// its first part. Such a file must therefore never reach it.
    /// </remarks>
    private void CheckModelFile()
    {
        // whisper.cpp model files start with this number, stored in little-endian order.
        ReadOnlySpan<byte> expectedStart = "lmgg"u8;
        Span<byte> start = stackalloc byte[expectedStart.Length];
        using var file = new FileStream(_modelPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (file.ReadAtLeast(start, start.Length, throwOnEndOfStream: false) < start.Length || !start.SequenceEqual(expectedStart))
            throw InvalidModel("it is not a whisper.cpp model");
        if (file.Length < MinimumModelSize)
            throw InvalidModel($"it has only {file.Length} bytes");
        if (_expectedModelSize is { } expected && file.Length != expected)
            throw InvalidModel($"it has {file.Length} bytes instead of {expected}");
    }

    private VoiceFlowRecognitionException InvalidModel(string problem, Exception? cause = null) => new(
        VoiceFlowErrorReason.ModelInvalid, $"The Whisper model at '{_modelPath}' cannot be used: {problem}.", cause);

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
        if (Interlocked.Exchange(ref _recording, null) is not { } recording)
            return;

        try
        {
            await recording.Recorder.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            await ReleaseModelAsync(recording.Model).ConfigureAwait(false);
        }
    }

    /// <summary>One recording in progress: its recorder and the model that is being loaded for it.</summary>
    private sealed record Recording(IAudioRecorder Recorder, Task<WhisperFactory> Model);
}
