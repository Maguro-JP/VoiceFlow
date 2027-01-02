using System.ComponentModel;
using System.Runtime.InteropServices;
using static VoiceFlow.E2E.NativeMethods;

namespace VoiceFlow.E2E.Targets;

/// <summary>
/// A plain Win32 top-level window with one child EDIT control, created through CreateWindowExW.
/// This is the kind of input field that classic Windows programs and dialogs use.
/// </summary>
internal sealed class NativeEditWindow : IDisposable
{
    private const string ClassName = "VoiceFlowE2ENativeHost";
    private const int EditControlId = 100;

    // Referenced from native code for as long as the window class exists, so it must not be collected.
    private readonly WindowProcedure _windowProcedure;
    private readonly IntPtr _instance;
    private bool _disposed;

    public NativeEditWindow(int left, int top)
    {
        _windowProcedure = HandleMessage;
        _instance = GetModuleHandleW(null);

        var windowClass = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_windowProcedure),
            hInstance = _instance,
            hCursor = LoadCursorW(IntPtr.Zero, new IntPtr(IDC_ARROW)),
            hbrBackground = new IntPtr(COLOR_WINDOW + 1),
            lpszClassName = ClassName
        };
        if (RegisterClassExW(ref windowClass) == 0)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "The window class for the Win32 target could not be registered.");

        Handle = CreateWindowExW(
            0, ClassName, TargetHost.TitlePrefix + "Win32 EDIT", WS_OVERLAPPEDWINDOW,
            left, top, 440, 110, IntPtr.Zero, IntPtr.Zero, _instance, IntPtr.Zero);
        if (Handle == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "The Win32 target window could not be created.");

        EditHandle = CreateWindowExW(
            WS_EX_CLIENTEDGE, "EDIT", "", WS_CHILD | WS_VISIBLE | WS_TABSTOP | ES_AUTOHSCROLL,
            12, 14, 396, 26, Handle, new IntPtr(EditControlId), _instance, IntPtr.Zero);
        if (EditHandle == IntPtr.Zero)
            throw new Win32Exception(Marshal.GetLastWin32Error(), "The Win32 EDIT control could not be created.");

        ShowWindow(Handle, SW_SHOWNOACTIVATE);

        Edit = new TargetControl
        {
            Name = "Win32 EDIT",
            TopLevel = Handle,
            FocusWindow = EditHandle,
            SetText = text => SendMessage(EditHandle, WM_SETTEXT, IntPtr.Zero, text),
            ReadText = ReadEditText,
            Focus = () => SetFocus(EditHandle),
            HasFocus = () => GetFocus() == EditHandle,
            PlaceCaret = index => SendMessage(EditHandle, EM_SETSEL, new IntPtr(index), new IntPtr(index)),
            Selection = ReadSelection
        };
    }

    public IntPtr Handle { get; }

    public IntPtr EditHandle { get; }

    public TargetControl Edit { get; }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        DestroyWindow(Handle);
        UnregisterClassW(ClassName, _instance);
    }

    private IntPtr HandleMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam)
    {
        // The frame itself has nothing to type into; hand the keyboard to the edit control.
        if (message == WM_SETFOCUS && EditHandle != IntPtr.Zero)
        {
            SetFocus(EditHandle);
            return IntPtr.Zero;
        }

        return DefWindowProcW(window, message, wParam, lParam);
    }

    private string ReadEditText()
    {
        var buffer = new char[GetWindowTextLengthW(EditHandle) + 1];
        var length = GetWindowTextW(EditHandle, buffer, buffer.Length);
        return new string(buffer, 0, Math.Max(0, length));
    }

    private (int Start, int Length) ReadSelection()
    {
        // Without output pointers EM_GETSEL returns the start in the low word and the end in the high word.
        var packed = SendMessage(EditHandle, EM_GETSEL, IntPtr.Zero, IntPtr.Zero).ToInt64();
        var start = (int)(packed & 0xFFFF);
        var end = (int)((packed >> 16) & 0xFFFF);
        return (start, end - start);
    }
}
