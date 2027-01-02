using System.Diagnostics;
using System.Windows;
using VoiceFlow.Insertion;

namespace VoiceFlow.WindowsHost;

public enum TextInsertionStatus
{
    /// <summary>The edit control confirmed that it processed the text.</summary>
    Inserted,

    /// <summary>Ctrl+V was sent. Whether the application pasted cannot be confirmed.</summary>
    PasteSent,

    /// <summary>The target is not one VoiceFlow inserts into.</summary>
    UnsupportedTarget,

    /// <summary>The captured control is no longer the focused one, or its state changed.</summary>
    TargetChanged,

    /// <summary>Ctrl, Shift, Alt or a Windows key stayed pressed.</summary>
    ModifiersHeld,

    /// <summary>The clipboard could not be saved, written, or changed under VoiceFlow.</summary>
    ClipboardUnavailable,

    /// <summary>Nothing was inserted: the input could not be sent or Windows refused it.</summary>
    SendFailed,

    /// <summary>The text is longer than the edit control accepts. Nothing was sent.</summary>
    TooLong,

    /// <summary>The edit control took the message, but its content grew by less than the text.</summary>
    InsertedIncompletely,

    /// <summary>The edit control did not answer in time; the text may or may not have been inserted.</summary>
    NoResponse,

    /// <summary>Another insertion, or the clipboard restore that follows a paste, is still in progress.</summary>
    Busy
}

/// <summary>Outcome of an insertion attempt.</summary>
/// <param name="Success"><see langword="true"/> for Inserted and PasteSent only.</param>
/// <param name="Status">What happened.</param>
/// <param name="Method">The method the target called for.</param>
/// <param name="Message">User-facing explanation.</param>
public sealed record TextInsertionResult(
    bool Success,
    TextInsertionStatus Status,
    InsertionMethod Method,
    string Message);

/// <summary>What became of the clipboard content that was set aside for a paste.</summary>
public enum ClipboardRestoreOutcome
{
    /// <summary>The clipboard was empty before and is empty again.</summary>
    NothingToRestore,

    /// <summary>Everything the user had on the clipboard is back.</summary>
    Restored,

    /// <summary>The main formats are back; formats VoiceFlow does not save were lost.</summary>
    RestoredPartially,

    /// <summary>Something else was copied in the meantime, so the clipboard was left as it is.</summary>
    LeftUserChange,

    /// <summary>The earlier content could not be put back.</summary>
    Failed
}

/// <summary>
/// Inserts recognized text into a captured control, by the method <see cref="InsertionPolicy"/> chose for it:
/// <list type="bullet">
/// <item>
/// <see cref="InsertionMethod.ReplaceSelection"/> sends the text straight to a standard edit control. The
/// clipboard is not touched.
/// </item>
/// <item>
/// <see cref="InsertionMethod.CtrlV"/> borrows the clipboard: the user's content is copied aside, the text is
/// written, one Ctrl+V is sent, and the content is put back about a second later. The delay is needed
/// because the receiving application reads the clipboard only when it gets round to handling the keystroke.
/// </item>
/// </list>
/// The target is checked again immediately before anything is sent, and nothing is sent when a check fails.
/// </summary>
public static class TextInsertionService
{
    private static readonly TimeSpan ModifierWaitLimit = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ModifierPollInterval = TimeSpan.FromMilliseconds(25);
    private static readonly TimeSpan RestoreDelay = TimeSpan.FromSeconds(1);

    // 1 while an insertion, or the clipboard restore that follows a paste, is in progress. A second paste in
    // that window would save the first transcript as "the user's clipboard" and later restore it.
    private static int s_busy;

    // Set while the clipboard holds the transcript instead of the user's content. UI thread only.
    private static PendingRestore? s_borrowed;

    /// <summary>
    /// Raised on the UI thread exactly once for every <see cref="InsertAsync"/> call that returned
    /// <see cref="TextInsertionStatus.PasteSent"/>, when the delayed clipboard restore has finished and the
    /// next insertion can start. It is not raised for any other result.
    /// </summary>
    public static event Action<ClipboardRestoreOutcome>? ClipboardRestoreCompleted;

    /// <summary>Whether the user's own clipboard content still has to be put back.</summary>
    public static bool IsClipboardBorrowed => s_borrowed is not null;

    /// <summary>
    /// Puts the user's clipboard content back at once. For the end of the app, which must not wait for the usual
    /// delay when Windows signs the user out. Call on the UI thread. Never throws.
    /// </summary>
    public static void RestoreClipboardNow()
    {
        if (s_borrowed is { } pending)
            RestoreIfStillOurs(pending);
    }

