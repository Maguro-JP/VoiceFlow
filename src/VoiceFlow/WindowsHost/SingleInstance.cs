using System.Diagnostics;
using System.Runtime.InteropServices;

namespace VoiceFlow.WindowsHost;

/// <summary>
/// Lets one VoiceFlow run per signed-in user. Later processes hand their request to the running one through
/// named events and end. Windows removes the events with the last process that holds them, so a crash cannot
/// leave a stale lock, and a request made while the first process is still starting waits until it is read.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private const string ShowEventName = @"Local\MaguroJP.VoiceFlow.Show";
    private const string ExitEventName = @"Local\MaguroJP.VoiceFlow.Exit";
    private const int AnyProcess = -1;
    private static readonly TimeSpan ExitLimit = TimeSpan.FromSeconds(12);

    private readonly EventWaitHandle _show;
    private readonly EventWaitHandle _exit;
    private readonly List<RegisteredWaitHandle> _waits = [];

    private SingleInstance(EventWaitHandle show, EventWaitHandle exit)
    {
        _show = show;
        _exit = exit;
    }

    /// <summary>
    /// Claims the role of the running instance. When another process already has it, that process is asked to
    /// show its window and the result is null.
    /// </summary>
    internal static SingleInstance? ClaimOrShowExisting()
    {
        EventWaitHandle? exit = null;
        EventWaitHandle? show = null;
        try
        {
            // The exit event comes first: whoever finds the show event can rely on the exit event being there.
            exit = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName);
            show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName, out var isFirst);
            if (isFirst)
                return new SingleInstance(show, exit);

            // Windows lets only the process the user has just started bring a window to the front.
            // This passes that right on to the running instance.
            AllowSetForegroundWindow(AnyProcess);
            show.Set();
        }
        catch (UnauthorizedAccessException)
        {
            // The running instance has higher rights than this process, so it cannot be asked for anything.
        }

        show?.Dispose();
        exit?.Dispose();
        return null;
    }

    /// <summary>
    /// Asks the running instance to end and waits until a new one could start. Returns false when it cannot be
    /// asked or does not end in time. Without a running instance there is nothing to do.
    /// </summary>
    internal static bool RequestExit()
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting(ExitEventName, out var exit))
            {
                using (exit)
                    exit.Set();
            }

            // The show event disappears once the running instance has given up its role.
            var waited = Stopwatch.StartNew();
            while (EventWaitHandle.TryOpenExisting(ShowEventName, out var show))
            {
                show.Dispose();
                if (waited.Elapsed > ExitLimit)
                    return false;
                Thread.Sleep(50);
            }

            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Starts listening for requests. The callbacks run on a pool thread.</summary>
    internal void Listen(Action showRequested, Action exitRequested)
    {
        _waits.Add(ThreadPool.RegisterWaitForSingleObject(
            _show, (_, _) => showRequested(), null, Timeout.Infinite, executeOnlyOnce: false));
        _waits.Add(ThreadPool.RegisterWaitForSingleObject(
            _exit, (_, _) => exitRequested(), null, Timeout.Infinite, executeOnlyOnce: false));
    }

    public void Dispose()
    {
        foreach (var wait in _waits)
            wait.Unregister(null);
        _show.Dispose();
        _exit.Dispose();
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int processId);
}
