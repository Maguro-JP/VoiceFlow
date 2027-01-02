using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;
using VoiceFlow.Recognition;
using VoiceFlow.WindowsHost;

namespace VoiceFlow;

/// <summary>
/// The course of a dictation: start, stop, cancel, and delivery of the transcript. Everything here runs on
/// the UI thread, and <see cref="_current"/> is the one place that says whether a dictation is in progress.
/// </summary>
public partial class MainWindow
{
    private const string SpeechLanguage = "ja-JP";
    private const string ReasonOther = "Other";

    // Below this level the input is digital silence or a muted device, not a quiet room.
    private const float NothingHeardLevel = 0.002f;
    private static readonly TimeSpan NothingHeardAfter = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan HideAfterInsertion = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan HideAfterPaste = TimeSpan.FromSeconds(6);
    private static readonly TimeSpan HideAfterCopy = TimeSpan.FromSeconds(8);

    private readonly DispatcherTimer _levelTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly Stopwatch _sinceSound = new();
    private RecordingOverlayWindow? _overlay;
    private Dictation? _current;

    // The dictation whose paste was sent last. Its clipboard restore may finish after the next one has begun.
    private Dictation? _pasted;
    private Dictation? _shownOnOverlay;
    private string _transcript = "";

    private static VoiceFlowRecognitionService Service =>
        ((App)Application.Current).RecognitionService
        ?? throw new InvalidOperationException("The recognition service has not been started.");

    private RecordingOverlayWindow Overlay => _overlay ??= CreateOverlay();

    private void InitializeDictation()
    {
        _levelTimer.Tick += (_, _) => UpdateLevel();
        TextInsertionService.ClipboardRestoreCompleted += OnClipboardRestoreCompleted;
    }

    private RecordingOverlayWindow CreateOverlay()
    {
        var overlay = new RecordingOverlayWindow();
        overlay.StopRequested += async (_, _) => await GuardAsync(StopCurrentAsync);
        overlay.CancelRequested += async (_, _) => await GuardAsync(CancelAsync);
        overlay.CopyRequested += (_, _) =>
        {
            if (CopyOnRequest())
                overlay.HideNow();
            else
                overlay.SetDetail(StatusText.Text);
        };
        return overlay;
    }

    /// <summary>Starts a dictation, or stops the one that is recording. Ignored while one is being finished.</summary>
    public Task ToggleRecognitionAsync(DictationSource source) =>
        GuardAsync(() => _current is null ? StartAsync(new Dictation(source)) : StopCurrentAsync());

    /// <summary>Reports a failure nobody expected. The details are in the error log.</summary>
    public void ShowUnexpectedFailure()
    {
        const string message = "予期しないエラーが発生しました。もう一度お試しください。";
        StatusText.Text = message;

        // While a dictation goes on, its overlay must keep the buttons that stop and cancel it.
        if (_current is null)
            Overlay.ShowError(message, transcript: _transcript);
    }

    /// <summary>
    /// Runs one step of a dictation. If it fails in a way no step handles, the dictation is given up, so that
    /// neither the microphone nor the "in progress" state is left behind. The failure then goes on to the
    /// application's handler, which records and reports it.
    /// </summary>
    private async Task GuardAsync(Func<Task> step)
    {
        try
        {
            await step();
        }
        catch (Exception)
        {
            await GiveUpAsync();
            throw;
        }
    }

    private async Task GiveUpAsync()
    {
        if (_current is not { } dictation)
            return;

        _current = null;
        _levelTimer.Stop();
        SetMicButton(recording: false, enabled: true);
        if (dictation.Session is not { } session)
            return;

        Unsubscribe(session);
        try
        {
            await Service.CancelAsync(session.SessionId, CancellationToken.None);
        }
        catch (KeyNotFoundException)
        {
            // The session had ended already.
        }
        catch (Exception ex)
        {
            ErrorLog.Write(ex);
        }
    }

    // ---- Start ----

