using System.Windows;
using VoiceFlow.Recognition;

namespace VoiceFlow.WindowsHost;

public partial class SettingsWindow : Window
{
    private readonly WhisperModelManager _modelManager = new();
    private CancellationTokenSource? _downloadCancellation;
    private bool _closeAfterDownload;

    public SettingsWindow()
    {
        InitializeComponent();
        RefreshModelStatus();
    }

    private void RefreshModelStatus()
    {
        var installed = _modelManager.IsSmallModelInstalled();
        ModelStatusText.Text = installed
            ? "インストール済み · SHA-256検証済み。対応するWhisper CPUランタイムが利用可能な場合、次回の音声入力から自動選択されます。"
            : "未インストール。ダウンロード後にSHA-256を検証してから利用可能になります。";
        DownloadButton.IsEnabled = !installed && _downloadCancellation is null;
        if (installed)
            ProgressText.Text = "モデルは正常にインストールされています。";
    }

    private async void DownloadButton_Click(object sender, RoutedEventArgs e)
    {
        if (_downloadCancellation is not null)
            return;

        _downloadCancellation = new CancellationTokenSource();
        DownloadButton.IsEnabled = false;
        CancelButton.Visibility = Visibility.Visible;
        DownloadProgress.Visibility = Visibility.Visible;
        ProgressText.Text = "ダウンロードを準備しています…";
        var progress = new Progress<WhisperModelDownloadProgress>(value =>
        {
            DownloadProgress.Value = value.Percentage;
            ProgressText.Text = $"{value.Percentage:0.0}%  ({value.BytesReceived:N0} / {value.TotalBytes:N0} bytes)";
        });

        try
        {
            await _modelManager.DownloadSmallModelAsync(progress, _downloadCancellation.Token);
            ProgressText.Text = "ダウンロードとSHA-256検証が完了しました。次回の音声入力から利用できます。";
            DownloadProgress.Value = 100;
        }
        catch (OperationCanceledException)
        {
            ProgressText.Text = "ダウンロードをキャンセルしました。取得済みデータは次回再開できます。";
        }
        catch (Exception ex)
        {
            ProgressText.Text = $"ダウンロードに失敗しました: {ex.Message}";
        }
        finally
        {
            _downloadCancellation.Dispose();
            _downloadCancellation = null;
            CancelButton.Visibility = Visibility.Collapsed;
            RefreshModelStatus();
            if (_closeAfterDownload)
                Dispatcher.BeginInvoke(new Action(Close));
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e) =>
        _downloadCancellation?.Cancel();

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        if (_downloadCancellation is not null)
        {
            _closeAfterDownload = true;
            _downloadCancellation.Cancel();
            return;
        }

        Close();
    }

    private void SettingsWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_downloadCancellation is null)
            return;

        e.Cancel = true;
        _closeAfterDownload = true;
        _downloadCancellation.Cancel();
    }
}
