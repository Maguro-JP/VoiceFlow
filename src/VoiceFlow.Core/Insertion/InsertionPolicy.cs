using System.Text;

namespace VoiceFlow.Insertion;

/// <summary>
/// Decides whether, and how, recognized text may be inserted into the control that has the keyboard focus.
/// <para>
/// Every rule is a gate. A fact that could not be read, or two facts that disagree, always give
/// <see cref="InsertionMethod.None"/>: text that lands in the wrong place cannot be taken back, while text
/// that is only offered for copying costs the user one keystroke.
/// </para>
/// <para>
/// Nothing here calls into the operating system. The host gathers <see cref="TargetFacts"/> and carries out
/// the chosen method; the decisions themselves are covered by tests on any platform.
/// </para>
/// </summary>
public static class InsertionPolicy
{
    /// <summary>UI Automation control type of a drop-down list or combo box (UIA_ComboBoxControlTypeId).</summary>
    public const int ComboBoxControlTypeId = 50003;

    /// <summary>UI Automation control type of a plain text field (UIA_EditControlTypeId).</summary>
    public const int EditControlTypeId = 50004;

    /// <summary>UI Automation control type of a document surface (UIA_DocumentControlTypeId).</summary>
    public const int DocumentControlTypeId = 50030;

    /// <summary>
    /// Number of keyboard events that make up one Ctrl+V, in this order: Ctrl down, V down, V up, Ctrl up.
    /// </summary>
    public const int CtrlVEventCount = 4;

    // Window style bits of edit controls (ES_PASSWORD and ES_READONLY). Rich edit controls use the same bits.
    private const long EditStylePassword = 0x0020;
    private const long EditStyleReadOnly = 0x0800;

    // The only place that names the window classes treated as standard edit controls: the classic edit
    // control and the rich edit generations, including the one in Windows 11 Notepad (RichEditD2DPT).
    // All of them take the "replace selection" message, which inserts at the caret without the clipboard.
    private static readonly string[] s_replaceSelectionClasses =
    [
        "Edit",
        "RichEdit20W",
        "RICHEDIT50W",
        "RICHEDIT50WPT",
        "RichEditD2DPT"
    ];

    /// <summary>Window classes that are inserted into with <see cref="InsertionMethod.ReplaceSelection"/>.</summary>
    public static IReadOnlyList<string> ReplaceSelectionClasses => s_replaceSelectionClasses;

    /// <summary>Window class names are not case-sensitive in Windows, so neither is this test.</summary>
    public static bool IsReplaceSelectionClass(string? className) =>
        className is not null
        && s_replaceSelectionClasses.Contains(className, StringComparer.OrdinalIgnoreCase);

    /// <summary>Chooses the insertion method for the observed control, or the reason for not inserting.</summary>
    public static (InsertionMethod Method, InsertionBlockReason Reason) Decide(TargetFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);

        // A password field is reported before anything else. That answer is final for the caller, so no
        // other reason may hide it.
        if (facts.IsPassword == true)
            return Blocked(InsertionBlockReason.Protected);

        // Windows silently drops messages and keystrokes sent to a process with higher rights, so such an
        // insertion could never be confirmed. Rights that cannot be read are treated the same way whenever
        // an application is in front.
        var rightsAllowInput = facts.TargetIsElevated == false
            || (facts.TargetIsElevated == true && facts.OwnProcessIsElevated);
        if (!rightsAllowInput && (facts.TargetIsElevated == true || IsWindow(facts.ForegroundWindow)))
            return Blocked(InsertionBlockReason.Elevated);

        if (facts.ElementProcessId == facts.OwnProcessId || facts.FocusWindowProcessId == facts.OwnProcessId)
            return Blocked(InsertionBlockReason.OwnWindow);

        if (facts.FocusedElementFound == false)
            return Blocked(InsertionBlockReason.NoFocusedElement);

        // A control that is plainly not a text input (a button, a list, a pane) is reported as such, which
        // tells the user more than a failed identity check would. A standard edit control is recognized by
        // its window class, so it is exempt from this shortcut.
        var focusIsStandardEdit = IsReplaceSelectionClass(facts.FocusWindowClass)
            || IsReplaceSelectionClass(facts.FocusWindowRealClass);
        if (!focusIsStandardEdit
            && facts.ControlTypeId is int knownType
            && knownType is not (EditControlTypeId or DocumentControlTypeId or ComboBoxControlTypeId))
            return Blocked(InsertionBlockReason.NotEditable);

        // Identity. The focused element must be tied to the window that will actually receive the input:
        // the keyboard focus window belongs to the element's process and sits inside the foreground window.
        // The runtime identifier is required because it is what a later check compares to prove that the
        // control is still the same one.
        if (facts.FocusedElementFound != true
            || facts.ElementProcessId is not int processId
            || facts.FocusWindow is not nint focusWindow || focusWindow == 0
            || facts.FocusWindowProcessId != processId
            || facts.FocusRootWindow is not nint rootWindow || rootWindow == 0
            || facts.ForegroundWindow != rootWindow
            || facts.ElementWindow is not nint elementWindow
            || facts.RuntimeId is not { Count: > 0 }
            || facts.HasKeyboardFocus != true)
            return Blocked(InsertionBlockReason.IdentityUncertain);

