using System.Diagnostics;
using System.Runtime.InteropServices;
using static VoiceFlow.E2E.NativeMethods;

namespace VoiceFlow.E2E;

/// <summary>Looks up top-level windows and their basic properties without sending them messages.</summary>
internal static class WindowFinder
{
    /// <summary>Visible top-level windows, front to back, that satisfy the filter.</summary>
    public static List<IntPtr> VisibleTopLevel(Func<IntPtr, bool>? filter = null)
    {
        var found = new List<IntPtr>();
        EnumWindowsCallback callback = (window, _) =>
        {
            try
            {
                if (IsWindowVisible(window) && (filter is null || filter(window)))
                    found.Add(window);
            }
            catch (Exception)
            {
                // A window that disappears while it is inspected is simply left out. An exception must not
                // travel back through the native enumeration.
            }

            return true;
        };
        EnumWindows(callback, IntPtr.Zero);
        GC.KeepAlive(callback);
        return found;
    }

    public static List<IntPtr> VisibleTopLevelOf(int processId) =>
        VisibleTopLevel(window => ProcessIdOf(window) == processId);

    public static int ProcessIdOf(IntPtr window)
    {
        GetWindowThreadProcessId(window, out var processId);
        return (int)processId;
    }

    public static uint ThreadIdOf(IntPtr window) => GetWindowThreadProcessId(window, out _);

    public static string TitleOf(IntPtr window)
    {
        var buffer = new char[GetWindowTextLengthW(window) + 1];
        var length = GetWindowTextW(window, buffer, buffer.Length);
        return new string(buffer, 0, Math.Max(0, length));
    }

    public static string ClassOf(IntPtr window)
    {
        var buffer = new char[256];
        var length = GetClassNameW(window, buffer, buffer.Length);
        return new string(buffer, 0, Math.Max(0, length));
    }

    public static bool HasExtendedStyle(IntPtr window, uint style) =>
        ((uint)GetWindowLongW(window, GWL_EXSTYLE) & style) != 0;

    public static string ProcessNameOf(IntPtr window)
    {
        try
        {
            using var process = Process.GetProcessById(ProcessIdOf(window));
            return process.ProcessName;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return "";
        }
    }

    /// <summary>
    /// The window's visible frame in physical pixels. The plain window rectangle also covers the invisible
    /// resize border and the shadow, which would add empty margins to a screenshot.
    /// </summary>
    public static RECT FrameOf(IntPtr window)
    {
        var size = Marshal.SizeOf<RECT>();
        if (DwmGetWindowAttribute(window, DWMWA_EXTENDED_FRAME_BOUNDS, out var frame, size) == 0
            && frame.Width > 0 && frame.Height > 0)
            return frame;

        if (GetWindowRect(window, out var bounds) && bounds.Width > 0 && bounds.Height > 0)
            return bounds;

        throw new InvalidOperationException($"The bounds of window {Readable.Hex(window)} could not be read.");
    }

    public static string Describe(IntPtr window) =>
        window == IntPtr.Zero
            ? "none"
            : $"{Readable.Hex(window)} (class '{ClassOf(window)}', process '{ProcessNameOf(window)}')";
}
