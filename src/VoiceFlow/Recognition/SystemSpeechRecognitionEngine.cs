using System.Globalization;
using System.Speech.Recognition;

namespace VoiceFlow.Recognition;

/// <summary>
/// Adapter for the Windows System.Speech recognizer. Availability is detected
/// at runtime because Japanese recognition resources are not installed on all PCs.
/// </summary>
public sealed class SystemSpeechRecognitionEngine : IVoiceRecognitionEngine
{
    private SpeechRecognitionEngine? _recognizer;
    private readonly List<string> _recognized = [];
    private readonly object _sync = new();
    private TaskCompletionSource<string>? _completion;
    private bool _started;

    public event EventHandler<RecognitionTextEventArgs>? PartialResult;
    public event EventHandler<RecognitionTextEventArgs>? FinalResult;
    public event EventHandler<RecognitionErrorEventArgs>? Error;

    public bool IsAvailable => SpeechRecognitionEngine.InstalledRecognizers().Count > 0;
    public string EngineId => "windows-system-speech";
    public IReadOnlyList<string> SupportedLanguages => SpeechRecognitionEngine.InstalledRecognizers()
        .Select(r => r.Culture.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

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

            recognizer.SetInputToDefaultAudioDevice();
            var completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_sync)
                _recognized.Clear();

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
                else if (e.Cancelled)
                {
                    completion.TrySetCanceled();
                }
                else
                {
                    string text;
                    lock (_sync)
                        text = TranscriptText.Join(language, _recognized);
                    completion.TrySetResult(text);
                }
            };

            _recognizer = recognizer;
            _completion = completion;
            _started = true;
            recognizer.RecognizeAsync(RecognizeMode.Multiple);
            return Task.CompletedTask;
        }
        catch
        {
            _started = false;
            _recognizer = null;
            _completion = null;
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

        try
        {
            recognizer.RecognizeAsyncStop();
            return await completion.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        }
        finally
        {
            await CancelAndDisposeAsync(recognizer, completion);
        }
    }

    private async Task CancelAndDisposeAsync(
        SpeechRecognitionEngine recognizer,
        TaskCompletionSource<string> completion)
    {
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
}
