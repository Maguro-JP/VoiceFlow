using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace VoiceFlow.E2E;

internal enum Outcome
{
    Pass,
    Fail,

    /// <summary>The application the scenario needs is not on this machine. This is never counted as a pass.</summary>
    NotInstalled,

    /// <summary>Left out on request, or because running it could disturb something the run did not start.</summary>
    Skipped,

    /// <summary>Not started because an earlier step made it impossible.</summary>
    NotRun
}

internal sealed record ScenarioResult(string Id, bool Required, Outcome Outcome, string Details, double Seconds);

/// <summary>Whether one picture was saved, and why not when it was not.</summary>
internal sealed record ScreenshotResult(string File, bool Saved, string Note);

/// <summary>Collects the outcome of the run and writes it as a Markdown table and as JSON.</summary>
internal sealed class Report(Options options)
{
    public List<ScenarioResult> Scenarios { get; } = [];

    public List<ScreenshotResult> Screenshots { get; } = [];

    /// <summary>Facts about the run that are not scenarios: the shortcut in use, the engine, early stops.</summary>
    public List<string> Notes { get; } = [];

    /// <summary>Set when the run ended before every scenario had its turn. Such a run never counts as passed.</summary>
    public bool StoppedEarly { get; set; }

    /// <summary>True when the run was complete and every required scenario, at least one, passed.</summary>
    public bool Passed =>
        !StoppedEarly
        && Scenarios.Any(scenario => scenario.Required)
        && Scenarios.Where(scenario => scenario.Required).All(scenario => scenario.Outcome == Outcome.Pass);

    public static string Name(Outcome outcome) => outcome switch
    {
        Outcome.Pass => "pass",
        Outcome.Fail => "fail",
        Outcome.NotInstalled => "not installed",
        Outcome.Skipped => "skipped",
        _ => "not run"
    };

    public string ToMarkdown()
    {
        var text = new StringBuilder();
        text.AppendLine("# VoiceFlow end-to-end check on Windows");
        text.AppendLine();
        text.AppendLine($"- Result: {(Passed ? "passed" : "failed")}");
        text.AppendLine($"- App: `{options.App}`");
        text.AppendLine($"- Expected phrase: {options.Expect}");
        text.AppendLine($"- Checks against other applications: {options.External.ToString().ToLowerInvariant()}");
        text.AppendLine($"- System: {Environment.OSVersion.VersionString}");
        foreach (var note in Notes)
            text.AppendLine($"- {Cell(note)}");
        text.AppendLine();
        text.AppendLine("| scenario | required | result | details |");
        text.AppendLine("|---|---|---|---|");
        foreach (var scenario in Scenarios)
        {
            text.AppendLine(
                $"| {scenario.Id} | {(scenario.Required ? "yes" : "no")} | {Name(scenario.Outcome)} | {Cell(scenario.Details)} |");
        }

        if (Screenshots.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("| screenshot | result |");
            text.AppendLine("|---|---|");
            foreach (var screenshot in Screenshots)
                text.AppendLine($"| {screenshot.File} | {Cell(screenshot.Note)} |");
        }

        return text.ToString();
    }

    public string ToJson()
    {
        var document = new
        {
            passed = Passed,
            app = options.App,
            expect = options.Expect,
            external = options.External.ToString().ToLowerInvariant(),
            system = Environment.OSVersion.VersionString,
            notes = Notes,
            scenarios = Scenarios.Select(scenario => new
            {
                id = scenario.Id,
                required = scenario.Required,
                result = Name(scenario.Outcome),
                details = scenario.Details,
                seconds = Math.Round(scenario.Seconds, 1)
            }),
            screenshots = Screenshots.Select(screenshot => new
            {
                file = screenshot.File,
                saved = screenshot.Saved,
                note = screenshot.Note
            })
        };

        // Japanese text stays readable instead of being written as escape sequences.
        return JsonSerializer.Serialize(document, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
    }

    // A table cell is a single line, and a vertical bar would end it.
    private static string Cell(string value) =>
        value.Replace("\r", " ").Replace("\n", " ").Replace("|", "\\|");
}
