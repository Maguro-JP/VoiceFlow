using static VoiceFlow.E2E.NativeMethods;

namespace VoiceFlow.E2E;

/// <summary>
/// Pictures of the app's main window and its Settings window for the documentation.
/// They are taken right after the app became ready, before the driver shows windows of its own.
/// </summary>
internal static class AppWindowPictures
{
    public static void Capture(AppUnderTest app, Screenshots screenshots, Action<string> note)
    {
        screenshots.CaptureWindow(
            "main-window.png", app.FindMainWindow, Timeouts.WindowAppears, Pauses.BeforeScreenshot, raise: true);

        // The Settings window is the titled window that appears after the button was pressed.
        // Tool tips are windows of the app as well, but they carry no title.
        var before = app.VisibleWindows().ToHashSet();
        IntPtr FindSettingsWindow() => app.VisibleWindows()
            .FirstOrDefault(window => !before.Contains(window) && WindowFinder.TitleOf(window).Length > 0);

        var pressed = false;
        screenshots.CaptureWindow(
            "settings.png",
            () =>
            {
                if (!pressed)
                {
                    // Set first: a failure to press the button must not be repeated on every poll.
                    pressed = true;
                    var main = app.FindMainWindow();
                    if (main == IntPtr.Zero)
                        throw new InvalidOperationException("The main window was not found, so Settings could not be opened.");
                    Uia.InvokeButton(main, "SettingsButton");
                }

                return FindSettingsWindow();
            },
            Timeouts.WindowCloses,
            Pauses.BeforeScreenshot,
            raise: true);

        // The Settings window is modal. It is closed whether or not the picture worked.
        var settings = FindSettingsWindow();
        if (settings == IntPtr.Zero)
            return;

        PostMessageW(settings, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        if (!Wait.Until(() => !IsWindow(settings) || !IsWindowVisible(settings), Timeouts.WindowCloses, pollMilliseconds: 50))
            note("The Settings window did not close after WM_CLOSE; later scenarios may be affected.");
    }
}
