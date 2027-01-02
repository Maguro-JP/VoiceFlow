using System.Diagnostics;
using VoiceFlow.E2E.Scenarios;
using VoiceFlow.E2E.Targets;

namespace VoiceFlow.E2E;

/// <summary>
/// One complete run: start the app, go through the scenarios in order, stop everything that was started
/// and write the report. A failed scenario never prevents the ones after it from running.
/// </summary>
internal sealed class E2ERun(Options options)
{
    // Scenarios that dictate are not started once this much time has passed. A dictation can take
    // minutes when the app hangs, and the scenarios after it would only repeat that.
    private static readonly TimeSpan TimeBudget = TimeSpan.FromMinutes(5);

    // The whole run is ended at this point whatever it is doing, and the report is written.
    // A healthy run takes two to three minutes.
    private static readonly TimeSpan HardLimit = TimeSpan.FromMinutes(8);

    private readonly Report _report = new(options);
    private readonly Screenshots _screenshots = new(options.Out);
    private readonly OutputFolder _output = new(options.Out);
    private readonly ProcessTracker _processes = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly DateTime _startedAtUtc = DateTime.UtcNow;

    // The report is filled by the run and, when the time limit is reached, finished by a timer thread.
    private readonly object _reportGate = new();
    private string? _scenarioInProgress;
    private bool _stoppedByTimeLimit;
    private ExternalAppScenarios? _externalApps;

    public int Execute()
    {
        _output.Prepare(text => Note(text));
        Console.CancelKeyPress += (_, _) => _processes.StopAll();

        using var deadline = new RunDeadline(HardLimit, StopAtTimeLimit);
        Session? session = null;
        try
        {
            session = Record("startup", required: true, Start);
            foreach (var scenario in Scenarios())
                RunScenario(scenario, session);
        }
        catch (Exception ex)
        {
            // Scenario failures are handled where they occur; this is a defect of the driver itself.
            Note($"The driver stopped early: {ex.GetType().Name}: {ex.Message}", stoppedEarly: true);
        }
        finally
        {
            // Cleaning up is still covered by the time limit, in case a window or process does not let go.
            StopEverything(session);
            if (deadline.TryFinish())
            {
                WriteOutputs();
            }
            else
            {
                // The time limit was reached: the timer thread writes the report and ends the process.
                Thread.Sleep(Timeout.Infinite);
            }
        }

        return _report.Passed ? 0 : 1;
    }

    // Runs on a timer thread while the run is stuck somewhere. It completes the report with what is known,
    // stops the started processes and ends the driver.
    private void StopAtTimeLimit()
    {
        lock (_reportGate)
        {
            _stoppedByTimeLimit = true;
            _report.StoppedEarly = true;
            _report.Notes.Add(
                $"The check was stopped after {HardLimit.TotalMinutes:0} minutes" +
                (_scenarioInProgress is null ? "." : $", during '{_scenarioInProgress}'."));

            var recorded = _report.Scenarios.Select(result => result.Id).ToHashSet();
            var all = new[] { new Scenario("startup", true, _ => "") }.Concat(Scenarios());
            foreach (var scenario in all.Where(scenario => !recorded.Contains(scenario.Id)))
            {
                var inProgress = scenario.Id == _scenarioInProgress;
                _report.Scenarios.Add(new ScenarioResult(
                    scenario.Id,
                    scenario.Required,
                    inProgress ? Outcome.Fail : Outcome.NotRun,
                    inProgress
                        ? "Still running when the time limit for the whole check was reached."
                        : "Not run: the time limit for the whole check was reached.",
                    0));
            }
        }

        _screenshots.CaptureScreen("stopped-at-time-limit.png");
        _processes.StopAll();
        WriteOutputs();
        Environment.Exit(1);
    }

    private void Note(string text, bool stoppedEarly = false)
    {
        lock (_reportGate)
        {
            _report.Notes.Add(text);
            if (stoppedEarly)
                _report.StoppedEarly = true;
        }
    }

