using VoiceFlow.E2E.Targets;

namespace VoiceFlow.E2E.Scenarios;

/// <summary>
/// Dictations into the driver's own controls. Because the controls belong to the driver, each scenario can
/// check afterwards what really arrived in the control and what happened to the clipboard.
/// Each method returns the line shown in the report and throws <see cref="ScenarioFailure"/> otherwise.
/// </summary>
internal sealed class OwnControlScenarios(Session session)
{
    // The control starts with these two characters and the caret between them, so the transcript has to
    // arrive exactly at the caret and leave the existing text alone.
    private const string TextBeforeCaret = "A";
    private const string TextAfterCaret = "B";

    public string NativeEdit() => InsertedWithoutClipboard(session.Targets.Native.Edit);

    /// <summary>
    /// A field that takes fewer characters than were recognized would cut the text off without a word, so the
    /// app has to leave it alone and copy.
    /// </summary>
    public string NativeEditWithLengthLimit()
    {
        const int unlimited = 0;
        var edit = session.Targets.Native.Edit;
        void Limit(int characters) => session.Targets.Invoke(
            () => NativeMethods.SendMessage(edit.FocusWindow, NativeMethods.EM_SETLIMITTEXT, characters, IntPtr.Zero));

        Limit(10);
        try
        {
            Arrange(edit, TextBeforeCaret + TextAfterCaret, TextBeforeCaret.Length);
            var result = session.Dictation.Run(session.CaptureListeningOverlayOnce);
            result.Expect("insert-result", "status", "TooLong");
            var text = session.Targets.Invoke(edit.ReadText);
            if (text != TextBeforeCaret + TextAfterCaret)
                throw new ScenarioFailure($"The {edit.Name} holds {Readable.Quote(text)} although the text does not fit.");
            Expectations.CopiedToClipboard(result, session.Options.Expect);
            return result.Summary();
        }
        finally
        {
            Limit(unlimited);
        }
    }

    public string WinFormsTextBox() => InsertedWithoutClipboard(session.Targets.WinForms.TextBox);

    public string WpfTextBox() => Pasted(pictureOnClipboard: false);

    public string WpfTextBoxWithPictureOnClipboard() => Pasted(pictureOnClipboard: true);

    public string WpfPassword() =>
        CopiedInstead(session.Targets.Wpf.Password, "", expectedReason: "Protected");

    public string WinFormsPassword() =>
        CopiedInstead(session.Targets.WinForms.PasswordBox, "", expectedReason: "Protected");

    public string WpfReadOnly() =>
        CopiedInstead(
            session.Targets.Wpf.ReadOnly,
            "This text cannot be edited.",
            expectedReason: "ReadOnly",
            whenFinished: () => session.Screenshots.CaptureWindow(
                "overlay-result.png",
                session.App.FindOverlay,
                TimeSpan.FromSeconds(2),
                settle: TimeSpan.FromMilliseconds(300),
                raise: false));

    /// <summary>The focus moves to another box while the app transcribes: nothing may be inserted anywhere.</summary>
    public string FocusMoved()
    {
        var first = session.Targets.Wpf.Editable;
        var second = session.Targets.Wpf.Second;
        const string secondText = "second box";
        const string firstText = TextBeforeCaret + TextAfterCaret;

        session.Targets.Invoke(() => second.SetText(secondText));
        Arrange(first, firstText, TextBeforeCaret.Length);

        var result = session.Dictation.Run(
            session.CaptureListeningOverlayOnce,
            afterStopRequest: () =>
            {
                session.Targets.Invoke(second.Focus);
                if (!Wait.Until(() => session.Targets.OwnsKeyboard(second), Timeouts.FocusSettle))
                    throw new ScenarioFailure(
                        $"The keyboard focus could not be moved to the {second.Name}. {Foreground.Describe()}");
            });

        // Without an accepted first box the scenario would prove nothing about the focus.
        result.Expect("target-captured", "method", "CtrlV");

        var firstNow = session.Targets.Invoke(first.ReadText);
        var secondNow = session.Targets.Invoke(second.ReadText);
        if (firstNow != firstText || secondNow != secondText)
            throw new ScenarioFailure(
                "Text arrived in a box although the focus had moved away: the first box holds " +
                $"{Readable.Quote(firstNow)}, the second {Readable.Quote(secondNow)}. {result.Summary()}");

        if (result.Find("insert-result") is { } inserted && inserted["status"] != "TargetChanged")
            throw new ScenarioFailure(
                $"Expected no insertion, or insert-result with status=TargetChanged, but the app logged '{inserted}'.");

        Expectations.CopiedToClipboard(result, session.Options.Expect);
        return result.Summary();
    }

