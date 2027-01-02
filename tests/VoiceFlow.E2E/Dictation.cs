using System.Diagnostics;

namespace VoiceFlow.E2E;

/// <summary>What the app logged during one dictation, with helpers to state expectations about it.</summary>
internal sealed class DictationResult(IReadOnlyList<AppEvent> events)
{
    public AppEvent? Find(string name) => events.FirstOrDefault(appEvent => appEvent.Name == name);

    public AppEvent Require(string name) =>
        Find(name) ?? throw new ScenarioFailure($"The app did not log '{name}'. It logged: {Describe()}");

    /// <summary>Requires the event and the given value in one of its fields.</summary>
    public void Expect(string eventName, string field, params string[] accepted)
    {
        var appEvent = Require(eventName);
        if (!accepted.Contains(appEvent[field], StringComparer.Ordinal))
            throw new ScenarioFailure(
                $"Expected {eventName} with {field}={string.Join(" or ", accepted)}, but the app logged '{appEvent}'. All events: {Describe()}");
    }

    /// <summary>How many characters the app recognized.</summary>
    public int TranscriptLength =>
        int.TryParse(Require("transcribed")["chars"], out var length)
            ? length
            : throw new ScenarioFailure($"'transcribed' has no usable number of characters. All events: {Describe()}");

    public string Describe() => EventLogReader.Describe(events);

    /// <summary>The decisions the app took, in one line for the report.</summary>
    public string Summary()
    {
        var parts = new List<string>();
        if (Find("target-captured") is { } captured)
        {
            parts.Add($"method={captured["method"]}");
            parts.Add($"reason={captured["reason"]}");
            parts.Add($"class={captured["class"]}");
            parts.Add($"controlType={captured["controlType"]}");
        }

        if (Find("transcribed") is { } transcribed)
            parts.Add($"chars={transcribed["chars"]}");
        if (Find("insert-result") is { } inserted)
            parts.Add($"insert={inserted["status"]}");
        if (Find("copied") is { } copied)
            parts.Add($"copied={copied["mode"]}");
        if (Find("clipboard-restore") is { } restored)
            parts.Add($"restore={restored["outcome"]}");
        return string.Join("; ", parts);
    }
}

/// <summary>
/// Performs one dictation the way a user does: press the shortcut, let the app listen, press the shortcut
/// again, and wait until the app reports that everything for this dictation is finished.
/// </summary>
/// <param name="log">The app's event log.</param>
/// <param name="shortcutName">The shortcut as shown in messages.</param>
/// <param name="pressShortcut">Presses and releases the app's global shortcut once.</param>
internal sealed class Dictation(EventLogReader log, string shortcutName, Action pressShortcut)
{
    // The app logs a stop request within moments of receiving it.
    private static readonly TimeSpan StopRequestShowsWithin = TimeSpan.FromMilliseconds(500);

    // Where in the log a dictation began whose end has not been seen yet. The next dictation tidies up first.
    private int? _unfinishedSince;

    // Whether the second press of that dictation went out. Taken from here and not from the log, because
    // the app needs a moment to log a stop request it has already received.
    private bool _stopRequested;

    /// <param name="whileListening">Runs once the app is recording and has looked at the focused control.</param>
    /// <param name="afterStopRequest">Runs right after the second press of the shortcut.</param>
    public DictationResult Run(Action? whileListening = null, Action? afterStopRequest = null)
    {
        if (_unfinishedSince is not null)
            throw new InvalidOperationException("The earlier dictation has to be finished before the scenario prepares its target.");

        var mark = log.Mark();
        _unfinishedSince = mark;
        _stopRequested = false;
        pressShortcut();
        log.WaitForAll(
            mark,
            ["recording-started", "target-captured"],
            Timeouts.DictationStart,
            $"the dictation to start after {shortcutName} (recording-started and target-captured)",
            failOn: ["error", "cancelled", "idle"]);

        var listening = Stopwatch.StartNew();
        whileListening?.Invoke();
        var remaining = Pauses.Listening - listening.Elapsed;
        if (remaining > TimeSpan.Zero)
            Thread.Sleep(remaining);

        pressShortcut();
        _stopRequested = true;
        afterStopRequest?.Invoke();

        var events = log.WaitForAll(
            mark,
            ["idle"],
            Timeouts.DictationEnd,
            "the dictation to finish (idle)");
        _unfinishedSince = null;

        var result = new DictationResult(events);
        if (result.Find("error") is { } error)
            throw new ScenarioFailure($"The app reported a failure ('{error}'). All events: {result.Describe()}");
        if (result.Find("cancelled") is not null)
            throw new ScenarioFailure($"The dictation was cancelled. All events: {result.Describe()}");
        return result;
    }

    /// <summary>
    /// Brings the app back to idle when an earlier scenario stopped in the middle of a dictation, so that
    /// one failure does not turn into a failure of every scenario after it. Called before a scenario prepares
    /// its target, because finishing may still insert text or change the clipboard.
    /// </summary>
    public void FinishEarlierDictation()
    {
        if (_unfinishedSince is not { } mark)
            return;

        // Whatever the app began for that dictation ends with "idle". Without any event it never began.
        var events = log.Since(mark);
        if (events.Count > 0 && events.All(appEvent => appEvent.Name != "idle"))
        {
            if (!_stopRequested && events.Any(appEvent => appEvent.Name == "recording-started"))
            {
                // The app is recording. Stop it, unless it turns out within a moment that a stop request
                // did reach it after all; a second press would then start a new recording.
                var stopping = Wait.Until(
                    () => log.Since(mark).Any(appEvent => appEvent.Name is "transcribing" or "idle"),
                    StopRequestShowsWithin);
                if (!stopping)
                    pressShortcut();
            }

            log.WaitForAll(
                mark,
                ["idle"],
                Timeouts.Recovery,
                "the app to finish the dictation that an earlier scenario left unfinished");
        }

        _unfinishedSince = null;
    }
}