    /// <summary>
    /// Inserts <paramref name="text"/> into <paramref name="target"/>. Call on the UI thread. Never throws.
    /// Only one insertion runs at a time: a call made while another insertion or its clipboard restore is
    /// pending returns <see cref="TextInsertionStatus.Busy"/> without touching anything.
    /// </summary>
    public static Task<TextInsertionResult> InsertAsync(ExternalTextTargetSnapshot target, string text)
    {
        if (target is null || !target.CanSafelyInsert)
            return Task.FromResult(Failure(TextInsertionStatus.UnsupportedTarget, InsertionMethod.None, InsertionMessages.UnsupportedTarget));

        if (string.IsNullOrWhiteSpace(text))
            return Task.FromResult(Failure(TextInsertionStatus.SendFailed, target.Method, InsertionMessages.NothingToInsert));

        // The clipboard belongs to the UI thread, and every step after an await must come back to it.
        if (!IsOnUiThread())
            return Task.FromResult(Failure(TextInsertionStatus.SendFailed, target.Method, InsertionMessages.WrongThread));

        if (Interlocked.CompareExchange(ref s_busy, 1, 0) != 0)
            return Task.FromResult(Failure(TextInsertionStatus.Busy, target.Method, InsertionMessages.Busy));

        return RunAsync(target, text);
    }

    /// <summary>User-facing sentence for the outcome reported by <see cref="ClipboardRestoreCompleted"/>.</summary>
    public static string DescribeClipboardRestore(ClipboardRestoreOutcome outcome) =>
        InsertionMessages.ForClipboardRestore(outcome);

    private static async Task<TextInsertionResult> RunAsync(ExternalTextTargetSnapshot target, string text)
    {
        var restoreOwnsGate = false;
        try
        {
            if (target.Method == InsertionMethod.ReplaceSelection)
                return await ReplaceSelectionAsync(target, text);

            var (result, pendingRestore) = await PasteAsync(target, text);
            if (pendingRestore is not null)
            {
                // The gate stays closed until the clipboard is back; the restore reopens it.
                restoreOwnsGate = true;
                RestoreAfterPaste(pendingRestore);
            }

            return result;
        }
        catch (Exception)
        {
            return Failure(TextInsertionStatus.SendFailed, target.Method, InsertionMessages.InsertionRefused);
        }
        finally
        {
            if (!restoreOwnsGate)
                Volatile.Write(ref s_busy, 0);
        }
    }

    private static async Task<TextInsertionResult> ReplaceSelectionAsync(ExternalTextTargetSnapshot target, string text)
    {
        // The message carries a zero-terminated string, so a zero character would silently cut the text short.
        // An empty replacement must never be sent: it would delete whatever the user has selected.
        var payload = text.Replace("\0", string.Empty);
        if (string.IsNullOrWhiteSpace(payload))
            return Failure(TextInsertionStatus.SendFailed, target.Method, InsertionMessages.NothingToInsert);

        var revalidation = await ExternalTextTargetCapture.RevalidateAsync(target);
        if (!revalidation.StillFocused)
            return Failure(TextInsertionStatus.TargetChanged, target.Method, revalidation.Reason);

        // The last checks and the message itself run together on a worker thread: the edit control belongs to
        // another application, and VoiceFlow's window must stay responsive while that application answers.
        return await Task.Run(() => SendReplaceSelection(target, payload));
    }

    private static TextInsertionResult SendReplaceSelection(ExternalTextTargetSnapshot target, string payload)
    {
        if (!ExternalTextTargetCapture.IsFocusUnchanged(target))
            return Failure(TextInsertionStatus.TargetChanged, target.Method, InsertionMessages.NotInsertedTargetChanged);

        var blockReason = ExternalTextTargetCapture.RecheckNativeEdit(target);
        if (blockReason != InsertionBlockReason.None)
            return Failure(TextInsertionStatus.TargetChanged, target.Method, InsertionMessages.ForBlockedTarget(blockReason));

        // An edit control cuts off what exceeds its limit and still reports success, so the lengths are compared.
        var isClassicEdit = IsClassicEdit(target.Facts.FocusWindowClass) || IsClassicEdit(target.Facts.FocusWindowRealClass);
        var before = InsertionNativeMethods.GetEditTextState(target.FocusWindowHandle);
        if (isClassicEdit && !InsertionPolicy.FitsIntoEdit(before, payload.Length))
            return Failure(TextInsertionStatus.TooLong, target.Method, InsertionMessages.TooLong);

        // Sent once. When the control does not answer, the text may still arrive later, so it is never sent again.
        var outcome = InsertionNativeMethods.SendReplaceSelection(target.FocusWindowHandle, payload);
        if (outcome == ReplaceSelectionOutcome.Delivered
            && !InsertionPolicy.WasInsertedCompletely(
                before, InsertionNativeMethods.GetTextLength(target.FocusWindowHandle), payload.Length, isClassicEdit))
        {
            return Failure(TextInsertionStatus.InsertedIncompletely, target.Method, InsertionMessages.InsertedIncompletely);
        }

        return outcome switch
        {
            ReplaceSelectionOutcome.Delivered =>
                new TextInsertionResult(true, TextInsertionStatus.Inserted, target.Method, InsertionMessages.Inserted),
            ReplaceSelectionOutcome.AccessDenied =>
                Failure(TextInsertionStatus.SendFailed, target.Method, InsertionMessages.InsertionRefused),
            ReplaceSelectionOutcome.WindowGone =>
                Failure(TextInsertionStatus.TargetChanged, target.Method, InsertionMessages.NotInsertedTargetChanged),
            _ => Failure(TextInsertionStatus.NoResponse, target.Method, InsertionMessages.NoResponse)
        };
    }

