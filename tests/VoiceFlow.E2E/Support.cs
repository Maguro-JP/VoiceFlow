using System.Diagnostics;

namespace VoiceFlow.E2E;

/// <summary>An expectation of a scenario was not met. The message is what the report shows.</summary>
internal sealed class ScenarioFailure(string message) : Exception(message);

/// <summary>A scenario could not be attempted, for example because an application is not installed.</summary>
internal sealed class ScenarioNotAttempted(Outcome outcome, string message) : Exception(message)
{
    public Outcome Outcome { get; } = outcome;
}

/// <summary>Upper bounds for every wait. Nothing in the driver waits without one.</summary>
internal static class Timeouts
{
    public static readonly TimeSpan AppReady = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan DictationStart = TimeSpan.FromSeconds(30);

    // Transcription runs on the CPU and the first one also loads the model.
    public static readonly TimeSpan DictationEnd = TimeSpan.FromSeconds(120);

    // How long an earlier, unfinished dictation gets to end before the next scenario gives up on the app.
    public static readonly TimeSpan Recovery = TimeSpan.FromSeconds(30);

    public static readonly TimeSpan SecondInstance = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan AppExit = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan Activation = TimeSpan.FromMilliseconds(700);
    public static readonly TimeSpan FocusSettle = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan WindowAppears = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan WindowCloses = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan PageUpdate = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan UiThread = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan UiAutomation = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan KeysReleased = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan ClipboardOpen = TimeSpan.FromSeconds(2);
}

/// <summary>Durations the driver lets pass on purpose. They are not waits for the app.</summary>
internal static class Pauses
{
    // Time between the two shortcut presses, so that a dictation has a listening phase.
    public static readonly TimeSpan Listening = TimeSpan.FromMilliseconds(1200);

    // The listening overlay is photographed this long after the recording started.
    public static readonly TimeSpan BeforeListeningScreenshot = TimeSpan.FromSeconds(1);

    // Lets a window finish drawing before it is photographed.
    public static readonly TimeSpan BeforeScreenshot = TimeSpan.FromMilliseconds(700);
}

internal static class Wait
{
    /// <summary>Polls until the condition holds. Returns false when the time is up.</summary>
    public static bool Until(Func<bool> condition, TimeSpan timeout, int pollMilliseconds = 25)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            if (condition())
                return true;
            if (watch.Elapsed >= timeout)
                return false;
            Thread.Sleep(pollMilliseconds);
        }
    }
}

/// <summary>Turns values into text for report lines.</summary>
internal static class Readable
{
    /// <summary>Quotes a value: one line, limited length, control characters made visible.</summary>
    public static string Quote(string? value, int limit = 120)
    {
        if (value is null)
            return "(nothing)";

        var visible = string.Concat(value.Select(character => char.IsControl(character) ? '\u00B7' : character));
        return visible.Length <= limit
            ? $"\"{visible}\" ({value.Length} characters)"
            : $"\"{visible[..limit]}\u2026\" ({value.Length} characters)";
    }

    public static string Hex(IntPtr handle) => $"0x{handle.ToInt64():X}";
}