    private async Task StartAsync(Dictation dictation)
    {
        _current = dictation;
        if (dictation.Source != DictationSource.Main)
        {
            // Begun before anything can change the focus. The recording does not wait for it.
            dictation.Capture = CaptureTargetAsync(dictation);
        }

        StatusText.Text = "音声入力を開始しています…";
        SetMicButton(recording: false, enabled: false);

        try
        {
            dictation.Session = await Service.StartAsync(SpeechLanguage, null, CancellationToken.None);
            if (dictation.WithdrawnWhileStarting)
            {
                // Nothing was said yet, so the previous text and its overlay stay as they are.
                await Service.CancelAsync(dictation.Session.SessionId, CancellationToken.None);
                DevEventLog.Write("cancelled");
                StatusText.Text = "音声入力をキャンセルしました";
                await FinishAsync(dictation);
                return;
            }

            dictation.Session.PartialResult += OnSessionText;
            dictation.Session.FinalResult += OnSessionText;
            ShowListening(dictation);
        }
        catch (Exception ex)
        {
            await FailStartAsync(dictation, ex);
            return;
        }

        dictation.Phase = DictationPhase.Recording;
        DevEventLog.Write("recording-started", ("source", dictation.Source.ToString().ToLowerInvariant()));
        StopWhenCaptureEnds(dictation, dictation.Session);
    }

    private void ShowListening(Dictation dictation)
    {
        var target = dictation.Capture switch
        {
            null => "メイン画面から開始しました。認識した文章はコピーできます。",
            { IsCompletedSuccessfully: true } capture => DescribeTarget(capture.Result),
            _ => "入力先を確認しています…"
        };

        // The previous text stays available until here, in case the recording cannot start.
        _transcript = "";
        TranscriptText.Text = "聞き取った文章がここに表示されます。";
        InsertButton.IsEnabled = false;
        _shownOnOverlay = dictation;
        Overlay.ShowListening(target);
        SetMicButton(recording: true, enabled: true);
        StatusText.Text = "聞き取り中… 話し終えたら停止してください";
        _sinceSound.Restart();
        _levelTimer.Start();
    }

    private async Task FailStartAsync(Dictation dictation, Exception exception)
    {
        _levelTimer.Stop();
        if (dictation.Session is { } session)
        {
            // The microphone is live although the recording could not be shown. Never leave it running.
            Unsubscribe(session);
            try
            {
                await Service.CancelAsync(session.SessionId, CancellationToken.None);
            }
            catch (Exception cleanupFailure)
            {
                ErrorLog.Write(cleanupFailure);
            }
        }

        ShowFailure(dictation, exception, "音声入力を開始できませんでした。");
        await FinishAsync(dictation);
    }

    /// <summary>Looks up the focused control, records the outcome and shows it while the user is speaking.</summary>
    private async Task<TargetCaptureResult> CaptureTargetAsync(Dictation dictation)
    {
        var result = await ExternalTextTargetCapture.CaptureFocusedTargetAsync();
        DevEventLog.Write(
            "target-captured",
            ("status", result.Status),
            ("method", result.Method),
            ("reason", result.BlockReason),
            ("process", result.Target?.ProcessName),
            ("class", result.Target?.WindowClassName),
            ("controlType", result.Target?.ControlTypeName));
        if (_current == dictation && dictation.Phase == DictationPhase.Recording)
            Overlay.SetDetail(DescribeTarget(result));
        return result;
    }

    private static string DescribeTarget(TargetCaptureResult result) =>
        result.Target is { CanSafelyInsert: true } target
            ? $"入力先: {target.ProcessName}"
            : $"{result.Message}認識後にコピーします。";

    private void UpdateLevel()
    {
        if (_current is not { Phase: DictationPhase.Recording, Session: { } session })
            return;

        var level = session.InputLevel;
        if (level > NothingHeardLevel)
            _sinceSound.Restart();
        Overlay.SetLevel(level, nothingHeard: _sinceSound.Elapsed >= NothingHeardAfter);
    }

