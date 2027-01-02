using static VoiceFlow.E2E.NativeMethods;
using Drawing = System.Drawing;

namespace VoiceFlow.E2E;

/// <summary>
/// Saves pictures of the screen as PNG files: the whole screen after a failed scenario, and single windows
/// for the documentation. A picture that cannot be taken is reported and never stops the run.
/// </summary>
internal sealed class Screenshots(string directory)
{
    private readonly List<ScreenshotResult> _results = [];

    /// <summary>The outcome of every picture so far. Safe to call while another thread takes a picture.</summary>
    public List<ScreenshotResult> Snapshot()
    {
        lock (_results)
            return [.. _results];
    }

    /// <summary>The whole desktop across all monitors.</summary>
    public void CaptureScreen(string fileName) => Record(fileName, path =>
    {
        var bounds = new RECT
        {
            Left = GetSystemMetrics(SM_XVIRTUALSCREEN),
            Top = GetSystemMetrics(SM_YVIRTUALSCREEN)
        };
        bounds.Right = bounds.Left + GetSystemMetrics(SM_CXVIRTUALSCREEN);
        bounds.Bottom = bounds.Top + GetSystemMetrics(SM_CYVIRTUALSCREEN);
        Save(bounds, path);
    });

    /// <summary>
    /// One window, cut out of the screen along its visible frame. <paramref name="find"/> is asked until it
    /// returns a window or the time is up; <paramref name="settle"/> then lets the window finish drawing.
    /// With <paramref name="raise"/> the window is put in front of all others for the moment of the picture
    /// and returned to the normal window order afterwards.
    /// </summary>
    public void CaptureWindow(string fileName, Func<IntPtr> find, TimeSpan findTimeout, TimeSpan settle, bool raise) =>
        Record(fileName, path =>
        {
            var window = IntPtr.Zero;
            if (!Wait.Until(() => (window = find()) != IntPtr.Zero, findTimeout, pollMilliseconds: 50))
                throw new InvalidOperationException("The window to photograph was not found.");

            const uint keepPlace = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE;
            if (raise)
                SetWindowPos(window, HWND_TOPMOST, 0, 0, 0, 0, keepPlace);
            try
            {
                Thread.Sleep(settle);
                Save(ClipToScreen(WindowFinder.FrameOf(window)), path);
            }
            finally
            {
                if (raise)
                    SetWindowPos(window, HWND_NOTOPMOST, 0, 0, 0, 0, keepPlace);
            }
        });

    private void Record(string fileName, Action<string> capture)
    {
        ScreenshotResult result;
        try
        {
            capture(Path.Combine(directory, fileName));
            result = new ScreenshotResult(fileName, true, "saved");
        }
        catch (Exception ex)
        {
            result = new ScreenshotResult(fileName, false, $"{ex.GetType().Name}: {ex.Message}");
        }

        lock (_results)
            _results.Add(result);
    }

    private static RECT ClipToScreen(RECT bounds)
    {
        var left = GetSystemMetrics(SM_XVIRTUALSCREEN);
        var top = GetSystemMetrics(SM_YVIRTUALSCREEN);
        return new RECT
        {
            Left = Math.Max(bounds.Left, left),
            Top = Math.Max(bounds.Top, top),
            Right = Math.Min(bounds.Right, left + GetSystemMetrics(SM_CXVIRTUALSCREEN)),
            Bottom = Math.Min(bounds.Bottom, top + GetSystemMetrics(SM_CYVIRTUALSCREEN))
        };
    }

    private static void Save(RECT bounds, string path)
    {
        if (bounds.Width <= 0 || bounds.Height <= 0)
            throw new InvalidOperationException("The area to photograph is empty or outside the screen.");

        using var bitmap = new Drawing.Bitmap(bounds.Width, bounds.Height, Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var graphics = Drawing.Graphics.FromImage(bitmap))
            graphics.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, new Drawing.Size(bounds.Width, bounds.Height));
        bitmap.Save(path, Drawing.Imaging.ImageFormat.Png);
    }
}
