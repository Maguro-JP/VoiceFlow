using System.ComponentModel;
using System.Diagnostics;
using static VoiceFlow.E2E.NativeMethods;

namespace VoiceFlow.E2E;

/// <summary>
/// Remembers every process this run started, so that exactly those are stopped at the end,
/// whatever happened in between.
/// </summary>
internal sealed class ProcessTracker
{
    private readonly List<Process> _processes = [];

    public Process Start(ProcessStartInfo startInfo)
    {
        var process = Process.Start(startInfo)
            ?? throw new ScenarioFailure($"'{startInfo.FileName}' could not be started.");
        Track(process);
        return process;
    }

    /// <summary>Adds a process that a started program launched in its place, such as a packaged application.</summary>
    public void Track(Process process)
    {
        lock (_processes)
            _processes.Add(process);
    }

    public void StopAll()
    {
        Process[] processes;
        lock (_processes)
            processes = [.. _processes];

        foreach (var process in processes)
            Stop(process);
    }

    /// <summary>Ends the process and the processes it started. A process that is already gone is not an error.</summary>
    public static void Stop(Process process)
    {
        try
        {
            if (process.HasExited)
                return;

            process.Kill(entireProcessTree: true);
            process.WaitForExit(5000);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException or AggregateException)
        {
            // It ended by itself in the meantime, or Windows does not let this process end it.
        }
    }
}

/// <summary>The VoiceFlow process under test and the windows it shows.</summary>
internal sealed class AppUnderTest
{
    private const string EventLogVariable = "VOICEFLOW_DEV_EVENT_LOG";
    private readonly Options _options;
    private readonly ProcessTracker _processes;

    private AppUnderTest(Options options, ProcessTracker processes, Process process)
    {
        _options = options;
        _processes = processes;
        Process = process;
    }

    public Process Process { get; }

    public static string ProcessNameOf(Options options) => Path.GetFileNameWithoutExtension(options.App);

    /// <summary>
    /// Starts the app with the local Whisper engine, the given model, speech from the WAV file instead of
    /// a microphone, and the diagnostic event log switched on.
    /// </summary>
    public static AppUnderTest Start(Options options, string eventLogPath, ProcessTracker processes)
    {
        // A running instance would take over: the new process would hand its request to it and exit.
        var running = Process.GetProcessesByName(ProcessNameOf(options));
        if (running.Length > 0)
            throw new ScenarioFailure(
                $"{ProcessNameOf(options)} is already running (process {string.Join(", ", running.Select(process => process.Id))}). " +
                "End it from its notification-area menu and run the check again.");

        var startInfo = CreateStartInfo(options);
        startInfo.Environment["VOICEFLOW_ENGINE"] = "whisper";
        startInfo.Environment["VOICEFLOW_WHISPER_MODEL_PATH"] = options.Model;
        startInfo.Environment["VOICEFLOW_DEV_AUDIO_FILE"] = options.Wav;
        startInfo.Environment[EventLogVariable] = eventLogPath;
        return new AppUnderTest(options, processes, processes.Start(startInfo));
    }

    /// <summary>
    /// Starts the same program again, as a user would by opening it a second time. The new process gets no
    /// event log, so every event in the log comes from the first instance.
    /// </summary>
    public Process StartAgain(params string[] arguments)
    {
        var startInfo = CreateStartInfo(_options);
        startInfo.Environment.Remove(EventLogVariable);
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);
        return _processes.Start(startInfo);
    }

    /// <summary>A sentence about the app having ended, or null while it is running.</summary>
    public string? ExitNotice()
    {
        if (!Process.HasExited)
            return null;
        return $"VoiceFlow is no longer running (exit code {Process.ExitCode}).";
    }

    public List<IntPtr> VisibleWindows() => WindowFinder.VisibleTopLevelOf(Process.Id);

    /// <summary>
    /// The main window: visible, able to take the focus, and titled "VoiceFlow". When no window carries
    /// that title, the only window that can take the focus is used.
    /// </summary>
    public IntPtr FindMainWindow()
    {
        var candidates = VisibleWindows().Where(window => !IsOverlay(window)).ToList();
        var titled = candidates.FirstOrDefault(window => WindowFinder.TitleOf(window) == "VoiceFlow");
        if (titled != IntPtr.Zero)
            return titled;
        return candidates.Count == 1 ? candidates[0] : IntPtr.Zero;
    }

    /// <summary>
    /// The recording overlay: the app's visible window that never takes the focus.
    /// A titled window is preferred, because pop-ups such as tool tips can share that trait.
    /// </summary>
    public IntPtr FindOverlay()
    {
        var candidates = VisibleWindows().Where(IsOverlay).ToList();
        var titled = candidates.FirstOrDefault(window => WindowFinder.TitleOf(window).Length > 0);
        return titled != IntPtr.Zero ? titled : candidates.FirstOrDefault();
    }

    private static bool IsOverlay(IntPtr window) => WindowFinder.HasExtendedStyle(window, WS_EX_NOACTIVATE);

    private static ProcessStartInfo CreateStartInfo(Options options) => new(options.App)
    {
        UseShellExecute = false,
        WorkingDirectory = Path.GetDirectoryName(options.App)!
    };
}
