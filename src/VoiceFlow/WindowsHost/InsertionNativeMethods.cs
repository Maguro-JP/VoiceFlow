using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using VoiceFlow.Insertion;

namespace VoiceFlow.WindowsHost;

/// <summary>Result of sending the "replace selection" message to an edit control.</summary>
internal enum ReplaceSelectionOutcome
{
    /// <summary>The edit control processed the message.</summary>
    Delivered,

    /// <summary>No answer within the time limit. The text may or may not have been inserted.</summary>
    NoResponse,

    /// <summary>Windows refused to deliver the message, so nothing was inserted.</summary>
    AccessDenied,

    /// <summary>The window no longer exists, so nothing was inserted.</summary>
    WindowGone
}

/// <summary>
/// The Win32 calls used to identify the input target and to deliver text to it, with their structures and
/// constants. Each wrapper turns a failed call into "unknown" (<see langword="null"/> or <see langword="false"/>)
/// so that callers never mistake a failure for a harmless value.
/// </summary>
internal static class InsertionNativeMethods
{
    private const uint GaRoot = 2;
    private const int GwlStyle = -16;
    private const int MaxClassNameLength = 260;

    private const uint EmReplaceSel = 0x00C2;
    private const uint EmGetPasswordChar = 0x00D2;
    private const uint EmGetSel = 0x00B0;
    private const uint EmGetLimitText = 0x00D5;
    private const uint WmGetTextLength = 0x000E;

    // Asks a standard control for its kind (OBJID_QUERYCLASSNAMEIDX). Other windows answer 0.
    private const uint WmGetObject = 0x003D;
    private const int ObjectIdQueryClassName = unchecked((int)0xFFFFFFF4);
    private const int ClassIndexEdit = 0x10004;
    private const uint SmtoAbortIfHung = 0x0002;
    private const uint ReplaceSelectionTimeoutMilliseconds = 2000;
    private const uint EditQueryTimeoutMilliseconds = 300;

    private const int ErrorAccessDenied = 5;
    private const int ErrorInvalidWindowHandle = 1400;

    private const uint ProcessQueryLimitedInformation = 0x1000;
    private const uint TokenQuery = 0x0008;
    private const int TokenElevationClass = 20;

    private const uint InputKeyboard = 1;
    private const uint KeyEventKeyUp = 0x0002;
    private const ushort VkShift = 0x10;
    private const ushort VkControl = 0x11;
    private const ushort VkMenu = 0x12;
    private const ushort VkV = 0x56;
    private const ushort VkLeftWindows = 0x5B;
    private const ushort VkRightWindows = 0x5C;

    // SendInput fails, without a useful error, when the size passed to it is not the size of INPUT.
    // INPUT is 40 bytes in a 64-bit process: a 4-byte type, 4 bytes of padding, then a 32-byte union whose
    // largest member is MOUSEINPUT (two LONG, three DWORD, 4 bytes of padding and a pointer-sized value).
    // In a 32-bit process it is 28 bytes (4 + 24). The layout is checked once; nothing is sent if it is off.
    private static readonly bool s_inputLayoutIsValid = Marshal.SizeOf<Input>() == (IntPtr.Size == 8 ? 40 : 28);

    /// <summary>The foreground window, or 0 when there is none (for example while activation is changing).</summary>
    [DllImport("user32.dll")]
    internal static extern nint GetForegroundWindow();

    /// <summary>
    /// Counter that Windows increments every time the clipboard content changes. It tells whether the
    /// clipboard still holds what VoiceFlow put there.
    /// </summary>
    [DllImport("user32.dll")]
    internal static extern uint GetClipboardSequenceNumber();

    /// <summary>Number of formats currently on the clipboard; 0 for an empty clipboard.</summary>
    [DllImport("user32.dll")]
    internal static extern int CountClipboardFormats();

    /// <summary>The window that has the keyboard focus in the foreground thread.</summary>
    /// <returns><see langword="false"/> when the focus state could not be read.</returns>
    internal static bool TryGetFocusWindow(out nint focusWindow)
    {
        var info = new GuiThreadInfo { Size = Marshal.SizeOf<GuiThreadInfo>() };

        // Thread id 0 selects the foreground thread, whichever process owns it.
        if (!GetGUIThreadInfo(0, ref info))
        {
            focusWindow = 0;
            return false;
        }

        focusWindow = info.Focus;
        return true;
    }

    /// <summary>The process that owns a window, or <see langword="null"/> when the window is not valid.</summary>
    internal static int? GetWindowProcessId(nint window) =>
        GetWindowThreadProcessId(window, out var processId) != 0 ? (int)processId : null;

    /// <summary>The top-level window that contains a window, or 0.</summary>
    internal static nint GetRootWindow(nint window) => GetAncestor(window, GaRoot);

    /// <summary>The class name a window was created with.</summary>
    internal static string? GetWindowClassName(nint window)
    {
        var buffer = new char[MaxClassNameLength];
        var length = GetClassName(window, buffer, buffer.Length);
        return length > 0 ? new string(buffer, 0, length) : null;
    }

