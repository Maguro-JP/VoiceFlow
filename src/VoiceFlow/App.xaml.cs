using System.Windows;
using VoiceFlow.Recognition;
using VoiceFlow.WindowsHost;

namespace VoiceFlow;

public partial class App : Application
{
    private VoiceFlowPipeServer? _pipeServer;
    private VoiceFlowTrayService? _trayService;
    private GlobalHotKeyService? _hotKeyService;
    public VoiceFlowRecognitionService? RecognitionService { get; private set; }
    public bool IsExiting { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        RecognitionService = new VoiceFlowRecognitionService();
        _pipeServer = new VoiceFlowPipeServer(RecognitionService);
        _pipeServer.Start();

        var mainWindow = new MainWindow();
        MainWindow = mainWindow;
        mainWindow.Show();

        _hotKeyService = new GlobalHotKeyService(mainWindow, () => _ = mainWindow.ToggleRecognitionAsync());
        _trayService = new VoiceFlowTrayService(mainWindow, _hotKeyService.IsRegistered);
        _trayService.ExitRequested += (_, _) =>
        {
            IsExiting = true;
            Shutdown();
        };
    }

    protected override void OnExit(ExitEventArgs e)
    {
        IsExiting = true;
        _trayService?.Dispose();
        _trayService = null;
        _hotKeyService?.Dispose();
        _hotKeyService = null;
        _pipeServer?.StopAsync().GetAwaiter().GetResult();
        _pipeServer = null;
        RecognitionService?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        RecognitionService = null;
        base.OnExit(e);
    }
}
