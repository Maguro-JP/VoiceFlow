using System.Runtime.InteropServices;
using static VoiceFlow.E2E.NativeMethods;

namespace VoiceFlow.E2E;

/// <summary>A key combination in the form the app reports it, for example "Ctrl+Shift+Space".</summary>
internal sealed record HotKey(string DisplayName, IReadOnlyList<ushort> Modifiers, ushort Key)
{
    public static HotKey Parse(string displayName)
    {
        var tokens = displayName.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length < 2)
            throw new FormatException($"'{displayName}' is not a key combination with a modifier.");

        return new HotKey(displayName, tokens[..^1].Select(ModifierCode).ToArray(), KeyCode(tokens[^1]));
    }

    private static ushort ModifierCode(string name) => name.ToUpperInvariant() switch
    {
        "CTRL" or "CONTROL" => VK_CONTROL,
        "SHIFT" => VK_SHIFT,
        "ALT" => VK_MENU,
        "WIN" => VK_LWIN,
        _ => throw new FormatException($"'{name}' is not a known modifier key.")
    };

    private static ushort KeyCode(string name)
    {
        var upper = name.ToUpperInvariant();
        if (upper == "SPACE")
            return VK_SPACE;
        if (upper.Length >= 2 && upper[0] == 'F' && int.TryParse(upper[1..], out var number) && number is >= 1 and <= 24)
            return (ushort)(VK_F1 + number - 1);
        if (upper.Length == 1 && upper[0] is (>= 'A' and <= 'Z') or (>= '0' and <= '9'))
            return upper[0];
        throw new FormatException($"'{name}' is not a known key.");
    }
}

/// <summary>Presses keys through SendInput, the same path a physical keyboard takes.</summary>
internal static class KeyboardInput
{
    private static readonly ushort[] AllModifiers = [VK_CONTROL, VK_SHIFT, VK_MENU, VK_LWIN, VK_RWIN];

    /// <summary>
    /// Modifiers down, key down, key up, modifiers up, as one uninterrupted batch.
    /// Returns only after every key reads as released again.
    /// </summary>
    public static void Press(HotKey hotKey)
    {
        // A modifier that is still held would turn the shortcut into a different combination.
        EnsureReleased(AllModifiers, "before the shortcut was pressed");

        var keys = hotKey.Modifiers.Append(hotKey.Key).ToArray();
        var batch = keys.Select(key => KeyEvent(key, release: false))
            .Concat(Enumerable.Reverse(keys).Select(key => KeyEvent(key, release: true)))
            .ToArray();
        Send(batch);
        EnsureReleased(keys, $"after {hotKey.DisplayName} was pressed");
    }

    public static void Tap(ushort key)
    {
        Send([KeyEvent(key, release: false), KeyEvent(key, release: true)]);
        EnsureReleased([key], "after a key was tapped");
    }

    /// <summary>Two complete Alt taps. Windows re-enables SetForegroundWindow when Alt is pressed.</summary>
    public static void TapAltTwice()
    {
        // The second tap closes the menu mode that a single Alt tap opens in the window that receives it.
        Send(
        [
            KeyEvent(VK_MENU, release: false), KeyEvent(VK_MENU, release: true),
            KeyEvent(VK_MENU, release: false), KeyEvent(VK_MENU, release: true)
        ]);
    }

    /// <summary>A left click at a screen position given in physical pixels.</summary>
    public static void ClickAt(POINT point)
    {
        if (!SetCursorPos(point.X, point.Y))
            throw new ScenarioFailure($"The pointer could not be moved (Win32 error {Marshal.GetLastWin32Error()}).");

        Send(
        [
            new INPUT { type = INPUT_MOUSE, U = new InputUnion { mi = new MOUSEINPUT { dwFlags = MOUSEEVENTF_LEFTDOWN } } },
            new INPUT { type = INPUT_MOUSE, U = new InputUnion { mi = new MOUSEINPUT { dwFlags = MOUSEEVENTF_LEFTUP } } }
        ]);
    }

    private static INPUT KeyEvent(ushort key, bool release)
    {
        var flags = release ? KEYEVENTF_KEYUP : 0;
        if (key is VK_LWIN or VK_RWIN)
            flags |= KEYEVENTF_EXTENDEDKEY;

        return new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = key,
                    wScan = (ushort)MapVirtualKeyW(key, MAPVK_VK_TO_VSC),
                    dwFlags = flags
                }
            }
        };
    }

    private static void Send(INPUT[] batch)
    {
        var accepted = SendInput((uint)batch.Length, batch, Marshal.SizeOf<INPUT>());
        if (accepted == batch.Length)
            return;

        var error = Marshal.GetLastWin32Error();
        ReleaseKeys(batch.Where(input => input.type == INPUT_KEYBOARD).Select(input => input.U.ki.wVk).Distinct().ToArray());
        throw new ScenarioFailure(
            $"Windows accepted {accepted} of {batch.Length} input events (Win32 error {error}). " +
            "Another program may be blocking synthetic input.");
    }

    private static void EnsureReleased(IReadOnlyCollection<ushort> keys, string when)
    {
        if (Wait.Until(() => keys.All(IsReleased), Timeouts.KeysReleased))
            return;

        // Never leave a key held down: release what still reads as pressed, then look once more.
        ReleaseKeys(keys.Where(key => !IsReleased(key)).ToArray());
        if (Wait.Until(() => keys.All(IsReleased), Timeouts.KeysReleased))
            return;

        var held = string.Join(", ", keys.Where(key => !IsReleased(key)).Select(key => $"0x{key:X2}"));
        throw new ScenarioFailure($"Keys were still held down {when}: virtual keys {held}.");
    }

    private static void ReleaseKeys(ushort[] keys)
    {
        if (keys.Length == 0)
            return;

        var batch = keys.Select(key => KeyEvent(key, release: true)).ToArray();
        _ = SendInput((uint)batch.Length, batch, Marshal.SizeOf<INPUT>());
    }

    private static bool IsReleased(ushort key) => (GetAsyncKeyState(key) & 0x8000) == 0;
}
