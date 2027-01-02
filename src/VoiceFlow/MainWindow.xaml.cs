using System.Diagnostics;
using System.Windows;
using VoiceFlow.Recognition;
using VoiceFlow.WindowsHost;

namespace VoiceFlow;

/// <summary>
/// The app's main window. This part covers the window itself, its status lines and Settings;
/// the course of a dictation is in MainWindow.Dictation.cs.
/// </summary>
public partial class MainWindow : Window
{
    private const double PreferredHeight = 640;

    private SettingsWindow? _settings;
    private bool _wasHiddenToTray;

    /// <summary>Raised the first time the user closes the window, which only hides it.</summary>
    public event EventHandler? HiddenToTray;

    public MainWindow()
    {
        InitializeComponent();
        // Small screens with a high scaling factor have less room than the window would like.
        Height = Math.Min(PreferredHeight, SystemParameters.WorkArea.Height);
        MinHeight = Math.Min(MinHeight, Height);
        InitializeDictation();
        RefreshEngineStatus();
    }

    /// <summary>Tells the user which global shortcut works in this run, or that none does.</summary>
    public void ShowShortcut(string? shortcutName) =>
        ShortcutText.Text = shortcutName is null
            ? "ショートカットを使えません。ほかのアプリが使用中の可能性があります。"
            : $"どのアプリからでも {shortcutName} で開始・停止";

    public void ShowAndActivate()
    {
        if (!IsVisible)
            Show();
        if (WindowState == WindowState.Minimized)
            WindowState = WindowState.Normal;
        Activate();
    }

    /// <summary>
    /// Opens Settings, or brings it to the front. It is not modal: a modal window would also disable the
    /// overlay, and a dictation started meanwhile could not be stopped or cancelled there.
    /// </summary>
    public void OpenSettings()
    {
        ShowAndActivate();
        if (_settings is null)
        {
            _settings = new SettingsWindow { Owner = this };
            _settings.Closed += (_, _) =>
            {
                _settings = null;
                RefreshEngineStatus();
            };
            _settings.Show();
        }

        _settings.Activate();
    }

    /// <summary>Shows which engine the next dictation uses and what is missing. Cheap: the model is not verified here.</summary>
    private void RefreshEngineStatus()
    {
        var engine = VoiceFlowEngineFactory.Inspect();
        var modelWouldHelp = engine is { ModelFileFound: false, WhisperRuntimeSupported: true };
        var usesWhisper = engine.Kind == EngineKind.Whisper;
        EngineText.Text = usesWhisper ? "音声認識: Whisper" : "音声認識: Windows 音声認識";
        SetupButton.Visibility = modelWouldHelp ? Visibility.Visible : Visibility.Collapsed;

        // A dictation in progress owns the status line.
        if (_current is not null)
            return;

        StatusText.Text = modelWouldHelp
            ? usesWhisper
                ? "高精度の音声モデルが未導入です（約488MB）"
                : "高精度の音声モデルが未導入です（約488MB）。導入するまでは Windows 音声認識を使います。"
            : "音声入力の準備ができています";
    }

    private void OpenExternally(string uri)
    {
        try
        {
            Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            ErrorLog.Write(ex);
            StatusText.Text = $"開けませんでした: {uri}";
        }
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (((App)Application.Current).IsExiting)
            return;

        e.Cancel = true;
        Hide();
        if (_wasHiddenToTray)
            return;

        _wasHiddenToTray = true;
        HiddenToTray?.Invoke(this, EventArgs.Empty);
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e) => OpenSettings();
}
