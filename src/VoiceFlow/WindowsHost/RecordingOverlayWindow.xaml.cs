using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace VoiceFlow.WindowsHost;

/// <summary>
/// Compact, non-activating recording surface. It must not take keyboard focus
/// away from the user's original input control.
/// </summary>
public partial class RecordingOverlayWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExNoActivate = 0x08000000;

    public event EventHandler? StopRequested;
    public event EventHandler? CancelRequested;
    public event EventHandler? PasteRequested;
    public event EventHandler? CopyRequested;
    public event EventHandler? CloseRequested;

    public RecordingOverlayWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => PositionOnScreen();
        SourceInitialized += (_, _) => ApplyNoActivateStyle();
    }

    public void SetTargetDescription(string description)
    {
        TargetText.Text = description;
    }

    public void SetListening(string transcript = "")
    {
        StateText.Text = "聞き取り中";
        TranscriptText.Text = string.IsNullOrWhiteSpace(transcript) ? "話してください…" : transcript;
        StopButton.IsEnabled = true;
        CancelButton.IsEnabled = true;
        StopButton.Visibility = Visibility.Visible;
        CancelButton.Visibility = Visibility.Visible;
        PasteButton.Visibility = Visibility.Collapsed;
        CopyButton.Visibility = Visibility.Collapsed;
        CloseButton.Visibility = Visibility.Collapsed;
    }

    public void SetProcessing(string transcript)
    {
        StateText.Text = "音声を解析中…";
        TranscriptText.Text = string.IsNullOrWhiteSpace(transcript) ? "認識結果を処理しています…" : transcript;
        StopButton.IsEnabled = false;
        CancelButton.IsEnabled = true; // Long recordings take time; let the user abort.
        PasteButton.Visibility = Visibility.Collapsed;
        CopyButton.Visibility = Visibility.Collapsed;
        CloseButton.Visibility = Visibility.Collapsed;
    }

    public void SetCompleted(string transcript, bool canPaste, string targetMessage)
    {
        StateText.Text = "認識完了";
        TranscriptText.Text = string.IsNullOrWhiteSpace(transcript) ? "音声を認識できませんでした。" : transcript;
        TargetText.Text = targetMessage;
        StopButton.Visibility = Visibility.Collapsed;
        CancelButton.Visibility = Visibility.Collapsed;
        PasteButton.Visibility = canPaste ? Visibility.Visible : Visibility.Collapsed;
        CopyButton.Visibility = string.IsNullOrWhiteSpace(transcript) ? Visibility.Collapsed : Visibility.Visible;
        CloseButton.Visibility = Visibility.Visible;
    }

    public void SetNotice(string message, bool disablePaste = false)
    {
        StateText.Text = "結果";
        TargetText.Text = message;
        if (disablePaste)
            PasteButton.Visibility = Visibility.Collapsed;
    }

    public void UpdateTranscript(string transcript)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => UpdateTranscript(transcript)));
            return;
        }

        TranscriptText.Text = string.IsNullOrWhiteSpace(transcript) ? "聞き取り中…" : transcript;
    }

    private void PositionOnScreen()
    {
        var workArea = SystemParameters.WorkArea;
        Left = Math.Max(workArea.Left + 12, workArea.Right - ActualWidth - 24);
        Top = Math.Max(workArea.Top + 12, workArea.Bottom - ActualHeight - 24);
    }

    private void ApplyNoActivateStyle()
    {
        var handle = new WindowInteropHelper(this).Handle;
        var style = GetWindowLong(handle, GwlExStyle);
        SetWindowLong(handle, GwlExStyle, style | WsExNoActivate);
    }

    private void StopButton_Click(object sender, RoutedEventArgs e) => StopRequested?.Invoke(this, EventArgs.Empty);
    private void CancelButton_Click(object sender, RoutedEventArgs e) => CancelRequested?.Invoke(this, EventArgs.Empty);
    private void PasteButton_Click(object sender, RoutedEventArgs e) => PasteRequested?.Invoke(this, EventArgs.Empty);
    private void CopyButton_Click(object sender, RoutedEventArgs e) => CopyRequested?.Invoke(this, EventArgs.Empty);
    private void CloseButton_Click(object sender, RoutedEventArgs e) => CloseRequested?.Invoke(this, EventArgs.Empty);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
}