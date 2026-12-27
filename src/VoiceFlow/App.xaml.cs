using System.Windows;

namespace VoiceFlow;

public partial class App : Application
{
    private VoiceFlowPipeServer? _pipeServer;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _pipeServer = new VoiceFlowPipeServer();
        _pipeServer.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _pipeServer?.StopAsync().GetAwaiter().GetResult();
        _pipeServer = null;
        base.OnExit(e);
    }
}
