using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace VoiceFlow.WindowsHost;

/// <summary>
/// Registers the system-wide shortcut that starts and stops a dictation. Windows gives a combination to one
/// application only, so the first free one of a short list is used.
/// </summary>
internal sealed class GlobalHotKeyService : IDisposable
{
    private const int HotKeyId = 0x5646;
    private const int WmHotKey = 0x0312;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModNoRepeat = 0x4000;
    private const uint VkSpace = 0x20;
    private const uint VkF9 = 0x78;

    private static readonly (string Name, uint Modifiers, uint Key)[] Candidates =
    [
        (PreferredName, ModControl | ModShift, VkSpace),
        ("Ctrl+Alt+Space", ModControl | ModAlt, VkSpace),
        ("Ctrl+Shift+F9", ModControl | ModShift, VkF9)
    ];

    internal const string PreferredName = "Ctrl+Shift+Space";

    private readonly IntPtr _windowHandle;
    private readonly HwndSource _source;
    private readonly Action _activate;

    /// <summary>The combination in use, or null when other applications hold all of them.</summary>
    public string? DisplayName { get; private set; }

    public GlobalHotKeyService(System.Windows.Window window, Action activate)
    {
        _activate = activate;
        _windowHandle = new WindowInteropHelper(window).Handle;
        _source = HwndSource.FromHwnd(_windowHandle)
            ?? throw new InvalidOperationException("Unable to access the VoiceFlow window message source.");
        _source.AddHook(WindowProc);
        DisplayName = Candidates
            .FirstOrDefault(candidate =>
                RegisterHotKey(_windowHandle, HotKeyId, candidate.Modifiers | ModNoRepeat, candidate.Key))
            .Name;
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
        if (DisplayName is not null)
        {
            UnregisterHotKey(_windowHandle, HotKeyId);
            DisplayName = null;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
