namespace VoiceFlow.E2E.Targets;

/// <summary>
/// One input control of the driver that a dictation can be aimed at. Every delegate runs on the thread
/// that owns the driver's windows; <see cref="TargetHost"/> takes care of that.
/// </summary>
internal sealed class TargetControl
{
    /// <summary>Name used in messages.</summary>
    public required string Name { get; init; }

    /// <summary>The top-level window that has to be the foreground window.</summary>
    public required IntPtr TopLevel { get; init; }

    /// <summary>The window that has to hold the Win32 keyboard focus while the control is focused.</summary>
    public required IntPtr FocusWindow { get; init; }

    public required Action<string> SetText { get; init; }

    public required Func<string> ReadText { get; init; }

    /// <summary>Gives the control the keyboard focus inside its window.</summary>
    public required Action Focus { get; init; }

    /// <summary>Whether the control's own framework considers it focused.</summary>
    public required Func<bool> HasFocus { get; init; }

    /// <summary>Puts the caret at a character index without selecting anything. Null when the control has no caret to place.</summary>
    public Action<int>? PlaceCaret { get; init; }

    /// <summary>Current selection start and length, to confirm where the caret is.</summary>
    public Func<(int Start, int Length)>? Selection { get; init; }
}
