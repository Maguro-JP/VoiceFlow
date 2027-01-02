using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace VoiceFlow.WindowsHost;

/// <summary>
/// Compact surface that accompanies a dictation from listening to its result. It never takes the keyboard
/// focus away from the user's input control, and it is where failures are shown, because a dialog would.
/// Every Show method replaces the complete state, so nothing of an earlier dictation can remain visible.
/// </summary>
public partial class RecordingOverlayWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExNoActivate = 0x08000000;
    private static readonly TimeSpan PointerLeaveGrace = TimeSpan.FromSeconds(1);

    private readonly DispatcherTimer _autoHide = new();
    private Action? _action;

    public event EventHandler? StopRequested;
    public event EventHandler? CancelRequested;
    public event EventHandler? CopyRequested;

    public RecordingOverlayWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ApplyNoActivateStyle();
        // The window grows upwards with its text, so that the buttons never end up behind the taskbar.
        // Queued, because a window must not be moved while it is still being laid out.
        SizeChanged += (_, _) => Dispatcher.BeginInvoke(
            () => PositionOnScreen(new Size(ActualWidth, ActualHeight)), DispatcherPriority.Loaded);
        _autoHide.Tick += (_, _) => HideUnlessInUse();
    }

    public void ShowListening(string target)
    {
        ShowState("聞き取り中", null, target, "話してください…", StopButton, CancelButton);
        LevelBar.Value = 0;
        LevelBar.Visibility = Visibility.Visible;
        RecordingDot.Visibility = Visibility.Visible;
    }

    public void ShowProcessing(string? notice, string progress)
    {
        ShowState("音声を解析中…", notice, null, progress, CancelButton);
        CancelButton.IsEnabled = true;
    }

    /// <summary>A state without buttons, for the moments in which nothing can be chosen.</summary>
    public void ShowBusy(string state, string transcript) => ShowState(state, null, null, transcript);

    /// <summary>Shows the outcome of a dictation.</summary>
    /// <param name="message">What happened.</param>
    /// <param name="detail">Why, or null.</param>
    /// <param name="transcript">The recognized text; empty when there is none, which also removes the copy button.</param>
    /// <param name="hideAfter">When to hide the overlay, or null to keep it until the user closes it.</param>
    public void ShowResult(string message, string? detail, string transcript, TimeSpan? hideAfter = null)
    {
        if (transcript.Length > 0)
            ShowState("結果", message, detail, transcript, CopyButton, CloseButton);
        else
            ShowState("結果", message, detail, null, CloseButton);

        if (hideAfter is { } delay)
        {
            _autoHide.Interval = delay;
            _autoHide.Start();
        }
    }

    public void ShowError(string message, string? actionLabel = null, Action? action = null, string transcript = "")
    {
        var buttons = new List<UIElement> { CloseButton };
        if (transcript.Length > 0)
            buttons.Add(CopyButton);
        if (actionLabel is not null && action is not null)
            buttons.Add(ActionButton);

        ShowState("エラー", message, null, transcript.Length > 0 ? transcript : null, [.. buttons]);
        ActionButton.Content = actionLabel;
        _action = action;
    }

    /// <summary>Replaces the line about the input target without touching the rest.</summary>
    public void SetDetail(string detail) => SetOptionalText(DetailText, detail);

    public void SetLevel(float level, bool nothingHeard)
    {
        // Speech is far below full scale; the square root makes normal speaking volume clearly visible.
        LevelBar.Value = Math.Sqrt(Math.Clamp(level, 0f, 1f));
        HintText.Visibility = nothingHeard ? Visibility.Visible : Visibility.Collapsed;
    }

    public void UpdateTranscript(string transcript)
    {
        if (string.IsNullOrWhiteSpace(transcript))
            return;

        TranscriptText.Text = transcript;
        TranscriptScroller.ScrollToEnd();
    }

    private void ShowState(
        string state, string? message, string? detail, string? transcript, params UIElement[] buttons)
    {
        _autoHide.Stop();
        _action = null;
        StateText.Text = state;
        SetOptionalText(MessageText, message);
        SetOptionalText(DetailText, detail);
        LevelBar.Visibility = Visibility.Collapsed;
        // The red dot means that the microphone is on, and nothing else.
        RecordingDot.Visibility = Visibility.Hidden;
        HintText.Visibility = Visibility.Collapsed;
        TranscriptText.Text = transcript ?? "";
        TranscriptScroller.Visibility = transcript is null ? Visibility.Collapsed : Visibility.Visible;
        TranscriptScroller.ScrollToTop();
        foreach (var button in new UIElement[] { CancelButton, StopButton, ActionButton, CopyButton, CloseButton })
            button.Visibility = buttons.Contains(button) ? Visibility.Visible : Visibility.Collapsed;

        if (IsVisible)
            return;

        // Placed before it appears, at the size it is about to have, so that it does not jump.
        RootBorder.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        PositionOnScreen(RootBorder.DesiredSize);
        Show();
    }

    private static void SetOptionalText(System.Windows.Controls.TextBlock block, string? text)
    {
        block.Text = text ?? "";
        block.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void HideUnlessInUse()
    {
        // While the pointer is on the overlay the user is reading it or about to press a button.
        if (IsMouseOver)
        {
            _autoHide.Interval = PointerLeaveGrace;
            return;
        }

        HideNow();
    }

    public void HideNow()
    {
        _autoHide.Stop();
        Hide();
    }

    private void PositionOnScreen(Size size)
    {
        var workArea = SystemParameters.WorkArea;
        Left = Math.Max(workArea.Left + 12, workArea.Right - size.Width - 24);
        Top = Math.Max(workArea.Top + 12, workArea.Bottom - size.Height - 24);
    }

    private void ApplyNoActivateStyle()
    {
        var handle = new WindowInteropHelper(this).Handle;
        var style = GetWindowLong(handle, GwlExStyle);
        SetWindowLong(handle, GwlExStyle, style | WsExNoActivate);
    }

    private void StopButton_Click(object sender, RoutedEventArgs e) => StopRequested?.Invoke(this, EventArgs.Empty);
    private void CancelButton_Click(object sender, RoutedEventArgs e) => CancelRequested?.Invoke(this, EventArgs.Empty);
    private void CopyButton_Click(object sender, RoutedEventArgs e) => CopyRequested?.Invoke(this, EventArgs.Empty);
    private void CloseButton_Click(object sender, RoutedEventArgs e) => HideNow();
    private void ActionButton_Click(object sender, RoutedEventArgs e) => _action?.Invoke();

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
}
