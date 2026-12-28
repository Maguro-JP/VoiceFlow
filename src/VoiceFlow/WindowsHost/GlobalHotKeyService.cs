using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace VoiceFlow.WindowsHost;

/// <summary>Registers Ctrl+Shift+Space for system-wide VoiceFlow activation.</summary>
internal sealed class GlobalHotKeyService : IDisposable
{
    private const int HotKeyId = 0x5646;
    private const int WmHotKey = 0x0312;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModNoRepeat = 0x4000;
    private const uint VkSpace = 0x20;

    private readonly IntPtr _windowHandle;
    private readonly HwndSource _source;
    private readonly Action _activate;
    private bool _registered;

    public bool IsRegistered => _registered;

    public GlobalHotKeyService(System.Windows.Window window, Action activate)
    {
        _activate = activate;
        _windowHandle = new WindowInteropHelper(window).Handle;
        _source = HwndSource.FromHwnd(_windowHandle)
            ?? throw new InvalidOperationException("Unable to access the VoiceFlow window message source.");
        _source.AddHook(WindowProc);
        _registered = RegisterHotKey(_windowHandle, HotKeyId, ModControl | ModShift | ModNoRepeat, VkSpace);
    }

    private IntPtr WindowProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WmHotKey && wParam.ToInt32() == HotKeyId)
        {
            handled = true;
            _activate();
        }

        return IntPtr.Zero;
    }

    public void Dispose()
    {
        _source.RemoveHook(WindowProc);
        if (_registered)
        {
            UnregisterHotKey(_windowHandle, HotKeyId);
            _registered = false;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
