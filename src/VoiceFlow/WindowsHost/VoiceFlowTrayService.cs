using Drawing = System.Drawing;
using Drawing2D = System.Drawing.Drawing2D;
using Forms = System.Windows.Forms;
using System.Runtime.InteropServices;

namespace VoiceFlow.WindowsHost;

internal sealed class VoiceFlowTrayService : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ContextMenuStrip _menu;
    private readonly MainWindow _window;
    private readonly Drawing.Icon _trayIcon;
    private readonly Forms.ToolStripItem _stopSdkSession;
    private readonly string _toolTip;

    public event EventHandler? ExitRequested;

    /// <summary>The user wants to end a recording that another application started.</summary>
    public event EventHandler? StopSdkSessionRequested;

    /// <param name="window">The window the menu acts on.</param>
    /// <param name="shortcutName">The global shortcut in use, or null when there is none.</param>
    public VoiceFlowTrayService(MainWindow window, string? shortcutName)
    {
        _window = window;
        _menu = new Forms.ContextMenuStrip();
        _menu.Items.Add("VoiceFlowを開く", null, (_, _) => window.ShowAndActivate());
        _menu.Items.Add("設定", null, (_, _) => window.OpenSettings());
        _menu.Items.Add(
            shortcutName is null ? "音声入力を開始 / 停止" : $"音声入力を開始 / 停止  {shortcutName}",
            null,
            (_, _) => ToggleRecognition());
        _stopSdkSession = _menu.Items.Add(
            "ほかのアプリの音声入力を止める", null, (_, _) => StopSdkSessionRequested?.Invoke(this, EventArgs.Empty));
        _stopSdkSession.Visible = false;
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add("終了", null, (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty));

        _toolTip = shortcutName is null ? "VoiceFlow - ショートカット未登録" : $"VoiceFlow - {shortcutName}";
        _trayIcon = CreateVoiceFlowIcon();
        _icon = new Forms.NotifyIcon
        {
            Icon = _trayIcon,
            Text = _toolTip,
            ContextMenuStrip = _menu,
            Visible = true
        };
        _icon.DoubleClick += (_, _) => window.ShowAndActivate();
    }

    private static Drawing.Icon CreateVoiceFlowIcon()
    {
        using var bitmap = new Drawing.Bitmap(64, 64);
        using (var graphics = Drawing.Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = Drawing2D.SmoothingMode.AntiAlias;
            graphics.Clear(Drawing.Color.Transparent);
            using var backgroundPath = new Drawing2D.GraphicsPath();
            backgroundPath.AddArc(3, 3, 34, 34, 180, 90);
            backgroundPath.AddArc(27, 3, 34, 34, 270, 90);
            backgroundPath.AddArc(27, 27, 34, 34, 0, 90);
            backgroundPath.AddArc(3, 27, 34, 34, 90, 90);
            backgroundPath.CloseFigure();
            using var background = new Drawing2D.LinearGradientBrush(
                new Drawing.Rectangle(3, 3, 58, 58),
                Drawing.Color.FromArgb(42, 35, 67),
                Drawing.Color.FromArgb(18, 22, 36),
                45f);
            graphics.FillPath(background, backgroundPath);
            using var accent = new Drawing2D.LinearGradientBrush(
                new Drawing.Rectangle(10, 10, 44, 44),
                Drawing.Color.FromArgb(177, 151, 255),
                Drawing.Color.FromArgb(105, 83, 220),
                90f);
            graphics.FillEllipse(accent, 10, 10, 44, 44);
            using var wavePen = new Drawing.Pen(Drawing.Color.White, 3.4f)
            {
                StartCap = Drawing2D.LineCap.Round,
                EndCap = Drawing2D.LineCap.Round
            };
            var points = new[]
            {
                new Drawing.Point(19, 32), new Drawing.Point(24, 32),
                new Drawing.Point(28, 23), new Drawing.Point(33, 42),
                new Drawing.Point(38, 27), new Drawing.Point(42, 32),
                new Drawing.Point(46, 32)
            };
            graphics.DrawLines(wavePen, points);
        }

        var handle = bitmap.GetHicon();
        try
        {
            using var temporary = Drawing.Icon.FromHandle(handle);
            return (Drawing.Icon)temporary.Clone();
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr handle);

    /// <summary>Shows a notification that needs no answer. Windows may suppress it, so nothing may depend on it.</summary>
    public void Notify(string title, string message) =>
        _icon.ShowBalloonTip(5000, title, message, Forms.ToolTipIcon.Info);

    /// <summary>
    /// Shows whether another application is using the microphone through VoiceFlow. That happens without any
    /// VoiceFlow window, so the user must be able to see it and to end it here.
    /// </summary>
    public void ShowSdkSession(bool active)
    {
        if (_stopSdkSession.Available == active)
            return;

        _stopSdkSession.Visible = active;
        _icon.Text = active ? "VoiceFlow - ほかのアプリが音声入力中" : _toolTip;
        if (active)
            Notify("ほかのアプリが音声入力を始めました", "マイクを使っています。止めるときは、このアイコンの右クリック メニューから選びます。");
    }

    // Queued instead of called directly, so that the menu has closed before the focused control is looked up.
    private void ToggleRecognition() =>
        _window.Dispatcher.BeginInvoke(
            new Action(async () => await _window.ToggleRecognitionAsync(DictationSource.Tray)));

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _trayIcon.Dispose();
        _menu.Dispose();
    }
}