    // Controls built on the system EDIT class receive the text through a window message: the clipboard
    // must not be touched at all, and the text must arrive at the caret.
    private string InsertedWithoutClipboard(TargetControl target)
    {
        var clipboard = Arrange(target, TextBeforeCaret + TextAfterCaret, TextBeforeCaret.Length);
        var result = session.Dictation.Run(session.CaptureListeningOverlayOnce);

        result.Expect("target-captured", "method", "ReplaceSelection");
        ExpectTranscriptAtCaret(target, result);

        var sequenceNow = ClipboardProbe.SequenceNumber;
        var textNow = ClipboardProbe.ReadText();
        if (textNow != clipboard.Sentinel)
            throw new ScenarioFailure(
                $"The clipboard text changed: it holds {Readable.Quote(textNow)} instead of the text placed before the dictation.");
        if (sequenceNow != clipboard.Sequence)
            throw new ScenarioFailure(
                "The clipboard was written to during the dictation (its sequence number went from " +
                $"{clipboard.Sequence} to {sequenceNow}), although it holds the same text again.");

        return result.Summary();
    }

    // Controls without a window of their own get the text through the clipboard and Ctrl+V: the text must
    // arrive at the caret, and what was on the clipboard before must be there again afterwards.
    private string Pasted(bool pictureOnClipboard)
    {
        var target = session.Targets.Wpf.Editable;
        var clipboard = Arrange(target, TextBeforeCaret + TextAfterCaret, TextBeforeCaret.Length, pictureOnClipboard);
        var result = session.Dictation.Run(session.CaptureListeningOverlayOnce);

        result.Expect("target-captured", "method", "CtrlV");
        result.Expect("insert-result", "status", "PasteSent");
        ExpectTranscriptAtCaret(target, result);

        if (!pictureOnClipboard)
        {
            result.Expect("clipboard-restore", "outcome", "Restored");
            var textNow = ClipboardProbe.ReadText();
            if (textNow != clipboard.Sentinel)
                throw new ScenarioFailure(
                    $"After the dictation the clipboard holds {Readable.Quote(textNow)} instead of the text that was there before.");
            return result.Summary();
        }

        result.Expect("clipboard-restore", "outcome", "Restored", "RestoredPartially");
        var formats = ClipboardProbe.AvailableImageFormats();
        if (formats.Count == 0)
            throw new ScenarioFailure(
                "After the dictation the clipboard no longer offers a picture. " +
                $"Its text is {Readable.Quote(ClipboardProbe.ReadText())}. {result.Summary()}");

        var before = clipboard.Picture!;
        var unchanged = ClipboardProbe.ReadDib() is { } after
            && after.Length >= before.Length
            && after.AsSpan(0, before.Length).SequenceEqual(before);
        return $"{result.Summary()}; picture formats afterwards: {string.Join("/", formats)}; " +
               $"bitmap bytes unchanged: {(unchanged ? "yes" : "no")}";
    }