    private static bool IsClassicEdit(string? className) =>
        string.Equals(className, "Edit", StringComparison.OrdinalIgnoreCase);

    private static async Task<(TextInsertionResult Result, PendingRestore? Restore)> PasteAsync(
        ExternalTextTargetSnapshot target, string text)
    {
        var payload = InsertionPolicy.SanitizeForPaste(text);
        if (string.IsNullOrWhiteSpace(payload))
            return (Failure(TextInsertionStatus.SendFailed, target.Method, InsertionMessages.NothingToInsert), null);

        // The shortcut that stopped the dictation may still be held. Wait for the keys before the clipboard
        // is touched, so that a refusal here costs the user nothing.
        if (!await WaitForModifierKeysReleasedAsync())
            return (Failure(TextInsertionStatus.ModifiersHeld, target.Method, InsertionMessages.ModifiersHeld), null);

        var backup = ClipboardSnapshot.TryCapture();
        if (backup is null)
            return (Failure(TextInsertionStatus.ClipboardUnavailable, target.Method, InsertionMessages.ClipboardNotSaved), null);

        if (!ClipboardText.TryPlaceTemporary(payload, out var sequenceNumber, out var leftOnClipboard))
        {
            // A write that failed half-way can leave the clipboard pointing at the transcript.
            var message = leftOnClipboard
                ? InsertionMessages.WithClipboardNote(InsertionMessages.ClipboardNotWritten, backup.Restore())
                : InsertionMessages.ClipboardNotWritten;
            return (Failure(TextInsertionStatus.ClipboardUnavailable, target.Method, message), null);
        }

        // From here on the clipboard holds the transcript. Every path that does not send the paste puts the
        // user's content back before returning.
        var pending = new PendingRestore(backup, sequenceNumber);
        s_borrowed = pending;
        TextInsertionResult failure;
        try
        {
            var revalidation = await ExternalTextTargetCapture.RevalidateAsync(target);
            if (!revalidation.StillFocused)
            {
                failure = Failure(TextInsertionStatus.TargetChanged, target.Method, revalidation.Reason);
            }
            else
            {
                var sendFailure = SendPasteIfStillSafe(target, sequenceNumber, out var acceptedEvents);
                if (sendFailure is null)
                {
                    return (new TextInsertionResult(true, TextInsertionStatus.PasteSent, target.Method, InsertionMessages.PasteSent), pending);
                }

                if (acceptedEvents != 0)
                {
                    // Part of the shortcut went out, so the application may still paste. Give it the same time
                    // as after a complete paste before the clipboard content is replaced.
                    await Task.Delay(RestoreDelay);
                }

                failure = sendFailure;
            }
        }
        catch (Exception)
        {
            failure = Failure(TextInsertionStatus.SendFailed, target.Method, InsertionMessages.SendFailed);
        }

        var outcome = RestoreIfStillOurs(pending);

        // Somebody copied something in the meantime. This status keeps the caller from copying over it.
        if (outcome == ClipboardRestoreOutcome.LeftUserChange)
            failure = failure with { Status = TextInsertionStatus.ClipboardUnavailable };
        return (failure with { Message = InsertionMessages.WithClipboardNote(failure.Message, outcome) }, null);
    }

