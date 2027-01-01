namespace VoiceFlow.Insertion;

/// <summary>
/// Everything the host observed about the control that has the keyboard focus, and about the window that
/// will receive the keyboard input. The values describe identity and state only; the content of the control
/// is never part of them.
/// <para>
/// A <see langword="null"/> value means "could not be read". <see cref="InsertionPolicy"/> treats every
/// unreadable value it needs as a reason not to insert.
/// </para>
/// </summary>
/// <param name="FocusedElementFound">
/// The accessibility tree reported a focused element; <see langword="false"/> when it reported that there is none.
/// </param>
/// <param name="HasKeyboardFocus">The focused element itself reports that it has the keyboard focus.</param>
/// <param name="IsEnabled">The focused element itself reports that it is enabled.</param>
/// <param name="IsPassword">The focused element itself reports that it is a password field.</param>
/// <param name="ControlTypeId">UI Automation control type identifier of the focused element.</param>
/// <param name="ElementProcessId">Process that owns the focused element.</param>
/// <param name="ElementWindow">Window handle of the focused element; 0 when the element has no window of its own.</param>
/// <param name="RuntimeId">Identifier of the focused element within the accessibility tree.</param>
/// <param name="HasValuePattern">The focused element can report whether its value is read-only.</param>
/// <param name="ValueIsReadOnly">The focused element reports its value as read-only.</param>
/// <param name="ForegroundWindow">The foreground window.</param>
/// <param name="FocusWindow">The window that has the keyboard focus in the foreground thread.</param>
/// <param name="FocusRootWindow">The top-level window that contains <paramref name="FocusWindow"/>.</param>
/// <param name="FocusWindowProcessId">Process that owns <paramref name="FocusWindow"/>.</param>
/// <param name="FocusWindowClass">Window class name of <paramref name="FocusWindow"/>.</param>
/// <param name="FocusWindowRealClass">
/// Class that <paramref name="FocusWindow"/> is built on. It differs from <paramref name="FocusWindowClass"/> for
/// controls that extend a standard class under their own name, such as Windows Forms text boxes.
/// </param>
/// <param name="FocusWindowStyle">Window style bits of <paramref name="FocusWindow"/>; read for standard edit controls only.</param>
/// <param name="FocusWindowPasswordChar">
/// Character that <paramref name="FocusWindow"/> shows in place of typed text, 0 when it shows the text itself;
/// read for standard edit controls only.
/// </param>
/// <param name="TargetIsElevated">The process that receives the input runs with administrator rights.</param>
/// <param name="OwnProcessId">VoiceFlow's own process.</param>
/// <param name="OwnProcessIsElevated">VoiceFlow itself runs with administrator rights.</param>
public sealed record TargetFacts(
    bool? FocusedElementFound,
    bool? HasKeyboardFocus,
    bool? IsEnabled,
    bool? IsPassword,
    int? ControlTypeId,
    int? ElementProcessId,
    nint? ElementWindow,
    IReadOnlyList<int>? RuntimeId,
    bool? HasValuePattern,
    bool? ValueIsReadOnly,
    nint? ForegroundWindow,
    nint? FocusWindow,
    nint? FocusRootWindow,
    int? FocusWindowProcessId,
    string? FocusWindowClass,
    string? FocusWindowRealClass,
    long? FocusWindowStyle,
    int? FocusWindowPasswordChar,
    bool? TargetIsElevated,
    int OwnProcessId,
    bool OwnProcessIsElevated);
