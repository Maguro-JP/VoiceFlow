using System.Diagnostics;

namespace VoiceFlow.E2E.Scenarios;

/// <summary>Starting the app a second time, and asking the running app to exit.</summary>
internal sealed class LifecycleScenarios(Session session)
{
    /// <summary>
    /// Opening the program again must not create a second VoiceFlow: the new process passes its request to
    /// the running one and ends.
    /// </summary>
    public string SecondInstance()
    {
        var mark = session.Log.Mark();
        var watch = Stopwatch.StartNew();
        var second = session.App.StartAgain();

        if (!second.WaitForExit(Timeouts.SecondInstance))
            throw new ScenarioFailure(
                $"The second VoiceFlow process was still running after {Timeouts.SecondInstance.TotalSeconds:0} s.");
        if (second.ExitCode != 0)
            throw new ScenarioFailure($"The second VoiceFlow process ended with exit code {second.ExitCode} instead of 0.");
        var seconds = watch.Elapsed.TotalSeconds;

        session.Log.WaitForAll(
            mark, ["second-instance"], Timeouts.SecondInstance, "the running app to log 'second-instance'");

        var name = AppUnderTest.ProcessNameOf(session.Options);
        var running = Process.GetProcessesByName(name).Select(process => process.Id).ToArray();
        if (running.Length != 1 || running[0] != session.App.Process.Id)
            throw new ScenarioFailure(
                $"Expected exactly one {name} process (process {session.App.Process.Id}), " +
                $"but found: {(running.Length == 0 ? "none" : string.Join(", ", running))}.");

        return $"the second process ended with exit code 0 after {seconds:0.0} s; one {name} process remains";
    }

    /// <summary>"VoiceFlow.exe --exit" must end the running app cleanly, and end cleanly itself.</summary>
    public string Exit()
    {
        if (session.App.ExitNotice() is { } ended)
            throw new ScenarioFailure($"{ended} It should have been running until this scenario asks it to end.");

        var mark = session.Log.Mark();
        var watch = Stopwatch.StartNew();
        var request = session.App.StartAgain("--exit");

        if (!request.WaitForExit(Timeouts.AppExit))
            throw new ScenarioFailure(
                $"The '--exit' process was still running after {Timeouts.AppExit.TotalSeconds:0} s.");
        if (request.ExitCode != 0)
            throw new ScenarioFailure($"The '--exit' process ended with exit code {request.ExitCode} instead of 0.");

        var remaining = Timeouts.AppExit - watch.Elapsed;
        if (remaining <= TimeSpan.Zero || !session.App.Process.WaitForExit(remaining))
            throw new ScenarioFailure(
                $"VoiceFlow was still running {Timeouts.AppExit.TotalSeconds:0} s after '--exit' was started.");
        if (session.App.Process.ExitCode != 0)
            throw new ScenarioFailure(
                $"VoiceFlow ended with exit code {session.App.Process.ExitCode} instead of 0 after '--exit'.");

        if (session.Log.Since(mark).All(appEvent => appEvent.Name != "exit-requested"))
            throw new ScenarioFailure("VoiceFlow ended, but it did not log 'exit-requested', so something else ended it.");
        return $"both processes ended with exit code 0 after {watch.Elapsed.TotalSeconds:0.0} s";
    }
}
