using System.Windows;
using VoiceFlow.Recognition;

namespace VoiceFlow;

public partial class App : Application
{
    private VoiceFlowPipeServer? _pipeServer;
    private VoiceFlowRecognitionService? _recognitionService;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _recognitionService = new VoiceFlowRecognitionService();
        _pipeServer = new VoiceFlowPipeServer(_recognitionService);
        _pipeServer.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _pipeServer?.StopAsync().GetAwaiter().GetResult();
        _pipeServer = null;
        _recognitionService?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _recognitionService = null;
        base.OnExit(e);
    }
}
