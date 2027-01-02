namespace VoiceFlow.E2E.Scenarios;

/// <summary>Expectations shared by scenarios for the driver's own controls and for other applications.</summary>
internal static class Expectations
{
    /// <summary>After an insertion the clipboard has to hold what the driver placed on it before.</summary>
    public static void ClipboardIsBack(ClipboardState before, DictationResult result)
    {
        var text = ClipboardProbe.ReadText();
        if (text != before.Sentinel)
            throw new ScenarioFailure(
                $"The clipboard holds {Readable.Quote(text)} instead of the text that was there before the dictation. " +
                result.Summary());
    }

    /// <summary>
    /// When the app does not insert, it has to put the transcript on the clipboard by itself and say so.
    /// The clipboard is read as well, so the check does not rest on the app's word alone.
    /// </summary>
    public static void CopiedToClipboard(DictationResult result, string expectedPhrase)
    {
        result.Expect("copied", "mode", "auto");
        var text = ClipboardProbe.ReadText();
        if (text is null || !text.Contains(expectedPhrase, StringComparison.Ordinal))
            throw new ScenarioFailure(
                $"The app logged 'copied', but the clipboard holds {Readable.Quote(text)}, " +
                $"which does not contain '{expectedPhrase}'.");
    }
}
