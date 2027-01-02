using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using static VoiceFlow.E2E.NativeMethods;

namespace VoiceFlow.E2E.Scenarios;

/// <summary>
/// Dictations into applications the driver does not contain: Notepad and a page in Microsoft Edge.
/// The driver starts its own copy of each and ends only that copy. What arrived is read from outside:
/// Notepad's text through UI Automation, the page's field lengths from the browser's window title.
/// </summary>
internal sealed partial class ExternalAppScenarios(Session session) : IDisposable
{
    private EdgePage? _edge;

    /// <summary>Text goes into Notepad's text area.</summary>
    public string Notepad()
    {
        var executable = Path.Combine(Environment.SystemDirectory, "notepad.exe");
        if (!File.Exists(executable))
            throw new ScenarioNotAttempted(Outcome.NotInstalled, "notepad.exe is not in the Windows system folder.");
        if (Process.GetProcessesByName("notepad").Length > 0)
            throw new ScenarioNotAttempted(
                Outcome.Skipped,
                "Notepad is already open. Close it, so that the check can start and end a Notepad of its own.");

        var windowsBefore = WindowFinder.VisibleTopLevel().ToHashSet();
        var started = new List<Process> { session.Processes.Start(new ProcessStartInfo(executable) { UseShellExecute = false }) };
        try
        {
            var window = IntPtr.Zero;
            if (!Wait.Until(
                    () => (window = FindNewWindow("notepad", windowsBefore)) != IntPtr.Zero,
                    Timeouts.WindowAppears,
                    pollMilliseconds: 100))
                throw new ScenarioFailure(
                    $"No Notepad window appeared within {Timeouts.WindowAppears.TotalSeconds:0} s.");

            // Current Windows versions open the packaged Notepad in place of the program in the system
            // folder, so the window can belong to another process than the one that was started.
            var processId = WindowFinder.ProcessIdOf(window);
            if (processId != started[0].Id)
            {
                var owner = Process.GetProcessById(processId);
                session.Processes.Track(owner);
                started.Add(owner);
            }

            var clipboard = PlaceSentinelOnClipboard();
            GiveKeyboardToNotepad(window, processId);
            var result = session.Dictation.Run(session.CaptureListeningOverlayOnce);

            var text = Uia.ReadEditorText(window, processId);
            if (text is null || !text.Contains(session.Options.Expect, StringComparison.Ordinal))
                throw new ScenarioFailure(
                    $"Notepad's text area holds {Readable.Quote(text)}, which does not contain " +
                    $"'{session.Options.Expect}'. {result.Summary()}");

            Expectations.ClipboardIsBack(clipboard, result);
            return result.Summary();
        }
        finally
        {
            // Nothing was saved; ending the process discards the text.
            foreach (var process in started)
                ProcessTracker.Stop(process);
        }
    }

    /// <summary>Text goes into a textarea of a web page.</summary>
    public string EdgeTextarea()
    {
        var page = OpenPage();
        var clipboard = PlaceSentinelOnClipboard();
        GiveKeyboardToTextarea(page);

        var result = session.Dictation.Run(session.CaptureListeningOverlayOnce);

        result.Expect("target-captured", "method", "CtrlV");
        var state = WaitForPage(page, current => current.TextareaLength > 0) ?? ReadPage(page);
        if (state is null || state.TextareaLength == 0)
            throw new ScenarioFailure(
                $"Nothing arrived in the textarea (window title: '{WindowFinder.TitleOf(page.Window)}'). {result.Summary()}");
        if (state.PasswordLength != 0)
            throw new ScenarioFailure(
                $"{state.PasswordLength} characters arrived in the password field of the page. {result.Summary()}");

        if (state.TextareaLength != result.TranscriptLength)
            throw new ScenarioFailure(
                $"The textarea holds {state.TextareaLength} characters instead of the {result.TranscriptLength} recognized. {result.Summary()}");

        Expectations.ClipboardIsBack(clipboard, result);
        return $"{result.Summary()}; textarea holds {state.TextareaLength} characters; password field is empty";
    }

