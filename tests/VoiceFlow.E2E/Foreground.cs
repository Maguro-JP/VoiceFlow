using System.Runtime.InteropServices;
using VoiceFlow.E2E.Targets;
using static VoiceFlow.E2E.NativeMethods;

namespace VoiceFlow.E2E;

/// <summary>
/// Makes a window the foreground window and reports who really owns the keyboard.
/// Windows refuses SetForegroundWindow from a process that is not in the foreground, so the usual remedies
/// follow the plain call, each one tried only when the one before it did not work.
/// </summary>
internal static class Foreground
{
    public static bool IsForeground(IntPtr topLevel) => GetForegroundWindow() == topLevel;

    /// <summary>The window that holds the keyboard focus in the foreground thread, as other programs see it.</summary>
    public static IntPtr FocusedWindow()
    {
        var info = new GUITHREADINFO { cbSize = (uint)Marshal.SizeOf<GUITHREADINFO>() };
        return GetGUIThreadInfo(0, ref info) ? info.hwndFocus : IntPtr.Zero;
    }

    public static string Describe() =>
        $"Foreground window: {WindowFinder.Describe(GetForegroundWindow())}; keyboard focus: {WindowFinder.Describe(FocusedWindow())}.";

    /// <summary>
    /// Brings the window to the foreground. <paramref name="clickPoint"/> names a spot inside the window that
    /// is safe to click; it is used last, and only when that spot really belongs to the window.
    /// The remedies run on the driver's window thread, which has a message queue to attach to.
    /// </summary>
    public static bool TryActivate(TargetHost host, IntPtr topLevel, Func<POINT> clickPoint)
    {
        Action[] remedies =
        [
            () => SetForeground(topLevel),
            () => SetForegroundWithAttachedInput(topLevel),
            () =>
            {
                KeyboardInput.TapAltTwice();
                Thread.Sleep(50);
                SetForeground(topLevel);
            },
            () => ClickInside(topLevel, clickPoint())
        ];

        foreach (var remedy in remedies)
        {
            if (IsForeground(topLevel))
                return true;

            host.Invoke(remedy);
            if (Wait.Until(() => IsForeground(topLevel), Timeouts.Activation))
                return true;
        }

        return IsForeground(topLevel);
    }

    /// <summary>A spot on the title bar, to the right of the window icon.</summary>
    public static POINT TitleBarPoint(IntPtr topLevel)
    {
        var frame = WindowFinder.FrameOf(topLevel);
        return new POINT { X = frame.Left + Math.Min(90, frame.Width / 2), Y = frame.Top + 14 };
    }

    public static POINT CenterPoint(IntPtr topLevel)
    {
        var frame = WindowFinder.FrameOf(topLevel);
        return new POINT { X = frame.Left + frame.Width / 2, Y = frame.Top + frame.Height / 2 };
    }

    /// <summary>Clicks the point only when the window under it belongs to <paramref name="topLevel"/>.</summary>
    public static bool ClickInside(IntPtr topLevel, POINT point)
    {
        var underPoint = WindowFromPoint(point);
        if (underPoint == IntPtr.Zero || GetAncestor(underPoint, GA_ROOT) != topLevel)
            return false;

        KeyboardInput.ClickAt(point);
        return true;
    }

    private static void SetForeground(IntPtr topLevel)
    {
        if (IsIconic(topLevel))
            ShowWindow(topLevel, SW_RESTORE);
        SetForegroundWindow(topLevel);
    }

    // A thread that shares its input state with the foreground thread is allowed to change the foreground window.
    private static void SetForegroundWithAttachedInput(IntPtr topLevel)
    {
        var foreground = GetForegroundWindow();
        var foregroundThread = foreground == IntPtr.Zero ? 0 : GetWindowThreadProcessId(foreground, out _);
        var thisThread = GetCurrentThreadId();
        var attached = foregroundThread != 0
            && foregroundThread != thisThread
            && AttachThreadInput(thisThread, foregroundThread, true);
        try
        {
            if (IsIconic(topLevel))
                ShowWindow(topLevel, SW_RESTORE);
            BringWindowToTop(topLevel);
            SetForegroundWindow(topLevel);
        }
        finally
        {
            if (attached)
                AttachThreadInput(thisThread, foregroundThread, false);
        }
    }
}
