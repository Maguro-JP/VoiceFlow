using System.Diagnostics;
using System.Windows.Automation;
using VoiceFlow.Insertion;

namespace VoiceFlow.WindowsHost;

public enum TargetCaptureStatus
{
    Captured,
    NoFocusedElement,
    NotEditableTextControl,
    ProtectedField,
    ReadOnlyField,
    Unavailable
}

/// <summary>
/// What VoiceFlow knows about the control that had the keyboard focus when a dictation started: who it
/// belongs to, how to recognize it again, and whether and how text may be inserted into it. It never holds
/// the content of the control.
/// </summary>
/// <param name="Facts">The observations the decision was made from; compared again before inserting.</param>
/// <param name="ProcessName">Name of the process that owns the control, for display and diagnostics.</param>
/// <param name="ControlTypeName">UI Automation name of the control type, for display and diagnostics.</param>
/// <param name="Method">How text is inserted, or <see cref="InsertionMethod.None"/>.</param>
/// <param name="BlockReason">Why the control is not inserted into when <paramref name="Method"/> is None.</param>
/// <param name="CapturedAt">When the control was observed.</param>
public sealed record ExternalTextTargetSnapshot(
    TargetFacts Facts,
    string ProcessName,
    string ControlTypeName,
    InsertionMethod Method,
    InsertionBlockReason BlockReason,
    DateTimeOffset CapturedAt)
{
    public bool CanSafelyInsert => Method != InsertionMethod.None;

    public int ProcessId => Facts.ElementProcessId ?? Facts.FocusWindowProcessId ?? 0;

    /// <summary>The top-level window that was in the foreground.</summary>
    public IntPtr RootWindowHandle => Facts.FocusRootWindow ?? IntPtr.Zero;

    /// <summary>The window that had the keyboard focus, which is where keyboard input goes.</summary>
    public IntPtr FocusWindowHandle => Facts.FocusWindow ?? IntPtr.Zero;

    /// <summary>The control's own window, or zero for a control drawn inside another window.</summary>
    public IntPtr ElementWindowHandle => Facts.ElementWindow ?? IntPtr.Zero;

    /// <summary>Class name of the keyboard focus window.</summary>
    public string WindowClassName => Facts.FocusWindowClass ?? string.Empty;

    public IReadOnlyList<int> RuntimeId => Facts.RuntimeId ?? [];

    public int ControlTypeId => Facts.ControlTypeId ?? 0;
}

/// <summary>Result of looking at the focused control.</summary>
/// <param name="Status">Coarse outcome.</param>
/// <param name="Target">
/// The observed control, also when it cannot be inserted into (see <see cref="ExternalTextTargetSnapshot.CanSafelyInsert"/>).
/// <see langword="null"/> only when nothing could be observed at all.
/// </param>
/// <param name="Message">User-facing explanation.</param>
public sealed record TargetCaptureResult(
    TargetCaptureStatus Status,
    ExternalTextTargetSnapshot? Target,
    string Message)
{
    public InsertionMethod Method => Target?.Method ?? InsertionMethod.None;

    public InsertionBlockReason BlockReason => Target?.BlockReason ?? InsertionBlockReason.IdentityUncertain;
}

/// <summary>Result of checking that the captured control is still the focused one.</summary>
/// <param name="StillFocused">The same control has the focus and may still be inserted into.</param>
/// <param name="Reason">User-facing explanation.</param>
public sealed record TargetRevalidation(bool StillFocused, string Reason);

/// <summary>
/// Observes the control that has the keyboard focus and decides, through <see cref="InsertionPolicy"/>,
/// whether text may be inserted into it.
/// <para>
/// Only identity and state are read: process, windows, control type, and the password, enabled and read-only
/// flags. The value or text of the control is never read.
/// </para>
/// <para>
/// UI Automation calls cross into the other application and can be slow, fail or hang. They therefore run on
/// a thread-pool thread, never on the caller's thread, under a time limit. An answer that arrives after the
/// limit is ignored, and every failure means "do not insert".
/// </para>
/// </summary>
public static class ExternalTextTargetCapture
{
    private static readonly TimeSpan CaptureTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RevalidationTimeout = TimeSpan.FromMilliseconds(1500);

    // A browser builds its accessibility tree only after the first request, so the first answer can describe
    // the page instead of the field. The capture is repeated for this long before that answer is accepted.
    // The window is shorter than the time limit above, so work that outlives the limit never starts another
    // attempt.
    private static readonly TimeSpan RetryWindow = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMilliseconds(75);

    private static readonly Lazy<bool> s_ownProcessIsElevated = new(ReadOwnElevation);