    /// <summary>A password field of a web page is refused: nothing arrives in it and the transcript is copied instead.</summary>
    public string EdgePassword()
    {
        try
        {
            var page = OpenPage();
            PlaceSentinelOnClipboard();
            GiveKeyboardToTextarea(page);

            // The password field follows the textarea in the page, so one Tab moves the focus to it.
            KeyboardInput.Tap(VK_TAB);
            var before = WaitForPage(page, current => current.Focus == 'p');
            if (before is null)
                throw new ScenarioFailure(
                    "The Tab key did not move the focus to the password field " +
                    $"(window title: '{WindowFinder.TitleOf(page.Window)}'). {Foreground.Describe()}");

            var result = session.Dictation.Run(session.CaptureListeningOverlayOnce);

            result.Expect("target-captured", "method", "None");
            result.Expect("target-captured", "reason", "Protected");
            if (result.Find("insert-result") is { } inserted)
                throw new ScenarioFailure(
                    $"The app went on to insert ('{inserted}') although a password field has to be refused.");

            // The page reports its state ten times a second; give a late change the chance to show.
            Thread.Sleep(500);
            var after = ReadPage(page)
                ?? throw new ScenarioFailure(
                    $"The page state could not be read from the window title '{WindowFinder.TitleOf(page.Window)}'.");
            if (after.PasswordLength != 0)
                throw new ScenarioFailure(
                    $"{after.PasswordLength} characters arrived in the password field. {result.Summary()}");
            if (after.TextareaLength != before.TextareaLength)
                throw new ScenarioFailure(
                    $"The textarea changed from {before.TextareaLength} to {after.TextareaLength} characters " +
                    $"while the password field had the focus. {result.Summary()}");

            Expectations.CopiedToClipboard(result, session.Options.Expect);
            return $"{result.Summary()}; password field is empty";
        }
        finally
        {
            ClosePage();
        }
    }

    public void Dispose() => ClosePage();

    private ClipboardState PlaceSentinelOnClipboard() =>
        session.Targets.Invoke(() => ClipboardState.WithSentinel(session.Targets.ClipboardOwner));

    // ---- Notepad ----

    private static IntPtr FindNewWindow(string processName, HashSet<IntPtr> windowsBefore) =>
        WindowFinder.VisibleTopLevel(window =>
                !windowsBefore.Contains(window)
                && WindowFinder.ProcessNameOf(window).Equals(processName, StringComparison.OrdinalIgnoreCase)
                && WindowFinder.FrameOf(window) is { Width: > 100, Height: > 100 })
            .FirstOrDefault();

    private void GiveKeyboardToNotepad(IntPtr window, int processId)
    {
        bool EditorOwnsKeyboard() =>
            Foreground.IsForeground(window)
            && Uia.TryGetFocus() is { } focus
            && focus.ProcessId == processId
            && focus.IsTextEditor;

        for (var attempt = 0; attempt < 3; attempt++)
        {
            Foreground.TryActivate(session.Targets, window, () => Foreground.CenterPoint(window));
            if (Wait.Until(EditorOwnsKeyboard, Timeouts.FocusSettle, pollMilliseconds: 200))
                return;

            // The text area fills the window, so a click in the middle puts the caret into it.
            session.Targets.Invoke(() => Foreground.ClickInside(window, Foreground.CenterPoint(window)));
            if (Wait.Until(EditorOwnsKeyboard, Timeouts.FocusSettle, pollMilliseconds: 200))
                return;
        }

        var focusNow = Uia.TryGetFocus();
        throw new ScenarioFailure(
            "Notepad's text area could not get the keyboard focus. Focused element: " +
            $"{(focusNow is null ? "unknown" : $"{focusNow.ControlType} in process {focusNow.ProcessId}")}. {Foreground.Describe()}");
    }

    // ---- Microsoft Edge ----

    /// <summary>The browser started for this run, its temporary folder and the window that shows the page.</summary>
    private sealed record EdgePage(Process Browser, string Folder, IntPtr Window);

    /// <summary>What the page reports about itself through the window title.</summary>
    private sealed record PageState(int TextareaLength, int PasswordLength, char Focus);

    [GeneratedRegex(@"vf t=(\d+) p=(\d+) f=([tp-])")]
    private static partial Regex PageTitle();

    // The page never exposes what was typed, only how many characters each field holds and which field has
    // the focus ("t" textarea, "p" password field, "-" neither). The textarea covers the upper part of the
    // page, so the middle of the browser window lies inside it.
    private const string PageHtml =
        """
        <!doctype html>
        <html lang="ja">
        <head>
        <meta charset="utf-8">
        <title>vf t=0 p=0 f=-</title>
        <style>
          html, body { height: 100%; margin: 0; font-family: sans-serif; }
          textarea { display: block; box-sizing: border-box; width: 100%; height: 70vh; font-size: 16px; }
          input { display: block; box-sizing: border-box; width: 100%; margin-top: 8px; font-size: 16px; }
        </style>
        </head>
        <body>
        <textarea id="t" autofocus></textarea>
        <input id="p" type="password" autocomplete="off">
        <script>
          const textarea = document.getElementById('t');
          const password = document.getElementById('p');
          function report() {
            const active = document.activeElement;
            const focus = !document.hasFocus() ? '-' : active === textarea ? 't' : active === password ? 'p' : '-';
            const title = 'vf t=' + textarea.value.length + ' p=' + password.value.length + ' f=' + focus;
            if (document.title !== title) document.title = title;
          }
          for (const name of ['input', 'change', 'focusin', 'focusout']) document.addEventListener(name, report, true);
          window.addEventListener('focus', report);
          window.addEventListener('blur', report);
          setInterval(report, 100);
          report();
        </script>
        </body>
        </html>
        """;

