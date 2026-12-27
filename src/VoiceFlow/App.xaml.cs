using System.Windows;
using VoiceFlow.Recognition;

namespace VoiceFlow;

public partial class App : Application
{
    private VoiceFlowPipeServer? _pipeServer;
    public VoiceFlowRecognitionService? RecognitionService { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        RecognitionService = new VoiceFlowRecognitionService();
        _pipeServer = new VoiceFlowPipeServer(RecognitionService);
        _pipeServer.Start();

        MainWindow = new MainWindow();
        MainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _pipeServer?.StopAsync().GetAwaiter().GetResult();
        _pipeServer = null;
        RecognitionService?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        RecognitionService = null;
        base.OnExit(e);
    }
}