    /// <summary>
    /// The standard class a window is built on. For a control that extends a standard control under a name
    /// of its own (a Windows Forms text box, for example) this is the standard name, such as "Edit".
    /// </summary>
    internal static string? GetRealWindowClassName(nint window)
    {
        // An application with visual styles gets its controls from a newer library, and for those the system
        // names only the application's own class. The control itself still tells accessibility tools what it is.
        if (QueryEdit(window, WmGetObject, ObjectIdQueryClassName) == ClassIndexEdit)
            return "Edit";

        var buffer = new char[MaxClassNameLength];
        var length = RealGetWindowClass(window, buffer, (uint)buffer.Length);
        return length > 0 ? new string(buffer, 0, (int)length) : null;
    }

    /// <summary>
    /// The window style bits. A focused control is always visible, so its style is never 0; 0 therefore
    /// means that the style could not be read.
    /// </summary>
    internal static long? GetWindowStyle(nint window)
    {
        var style = GetWindowLong(window, GwlStyle);
        return style != 0 ? (uint)style : null;
    }

    /// <summary>
    /// Asks an edit control which character it shows in place of typed text. 0 means it shows the text
    /// itself; anything else means it is a password box. Nothing about the text is read.
    /// </summary>
    /// <returns><see langword="null"/> when the control did not answer in time.</returns>
    internal static int? GetPasswordChar(nint editWindow) => QueryEdit(editWindow, EmGetPasswordChar);

    /// <summary>Asks an edit control how much text it holds, has selected and accepts. The text itself is not read.</summary>
    internal static EditTextState GetEditTextState(nint editWindow)
    {
        // The answer packs the start and the end of the selection into 16 bits each, and is -1 when one of
        // them does not fit.
        int? selected = QueryEdit(editWindow, EmGetSel) is int packed && packed != -1
            ? ((packed >> 16) & 0xFFFF) - (packed & 0xFFFF)
            : null;
        return new EditTextState(GetTextLength(editWindow), selected, QueryEdit(editWindow, EmGetLimitText));
    }

    /// <summary>Number of characters in a control, or <see langword="null"/> when it did not answer in time.</summary>
    internal static int? GetTextLength(nint window) => QueryEdit(window, WmGetTextLength);

    private static int? QueryEdit(nint editWindow, uint message, nint parameter = 0)
    {
        var delivered = SendMessageTimeout(
            editWindow, message, 0, parameter, SmtoAbortIfHung, EditQueryTimeoutMilliseconds, out var result);
        return delivered != 0 ? unchecked((int)(uint)result) : null;
    }

    /// <summary>
    /// Replaces the selection of an edit control with <paramref name="text"/>, or inserts it at the caret when
    /// nothing is selected. The user can undo it in one step, and the clipboard is not involved. Windows
    /// copies the string into the target process because the message belongs to the system-defined range.
    /// </summary>
    internal static ReplaceSelectionOutcome SendReplaceSelection(nint editWindow, string text)
    {
        const nuint CanBeUndone = 1;

        // The function does not always set an error code when it fails, so an older code is cleared first.
        Marshal.SetLastSystemError(0);
        var delivered = SendMessageTimeoutText(
            editWindow, EmReplaceSel, CanBeUndone, text, SmtoAbortIfHung, ReplaceSelectionTimeoutMilliseconds, out _);
        if (delivered != 0)
            return ReplaceSelectionOutcome.Delivered;

        return Marshal.GetLastPInvokeError() switch
        {
            ErrorAccessDenied => ReplaceSelectionOutcome.AccessDenied,
            ErrorInvalidWindowHandle => ReplaceSelectionOutcome.WindowGone,
            _ => ReplaceSelectionOutcome.NoResponse
        };
    }

    /// <summary>
    /// Tells whether a process runs with administrator rights (an elevated token).
    /// </summary>
    /// <returns>
    /// <see langword="null"/> when the token could not be read, which is what happens for a process that was
    /// elevated under another administrator account.
    /// </returns>
    internal static bool? IsProcessElevated(int processId)
    {
        using var process = OpenProcess(ProcessQueryLimitedInformation, false, (uint)processId);
        if (process.IsInvalid)
            return null;

        var opened = OpenProcessToken(process, TokenQuery, out var token);
        using (token)
        {
            if (!opened || token.IsInvalid)
                return null;

            // TOKEN_ELEVATION is a single DWORD that is non-zero for an elevated token.
            return GetTokenInformation(token, TokenElevationClass, out var isElevated, sizeof(uint), out _)
                ? isElevated != 0
                : null;
        }
    }

    /// <summary>
    /// Tells whether Ctrl, Shift, Alt and both Windows keys are up right now. A key that is still held would
    /// combine with an injected Ctrl+V into a different shortcut.
    /// </summary>
    internal static bool AreModifierKeysUp() =>
        !IsKeyDown(VkControl) && !IsKeyDown(VkShift) && !IsKeyDown(VkMenu)
        && !IsKeyDown(VkLeftWindows) && !IsKeyDown(VkRightWindows);

