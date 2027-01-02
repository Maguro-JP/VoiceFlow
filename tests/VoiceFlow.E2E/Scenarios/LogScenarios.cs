using System.Text;
using VoiceFlow.E2E.Targets;

namespace VoiceFlow.E2E.Scenarios;

/// <summary>What the app's own log files hold after all dictations of this run.</summary>
internal sealed class LogScenarios(Session session, OutputFolder output)
{
    /// <summary>
    /// Neither the recognized text nor a window title nor clipboard content may be in a log file. The driver
    /// knows a part of each, so it can look for them. A match is reported without the line it is in.
    /// </summary>
    public string NothingPrivateIsLogged()
    {
        (string What, string Text)[] privateTexts =
        [
            ("the recognized text", session.Options.Expect),
            ("a window title", TargetHost.TitlePrefix),
            ("clipboard content", ClipboardState.SentinelPrefix)
        ];

        var eventLog = Read(output.EventLogPath);
        if (eventLog.Length == 0)
            throw new ScenarioFailure("The event log of this run is empty or missing, so it proves nothing.");

        var errorLog = File.Exists(OutputFolder.ErrorLogPath) ? Read(OutputFolder.ErrorLogPath) : null;
        foreach (var (name, content) in new[] { ("event log", eventLog), ("error.log", errorLog) })
        foreach (var (what, text) in privateTexts)
        {
            if (content?.Contains(text, StringComparison.Ordinal) == true)
                throw new ScenarioFailure($"The {name} contains {what}.");
        }

        var unreadable = session.Log.Since(0).Count(appEvent => appEvent.Name == AppEvent.Unreadable);
        if (unreadable > 0)
            throw new ScenarioFailure($"{unreadable} lines of the event log do not have the documented form.");

        return $"event log: {session.Log.Since(0).Count} events; error.log: {(errorLog is null ? "not written" : "checked")}";
    }

    private static string Read(string path)
    {
        if (!File.Exists(path))
            return "";
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
