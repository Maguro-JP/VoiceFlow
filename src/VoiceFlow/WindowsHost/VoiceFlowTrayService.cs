using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace VoiceFlow.WindowsHost;

internal sealed class VoiceFlowTrayService : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ContextMenuStrip _menu;
    private readonly MainWindow _window;

    public event EventHandler? ExitRequested;

    public VoiceFlowTrayService(MainWindow window, bool hotKeyRegistered)
    {
        _window = window;
        _menu = new Forms.ContextMenuStrip();
        _menu.Items.Add("VoiceFlowを開く", null, (_, _) => ShowWindow());
        _menu.Items.Add("設定", null, (_, _) => ShowSettings());
        _menu.Items.Add(
            hotKeyRegistered ? "音声入力を開始 / 停止  Ctrl+Shift+Space" : "音声入力を開始 / 停止",
            null,
            (_, _) => ToggleRecognition());
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add("終了", null, (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty));

        _icon = new Forms.NotifyIcon
        {
            Icon = Drawing.SystemIcons.Application,
            Text = hotKeyRegistered ? "VoiceFlow - Ctrl+Shift+Space" : "VoiceFlow - ショートカット未登録",
            ContextMenuStrip = _menu,
            Visible = true
        };
        _icon.DoubleClick += (_, _) => ShowWindow();
    }

    private void ShowWindow()
    {
        if (!_window.Dispatcher.CheckAccess())
        {
            _window.Dispatcher.BeginInvoke(new Action(ShowWindow));
            return;
        }

        if (!_window.IsVisible)
            _window.Show();
        if (_window.WindowState == System.Windows.WindowState.Minimized)
            _window.WindowState = System.Windows.WindowState.Normal;
        _window.Activate();
    }

    private void ToggleRecognition() =>
        _window.Dispatcher.BeginInvoke(new Action(async () => await _window.ToggleRecognitionAsync()));

    private void ShowSettings() =>
        _window.Dispatcher.BeginInvoke(new Action(() =>
        {
            var settings = new SettingsWindow { Owner = _window };
            settings.ShowDialog();
        }));

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
    }
}
