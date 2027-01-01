using System.Runtime.CompilerServices;
using System.Text;
using Forms = System.Windows.Forms;

namespace VoiceFlow.E2E;

/// <summary>
/// End-to-end check of the Windows app. It starts VoiceFlow, presses its global shortcut while real input
/// controls have the keyboard focus, and follows the app through its diagnostic event log.
/// Exit code: 0 when every required scenario passed, 1 when one did not, 2 when the arguments are unusable.
/// </summary>
internal static class Program
{
    private const int UsageError = 2;

    private static int Main(string[] args)
    {
        // Window bounds and screenshots are in physical pixels on every monitor. This has to be the first
        // thing the process does: it must precede every window, and WPF declares the process system-DPI
        // aware as soon as it loads.
        Forms.Application.SetHighDpiMode(Forms.HighDpiMode.PerMonitorV2);
        return Run(args);
    }

    // Kept out of Main so that nothing in it is loaded before the DPI mode is set.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Run(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        Options options;
        try
        {
            options = Options.Parse(args);
            options.Validate();
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            Console.Error.WriteLine(Options.Usage);
            return UsageError;
        }

        return new E2ERun(options).Execute();
    }
}