    /// <summary>
    /// Sends one Ctrl+V to whichever window has the keyboard focus, as a single uninterrupted group of four
    /// events.
    /// </summary>
    /// <returns>
    /// The number of events Windows accepted. Anything but <see cref="InsertionPolicy.CtrlVEventCount"/> is a
    /// failure. Windows does not report input that it drops because the target has higher rights, so that
    /// case must be ruled out before calling.
    /// </returns>
    internal static int SendCtrlV()
    {
        if (!s_inputLayoutIsValid)
            return 0;

        Input[] events =
        [
            KeyEvent(VkControl, keyUp: false),
            KeyEvent(VkV, keyUp: false),
            KeyEvent(VkV, keyUp: true),
            KeyEvent(VkControl, keyUp: true)
        ];
        return (int)SendInput((uint)events.Length, events, Marshal.SizeOf<Input>());
    }

    /// <summary>
    /// Releases the keys that a partly accepted Ctrl+V left pressed, so that Ctrl does not stay down for
    /// whatever the user types next. Keys that VoiceFlow did not press are left alone.
    /// </summary>
    /// <param name="acceptedEvents">The value <see cref="SendCtrlV"/> returned.</param>
    internal static void ReleaseKeysAfterPartialCtrlV(int acceptedEvents)
    {
        var (releaseV, releaseControl) = InsertionPolicy.KeysLeftPressedAfterPartialCtrlV(acceptedEvents);

        var releases = new List<Input>(2);
        if (releaseV)
            releases.Add(KeyEvent(VkV, keyUp: true));
        if (releaseControl)
            releases.Add(KeyEvent(VkControl, keyUp: true));

        if (releases.Count > 0 && s_inputLayoutIsValid)
            SendInput((uint)releases.Count, releases.ToArray(), Marshal.SizeOf<Input>());
    }

    // The most significant bit of the result is set while the key is down.
    private static bool IsKeyDown(ushort virtualKey) => GetAsyncKeyState(virtualKey) < 0;

    private static Input KeyEvent(ushort virtualKey, bool keyUp) => new()
    {
        Type = InputKeyboard,
        Data = new InputUnion
        {
            Keyboard = new KeyboardInput { VirtualKey = virtualKey, Flags = keyUp ? KeyEventKeyUp : 0 }
        }
    };

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetGUIThreadInfo(uint threadId, ref GuiThreadInfo info);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetClassNameW", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetClassName(nint window, [Out] char[] className, int maxCount);

    [DllImport("user32.dll", EntryPoint = "RealGetWindowClassW", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RealGetWindowClass(nint window, [Out] char[] className, uint maxCount);

    // The 32-bit entry point exists in both 32-bit and 64-bit Windows and is enough for the style bits.
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", ExactSpelling = true, SetLastError = true)]
    private static extern int GetWindowLong(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", ExactSpelling = true, SetLastError = true)]
    private static extern nint SendMessageTimeout(
        nint window, uint message, nuint wParam, nint lParam, uint flags, uint timeoutMilliseconds, out nuint result);

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", ExactSpelling = true, SetLastError = true)]
    private static extern nint SendMessageTimeoutText(
        nint window,
        uint message,
        nuint wParam,
        [MarshalAs(UnmanagedType.LPWStr)] string lParam,
        uint flags,
        uint timeoutMilliseconds,
        out nuint result);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, [In] Input[] inputs, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeKernelHandle OpenProcess(
        uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, uint processId);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeKernelHandle process, uint desiredAccess, out SafeKernelHandle token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(
        SafeKernelHandle token, int informationClass, out uint information, uint informationLength, out uint returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint handle);

    /// <summary>A process or token handle that is closed when it is disposed.</summary>
    private sealed class SafeKernelHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public SafeKernelHandle()
            : base(ownsHandle: true)
        {
        }

        protected override bool ReleaseHandle() => CloseHandle(handle);
    }

    // GUITHREADINFO: 72 bytes in a 64-bit process, 48 bytes in a 32-bit process.
    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public int Size;
        public uint Flags;
        public nint Active;
        public nint Focus;
        public nint Capture;
        public nint MenuOwner;
        public nint MoveSize;
        public nint Caret;
        public int CaretLeft;
        public int CaretTop;
        public int CaretRight;
        public int CaretBottom;
    }

    // INPUT and its three union members, declared in full so that the size matches what Windows expects.
    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)]
        public MouseInput Mouse;

        [FieldOffset(0)]
        public KeyboardInput Keyboard;

        [FieldOffset(0)]
        public HardwareInput Hardware;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X;
        public int Y;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HardwareInput
    {
        public uint Message;
        public ushort ParameterLow;
        public ushort ParameterHigh;
    }
}
