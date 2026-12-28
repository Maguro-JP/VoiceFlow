using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;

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

public sealed record ExternalTextTargetSnapshot(
    int ProcessId,
    string ProcessName,
    IntPtr RootWindowHandle,
    int[] RuntimeId,
    int ControlTypeId,
    string ControlTypeName,
    bool IsPassword,
    bool IsEnabled,
    bool SupportsValuePattern,
    bool SupportsTextPattern,
    bool CanSafelyInsert,
    DateTimeOffset CapturedAt);

public sealed record TargetCaptureResult(
    TargetCaptureStatus Status,
    ExternalTextTargetSnapshot? Target,
    string Message);

/// <summary>
/// Captures only the identity and capabilities of the focused UI Automation element.
/// It deliberately never reads the value/text of the user's input control.
/// </summary>
public static class ExternalTextTargetCapture
{
    private const uint GaRoot = 2;
    private const int StateSystemReadonly = 0x40;

    public static TargetCaptureResult CaptureFocusedTarget()
    {
        try
        {
            var element = AutomationElement.FocusedElement;
            if (element is null)
                return new(TargetCaptureStatus.NoFocusedElement, null, "フォーカス中の入力欄を特定できません。");

            var current = element.Current;
            if (current.IsPassword)
                return new(TargetCaptureStatus.ProtectedField, null, "パスワード欄は安全のため対象外です。");

            if (!current.IsEnabled)
                return new(TargetCaptureStatus.ReadOnlyField, null, "無効化された入力欄は対象外です。");

            var supportsValue = element.TryGetCurrentPattern(ValuePattern.Pattern, out var valueObject);
            var supportsText = element.TryGetCurrentPattern(TextPattern.Pattern, out _);
            var isTextControl = current.ControlType == ControlType.Edit
                || current.ControlType == ControlType.Document
                || current.ControlType == ControlType.ComboBox;

            if (!isTextControl || (!supportsValue && !supportsText))
                return new(TargetCaptureStatus.NotEditableTextControl, null, "フォーカス先は対応するテキスト入力欄ではありません。");

            var canSafelyInsert = false;
            if (supportsValue && valueObject is ValuePattern valuePattern)
            {
                if (valuePattern.Current.IsReadOnly)
                    return new(TargetCaptureStatus.ReadOnlyField, null, "読み取り専用の入力欄は対象外です。");

                // ValuePattern exposes whole-value replacement, not caret insertion.
                // It is captured as a capability but is not approved for insertion.
                canSafelyInsert = false;
            }

            if (element.TryGetCurrentPattern(LegacyIAccessiblePattern.Pattern, out var legacyObject)
                && legacyObject is LegacyIAccessiblePattern legacy)
            {
                var isReadOnly = (legacy.Current.State & StateSystemReadonly) != 0;
                if (isReadOnly)
                    return new(TargetCaptureStatus.ReadOnlyField, null, "読み取り専用の入力欄は対象外です.");
            }

            var runtimeId = element.GetRuntimeId();
            var processName = "unknown";
            try
            {
                using var process = Process.GetProcessById(current.ProcessId);
                processName = process.ProcessName;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Process metadata is diagnostic only; the process ID remains authoritative.
            }

            var rootHandle = current.NativeWindowHandle != 0
                ? GetAncestor(new IntPtr(current.NativeWindowHandle), GaRoot)
                : IntPtr.Zero;

            var snapshot = new ExternalTextTargetSnapshot(
                current.ProcessId,
                processName,
                rootHandle,
                runtimeId,
                current.ControlType.Id,
                current.ControlType.ProgrammaticName,
                current.IsPassword,
                current.IsEnabled,
                supportsValue,
                supportsText,
                canSafelyInsert,
                DateTimeOffset.UtcNow);

            return new(TargetCaptureStatus.Captured, snapshot,
                $"入力先を確認しました: {processName} / {current.LocalizedControlType}");
        }
        catch (ElementNotAvailableException)
        {
            return new(TargetCaptureStatus.Unavailable, null, "入力欄が切り替わりました。もう一度実行してください。");
        }
        catch (COMException)
        {
            return new(TargetCaptureStatus.Unavailable, null, "Windows UI Automationから入力欄の情報を取得できません。");
        }
        catch (InvalidOperationException)
        {
            return new(TargetCaptureStatus.Unavailable, null, "現在の入力欄を確認できません。");
        }
    }

    public static bool TryRevalidateFocusedTarget(
        ExternalTextTargetSnapshot snapshot,
        out string reason)
    {
        reason = "元の入力欄が現在もフォーカスされています。";
        try
        {
            var focused = AutomationElement.FocusedElement;
            if (focused is null)
            {
                reason = "フォーカス中の入力欄を再取得できません。";
                return false;
            }

            var current = focused.Current;
            if (current.IsPassword || !current.IsEnabled)
            {
                reason = "入力欄が保護状態または無効状態に変わりました。";
                return false;
            }

            if (current.ProcessId != snapshot.ProcessId)
            {
                reason = "入力先アプリケーションが変わりました。";
                return false;
            }

            if (current.ControlType.Id != snapshot.ControlTypeId)
            {
                reason = "入力欄の種類が変わりました。";
                return false;
            }

            if (focused.TryGetCurrentPattern(ValuePattern.Pattern, out var valueObject)
                && valueObject is ValuePattern valuePattern
                && valuePattern.Current.IsReadOnly)
            {
                reason = "入力欄が読み取り専用に変わりました。";
                return false;
            }

            if (focused.TryGetCurrentPattern(LegacyIAccessiblePattern.Pattern, out var legacyObject)
                && legacyObject is LegacyIAccessiblePattern legacy
                && (legacy.Current.State & StateSystemReadonly) != 0)
            {
                reason = "入力欄が読み取り専用に変わりました。";
                return false;
            }

            var currentRoot = current.NativeWindowHandle != 0
                ? GetAncestor(new IntPtr(current.NativeWindowHandle), GaRoot)
                : IntPtr.Zero;
            if (snapshot.RootWindowHandle != IntPtr.Zero && currentRoot != snapshot.RootWindowHandle)
            {
                reason = "入力先ウィンドウが変わりました。";
                return false;
            }

            var runtimeId = focused.GetRuntimeId();
            if (!snapshot.RuntimeId.SequenceEqual(runtimeId))
            {
                reason = "フォーカス先の入力欄が変わりました。";
                return false;
            }

            return true;
        }
        catch (ElementNotAvailableException)
        {
            reason = "元の入力欄が閉じられたか、再取得できません。";
            return false;
        }
        catch (COMException)
        {
            reason = "入力欄の安全性を再確認できません。";
            return false;
        }
        catch (InvalidOperationException)
        {
            reason = "入力欄の状態を再確認できません。";
            return false;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
}