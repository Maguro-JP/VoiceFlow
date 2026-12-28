using System.Runtime.InteropServices;
using System.Windows;

namespace VoiceFlow.WindowsHost;

public enum TextInsertionStatus
{
    InsertedAndClipboardRestored,
    InsertedClipboardChanged,
    UnsupportedTarget,
    TargetChanged,
    ClipboardUnavailable,
    PasteFailed,
    ClipboardRestoreFailed
}

public sealed record TextInsertionResult(
    bool Success,
    TextInsertionStatus Status,
    string Message);

/// <summary>
/// Conservative insertion adapter for verified native Win32 Edit/RichEdit controls only.
/// It uses synchronous WM_PASTE so the target consumes the clipboard before restoration.
/// Browser, Electron, custom WPF/WinUI, secure, and unknown controls remain copy-only.
/// </summary>
public static class TextInsertionService
{
    private const uint WmPaste = 0x0302;
    private const uint SmtoBlock = 0x0001;
    private const uint SmtoAbortIfHung = 0x0002;
    private const uint PasteTimeoutMs = 1500;

    public static TextInsertionResult PasteIntoCapturedTarget(
        ExternalTextTargetSnapshot target,
        string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return new(false, TextInsertionStatus.PasteFailed, "挿入するテキストがありません。");

        if (!target.CanSafelyInsert
            || target.ElementWindowHandle == IntPtr.Zero
            || !IsSupportedNativeEditClass(target.WindowClassName))
            return new(false, TextInsertionStatus.UnsupportedTarget,
                "この入力欄は安全な直接挿入に未対応です。認識結果をコピーして利用してください。");

        if (Application.Current?.Dispatcher.CheckAccess() != true)
            return new(false, TextInsertionStatus.ClipboardUnavailable,
                "クリップボード操作を実行できるUIスレッドではありません。");

        if (!ExternalTextTargetCapture.TryRevalidateFocusedTarget(target, out var reason))
            return new(false, TextInsertionStatus.TargetChanged,
                $"入力先を再確認できません: {reason}");

        if (!IsWindow(target.ElementWindowHandle))
            return new(false, TextInsertionStatus.TargetChanged, "元の入力欄が閉じられています。");

        GetWindowThreadProcessId(target.ElementWindowHandle, out var processId);
        if (processId != (uint)target.ProcessId)
            return new(false, TextInsertionStatus.TargetChanged, "入力欄の所有プロセスが変わりました。");

        IDataObject? clipboardBackup;
        try
        {
            clipboardBackup = Clipboard.GetDataObject();
        }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException)
        {
            return new(false, TextInsertionStatus.ClipboardUnavailable,
                $"クリップボードを退避できません: {ex.Message}");
        }

        try
        {
            Clipboard.SetText(text, TextDataFormat.UnicodeText);
        }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException)
        {
            return new(false, TextInsertionStatus.ClipboardUnavailable,
                $"認識結果をクリップボードに設定できません: {ex.Message}");
        }

        var sequenceAfterWrite = GetClipboardSequenceNumber();

        if (!ExternalTextTargetCapture.TryRevalidateFocusedTarget(target, out reason))
        {
            var restored = TryRestoreClipboard(clipboardBackup, text, sequenceAfterWrite);
            return new(false, restored ? TextInsertionStatus.TargetChanged : TextInsertionStatus.ClipboardRestoreFailed,
                restored
                    ? $"貼り付け直前に入力先が変わりました: {reason}"
                    : $"入力先が変わり、クリップボードも安全に復元できませんでした: {reason}");
        }

        // Recheck the HWND owner and class immediately before crossing the process
        // boundary. UIA identity checks alone do not protect against HWND reuse.
        if (!IsCapturedNativeWindowValid(target))
        {
            var restored = TryRestoreClipboard(clipboardBackup, text, sequenceAfterWrite);
            return new(false, restored ? TextInsertionStatus.TargetChanged : TextInsertionStatus.ClipboardRestoreFailed,
                restored
                    ? "貼り付け直前に入力欄のウィンドウ識別情報が変わりました。"
                    : "入力欄の識別情報が変わり、クリップボードも安全に復元できませんでした。");
        }

        var sendResult = SendMessageTimeout(
            target.ElementWindowHandle,
            WmPaste,
            UIntPtr.Zero,
            IntPtr.Zero,
            SmtoBlock | SmtoAbortIfHung,
            PasteTimeoutMs,
            out _);

        if (sendResult == IntPtr.Zero)
        {
            var restored = TryRestoreClipboard(clipboardBackup, text, sequenceAfterWrite);
            return new(false, restored ? TextInsertionStatus.PasteFailed : TextInsertionStatus.ClipboardRestoreFailed,
                restored
                    ? "入力欄が貼り付け要求に応答しませんでした。"
                    : "貼り付けに失敗し、クリップボードも安全に復元できませんでした。");
        }

        if (TryRestoreClipboard(clipboardBackup, text, sequenceAfterWrite))
            return new(true, TextInsertionStatus.InsertedAndClipboardRestored,
                "元の入力欄に挿入し、クリップボードも復元しました。");

        return new(true, TextInsertionStatus.InsertedClipboardChanged,
            "入力欄には挿入しました。処理中にクリップボードが変更されたため、他のアプリのコピー内容を保護して復元は行いませんでした。");
    }

    private static bool IsCapturedNativeWindowValid(ExternalTextTargetSnapshot target)
    {
        var hwnd = target.ElementWindowHandle;
        if (hwnd == IntPtr.Zero || !IsWindow(hwnd))
            return false;

        GetWindowThreadProcessId(hwnd, out var processId);
        if (processId != (uint)target.ProcessId)
            return false;

        var className = new System.Text.StringBuilder(256);
        var length = GetClassName(hwnd, className, className.Capacity);
        return length > 0
            && string.Equals(className.ToString(), target.WindowClassName, StringComparison.Ordinal)
            && IsSupportedNativeEditClass(className.ToString());
    }

    private static bool IsSupportedNativeEditClass(string className) =>
        className.Equals("Edit", StringComparison.OrdinalIgnoreCase)
        || className.Equals("RichEdit20W", StringComparison.OrdinalIgnoreCase)
        || className.Equals("RICHEDIT50W", StringComparison.OrdinalIgnoreCase)
        || className.Equals("RICHEDIT50WPT", StringComparison.OrdinalIgnoreCase);

    private static bool TryRestoreClipboard(IDataObject? backup, string expectedText, uint expectedSequence)
    {
        try
        {
            if (GetClipboardSequenceNumber() != expectedSequence)
                return false;

            if (!Clipboard.ContainsText(TextDataFormat.UnicodeText)
                || !string.Equals(Clipboard.GetText(TextDataFormat.UnicodeText), expectedText, StringComparison.Ordinal)
                || GetClipboardSequenceNumber() != expectedSequence)
                return false;

            if (backup is null)
                Clipboard.Clear();
            else
                Clipboard.SetDataObject(backup, copy: true);

            return true;
        }
        catch (Exception ex) when (ex is ExternalException or InvalidOperationException)
        {
            return false;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int GetClassName(IntPtr hwnd, System.Text.StringBuilder className, int maxCount);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SendMessageTimeout(
        IntPtr hwnd,
        uint message,
        UIntPtr wParam,
        IntPtr lParam,
        uint flags,
        uint timeout,
        out UIntPtr result);
}