    // Not awaited by the caller: for most recordings this never completes, because the user stops them.
    private async void StopWhenCaptureEnds(Dictation dictation, VoiceFlowRecognitionSession session)
    {
        var reason = await session.CaptureEnded;
        if (_current != dictation || dictation.Phase != DictationPhase.Recording)
            return;

        dictation.EndNotice = reason == CaptureEndReason.DeviceLost
            ? "マイクが切断されたため、ここまでの音声を認識します。"
            : "録音が10分に達したため停止しました。";
        await GuardAsync(StopCurrentAsync);
    }

    // ---- Stop ----

    private async Task StopCurrentAsync()
    {
        if (_current is { Phase: DictationPhase.Starting } starting)
        {
            // Nothing can have been recorded yet, so this press takes the first one back.
            starting.WithdrawnWhileStarting = true;
            return;
        }

        if (_current is not { Phase: DictationPhase.Recording, Session: { } session } dictation)
            return;

        dictation.Phase = DictationPhase.Transcribing;
        _levelTimer.Stop();
        DevEventLog.Write("transcribing");
        StatusText.Text = dictation.EndNotice ?? "認識結果を確定しています…";
        SetMicButton(recording: true, enabled: false);
        Overlay.ShowProcessing(dictation.EndNotice, "認識結果を処理しています…");

        string transcript;
        try
        {
            transcript = await Service.StopAsync(session.SessionId, CancellationToken.None);
        }
        catch (Exception ex)
        {
            Unsubscribe(session);
            if (ex is OperationCanceledException || dictation.CancelRequested)
            {
                ShowCancelled();
            }
            else
            {
                // What was recognized before the failure is offered for copying. It is incomplete, so it is not inserted.
                _transcript = session.GetCurrentText();
                InsertButton.IsEnabled = _transcript.Length > 0;
                ShowFailure(dictation, ex, "音声を最後まで認識できませんでした。");
            }

            await FinishAsync(dictation);
            return;
        }

        Unsubscribe(session);
        if (dictation.CancelRequested)
        {
            // The transcription was done before the request arrived. The user still does not want the text.
            ShowCancelled();
            await FinishAsync(dictation);
            return;
        }

        // First of all, make the text available: nothing that fails later may cost the user what they said.
        dictation.Phase = DictationPhase.Delivering;
        var hasText = !string.IsNullOrWhiteSpace(transcript);
        _transcript = hasText ? transcript : "";
        TranscriptText.Text = hasText ? transcript : "音声を認識できませんでした。";
        InsertButton.IsEnabled = hasText;
        DevEventLog.Write("transcribed", ("chars", _transcript.Length));

        try
        {
            await DeliverAsync(dictation);
        }
        finally
        {
            await FinishAsync(dictation);
        }
    }

    private async Task DeliverAsync(Dictation dictation)
    {
        if (_transcript.Length == 0)
        {
            const string nothingSaid = "音声が入っていませんでした。マイクを確認してください。";
            StatusText.Text = nothingSaid;
            Overlay.ShowResult(nothingSaid, dictation.EndNotice, "", HideAfterCopy);
            return;
        }

        if (dictation.Capture is null)
        {
            const string ready = "認識が完了しました。コピーして利用できます。";
            StatusText.Text = ready;
            Overlay.ShowResult(ready, dictation.EndNotice, _transcript);
            return;
        }

        Overlay.ShowBusy("入力欄を確認しています…", _transcript);
        await InsertOrCopyAsync(dictation, await dictation.Capture);
    }

