using System.Globalization;
using System.Speech.Recognition;

namespace VoiceFlow.Recognition;

/// <summary>
/// Adapter for the Windows System.Speech recognizer. Availability is detected
/// at runtime because Japanese recognition resources are not installed on all PCs.
/// </summary>
public sealed class SystemSpeechRecognitionEngine : IVoiceRecognitionEngine
{
    private static readonly TimeSpan MaxDuration = TimeSpan.FromMinutes(10);

    private SpeechRecognitionEngine? _recognizer;
    private readonly List<string> _recognized = [];
    private readonly object _sync = new();
    private TaskCompletionSource<string>? _completion;
    private bool _started;
    private volatile bool _stopRequested;
    private Timer? _durationLimit;
    private string _language = "";

    // The level of the recognition in progress. Each recognition writes to its own meter, so a level
    // event that arrives after recognition has ended cannot show up as the current level.
    private volatile InputMeter? _meter;

    private readonly TaskCompletionSource<CaptureEndReason> _captureEnded =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public event EventHandler<RecognitionTextEventArgs>? PartialResult;
    public event EventHandler<RecognitionTextEventArgs>? FinalResult;
    public event EventHandler<RecognitionErrorEventArgs>? Error;

    public bool IsAvailable => SpeechRecognitionEngine.InstalledRecognizers().Count > 0;
    public string EngineId => "windows-system-speech";
    public IReadOnlyList<string> SupportedLanguages => SpeechRecognitionEngine.InstalledRecognizers()
        .Select(r => r.Culture.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public Task<CaptureEndReason> CaptureEnded => _captureEnded.Task;

    public float InputLevel => _meter?.Level ?? 0f;

    public Task StartAsync(string language, IReadOnlyList<string>? vocabulary, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_started)
            throw new InvalidOperationException("Recognition is already running.");
        if (string.IsNullOrWhiteSpace(language))
            throw new ArgumentException("Language is required.", nameof(language));

        var culture = CultureInfo.GetCultureInfo(language);
        var recognizerInfo = SpeechRecognitionEngine.InstalledRecognizers()
            .FirstOrDefault(r => string.Equals(r.Culture.Name, culture.Name, StringComparison.OrdinalIgnoreCase));

        if (recognizerInfo is null)
            throw new InvalidOperationException($"Windows speech recognition resources for {culture.Name} are not installed.");

        SpeechRecognitionEngine? recognizer = null;
        try
        {
            recognizer = new SpeechRecognitionEngine(recognizerInfo);
            recognizer.LoadGrammar(new DictationGrammar());

            if (vocabulary is { Count: > 0 })
            {
                var terms = vocabulary.Where(v => !string.IsNullOrWhiteSpace(v)).Distinct().ToArray();
                if (terms.Length > 0)
                {
                    var choices = new Choices(terms);
                    var builder = new GrammarBuilder { Culture = culture };
                    builder.Append(choices);
                    recognizer.LoadGrammar(new Grammar(builder));
                }
            }

            try
            {
                recognizer.SetInputToDefaultAudioDevice();
            }
            catch (InvalidOperationException ex)
            {
                throw new VoiceFlowRecognitionException(
                    VoiceFlowErrorReason.MicrophoneUnavailable, $"The microphone could not be opened ({ex.Message}).", ex);
            }

            var completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_sync)
                _recognized.Clear();

            // The recognizer reports the level as a whole number from 0 to 100.
            var meter = new InputMeter();
            recognizer.AudioLevelUpdated += (_, e) => meter.Level = Math.Clamp(e.AudioLevel / 100f, 0f, 1f);
            recognizer.SpeechHypothesized += (_, e) =>
                PartialResult?.Invoke(this, new RecognitionTextEventArgs(e.Result.Text, e.Result.Confidence));
            recognizer.SpeechRecognized += (_, e) =>
            {
                if (e.Result.Confidence < 0.35f)
                    return;

                lock (_sync)
                    _recognized.Add(e.Result.Text);

                FinalResult?.Invoke(this, new RecognitionTextEventArgs(e.Result.Text, e.Result.Confidence));
            };
            recognizer.RecognizeCompleted += (_, e) =>
            {
                if (e.Error is not null)
                {
                    Error?.Invoke(this, new RecognitionErrorEventArgs("recognition_failed", e.Error.Message));
                    completion.TrySetException(e.Error);
                }
                else
                {
                    // e.Cancelled says nothing about what the user wants: Windows sets it after an ordinary
                    // RecognizeAsyncStop too. A dictation the user cancels never asks for this result.
                    completion.TrySetResult(RecognizedText());
                }

                if (!_stopRequested)
                    _captureEnded.TrySetResult(CaptureEndReason.DeviceLost);
            };

            _recognizer = recognizer;
            _completion = completion;
            _meter = meter;
            _language = language;
            _started = true;
            recognizer.RecognizeAsync(RecognizeMode.Multiple);
            _durationLimit = new Timer(
                _ => _captureEnded.TrySetResult(CaptureEndReason.MaxDurationReached),
                null, MaxDuration, Timeout.InfiniteTimeSpan);
            return Task.CompletedTask;
        }
        catch
        {
            _started = false;
            _recognizer = null;
            _completion = null;
            _meter = null;
            recognizer?.Dispose();
            throw;
        }
    }

    public async Task<string> StopAsync(CancellationToken cancellationToken)
    {
        var recognizer = _recognizer;
        var completion = _completion;
        if (recognizer is null || completion is null)
            return string.Empty;

        _stopRequested = true;
        try
        {
            recognizer.RecognizeAsyncStop();
            return await completion.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException && RecognizedText().Length > 0)
        {
            // What was recognized before the failure is still worth having.
            return RecognizedText();
        }
        finally
        {
            await CancelAndDisposeAsync(recognizer, completion);
        }
    }

    private string RecognizedText()
    {
        lock (_sync)
            return TranscriptText.Join(_language, _recognized);
    }

    private async Task CancelAndDisposeAsync(
        SpeechRecognitionEngine recognizer,
        TaskCompletionSource<string> completion)
    {
        _stopRequested = true;
        _durationLimit?.Dispose();
        try
        {
            if (!completion.Task.IsCompleted)
                recognizer.RecognizeAsyncCancel();
        }
        catch (InvalidOperationException)
        {
            // Recognition may already have completed between the state check and cancellation.
        }

        try
        {
            if (!completion.Task.IsCompleted)
                await completion.Task.WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch
        {
            // Cleanup must continue even when recognition faults, is cancelled, or times out.
        }

        if (ReferenceEquals(_recognizer, recognizer))
        {
            _recognizer = null;
            _completion = null;
            _meter = null;
            _started = false;
        }

        recognizer.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        var recognizer = _recognizer;
        var completion = _completion;
        if (recognizer is not null && completion is not null)
            await CancelAndDisposeAsync(recognizer, completion);
    }

    private sealed class InputMeter
    {
        public volatile float Level;
    }
}