    private sealed record Scenario(
        string Id, bool Required, Func<Session, string> Run, bool External = false, bool Dictates = true);

    private IEnumerable<Scenario> Scenarios()
    {
        yield return new("native-edit", true, session => new OwnControlScenarios(session).NativeEdit());
        yield return new("native-edit-limit", true, session => new OwnControlScenarios(session).NativeEditWithLengthLimit());
        yield return new("winforms-textbox", true, session => new OwnControlScenarios(session).WinFormsTextBox());
        yield return new("wpf-textbox", true, session => new OwnControlScenarios(session).WpfTextBox());
        yield return new("wpf-textbox-image-clipboard", true,
            session => new OwnControlScenarios(session).WpfTextBoxWithPictureOnClipboard());
        yield return new("wpf-password", true, session => new OwnControlScenarios(session).WpfPassword());
        yield return new("winforms-password", true, session => new OwnControlScenarios(session).WinFormsPassword());
        yield return new("wpf-readonly", true, session => new OwnControlScenarios(session).WpfReadOnly());
        yield return new("focus-moved", true, session => new OwnControlScenarios(session).FocusMoved());

        // Other applications come before the two scenarios that end with the app in the foreground or gone.
        var externalRequired = options.External == ExternalMode.Required;
        yield return new("notepad", externalRequired, session => ExternalApps(session).Notepad(), External: true);
        yield return new("edge-textarea", externalRequired, session => ExternalApps(session).EdgeTextarea(), External: true);
        yield return new("edge-password", externalRequired, session => ExternalApps(session).EdgePassword(), External: true);

        yield return new("second-instance", true,
            session => new LifecycleScenarios(session).SecondInstance(), Dictates: false);
        yield return new("exit", true, session => new LifecycleScenarios(session).Exit(), Dictates: false);
        yield return new("log-privacy", true,
            session => new LogScenarios(session, _output).NothingPrivateIsLogged(), Dictates: false);
    }

    private ExternalAppScenarios ExternalApps(Session session) => _externalApps ??= new ExternalAppScenarios(session);

    /// <summary>Starts the app and everything the scenarios need. Its result is the "startup" row of the report.</summary>
    private (Session Value, string Details) Start()
    {
        NativeMethods.VerifyLayouts();

        var log = new EventLogReader(_output.EventLogPath);
        var watch = Stopwatch.StartNew();
        var app = AppUnderTest.Start(options, _output.EventLogPath, _processes);
        log.AbortReason = app.ExitNotice;

        var ready = log.WaitForAll(0, ["app-ready"], Timeouts.AppReady, "the app to become ready (app-ready)")
            .First(appEvent => appEvent.Name == "app-ready");
        var details = $"{ready}; ready after {watch.Elapsed.TotalSeconds:0.0} s";
        Note($"App reported: {ready}");

        if (ready["hotkey"] is not { Length: > 0 } hotKeyName || hotKeyName == "none")
            throw new ScenarioFailure(
                $"The app could not register a global shortcut, so nothing can be dictated. It reported '{ready}'.");
        if (ready["engine"] != "Whisper" || ready["model"] != "found")
            throw new ScenarioFailure(
                $"The app did not select Whisper with the given model. It reported '{ready}'.");

        HotKey hotKey;
        try
        {
            hotKey = HotKey.Parse(hotKeyName);
        }
        catch (FormatException ex)
        {
            throw new ScenarioFailure($"The shortcut the app reported cannot be pressed by the driver: {ex.Message}");
        }

        // Taken before the driver shows windows of its own, which would overlap the app's windows.
        AppWindowPictures.Capture(app, _screenshots, text => Note(text));

        var session = new Session
        {
            Options = options,
            App = app,
            Log = log,
            HotKey = hotKey,
            Dictation = new Dictation(log, hotKey.DisplayName, () => KeyboardInput.Press(hotKey)),
            Targets = TargetHost.Start(),
            Screenshots = _screenshots,
            Processes = _processes
        };
        return (session, details);
    }