        // Safeguard. The rules above already imply this: unreadable rights get past the rights rule only when
        // no window is in front, and that fails the identity rule. It is stated once more so that reordering
        // those rules can never open a path to a target whose rights were not read.
        if (!rightsAllowInput)
            return Blocked(InsertionBlockReason.IdentityUncertain);

        // "Not a password field" and "enabled" must have been read, not assumed.
        if (facts.IsPassword is null || facts.IsEnabled is null)
            return Blocked(InsertionBlockReason.IdentityUncertain);

        if (facts.IsEnabled == false)
            return Blocked(InsertionBlockReason.Disabled);

        // Standard edit control. Its own window state is authoritative: a password or read-only edit control
        // is refused here and never handed on to the Ctrl+V rule below. The text is sent to the window
        // directly only when the focused element is that window.
        if (focusIsStandardEdit)
        {
            var editReason = CheckNativeEdit(facts.FocusWindowStyle, facts.FocusWindowPasswordChar);
            if (editReason != InsertionBlockReason.None)
                return Blocked(editReason);

            // The accessibility tree calls the field read-only although its window does not. An application
            // can guard a field in its own way, and two facts that disagree never lead to an insertion.
            if (facts.ValueIsReadOnly == true)
                return Blocked(InsertionBlockReason.ReadOnly);

            if (elementWindow == focusWindow)
                return (InsertionMethod.ReplaceSelection, InsertionBlockReason.None);
        }

        // Everything else is pasted into only when the focused element itself is a plain text field that
        // states its value can be changed. Documents, combo boxes, terminals and custom controls are left out
        // until each has been verified.
        if (facts.ControlTypeId == EditControlTypeId && facts.HasValuePattern == true && facts.ValueIsReadOnly == false)
        {
            // Ctrl+V goes to the keyboard focus window. An element that has a window of its own must be that
            // window; otherwise the keystrokes would reach a control other than the one that was examined.
            return elementWindow == 0 || elementWindow == focusWindow
                ? (InsertionMethod.CtrlV, InsertionBlockReason.None)
                : Blocked(InsertionBlockReason.IdentityUncertain);
        }

