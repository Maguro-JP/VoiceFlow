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
    }

    public void SetProcessing(string transcript)
    {
        StateText.Text = "音声を解析中…";
        TranscriptText.Text = string.IsNullOrWhiteSpace(transcript) ? "認識結果を処理しています…" : transcript;
        StopButton.IsEnabled = false;
        CancelButton.IsEnabled = false;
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
        var style = GetWindowLongPtr(handle, GwlExStyle).ToInt64();
        SetWindowLongPtr(handle, GwlExStyle, new IntPtr(style | WsExNoActivate));
    }

    private void StopButton_Click(object sender, RoutedEventArgs e) => StopRequested?.Invoke(this, EventArgs.Empty);
    private void CancelButton_Click(object sender, RoutedEventArgs e) => CancelRequested?.Invoke(this, EventArgs.Empty);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);
}