using System.Windows;
using VoiceFlow.Recognition;
using VoiceFlow.WindowsHost;

namespace VoiceFlow;

public partial class MainWindow : Window
{
    private VoiceFlowRecognitionSession? _session;
    private RecordingOverlayWindow? _overlay;
    private ExternalTextTargetSnapshot? _targetSnapshot;
    private string _targetCaptureMessage = "入力先を特定できません。";
    private string _transcript = "";
    private bool _toggleInProgress;
    private bool _isStopping;

    public MainWindow() => InitializeComponent();

    private async void MicButton_Click(object sender, RoutedEventArgs e) => await ToggleRecognitionAsync(captureExternalTarget: false);

    public async Task ToggleRecognitionAsync(bool captureExternalTarget = true)
    {
        if (_toggleInProgress)
            return;

        _toggleInProgress = true;
        try
        {
            if (_session is null)
                await StartRecognitionAsync(captureExternalTarget);
            else
                await StopRecognitionAsync();
        }
        finally
        {
            _toggleInProgress = false;
        }
    }

    private async Task StartRecognitionAsync(bool captureExternalTarget)
    {
        var service = ((App)Application.Current).RecognitionService;
        if (service is null)
            return;

        try
        {
            // A global hotkey/tray invocation captures the external control before VoiceFlow changes focus.
            // Starting from the visible main window cannot reliably recover the previously focused app,
            // so that path deliberately stays in transcript/copy mode.
            if (captureExternalTarget)
            {
                var targetCapture = await ExternalTextTargetCapture.CaptureFocusedTargetAsync();
                // Only a target that can be inserted into is kept. Anything else stays in copy mode,
                // and the capture message says why.
                _targetSnapshot = targetCapture.Target is { CanSafelyInsert: true } target ? target : null;
                _targetCaptureMessage = targetCapture.Message;
            }
            else
            {
                _targetSnapshot = null;
                _targetCaptureMessage = "メイン画面から開始しました。外部入力先は取得していません。";
            }
            _transcript = "";
            TranscriptText.Text = "聞き取った文章がここに表示されます。";
            InsertButton.IsEnabled = false;
            StatusText.Text = "音声入力を開始しています…";
            _session = await service.StartAsync("ja-JP", null, CancellationToken.None);
            _session.PartialResult += Session_PartialResult;
            _session.FinalResult += Session_FinalResult;
            MicButton.Content = "■";
            MicHint.Text = "停止して確定";
            StatusText.Text = "聞き取り中… 話し終えたら停止してください";
            ShowRecordingOverlay();
        }
        catch (Exception ex)
        {
            // Start can succeed before a later UI/overlay operation fails. Never
            // abandon a live microphone session when the host cannot present it.
            if (_session is { } failedSession)
            {
                _session = null;
                failedSession.PartialResult -= Session_PartialResult;
                failedSession.FinalResult -= Session_FinalResult;
                try
                {
                    await service.CancelAsync(failedSession.SessionId, CancellationToken.None);
                }
                catch (Exception cleanupException)
                {
                    StatusText.Text = $"音声入力の開始に失敗し、録音セッションの終了確認もできません: {cleanupException.Message}";
                }
            }

            MicButton.Content = "🎙";
            MicHint.Text = "クリックして話す";
            _targetSnapshot = null;
            if (string.IsNullOrWhiteSpace(StatusText.Text) || !StatusText.Text.StartsWith("音声入力の開始に失敗し", StringComparison.Ordinal))
                StatusText.Text = "音声認識を開始できません";
            MessageBox.Show(ex.Message, "VoiceFlow", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task StopRecognitionAsync()
    {
        var service = ((App)Application.Current).RecognitionService;
        if (service is null || _session is null)
            return;

        var session = _session;
        _isStopping = true;
        StatusText.Text = "認識結果を確定しています…";
        MicButton.IsEnabled = false;
        _overlay?.SetProcessing(_transcript);
        try
        {
            _transcript = await service.StopAsync(session.SessionId, CancellationToken.None);
            var targetStillFocused = false;
            var targetReason = "入力先を特定できていないため、コピーで利用してください。";
            if (_targetSnapshot is not null)
            {
                var revalidation = await ExternalTextTargetCapture.RevalidateAsync(_targetSnapshot);
                targetStillFocused = revalidation.StillFocused;
                targetReason = revalidation.Reason;
            }

            TranscriptText.Text = string.IsNullOrWhiteSpace(_transcript) ? "音声を認識できませんでした。" : _transcript;
            InsertButton.IsEnabled = !string.IsNullOrWhiteSpace(_transcript);
            var canPaste = !string.IsNullOrWhiteSpace(_transcript)
                && _targetSnapshot is not null
                && targetStillFocused
                && _targetSnapshot.CanSafelyInsert;
            var completionMessage = _targetSnapshot is null
                ? "入力先未特定。認識結果をコピーしてください。"
                : !targetStillFocused
                    ? $"入力先を再確認できません: {targetReason}"
                    : canPaste
                        ? $"入力先確認済み: {_targetSnapshot.ProcessName} / {_targetSnapshot.WindowClassName}"
                        : "入力先は確認できましたが、このコントロールへの直接挿入は未対応です。コピーしてください。";
            StatusText.Text = canPaste
                ? "認識が完了しました。入力先へ挿入するかコピーできます。"
                : "認識が完了しました。コピーして利用してください。";
            _overlay?.SetCompleted(_transcript, canPaste, completionMessage);
        }
        catch (OperationCanceledException)
        {
            ShowCancelled();
        }
        catch (Exception ex)
        {
            StatusText.Text = "音声認識を停止できませんでした";
            HideRecordingOverlay();
            _targetSnapshot = null;
            MessageBox.Show(ex.Message, "VoiceFlow", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            session.PartialResult -= Session_PartialResult;
            session.FinalResult -= Session_FinalResult;
            _session = null;
            _isStopping = false;
            MicButton.IsEnabled = true;
            MicButton.Content = "🎙";
            MicHint.Text = "クリックして話す";
        }
    }

    private void ShowCancelled()
    {
        _transcript = "";
        _targetSnapshot = null;
        TranscriptText.Text = "音声入力をキャンセルしました。";
        InsertButton.IsEnabled = false;
        StatusText.Text = "音声入力をキャンセルしました";
        HideRecordingOverlay();
    }

    private async Task CancelRecognitionAsync()
    {
        var service = ((App)Application.Current).RecognitionService;
        if (service is null || _session is null)
            return;

        var session = _session;
        StatusText.Text = "音声入力をキャンセルしています…";
        if (_isStopping)
        {
            // StopRecognitionAsync observes the abort and restores the UI.
            try { await service.CancelAsync(session.SessionId, CancellationToken.None); }
            catch (KeyNotFoundException) { /* Transcription finished first; its result is shown. */ }
            return;
        }

        MicButton.IsEnabled = false;
        _overlay?.SetProcessing(_transcript);
        try
        {
            await service.CancelAsync(session.SessionId, CancellationToken.None);
            session.PartialResult -= Session_PartialResult;
            session.FinalResult -= Session_FinalResult;
            _session = null;
            ShowCancelled();
        }
        catch (Exception ex)
        {
            // Keep the active session and its event subscriptions reachable so
            // the user can retry stop/cancel instead of orphaning microphone capture.
            StatusText.Text = "キャンセルできませんでした。録音セッションは維持されています。";
            _overlay?.SetListening(_transcript);
            MessageBox.Show(ex.Message, "VoiceFlow", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            MicButton.IsEnabled = true;
            if (_session is null)
            {
                MicButton.Content = "🎙";
                MicHint.Text = "クリックして話す";
                HideRecordingOverlay();
                _targetSnapshot = null;
            }
            else
            {
                MicButton.Content = "■";
                MicHint.Text = "停止して確定";
            }
        }
    }

    private void ShowRecordingOverlay()
    {
        _overlay ??= new RecordingOverlayWindow();
        _overlay.StopRequested -= Overlay_StopRequested;
        _overlay.CancelRequested -= Overlay_CancelRequested;
        _overlay.PasteRequested -= Overlay_PasteRequested;
        _overlay.CopyRequested -= Overlay_CopyRequested;
        _overlay.CloseRequested -= Overlay_CloseRequested;
        _overlay.StopRequested += Overlay_StopRequested;
        _overlay.CancelRequested += Overlay_CancelRequested;
        _overlay.PasteRequested += Overlay_PasteRequested;
        _overlay.CopyRequested += Overlay_CopyRequested;
        _overlay.CloseRequested += Overlay_CloseRequested;
        var targetLabel = _targetSnapshot is null
            ? $"{_targetCaptureMessage} · コピーして利用できます"
            : $"入力先: {_targetSnapshot.ProcessName} / {_targetSnapshot.ControlTypeName}";
        _overlay.SetTargetDescription(targetLabel);
        _overlay.SetListening();
        if (!_overlay.IsVisible)
            _overlay.Show();
    }

    private void HideRecordingOverlay()
    {
        if (_overlay is null)
            return;
        _overlay.Hide();
    }

    private async void Overlay_StopRequested(object? sender, EventArgs e) => await ToggleRecognitionAsync();
    private async void Overlay_CancelRequested(object? sender, EventArgs e) => await CancelRecognitionAsync();

    private async void Overlay_PasteRequested(object? sender, EventArgs e)
    {
        var target = _targetSnapshot;
        if (target is null || string.IsNullOrWhiteSpace(_transcript))
            return;

        // InsertAsync never throws, and it refuses a second call while the first is still running.
        var result = await TextInsertionService.InsertAsync(target, _transcript);
        StatusText.Text = result.Message;
        _overlay?.SetNotice(result.Message, disablePaste: !result.Success);
        if (result.Success)
        {
            if (ReferenceEquals(_targetSnapshot, target))
                _targetSnapshot = null;
            HideRecordingOverlay();
        }
    }

    private void Overlay_CopyRequested(object? sender, EventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_transcript))
            return;

        CopyTranscriptToClipboard(closeOverlay: true);
    }

    private void Overlay_CloseRequested(object? sender, EventArgs e)
    {
        _targetSnapshot = null;
        HideRecordingOverlay();
    }

    private void Session_PartialResult(object? sender, RecognitionTextEventArgs e) => ShowLiveTranscript();
    private void Session_FinalResult(object? sender, RecognitionTextEventArgs e) => ShowLiveTranscript();

    private void ShowLiveTranscript()
    {
        // Engine events arrive on worker threads. Never block them on the UI thread, which may be exiting.
        Dispatcher.BeginInvoke(() =>
        {
            if (_session is null)
                return;

            var text = _session.GetCurrentText();
            TranscriptText.Text = text;
            _overlay?.UpdateTranscript(text);
        });
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!((App)Application.Current).IsExiting)
        {
            e.Cancel = true;
            Hide();
        }
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        var settings = new SettingsWindow { Owner = this };
        settings.ShowDialog();
    }

    private void InsertButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_transcript)) return;
        CopyTranscriptToClipboard(closeOverlay: false);
    }

    private void CopyTranscriptToClipboard(bool closeOverlay)
    {
        if (string.IsNullOrWhiteSpace(_transcript))
            return;

        if (ClipboardText.TrySetUserCopy(_transcript, out var error))
        {
            StatusText.Text = "文章をクリップボードにコピーしました";
            _targetSnapshot = null;
            if (closeOverlay)
                HideRecordingOverlay();
        }
        else
        {
            StatusText.Text = error;
            _overlay?.SetNotice(error);
        }
    }
}