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

    public bool IsAvailable => SpeechRecognitionEngine.InstalledRecognizers()
        .Any(r => string.Equals(r.Culture.Name, "ja-JP", StringComparison.OrdinalIgnoreCase));

    public string EngineId => "windows-system-speech";
    public IReadOnlyList<string> SupportedLanguages => SpeechRecognitionEngine.InstalledRecognizers()
        .Select(r => r.Culture.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public Task StartAsync(string language, IReadOnlyList<string>? vocabulary, CancellationToken cancellationToken)
    {
        if (_started)
            throw new InvalidOperationException("Recognition is already running.");
        if (string.IsNullOrWhiteSpace(language))
            throw new ArgumentException("Language is required.", nameof(language));

        var culture = CultureInfo.GetCultureInfo(language);
        var recognizerInfo = SpeechRecognitionEngine.InstalledRecognizers()
            .FirstOrDefault(r => string.Equals(r.Culture.Name, culture.Name, StringComparison.OrdinalIgnoreCase));

        if (recognizerInfo is null)
            throw new InvalidOperationException($"Windows speech recognition resources for {culture.Name} are not installed.");

        var recognizer = new SpeechRecognitionEngine(recognizerInfo);
        recognizer.LoadGrammar(new DictationGrammar());

        if (vocabulary is { Count: > 0 })
        {
            var choices = new Choices(vocabulary.Where(v => !string.IsNullOrWhiteSpace(v)).Distinct().ToArray());
            if (choices.ToString().Length > 0)
            {
                var builder = new GrammarBuilder { Culture = culture };
                builder.Append(choices);
                recognizer.LoadGrammar(new Grammar(builder));
            }
        }

        recognizer.SetInputToDefaultAudioDevice();
        _completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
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
                _completion.TrySetException(e.Error);
            }
            else if (e.Cancelled)
            {
                _completion.TrySetCanceled();
            }
            else
            {
                string text;
                lock (_sync)
                    text = string.Join(" ", _recognized);
                _completion.TrySetResult(text);
            }
        };

        _recognizer = recognizer;
        _started = true;
        try
        {
            recognizer.RecognizeAsync(RecognizeMode.Multiple);
        }
        catch
        {
            _started = false;
            _recognizer.Dispose();
            _recognizer = null;
            throw;
        }

        return Task.CompletedTask;
    }

    public async Task<string> StopAsync(CancellationToken cancellationToken)
    {
        var recognizer = _recognizer;
        var completion = _completion;
        if (recognizer is null || completion is null)
            return string.Empty;

        recognizer.RecognizeAsyncStop();
        var text = await completion.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        await DisposeRecognizerAsync();
        return text;
    }

    private Task DisposeRecognizerAsync()
    {
        _started = false;
        _recognizer?.Dispose();
        _recognizer = null;
        _completion = null;
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        if (_recognizer is not null)
        {
            try { _recognizer.RecognizeAsyncCancel(); } catch { }
            try
            {
                if (_completion is not null)
                    await _completion.Task.WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch { }
            await DisposeRecognizerAsync();
        }
    }
}
