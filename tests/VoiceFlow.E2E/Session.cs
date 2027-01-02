using VoiceFlow.E2E.Targets;

namespace VoiceFlow.E2E;

/// <summary>Everything a scenario works with once the app is running and ready.</summary>
internal sealed class Session
{
    private bool _listeningOverlayCaptured;

    public required Options Options { get; init; }

    public required AppUnderTest App { get; init; }

    public required EventLogReader Log { get; init; }

    public required HotKey HotKey { get; init; }

    public required Dictation Dictation { get; init; }

    public required TargetHost Targets { get; init; }

    public required Screenshots Screenshots { get; init; }

    public required ProcessTracker Processes { get; init; }

    /// <summary>
    /// Photographs the recording overlay about one second into a dictation. Passed to every dictation;
    /// only the first one that reaches the listening phase takes the picture.
    /// </summary>
    public void CaptureListeningOverlayOnce()
    {
        if (_listeningOverlayCaptured)
            return;

        _listeningOverlayCaptured = true;
        Thread.Sleep(Pauses.BeforeListeningScreenshot);
        Screenshots.CaptureWindow(
            "overlay-listening.png", App.FindOverlay, TimeSpan.FromSeconds(2), settle: TimeSpan.Zero, raise: false);

        // The overlay is the only thing a user sees of a dictation, so a collapsed one is a failure.
        var frame = WindowFinder.FrameOf(App.FindOverlay());
        if (frame.Width < 300 || frame.Height < 100)
            throw new ScenarioFailure($"The recording overlay is only {frame.Width} x {frame.Height} pixels large.");
    }
}