        return Blocked(ExplainUnsupported(facts));
    }

    /// <summary>
    /// Checks the window state of a standard edit control: it must not be a password box and must not be
    /// read-only. The host repeats this check immediately before it sends the text.
    /// </summary>
    /// <param name="windowStyle">Window style bits, or <see langword="null"/> when they could not be read.</param>
    /// <param name="passwordChar">
    /// Character shown in place of typed text (0 when the text itself is shown), or <see langword="null"/>
    /// when it could not be read.
    /// </param>
    /// <returns><see cref="InsertionBlockReason.None"/> when the control may be inserted into.</returns>
    public static InsertionBlockReason CheckNativeEdit(long? windowStyle, int? passwordChar)
    {
        // Either sign of a password box is enough, even when the other value could not be read.
        if (windowStyle is long passwordStyle && (passwordStyle & EditStylePassword) != 0)
            return InsertionBlockReason.Protected;
        if (passwordChar is int shownChar && shownChar != 0)
            return InsertionBlockReason.Protected;

        if (windowStyle is not long style || passwordChar is null)
            return InsertionBlockReason.IdentityUncertain;

        return (style & EditStyleReadOnly) != 0 ? InsertionBlockReason.ReadOnly : InsertionBlockReason.None;
    }

    /// <summary>
    /// Tells whether a text fits into a classic edit control. Such a control silently cuts off what exceeds its
    /// limit, so this is checked before the text is sent. Values that could not be read do not count against it;
    /// <see cref="WasInsertedCompletely"/> still looks at the result.
    /// </summary>
    /// <param name="before">The control's state before the insertion.</param>
    /// <param name="insertedLength">Number of characters to insert.</param>
    public static bool FitsIntoEdit(EditTextState before, int insertedLength) =>
        before is not { Length: int length, SelectedLength: int selected, Limit: int limit }
        || limit <= 0
        || (long)length - selected + insertedLength <= limit;

    /// <summary>
    /// Tells whether an edit control took the whole text, judging by how much its content grew. Only a shortfall
    /// counts: controls may add characters of their own, such as the second half of a line break.
    /// </summary>
    /// <param name="before">The control's state before the insertion.</param>
    /// <param name="lengthAfter">Number of characters in the control afterwards.</param>
    /// <param name="insertedLength">Number of characters that were sent.</param>
    /// <param name="isClassicEdit">
    /// Rich edit controls count line breaks differently in a selection and in the whole text, so with text
    /// selected only the classic control allows a comparison.
    /// </param>
    /// <returns><see langword="true"/> as well when the lengths needed for the comparison are not known.</returns>
    public static bool WasInsertedCompletely(
        EditTextState before, int? lengthAfter, int insertedLength, bool isClassicEdit)
    {
        if (before is not { Length: int length, SelectedLength: int selected } || lengthAfter is not int after)
            return true;
        if (selected > 0 && !isClassicEdit)
            return true;

        return after >= (long)length - selected + insertedLength;
    }

    /// <summary>
    /// Tells whether two observations describe the same control: same process, same windows, same kind of
    /// control and the same runtime identifier. Anything that is missing on the captured side counts as a
    /// difference.
    /// </summary>
    public static bool IsSameTarget(TargetFacts captured, TargetFacts current)
    {
        ArgumentNullException.ThrowIfNull(captured);
        ArgumentNullException.ThrowIfNull(current);

        return captured.ElementProcessId is int processId && current.ElementProcessId == processId
            && captured.FocusWindow is nint focusWindow && focusWindow != 0 && current.FocusWindow == focusWindow
            && captured.FocusRootWindow is nint rootWindow && rootWindow != 0 && current.FocusRootWindow == rootWindow
            && captured.ElementWindow is nint elementWindow && current.ElementWindow == elementWindow
            && captured.ControlTypeId == current.ControlTypeId
            && string.Equals(captured.FocusWindowClass, current.FocusWindowClass, StringComparison.Ordinal)
            && captured.RuntimeId is { Count: > 0 } runtimeId
            && current.RuntimeId is not null
            && runtimeId.SequenceEqual(current.RuntimeId);
    }

    /// <summary>
    /// Prepares text for the Ctrl+V path. A paste is carried out by the receiving application, where a line
    /// break can send a chat message or run a command. Every run of line breaks and other control characters
    /// therefore becomes one space, so that a paste only ever adds text to the current line.
    /// </summary>
    public static string SanitizeForPaste(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var result = new StringBuilder(text.Length);
        var separatorPending = false;
        foreach (var character in text)
        {
            if (IsControlOrLineBreak(character))
            {
                // Nothing is added for control characters at the very start, or at the end.
                separatorPending = result.Length > 0;
                continue;
            }

            if (separatorPending)
            {
                // The words on both sides stay apart, but existing spacing is not widened.
                if (!char.IsWhiteSpace(result[^1]) && !char.IsWhiteSpace(character))
                    result.Append(' ');
                separatorPending = false;
            }

            result.Append(character);
        }

        return result.ToString();
    }

    /// <summary>
    /// Tells which keys are still pressed when Windows accepted only the first
    /// <paramref name="acceptedEvents"/> events of a Ctrl+V. They must be released, or Ctrl would stay down
    /// for whatever the user types next. Keys that were never pressed are not touched.
    /// </summary>
    public static (bool ReleaseV, bool ReleaseControl) KeysLeftPressedAfterPartialCtrlV(int acceptedEvents) =>
        acceptedEvents switch
        {
            1 => (false, true),   // Ctrl down
            2 => (true, true),    // Ctrl down, V down
            3 => (false, true),   // Ctrl down, V down, V up
            _ => (false, false)   // nothing was sent, or the whole shortcut was
        };

    // U+2028 and U+2029 are line and paragraph separators. They are not control characters, but
    // applications treat them as line breaks.
    private static bool IsControlOrLineBreak(char character) =>
        char.IsControl(character) || character is '\u2028' or '\u2029';

    private static bool IsWindow(nint? handle) => handle is nint value && value != 0;

    private static (InsertionMethod Method, InsertionBlockReason Reason) Blocked(InsertionBlockReason reason) =>
        (InsertionMethod.None, reason);

    // Picks the most helpful reason for a control that passed the identity gates but matched no method.
    private static InsertionBlockReason ExplainUnsupported(TargetFacts facts)
    {
        if (facts.ControlTypeId is not int controlType)
            return InsertionBlockReason.IdentityUncertain;

        switch (controlType)
        {
            case EditControlTypeId:
                if (facts.HasValuePattern is null)
                    return InsertionBlockReason.IdentityUncertain;
                if (facts.HasValuePattern == false)
                    return InsertionBlockReason.Unsupported;
                return facts.ValueIsReadOnly is null
                    ? InsertionBlockReason.IdentityUncertain
                    : InsertionBlockReason.ReadOnly;

            case DocumentControlTypeId:
                // A document that reports itself as read-only is a page being viewed, not a field being edited.
                return facts.HasValuePattern == true && facts.ValueIsReadOnly == true
                    ? InsertionBlockReason.NotEditable
                    : InsertionBlockReason.Unsupported;

            case ComboBoxControlTypeId:
                return InsertionBlockReason.Unsupported;

            default:
                return InsertionBlockReason.NotEditable;
        }
    }
}
