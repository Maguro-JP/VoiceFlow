using System.Windows;
using VoiceFlow.Recognition;

namespace VoiceFlow;

public partial class MainWindow : Window
{
    private VoiceFlowRecognitionSession? _session;
    private string _transcript = "";
    private bool _toggleInProgress;

    public MainWindow() => InitializeComponent();

    private async void MicButton_Click(object sender, RoutedEventArgs e) => await ToggleRecognitionAsync();

    public async Task ToggleRecognitionAsync()
    {
        if (_toggleInProgress)
            return;

        _toggleInProgress = true;
        try
        {
            await ToggleRecognitionCoreAsync();
        }
        finally
        {
            _toggleInProgress = false;
        }
    }

    private async Task ToggleRecognitionCoreAsync()
    {
        var service = ((App)Application.Current).RecognitionService;
        if (service is null)
            return;

        if (_session is not null)
        {
            StatusText.Text = "認識を確定しています…";
            MicButton.IsEnabled = false;
            try
            {
                _transcript = await service.StopAsync(_session.SessionId, CancellationToken.None);
                TranscriptText.Text = string.IsNullOrWhiteSpace(_transcript) ? "音声を認識できませんでした。" : _transcript;
                InsertButton.IsEnabled = !string.IsNullOrWhiteSpace(_transcript);
                StatusText.Text = "音声入力が終了しました";
                _session = null;
                MicButton.Content = "🎙";
            }
            catch (Exception ex)
            {
                StatusText.Text = "音声認識を停止できませんでした";
                MessageBox.Show(ex.Message, "VoiceFlow", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                MicButton.IsEnabled = true;
            }
            return;
        }

        try
        {
            _transcript = "";
            TranscriptText.Text = "聞き取った文章がここに表示されます。";
            InsertButton.IsEnabled = false;
            StatusText.Text = "音声入力を開始しています…";
            _session = await service.StartAsync("ja-JP", null, CancellationToken.None);
            _session.PartialResult += Session_PartialResult;
            _session.FinalResult += Session_FinalResult;
            MicButton.Content = "■";
            StatusText.Text = "聞き取り中… 話し終えたら停止してください";
        }
        catch (Exception ex)
        {
            _session = null;
            MicButton.Content = "🎙";
            StatusText.Text = "音声認識を開始できません";
            MessageBox.Show(ex.Message, "VoiceFlow", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Session_PartialResult(object? sender, RecognitionTextEventArgs e) =>
        Dispatcher.Invoke(() =>
        {
            TranscriptText.Text = string.IsNullOrWhiteSpace(_transcript)
                ? e.Text
                : $"{_transcript} {e.Text}";
        });

    private void Session_FinalResult(object? sender, RecognitionTextEventArgs e) =>
        Dispatcher.Invoke(() =>
        {
            _transcript = _session?.GetCurrentText() ?? e.Text;
            TranscriptText.Text = _transcript;
            InsertButton.IsEnabled = true;
        });

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!((App)Application.Current).IsExiting)
        {
            e.Cancel = true;
            Hide();
        }
    }

    private void InsertButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_transcript)) return;
        Clipboard.SetText(_transcript);
        StatusText.Text = "文章をクリップボードにコピーしました";
    }
}