    private async Task InsertOrCopyAsync(Dictation dictation, TargetCaptureResult capture)
    {
        if (capture.Target is not { CanSafelyInsert: true } target)
        {
            CopyInstead(dictation, capture.Message);
            return;
        }

        var revalidation = await ExternalTextTargetCapture.RevalidateAsync(target);
        if (!revalidation.StillFocused)
        {
            CopyInstead(dictation, revalidation.Reason);
            return;
        }

        var result = await TextInsertionService.InsertAsync(target, _transcript);
        DevEventLog.Write("insert-result", ("status", result.Status), ("method", result.Method));
        if (result.Status == TextInsertionStatus.ClipboardUnavailable)
        {
            // The clipboard holds something that cannot be put back, or somebody has just written to it.
            // Copying now would destroy exactly what the insertion was called off to protect.
            const string hint = "「コピー」を押すと、今のクリップボードの内容と置き換わります。";
            StatusText.Text = result.Message;
            Overlay.ShowResult(
                result.Message, dictation.EndNotice is null ? hint : $"{dictation.EndNotice}\n{hint}", _transcript);
            return;
        }

        if (!result.Success)
        {
            CopyInstead(dictation, result.Message);
            return;
        }

        StatusText.Text = result.Message;
        if (result.Status == TextInsertionStatus.PasteSent)
        {
            // Nobody confirms a paste, so the text stays at hand for a while.
            _pasted = dictation;
            Overlay.ShowResult(result.Message, dictation.EndNotice, _transcript, HideAfterPaste);
        }
        else
        {
            Overlay.ShowResult(result.Message, dictation.EndNotice, _transcript,
                // A recording that ended by itself needs more time to be read about.
                dictation.EndNotice is null ? HideAfterInsertion : HideAfterPaste);
        }
    }

    private void CopyInstead(Dictation dictation, string reason)
    {
        var detail = dictation.EndNotice is null ? reason : $"{dictation.EndNotice}\n{reason}";
        if (ClipboardText.TrySetUserCopy(_transcript, out var error))
        {
            DevEventLog.Write("copied", ("mode", "auto"));
            const string copied = "コピーしました。Ctrl+V で貼り付けてください。";
            StatusText.Text = copied;
            Overlay.ShowResult(copied, detail, _transcript, HideAfterCopy);
            return;
        }

        DevEventLog.Write("error", ("reason", ReasonOther));
        StatusText.Text = error;
        Overlay.ShowError($"{error}\n{detail}", transcript: _transcript);
    }

    private void OnClipboardRestoreCompleted(ClipboardRestoreOutcome outcome)
    {
        var dictation = _pasted;
        _pasted = null;
        DevEventLog.Write("clipboard-restore", ("outcome", outcome));

        // A newer dictation owns the screen and reports its own end.
        if (_current is not null)
            return;

        if (outcome is ClipboardRestoreOutcome.RestoredPartially or ClipboardRestoreOutcome.Failed
            && dictation is not null && _shownOnOverlay == dictation)
        {
            var note = TextInsertionService.DescribeClipboardRestore(outcome);
            StatusText.Text = note;
            Overlay.SetDetail(note);
        }

        DevEventLog.Write("idle");
    }

    // ---- Cancel ----

    private async Task CancelAsync()
    {
        if (_current is not { Session: { } session } dictation)
            return;

        if (dictation.Phase == DictationPhase.Transcribing)
        {
            // StopCurrentAsync notices the request, or the aborted transcription, and restores the window.
            dictation.CancelRequested = true;
            StatusText.Text = "音声入力をキャンセルしています…";
            Overlay.ShowBusy("キャンセルしています…", "");
            try
            {
                await Service.CancelAsync(session.SessionId, CancellationToken.None);
            }
            catch (KeyNotFoundException)
            {
                // The transcription finished first.
            }

            return;
        }

        if (dictation.Phase != DictationPhase.Recording)
            return;

        dictation.Phase = DictationPhase.Cancelling;
        _levelTimer.Stop();
        StatusText.Text = "音声入力をキャンセルしています…";
        SetMicButton(recording: true, enabled: false);
        Overlay.ShowBusy("キャンセルしています…", "");
        try
        {
            await Service.CancelAsync(session.SessionId, CancellationToken.None);
        }
        catch (KeyNotFoundException)
        {
            // The session is gone already, which is what the user asked for.
        }
        catch (Exception ex)
        {
            // The service forgets the session before it releases the microphone, so there is nothing to go back to.
            ErrorLog.Write(ex);
            Unsubscribe(session);
            ShowFailure(dictation, ex, "録音を正しく終了できませんでした。マイクが使用中のままの場合は、VoiceFlow を起動し直してください。");
            await FinishAsync(dictation);
            return;
        }

        Unsubscribe(session);
        ShowCancelled();
        await FinishAsync(dictation);
    }