    /// <summary>
    /// The last checks and the keystrokes, with nothing awaited in between: while this runs on the UI thread
    /// no other VoiceFlow code can change the clipboard or the focus.
    /// </summary>
    /// <param name="target">The captured control.</param>
    /// <param name="sequenceNumber">Clipboard sequence number right after the transcript was written.</param>
    /// <param name="acceptedEvents">Number of keyboard events Windows accepted; 0 when nothing was sent.</param>
    /// <returns><see langword="null"/> when the complete Ctrl+V was sent, otherwise the failure to report.</returns>
    private static TextInsertionResult? SendPasteIfStillSafe(
        ExternalTextTargetSnapshot target, uint sequenceNumber, out int acceptedEvents)
    {
        acceptedEvents = 0;

        if (!ExternalTextTargetCapture.IsFocusUnchanged(target))
            return Failure(TextInsertionStatus.TargetChanged, target.Method, InsertionMessages.NotInsertedTargetChanged);

        // Another application wrote to the clipboard while the target was being checked. Ctrl+V would paste
        // that content, not the transcript.
        if (InsertionNativeMethods.GetClipboardSequenceNumber() != sequenceNumber)
            return Failure(TextInsertionStatus.ClipboardUnavailable, target.Method, InsertionMessages.ClipboardChanged);

        if (!InsertionNativeMethods.AreModifierKeysUp())
            return Failure(TextInsertionStatus.ModifiersHeld, target.Method, InsertionMessages.ModifiersHeld);

        acceptedEvents = InsertionNativeMethods.SendCtrlV();
        if (acceptedEvents == InsertionPolicy.CtrlVEventCount)
            return null;

        InsertionNativeMethods.ReleaseKeysAfterPartialCtrlV(acceptedEvents);
        return Failure(TextInsertionStatus.SendFailed, target.Method, InsertionMessages.SendFailed);
    }

    /// <summary>
    /// Puts the user's clipboard content back once the receiving application has had time to read the
    /// transcript, then reopens the gate and reports the outcome. It runs on its own, so the restore happens
    /// whether or not the caller of <see cref="InsertAsync"/> is still waiting for anything.
    /// </summary>
    private static async void RestoreAfterPaste(PendingRestore pending)
    {
        var outcome = ClipboardRestoreOutcome.Failed;
        try
        {
            await Task.Delay(RestoreDelay);
            outcome = RestoreIfStillOurs(pending);
        }
        catch (Exception)
        {
            // Reported as Failed below.
        }
        finally
        {
            Volatile.Write(ref s_busy, 0);
        }

        // Raised after the gate is open, so that a handler may start the next insertion at once.
        ClipboardRestoreCompleted?.Invoke(outcome);
    }

    /// <summary>
    /// Restores the saved clipboard content, but only while the clipboard still holds the transcript VoiceFlow
    /// wrote. If the user or another application copied something in the meantime, that newer content wins.
    /// Never throws.
    /// <para>
    /// The sequence number alone decides. It is read without opening the clipboard, so it cannot fail because
    /// another application happens to have the clipboard open; reading the text back to compare it could,
    /// and a failed read would look like changed content and leave the user without their earlier data.
    /// </para>
    /// </summary>
    private static ClipboardRestoreOutcome RestoreIfStillOurs(PendingRestore pending)
    {
        s_borrowed = null;
        try
        {
            return InsertionNativeMethods.GetClipboardSequenceNumber() == pending.SequenceNumber
                ? pending.Backup.Restore()
                : ClipboardRestoreOutcome.LeftUserChange;
        }
        catch (Exception)
        {
            return ClipboardRestoreOutcome.Failed;
        }
    }

    private static async Task<bool> WaitForModifierKeysReleasedAsync()
    {
        var started = Stopwatch.GetTimestamp();
        while (!InsertionNativeMethods.AreModifierKeysUp())
        {
            // Keys the user is holding are never released on their behalf; VoiceFlow only waits.
            if (Stopwatch.GetElapsedTime(started) >= ModifierWaitLimit)
                return false;

            await Task.Delay(ModifierPollInterval);
        }

        return true;
    }

    // Being on the UI thread is not enough: a synchronization context must be present as well, because it is
    // what brings the code after each await back to this thread. The plain base context does not do that.
    private static bool IsOnUiThread() =>
        Application.Current?.Dispatcher is { } dispatcher
        && dispatcher.CheckAccess()
        && SynchronizationContext.Current is { } context
        && context.GetType() != typeof(SynchronizationContext);

    private static TextInsertionResult Failure(TextInsertionStatus status, InsertionMethod method, string message) =>
        new(false, status, method, message);

    /// <summary>What is needed to put the user's clipboard content back after a paste.</summary>
    /// <param name="Backup">The user's content.</param>
    /// <param name="SequenceNumber">Clipboard sequence number right after the transcript was written.</param>
    private sealed record PendingRestore(ClipboardSnapshot Backup, uint SequenceNumber);
}