    /// <summary>
    /// Observes the focused control. Never throws, never runs UI Automation on the calling thread, and
    /// completes within about two seconds.
    /// </summary>
    public static async Task<TargetCaptureResult> CaptureFocusedTargetAsync()
    {
        try
        {
            return await Task.Run(CaptureWithRetryAsync)
                .WaitAsync(CaptureTimeout)
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The target did not answer in time, or something unexpected failed. The work may still be
            // running; nobody waits for it any more, so whatever it produces later is dropped.
            return new TargetCaptureResult(TargetCaptureStatus.Unavailable, null, InsertionMessages.CaptureUnavailable);
        }
    }

    /// <summary>
    /// Checks that the captured control is still the focused one and may still be inserted into. Never throws,
    /// never runs UI Automation on the calling thread, and completes within about two seconds.
    /// </summary>
    public static async Task<TargetRevalidation> RevalidateAsync(ExternalTextTargetSnapshot snapshot)
    {
        if (snapshot is null)
            return new TargetRevalidation(false, InsertionMessages.CaptureUnavailable);
        if (!snapshot.CanSafelyInsert)
            return new TargetRevalidation(false, InsertionMessages.ForBlockedTarget(snapshot.BlockReason));

        try
        {
            return await Task.Run(() => Revalidate(snapshot))
                .WaitAsync(RevalidationTimeout)
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            return new TargetRevalidation(false, InsertionMessages.CaptureUnavailable);
        }
    }