    private void ShowCancelled()
    {
        DevEventLog.Write("cancelled");
        _transcript = "";
        TranscriptText.Text = "ここに認識した文章が表示されます。";
        InsertButton.IsEnabled = false;
        StatusText.Text = "音声入力をキャンセルしました";
        _overlay?.HideNow();
    }

    // ---- Shared ----

    /// <summary>Ends the dictation. Once this has run, the next one can start.</summary>
    private async Task FinishAsync(Dictation dictation)
    {
        // A dictation that ended at once may still be looking up its target. "idle" has to be its last event.
        if (dictation.Capture is { } capture)
            await capture;

        if (_current != dictation)
            return;

        _current = null;
        SetMicButton(recording: false, enabled: true);

        // After a paste, the clipboard restore is the last step and reports the end.
        if (_pasted != dictation)
            DevEventLog.Write("idle");
    }

    private void ShowFailure(Dictation dictation, Exception exception, string whatFailed)
    {
        ErrorLog.Write(exception);
        var error = UserError.From(exception, whatFailed, VoiceFlowEngineFactory.Inspect());
        DevEventLog.Write("error", ("reason", error.Reason));
        StatusText.Text = error.Message;
        TranscriptText.Text = _transcript.Length > 0 ? _transcript : "ここに認識した文章が表示されます。";
        _shownOnOverlay = dictation;
        Overlay.ShowError(error.Message, error.ActionLabel, () => OpenHelpFor(error.Action), _transcript);
    }

    private void OpenHelpFor(UserErrorAction action)
    {
        _overlay?.HideNow();
        switch (action)
        {
            case UserErrorAction.OpenSettings:
                OpenSettings();
                break;
            case UserErrorAction.OpenMicrophonePrivacy:
                OpenExternally(UserError.MicrophonePrivacyUri);
                break;
            case UserErrorAction.OpenRuntimeDownload:
                OpenExternally(UserError.RuntimeDownloadUri);
                break;
        }
    }

    private void SetMicButton(bool recording, bool enabled)
    {
        MicButton.IsEnabled = enabled;
        MicGlyph.Text = recording ? "■" : "🎙";
        MicHint.Text = recording ? "停止して確定" : "クリックして話す";
        AutomationProperties.SetName(MicButton, recording ? "停止して確定" : "音声入力を開始");
    }

    private void Unsubscribe(VoiceFlowRecognitionSession session)
    {
        session.PartialResult -= OnSessionText;
        session.FinalResult -= OnSessionText;
    }

    // Engine events arrive on worker threads. Never block them on the UI thread, which may be exiting.
    private void OnSessionText(object? sender, RecognitionTextEventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        if (_current is not { Phase: DictationPhase.Recording or DictationPhase.Transcribing, CancelRequested: false, Session: { } session })
            return;

        var text = session.GetCurrentText();
        if (string.IsNullOrWhiteSpace(text))
            return;

        TranscriptText.Text = text;
        Overlay.UpdateTranscript(text);
    });

    private async void MicButton_Click(object sender, RoutedEventArgs e) =>
        await ToggleRecognitionAsync(DictationSource.Main);

    private void InsertButton_Click(object sender, RoutedEventArgs e) => CopyOnRequest();

    private bool CopyOnRequest()
    {
        if (_transcript.Length == 0)
            return false;

        if (!ClipboardText.TrySetUserCopy(_transcript, out var error))
        {
            StatusText.Text = error;
            return false;
        }

        DevEventLog.Write("copied", ("mode", "manual"));
        StatusText.Text = "文章をクリップボードにコピーしました";
        return true;
    }
}