    private static string? FindEdge()
    {
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
        };
        return roots.Where(root => root.Length > 0)
            .Select(root => Path.Combine(root, "Microsoft", "Edge", "Application", "msedge.exe"))
            .FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// Opens the page in a browser of its own: a new, empty profile folder keeps it apart from the user's
    /// Edge, and that folder is removed again when the page is closed.
    /// </summary>
    private EdgePage OpenPage()
    {
        if (_edge is { } open && !open.Browser.HasExited && open.Window != IntPtr.Zero && IsWindow(open.Window))
            return open;

        ClosePage();
        var executable = FindEdge()
            ?? throw new ScenarioNotAttempted(Outcome.NotInstalled, "Microsoft Edge (msedge.exe) was not found.");

        var folder = Path.Combine(Path.GetTempPath(), $"voiceflow-e2e-edge-{Guid.NewGuid():N}");
        var profile = Path.Combine(folder, "profile");
        Directory.CreateDirectory(profile);
        var pagePath = Path.Combine(folder, "dictation-targets.html");
        File.WriteAllText(pagePath, PageHtml, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var startInfo = new ProcessStartInfo(executable) { UseShellExecute = false };
        foreach (var argument in new[]
                 {
                     $"--user-data-dir={profile}",
                     "--no-first-run",
                     "--no-default-browser-check",
                     "--window-position=60,60",
                     "--window-size=900,640",
                     new Uri(pagePath).AbsoluteUri
                 })
            startInfo.ArgumentList.Add(argument);

        // Remembered before the window is known, so that the browser is ended even when the page never shows.
        _edge = new EdgePage(session.Processes.Start(startInfo), folder, IntPtr.Zero);

        var window = IntPtr.Zero;
        if (!Wait.Until(() => (window = FindPageWindow()) != IntPtr.Zero, Timeouts.WindowAppears, pollMilliseconds: 200))
        {
            var titles = WindowFinder.VisibleTopLevel(IsEdgeWindow).Select(WindowFinder.TitleOf).ToList();
            throw new ScenarioFailure(
                $"The test page did not show in Microsoft Edge within {Timeouts.WindowAppears.TotalSeconds:0} s. " +
                $"Edge windows: {(titles.Count == 0 ? "none" : string.Join(" / ", titles))}");
        }

        // Edge can hand the page over to another process of its own and end the one that was started.
        var owner = _edge.Browser;
        var ownerId = WindowFinder.ProcessIdOf(window);
        if (ownerId != owner.Id)
        {
            owner = Process.GetProcessById(ownerId);
            session.Processes.Track(owner);
        }

        _edge = _edge with { Browser = owner, Window = window };
        return _edge;
    }

    private void ClosePage()
    {
        if (_edge is not { } edge)
            return;

        _edge = null;
        ProcessTracker.Stop(edge.Browser);

        // The browser's helper processes let go of the profile files a moment after they end.
        Wait.Until(() => TryDelete(edge.Folder), TimeSpan.FromSeconds(10), pollMilliseconds: 500);
    }

    private static bool TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, recursive: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsEdgeWindow(IntPtr window) =>
        WindowFinder.ProcessNameOf(window).Equals("msedge", StringComparison.OrdinalIgnoreCase);

    private static IntPtr FindPageWindow() =>
        WindowFinder.VisibleTopLevel(window => PageTitle().IsMatch(WindowFinder.TitleOf(window)) && IsEdgeWindow(window))
            .FirstOrDefault();

    private static PageState? ReadPage(EdgePage page)
    {
        var match = PageTitle().Match(WindowFinder.TitleOf(page.Window));
        return match.Success
            ? new PageState(int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value), match.Groups[3].Value[0])
            : null;
    }

    private static PageState? WaitForPage(EdgePage page, Func<PageState, bool> condition)
    {
        PageState? state = null;
        return Wait.Until(
            () => (state = ReadPage(page)) is not null && condition(state),
            Timeouts.PageUpdate,
            pollMilliseconds: 100)
            ? state
            : null;
    }

    private void GiveKeyboardToTextarea(EdgePage page)
    {
        bool TextareaOwnsKeyboard() =>
            Foreground.IsForeground(page.Window) && ReadPage(page) is { Focus: 't' };

        for (var attempt = 0; attempt < 3; attempt++)
        {
            Foreground.TryActivate(session.Targets, page.Window, () => Foreground.CenterPoint(page.Window));
            if (Wait.Until(TextareaOwnsKeyboard, Timeouts.FocusSettle, pollMilliseconds: 100))
                return;

            session.Targets.Invoke(() => Foreground.ClickInside(page.Window, Foreground.CenterPoint(page.Window)));
            if (Wait.Until(TextareaOwnsKeyboard, Timeouts.FocusSettle, pollMilliseconds: 100))
                return;
        }

        throw new ScenarioFailure(
            "The textarea of the test page could not get the keyboard focus " +
            $"(window title: '{WindowFinder.TitleOf(page.Window)}'). {Foreground.Describe()}");
    }
}