    /// <summary>
    /// Last check before input is sent: the same window is in front, the same window has the keyboard focus
    /// and it still belongs to the same process. It uses window state only (no UI Automation and no message
    /// to the target), so it returns at once and is safe on the UI thread.
    /// </summary>
    internal static bool IsFocusUnchanged(ExternalTextTargetSnapshot snapshot)
    {
        try
        {
            var facts = snapshot.Facts;
            if (facts.FocusWindow is not nint focusWindow || focusWindow == 0
                || facts.FocusRootWindow is not nint rootWindow || rootWindow == 0
                || facts.ElementProcessId is not int processId)
                return false;

            return InsertionNativeMethods.GetForegroundWindow() == rootWindow
                && InsertionNativeMethods.TryGetFocusWindow(out var currentFocus)
                && currentFocus == focusWindow
                && InsertionNativeMethods.GetRootWindow(focusWindow) == rootWindow
                && InsertionNativeMethods.GetWindowProcessId(focusWindow) == processId
                && string.Equals(
                    InsertionNativeMethods.GetWindowClassName(focusWindow), facts.FocusWindowClass, StringComparison.Ordinal);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Reads the state of a standard edit control again (password box, read-only) immediately before text is
    /// sent to it. It sends one short query to the control, so it must not run on the UI thread.
    /// </summary>
    /// <returns><see cref="InsertionBlockReason.None"/> when the control may still be inserted into.</returns>
    internal static InsertionBlockReason RecheckNativeEdit(ExternalTextTargetSnapshot snapshot)
    {
        try
        {
            var editWindow = snapshot.FocusWindowHandle;
            if (editWindow == IntPtr.Zero)
                return InsertionBlockReason.IdentityUncertain;

            return InsertionPolicy.CheckNativeEdit(
                InsertionNativeMethods.GetWindowStyle(editWindow),
                InsertionNativeMethods.GetPasswordChar(editWindow));
        }
        catch (Exception)
        {
            return InsertionBlockReason.IdentityUncertain;
        }
    }

    private static async Task<TargetCaptureResult> CaptureWithRetryAsync()
    {
        var started = Stopwatch.GetTimestamp();
        var observation = Observe();
        var foregroundAtStart = observation.Facts.ForegroundWindow;

        // A password field is a final answer. Any other refusal may only mean that the application has not
        // finished describing itself yet, so it is asked again for a short while.
        while (observation.Method == InsertionMethod.None
            && observation.Reason != InsertionBlockReason.Protected
            && Stopwatch.GetElapsedTime(started) < RetryWindow)
        {
            await Task.Delay(RetryInterval).ConfigureAwait(false);

            var next = Observe();

            // Another window in front means the user has moved on. The control that was focused when the
            // dictation started is the one that counts, so the earlier answer stands.
            if (next.Facts.ForegroundWindow != foregroundAtStart)
                break;

            observation = next;
        }

        return ToResult(observation);
    }

    private static TargetRevalidation Revalidate(ExternalTextTargetSnapshot snapshot)
    {
        var observation = Observe();

        if (!InsertionPolicy.IsSameTarget(snapshot.Facts, observation.Facts))
            return new TargetRevalidation(false, InsertionMessages.TargetChanged);

        // Same control, but its state may have changed, for example to read-only or to a password box.
        if (observation.Method == InsertionMethod.None)
            return new TargetRevalidation(false, InsertionMessages.ForBlockedTarget(observation.Reason));

        return observation.Method == snapshot.Method
            ? new TargetRevalidation(true, InsertionMessages.TargetStillFocused)
            : new TargetRevalidation(false, InsertionMessages.TargetChanged);
    }

    /// <summary>
    /// Gathers the facts about the focused control once. Each value is read on its own, so one value that
    /// cannot be read never hides another; in particular a password flag is still seen when something else fails.
    /// </summary>
    private static Observation Observe()
    {
        var focusBefore = FocusState.Read();

        bool? elementFound;
        AutomationElement? element = null;
        try
        {
            // Only the focused element itself is examined. Its ancestors say nothing about what the keyboard
            // input will reach, and a password flag exists on the field only.
            element = AutomationElement.FocusedElement;
            elementFound = element is not null;
        }
        catch (Exception)
        {
            elementFound = null;
        }

        bool? isPassword = null;
        bool? hasKeyboardFocus = null;
        bool? isEnabled = null;
        int? controlTypeId = null;
        var controlTypeName = string.Empty;
        int? elementProcessId = null;
        nint? elementWindow = null;
        IReadOnlyList<int>? runtimeId = null;
        bool? hasValuePattern = null;
        bool? valueIsReadOnly = null;
        if (element is not null)
        {
            isPassword = ReadBool(element, AutomationElement.IsPasswordProperty);
            hasKeyboardFocus = ReadBool(element, AutomationElement.HasKeyboardFocusProperty);
            isEnabled = ReadBool(element, AutomationElement.IsEnabledProperty);
            (controlTypeId, controlTypeName) = ReadControlType(element);
            elementProcessId = ReadProcessId(element);
            elementWindow = ReadWindowHandle(element);
            runtimeId = ReadRuntimeId(element);
            hasValuePattern = ReadHasValuePattern(element);
            if (hasValuePattern == true)
                valueIsReadOnly = ReadBool(element, ValuePattern.IsReadOnlyProperty);
        }

        // The window state is read before and after the element. If the focus moved in between, the two
        // halves may describe different controls, so the window side counts as unknown.
        var focusAfter = FocusState.Read();
        nint? foregroundWindow = focusBefore.Foreground == focusAfter.Foreground ? focusAfter.Foreground : null;
        nint? focusWindow = focusBefore.Focus == focusAfter.Focus ? focusAfter.Focus : null;

        int? focusProcessId = null;
        nint? focusRootWindow = null;
        string? focusClass = null;
        string? focusRealClass = null;
        long? focusStyle = null;
        int? focusPasswordChar = null;
        bool? targetIsElevated = null;
        try
        {
            if (focusWindow is nint focus && focus != 0)
            {
                focusProcessId = InsertionNativeMethods.GetWindowProcessId(focus);
                focusRootWindow = InsertionNativeMethods.GetRootWindow(focus);
                focusClass = InsertionNativeMethods.GetWindowClassName(focus);
                focusRealClass = InsertionNativeMethods.GetRealWindowClassName(focus);

                // Only a standard edit control is asked about its state; the query means nothing to other windows.
                if (InsertionPolicy.IsReplaceSelectionClass(focusClass) || InsertionPolicy.IsReplaceSelectionClass(focusRealClass))
                {
                    focusStyle = InsertionNativeMethods.GetWindowStyle(focus);
                    focusPasswordChar = InsertionNativeMethods.GetPasswordChar(focus);
                }
            }

            // The rights are those of the process that receives the input. When the focus window is unknown,
            // the window in front is used so that an elevated application is still named as the reason.
            var receivingProcessId = focusProcessId
                ?? (foregroundWindow is nint foreground && foreground != 0
                    ? InsertionNativeMethods.GetWindowProcessId(foreground)
                    : null);
            if (receivingProcessId is int receiver)
                targetIsElevated = InsertionNativeMethods.IsProcessElevated(receiver);
        }
        catch (Exception)
        {
            // Whatever was not read stays unknown, which blocks insertion.
        }

        var facts = new TargetFacts(
            FocusedElementFound: elementFound,
            HasKeyboardFocus: hasKeyboardFocus,
            IsEnabled: isEnabled,
            IsPassword: isPassword,
            ControlTypeId: controlTypeId,
            ElementProcessId: elementProcessId,
            ElementWindow: elementWindow,
            RuntimeId: runtimeId,
            HasValuePattern: hasValuePattern,
            ValueIsReadOnly: valueIsReadOnly,
            ForegroundWindow: foregroundWindow,
            FocusWindow: focusWindow,
            FocusRootWindow: focusRootWindow,
            FocusWindowProcessId: focusProcessId,
            FocusWindowClass: focusClass,
            FocusWindowRealClass: focusRealClass,
            FocusWindowStyle: focusStyle,
            FocusWindowPasswordChar: focusPasswordChar,
            TargetIsElevated: targetIsElevated,
            OwnProcessId: Environment.ProcessId,
            OwnProcessIsElevated: s_ownProcessIsElevated.Value);

        var (method, reason) = InsertionPolicy.Decide(facts);
        return new Observation(facts, controlTypeName, method, reason);
    }

    private static TargetCaptureResult ToResult(Observation observation)
    {
        var processName = ReadProcessName(observation.Facts.ElementProcessId ?? observation.Facts.FocusWindowProcessId);
        var snapshot = new ExternalTextTargetSnapshot(
            observation.Facts,
            processName,
            observation.ControlTypeName,
            observation.Method,
            observation.Reason,
            DateTimeOffset.UtcNow);

        if (observation.Method != InsertionMethod.None)
            return new TargetCaptureResult(TargetCaptureStatus.Captured, snapshot, InsertionMessages.TargetConfirmed(processName));

        var status = observation.Reason switch
        {
            InsertionBlockReason.NoFocusedElement => TargetCaptureStatus.NoFocusedElement,
            InsertionBlockReason.Protected => TargetCaptureStatus.ProtectedField,
            InsertionBlockReason.ReadOnly or InsertionBlockReason.Disabled => TargetCaptureStatus.ReadOnlyField,
            InsertionBlockReason.NotEditable or InsertionBlockReason.Unsupported => TargetCaptureStatus.NotEditableTextControl,
            _ => TargetCaptureStatus.Unavailable
        };
        return new TargetCaptureResult(status, snapshot, InsertionMessages.ForBlockedTarget(observation.Reason));
    }

    // A property the provider does not support comes back as a marker object, not as a default value, so
    // "false" is only ever reported when the application actually said so.
    private static bool? ReadBool(AutomationElement element, AutomationProperty property)
    {
        try
        {
            return element.GetCurrentPropertyValue(property, ignoreDefaultValue: true) as bool?;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static (int? Id, string Name) ReadControlType(AutomationElement element)
    {
        try
        {
            if (element.GetCurrentPropertyValue(AutomationElement.ControlTypeProperty, ignoreDefaultValue: true) is ControlType controlType)
                return (controlType.Id, controlType.ProgrammaticName);
        }
        catch (Exception)
        {
            // Reported as unknown below.
        }

        return (null, string.Empty);
    }

    private static int? ReadProcessId(AutomationElement element)
    {
        try
        {
            return element.GetCurrentPropertyValue(AutomationElement.ProcessIdProperty, ignoreDefaultValue: true) as int?;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // A control drawn inside another window has no window handle of its own; that is reported as 0.
    // Only a failed read is unknown.
    private static nint? ReadWindowHandle(AutomationElement element)
    {
        try
        {
            return element.GetCurrentPropertyValue(AutomationElement.NativeWindowHandleProperty, ignoreDefaultValue: true) is int handle
                ? handle
                : 0;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static IReadOnlyList<int>? ReadRuntimeId(AutomationElement element)
    {
        try
        {
            return element.GetRuntimeId() is { Length: > 0 } runtimeId ? runtimeId : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // Asks only whether the control can report a value; the value itself is never requested.
    private static bool? ReadHasValuePattern(AutomationElement element)
    {
        try
        {
            return element.TryGetCurrentPattern(ValuePattern.Pattern, out _);
        }
        catch (Exception)
        {
            return null;
        }
    }

    // The name is for display and diagnostics only; the process id is what identifies the target.
    private static string ReadProcessName(int? processId)
    {
        if (processId is not int id)
            return "unknown";

        try
        {
            using var process = Process.GetProcessById(id);
            return process.ProcessName;
        }
        catch (Exception)
        {
            return "unknown";
        }
    }

    // When VoiceFlow's own rights cannot be read it is treated as not elevated, which keeps elevated targets blocked.
    private static bool ReadOwnElevation()
    {
        try
        {
            return Environment.IsPrivilegedProcess;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private sealed record Observation(
        TargetFacts Facts,
        string ControlTypeName,
        InsertionMethod Method,
        InsertionBlockReason Reason);

    /// <summary>The foreground window and the keyboard focus window at one moment.</summary>
    private readonly record struct FocusState(nint? Foreground, nint? Focus)
    {
        public static FocusState Read()
        {
            try
            {
                nint foreground = InsertionNativeMethods.GetForegroundWindow();
                return InsertionNativeMethods.TryGetFocusWindow(out var focus)
                    ? new FocusState(foreground, focus)
                    : new FocusState(foreground, null);
            }
            catch (Exception)
            {
                return new FocusState(null, null);
            }
        }
    }
}
