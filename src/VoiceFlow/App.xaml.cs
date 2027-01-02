using System.Windows;
using System.Windows.Threading;
using VoiceFlow.Recognition;
using VoiceFlow.WindowsHost;

namespace VoiceFlow;

public partial class App : Application
{
    private const string ExitArgument = "--exit";

    // A paste puts the user's clipboard content back after about a second. Ending sooner would lose it.
    private static readonly TimeSpan ClipboardRestoreLimit = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ShutdownLimit = TimeSpan.FromSeconds(10);

    private SingleInstance? _singleInstance;
    private VoiceFlowPipeServer? _pipeServer;
    private VoiceFlowTrayService? _trayService;
    private GlobalHotKeyService? _hotKeyService;
    private bool _startupCompleted;
    private bool _exitRequested;
    private bool _reportingFailure;

    public VoiceFlowRecognitionService? RecognitionService { get; private set; }
    public bool IsExiting { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception exception)
                ErrorLog.Write(exception);
        };
        base.OnStartup(e);

        if (e.Args.Contains(ExitArgument, StringComparer.OrdinalIgnoreCase))
        {
            Shutdown(SingleInstance.RequestExit() ? 0 : 1);
            return;
        }

        _singleInstance = SingleInstance.ClaimOrShowExisting();
        if (_singleInstance is null)
        {
            Shutdown();
            return;
        }

        StartHost(_singleInstance);
    }

    private void StartHost(SingleInstance singleInstance)
    {
        RecognitionService = new VoiceFlowRecognitionService(VoiceFlowEngineFactory.CreateDefault);
        _pipeServer = new VoiceFlowPipeServer(RecognitionService);
        _pipeServer.ListenerFailed += ErrorLog.Write;
        _pipeServer.Start();

        var mainWindow = new MainWindow();
        MainWindow = mainWindow;
        mainWindow.Show();

        // The handler awaits the dictation, so that an unexpected failure reaches OnDispatcherUnhandledException.
        _hotKeyService = new GlobalHotKeyService(
            mainWindow, async () => await mainWindow.ToggleRecognitionAsync(DictationSource.Hotkey));
        var shortcut = _hotKeyService.DisplayName;
        mainWindow.ShowShortcut(shortcut);

        _trayService = new VoiceFlowTrayService(mainWindow, shortcut);
        RecognitionService.ActiveSessionChanged += (_, _) => Dispatcher.BeginInvoke(
            () => _trayService?.ShowSdkSession(RecognitionService.ActiveSession is { Origin: SessionOrigin.Sdk }));
        _trayService.StopSdkSessionRequested += async (_, _) => await StopSdkSessionAsync(RecognitionService);
        _trayService.ExitRequested += async (_, _) => await ExitAsync();
        mainWindow.HiddenToTray += (_, _) => _trayService?.Notify(
            "VoiceFlow は通知領域で動作中です", "終了するには、通知領域のアイコンを右クリックして「終了」を選びます。");
        if (shortcut is null)
            _trayService.Notify("ショートカットを使えません", "ほかのアプリが使用中の可能性があります。VoiceFlow の画面かこのアイコンから開始してください。");
        else if (shortcut != GlobalHotKeyService.PreferredName)
            _trayService.Notify("ショートカットが変わりました", $"{GlobalHotKeyService.PreferredName} はほかのアプリが使用中のため、{shortcut} を使います。");

        _startupCompleted = true;
        singleInstance.Listen(
            showRequested: () => Dispatcher.BeginInvoke(() =>
            {
                DevEventLog.Write("second-instance");
                mainWindow.ShowAndActivate();
            }),
            exitRequested: () => Dispatcher.BeginInvoke(async () =>
            {
                DevEventLog.Write("exit-requested");
                await ExitAsync();
            }));

        var engine = VoiceFlowEngineFactory.Inspect();
        DevEventLog.Write(
            "app-ready",
            ("hotkey", shortcut ?? "none"),
            ("engine", engine.Kind),
            ("model", engine.ModelFileFound ? "found" : "missing"));
    }

    /// <summary>Discards a recording that another application started through the SDK.</summary>
    private static async Task StopSdkSessionAsync(VoiceFlowRecognitionService service)
    {
        if (service.ActiveSession is not { Origin: SessionOrigin.Sdk } session)
            return;

        try
        {
            await service.CancelAsync(session.SessionId, CancellationToken.None);
        }
        catch (KeyNotFoundException)
        {
            // The other application ended it first.
        }
    }

    /// <summary>Ends the app after a clipboard restore that is still due.</summary>
    private async Task ExitAsync()
    {
        if (_exitRequested)
            return;

        _exitRequested = true;
        var deadline = DateTime.UtcNow + ClipboardRestoreLimit;
        while (TextInsertionService.IsClipboardBorrowed && DateTime.UtcNow < deadline)
            await Task.Delay(50);

        IsExiting = true;
        Shutdown();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        ErrorLog.Write(e.Exception);

        // A failed start must end the process: there may be no window or tray icon to reach it by.
        e.Handled = _startupCompleted;
        if (_reportingFailure)
            return;

        _reportingFailure = true;
        try
        {
            if (_startupCompleted)
                (MainWindow as MainWindow)?.ShowUnexpectedFailure();
            else
                MessageBox.Show(
                    $"VoiceFlow を起動できませんでした。詳しい内容は次のファイルに記録しました。\n{ErrorLog.FilePath}",
                    "VoiceFlow", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch (Exception reportFailure)
        {
            ErrorLog.Write(reportFailure);
        }
        finally
        {
            _reportingFailure = false;
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        IsExiting = true;

        // Every step runs whatever happened to the ones before it, so that the process always ends.
        Attempt(TextInsertionService.RestoreClipboardNow);
        Attempt(() => _trayService?.Dispose());
        Attempt(() => _hotKeyService?.Dispose());
        // From here on a new VoiceFlow may start: it must not hand its request to one that is about to end.
        Attempt(() => _singleInstance?.Dispose());
        // Run off the UI thread: it is blocked here, so nothing awaited may need to return to it.
        Attempt(() => Task.Run(async () =>
        {
            if (RecognitionService is not null)
                await RecognitionService.DisposeAsync();
            if (_pipeServer is not null)
                await _pipeServer.StopAsync();
        }).Wait(ShutdownLimit));
        base.OnExit(e);
    }

    private static void Attempt(Action step)
    {
        try
        {
            step();
        }
        catch (Exception ex)
        {
            ErrorLog.Write(ex);
        }
    }
}
