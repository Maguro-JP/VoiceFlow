using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace VoiceFlow.E2E.Targets;

/// <summary>
/// Owns the driver's input controls. They all live on one STA thread that runs a WPF dispatcher loop, so a
/// scenario can set them up and read them back directly while another process types into them.
/// </summary>
internal sealed class TargetHost : IDisposable
{
    /// <summary>How the titles of all target windows begin.</summary>
    public const string TitlePrefix = "VoiceFlow E2E - ";

    private readonly Thread _thread;
    private readonly ManualResetEventSlim _started = new();
    private Dispatcher? _dispatcher;
    private Exception? _startupError;
    private NativeEditWindow? _native;
    private WinFormsTargetForm? _forms;
    private WpfTargetWindow? _wpf;

    private TargetHost()
    {
        _thread = new Thread(RunWindowThread) { IsBackground = true, Name = "E2E target windows" };
        _thread.SetApartmentState(ApartmentState.STA);
    }

    public static TargetHost Start()
    {
        var host = new TargetHost();
        host._thread.Start();
        if (!host._started.Wait(Timeouts.WindowAppears))
            throw new ScenarioFailure("The driver's own target windows did not appear in time.");
        if (host._startupError is { } error)
            throw new ScenarioFailure(
                $"The driver's own target windows could not be created: {error.GetType().Name}: {error.Message}");
        return host;
    }

    public NativeEditWindow Native => _native!;

    public WinFormsTargetForm WinForms => _forms!;

    public WpfTargetWindow Wpf => _wpf!;

    /// <summary>A window of the driver that clipboard content can be registered to.</summary>
    public IntPtr ClipboardOwner => Native.Handle;

    /// <summary>Runs an action on the thread that owns the windows and waits for it.</summary>
    public void Invoke(Action action) =>
        _dispatcher!.Invoke(action, DispatcherPriority.Normal, CancellationToken.None, Timeouts.UiThread);

    public T Invoke<T>(Func<T> function) =>
        _dispatcher!.Invoke(function, DispatcherPriority.Normal, CancellationToken.None, Timeouts.UiThread);

    /// <summary>
    /// Makes the control the real owner of the keyboard: its window is the foreground window, Windows reports
    /// the keyboard focus on it, and the control's own framework agrees. Fails when that cannot be reached.
    /// </summary>
    public void GiveKeyboardTo(TargetControl target)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (!Foreground.TryActivate(this, target.TopLevel, () => Foreground.TitleBarPoint(target.TopLevel)))
                continue;

            Invoke(target.Focus);
            if (Wait.Until(() => OwnsKeyboard(target), Timeouts.FocusSettle))
                return;
        }

        throw new ScenarioFailure(
            $"The {target.Name} could not get the foreground and the keyboard focus. {Foreground.Describe()}");
    }

    public bool OwnsKeyboard(TargetControl target) =>
        Foreground.IsForeground(target.TopLevel)
        && Foreground.FocusedWindow() == target.FocusWindow
        && Invoke(target.HasFocus);

    public void Dispose()
    {
        if (_dispatcher is null)
            return;

        try
        {
            Invoke(() =>
            {
                _wpf?.Close();
                _forms?.Dispose();
                _native?.Dispose();
            });
        }
        catch (Exception ex) when (ex is TimeoutException or InvalidOperationException or TaskCanceledException)
        {
            // The windows disappear with the process anyway.
        }

        // Asked without waiting: a window thread that is stuck must not hold up the end of the run.
        _dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
        _thread.Join(Timeouts.UiThread);
    }

    private void RunWindowThread()
    {
        try
        {
            // Windows Forms would otherwise replace the synchronization context that the dispatcher manages.
            Forms.WindowsFormsSynchronizationContext.AutoInstall = false;
            Forms.Application.EnableVisualStyles();

            _native = new NativeEditWindow(left: 24, top: 24);
            _forms = new WinFormsTargetForm(left: 24, top: 150);
            _wpf = new WpfTargetWindow(left: 24, top: 300);
            _dispatcher = Dispatcher.CurrentDispatcher;
        }
        catch (Exception ex)
        {
            _startupError = ex;
        }
        finally
        {
            _started.Set();
        }

        if (_startupError is null)
            Dispatcher.Run();
    }
}
