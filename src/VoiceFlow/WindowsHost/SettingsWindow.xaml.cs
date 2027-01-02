using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Net.Sockets;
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
        // On a small screen the middle part scrolls, so that the buttons stay reachable.
        MaxHeight = SystemParameters.WorkArea.Height;
        DownloadButton.IsEnabled = false;
        Loaded += async (_, _) => await RefreshModelStatusAsync();
    }

    private async Task RefreshModelStatusAsync()
    {
        // Hashing the 488 MB model takes seconds, so keep it off the UI thread.
        bool installed;
        try
        {
            installed = await Task.Run(_modelManager.IsSmallModelInstalled);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ModelStatusText.Text = $"モデルのファイルを読み取れません。ほかのアプリが使用していないか確認してください: {ex.Message}";
            DownloadButton.IsEnabled = true;
            return;
        }

        ModelStatusText.Text = installed
            ? "インストール済みです（改ざんや破損がないことを SHA-256 で確認済み）。次の音声入力から使います。"
            : "未インストールです。ダウンロードすると、内容を SHA-256 で確認してから使えるようになります。";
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
            ProgressText.Text = $"{value.Percentage:0.0}%（{value.BytesReceived / 1_000_000:N0} / {value.TotalBytes / 1_000_000:N0} MB）";
        });

        try
        {
            await _modelManager.DownloadSmallModelAsync(progress, _downloadCancellation.Token);
            ProgressText.Text = "ダウンロードと確認が完了しました。次の音声入力から使えます。";
            DownloadProgress.Value = 100;
        }
        catch (OperationCanceledException)
        {
            ProgressText.Text = "ダウンロードをキャンセルしました。次に押したときは続きから始めます。";
        }
        catch (Exception ex)
        {
            ErrorLog.Write(ex);
            ProgressText.Text = DescribeDownloadFailure(ex);
        }
        finally
        {
            _downloadCancellation.Dispose();
            _downloadCancellation = null;
            CancelButton.Visibility = Visibility.Collapsed;
            if (_closeAfterDownload)
                _ = Dispatcher.BeginInvoke(new Action(Close));
            else
                await RefreshModelStatusAsync();
        }
    }

    /// <summary>Says in the user's words why the model could not be fetched, and what to try.</summary>
    private static string DescribeDownloadFailure(Exception exception) => exception switch
    {
        // A connection that breaks off during the transfer arrives as an IOException of its own kind.
        HttpRequestException or HttpIOException or IOException { InnerException: SocketException } =>
            "ダウンロードできませんでした。インターネット接続を確認して、もう一度お試しください。途中まで取得した分は残っています。",
        InvalidDataException =>
            "取得したファイルが不完全か、正しいファイルと一致しませんでした。もう一度「モデルをダウンロード」を押してください。",
        IOException or UnauthorizedAccessException =>
            $"ファイルを保存できませんでした。ディスクの空き容量（約500MB）と保存先を確認してください: {exception.Message}",
        _ => $"ダウンロードに失敗しました。もう一度お試しください: {exception.Message}"
    };

    private void RuntimeButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(UserError.RuntimeDownloadUri) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            ErrorLog.Write(ex);
            ProgressText.Text = $"開けませんでした。ブラウザーで次を開いてください: {UserError.RuntimeDownloadUri}";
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