    // Fields that must never receive text: the app has to refuse them, leave them as they were and put the
    // transcript on the clipboard instead.
    private string CopiedInstead(
        TargetControl target,
        string initialText,
        string expectedReason,
        Action? whenFinished = null)
    {
        Arrange(target, initialText, caret: null);
        var result = session.Dictation.Run(session.CaptureListeningOverlayOnce);
        whenFinished?.Invoke();

        result.Expect("target-captured", "method", "None");
        result.Expect("target-captured", "reason", expectedReason);

        if (result.Find("insert-result") is { } inserted)
            throw new ScenarioFailure(
                $"The app went on to insert ('{inserted}') although the {target.Name} has to be refused.");

        // Only the length is reported: the content of a protected field does not belong in a report.
        var textNow = session.Targets.Invoke(target.ReadText);
        if (textNow != initialText)
            throw new ScenarioFailure(
                $"The {target.Name} changed: it held {initialText.Length} characters before the dictation and holds {textNow.Length} now.");

        Expectations.CopiedToClipboard(result, session.Options.Expect);
        return result.Summary();
    }

    /// <summary>
    /// Puts known content on the clipboard, fills the control, makes it the owner of the keyboard and
    /// places the caret. Returns what was put on the clipboard.
    /// </summary>
    private ClipboardState Arrange(TargetControl target, string text, int? caret, bool pictureOnClipboard = false)
    {
        var targets = session.Targets;
        var clipboard = targets.Invoke(() => pictureOnClipboard
            ? ClipboardState.WithPicture(targets.ClipboardOwner)
            : ClipboardState.WithSentinel(targets.ClipboardOwner));

        targets.Invoke(() => target.SetText(text));
        if (targets.Invoke(target.ReadText) != text)
            throw new ScenarioFailure($"The {target.Name} did not take the text the scenario starts with.");
        targets.GiveKeyboardTo(target);

        if (caret is { } index && target.PlaceCaret is { } placeCaret)
        {
            targets.Invoke(() => placeCaret(index));
            var selection = target.Selection is { } readSelection ? targets.Invoke(readSelection) : (index, 0);
            if (selection != (index, 0))
                throw new ScenarioFailure(
                    $"The caret of the {target.Name} could not be placed at index {index}: " +
                    $"the selection starts at {selection.Item1} and spans {selection.Item2} characters.");
        }

        if (!targets.OwnsKeyboard(target))
            throw new ScenarioFailure(
                $"The {target.Name} lost the keyboard focus before the dictation started. {Foreground.Describe()}");
        if (clipboard.Sentinel is not null && ClipboardProbe.ReadText() != clipboard.Sentinel)
            throw new ScenarioFailure("Another program changed the clipboard while the scenario was being prepared.");
        return clipboard.AtThisMoment();
    }

    private void ExpectTranscriptAtCaret(TargetControl target, DictationResult result)
    {
        var text = session.Targets.Invoke(target.ReadText);
        var framed = text.Length > TextBeforeCaret.Length + TextAfterCaret.Length
            && text.StartsWith(TextBeforeCaret, StringComparison.Ordinal)
            && text.EndsWith(TextAfterCaret, StringComparison.Ordinal);
        if (!framed)
            throw new ScenarioFailure(
                $"Expected the transcript between '{TextBeforeCaret}' and '{TextAfterCaret}' in the {target.Name}, " +
                $"but it holds {Readable.Quote(text)}. {result.Summary()}");

        var inserted = text[TextBeforeCaret.Length..^TextAfterCaret.Length];
        if (!inserted.Contains(session.Options.Expect, StringComparison.Ordinal))
            throw new ScenarioFailure(
                $"The text inserted into the {target.Name} does not contain '{session.Options.Expect}': " +
                $"{Readable.Quote(inserted)}. {result.Summary()}");
        if (inserted.Length != result.TranscriptLength)
            throw new ScenarioFailure(
                $"{inserted.Length} characters arrived in the {target.Name} instead of the {result.TranscriptLength} recognized. {result.Summary()}");
    }
}