    private void RunScenario(Scenario scenario, Session? session)
    {
        if (scenario.External && options.External == ExternalMode.Skip)
        {
            Add(scenario.Id, scenario.Required, Outcome.Skipped, "Left out because of --external skip.", 0);
            return;
        }

        if (session is null)
        {
            Add(scenario.Id, scenario.Required, Outcome.NotRun, "Not run because the startup failed.", 0);
            return;
        }

        if (scenario.Dictates && _clock.Elapsed > TimeBudget)
        {
            Add(scenario.Id, scenario.Required, Outcome.NotRun,
                $"Not run: the time budget of {TimeBudget.TotalMinutes:0} minutes for the whole check was used up.", 0);
            return;
        }

        Record(scenario.Id, scenario.Required, () =>
        {
            if (scenario.Dictates)
                session.Dictation.FinishEarlierDictation();
            return (true, scenario.Run(session));
        });
    }

    /// <summary>
    /// Runs one step, turns its outcome into a row of the report and returns the step's value,
    /// or the default value when the step did not pass.
    /// </summary>
    private T? Record<T>(string id, bool required, Func<(T Value, string Details)> step)
    {
        Console.WriteLine($"[{_clock.Elapsed:mm\\:ss}] {id} ...");
        lock (_reportGate)
            _scenarioInProgress = id;
        var watch = Stopwatch.StartNew();
        try
        {
            var (value, details) = step();
            Add(id, required, Outcome.Pass, details, watch.Elapsed.TotalSeconds);
            return value;
        }
        catch (ScenarioNotAttempted notAttempted)
        {
            Add(id, required, notAttempted.Outcome, notAttempted.Message, watch.Elapsed.TotalSeconds);
        }
        catch (ScenarioFailure failure)
        {
            Fail(id, required, failure.Message, watch.Elapsed.TotalSeconds);
        }
        catch (Exception ex)
        {
            // For example a Win32 call that failed or the driver's window thread not answering in time.
            Fail(id, required, $"{ex.GetType().Name}: {ex.Message}", watch.Elapsed.TotalSeconds);
        }

        return default;
    }

    private void Fail(string id, bool required, string details, double seconds)
    {
        Add(id, required, Outcome.Fail, details, seconds);
        _screenshots.CaptureScreen($"failed-{id}.png");
    }

    private void Add(string id, bool required, Outcome outcome, string details, double seconds)
    {
        lock (_reportGate)
        {
            // After the time limit the report is complete; a scenario that ends later changes nothing.
            if (_stoppedByTimeLimit)
                return;

            _report.Scenarios.Add(new ScenarioResult(id, required, outcome, details, seconds));
            if (_scenarioInProgress == id)
                _scenarioInProgress = null;
        }

        Console.WriteLine($"[{_clock.Elapsed:mm\\:ss}] {id}: {Report.Name(outcome)} - {details}");
    }

    // Runs after every outcome. Only processes this run started are ended.
    private void StopEverything(Session? session)
    {
        try
        {
            _externalApps?.Dispose();
            session?.Targets.Dispose();
        }
        catch (Exception ex)
        {
            Note($"Cleaning up did not finish: {ex.GetType().Name}: {ex.Message}");
        }

        _processes.StopAll();
    }

    private void WriteOutputs()
    {
        _output.CopyErrorLogTail(_startedAtUtc, text => Note(text));

        string markdown;
        string json;
        lock (_reportGate)
        {
            _report.Screenshots.AddRange(_screenshots.Snapshot());
            markdown = _report.ToMarkdown();
            json = _report.ToJson();
        }

        _output.WriteResults(markdown, json);
        Console.WriteLine();
        Console.WriteLine(markdown);
    }
}
