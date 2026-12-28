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
/// Captures only the identity and capabilities of a focused UI Automation text control.
/// It deliberately never reads the value/text of the user's input control.
/// </summary>
public static class ExternalTextTargetCapture
{
    private const uint GaRoot = 2;
    private const int StateSystemReadonly = 0x40;
    private const int MaxAncestorDepth = 8;

    public static TargetCaptureResult CaptureFocusedTarget()
    {
        try
        {
            var search = FindFocusedTextElement();
            if (search.Status != TargetCaptureStatus.Captured || search.Element is null)
                return new(search.Status, null, search.Message);

            var element = search.Element;
            var current = element.Current;
            var supportsValue = element.TryGetCurrentPattern(ValuePattern.Pattern, out var valueObject);
            var supportsText = element.TryGetCurrentPattern(TextPattern.Pattern, out _);

            if (supportsValue && valueObject is ValuePattern valuePattern && valuePattern.Current.IsReadOnly)
                return new(TargetCaptureStatus.ReadOnlyField, null, "読み取り専用の入力欄は対象外です。");

            if (IsLegacyReadOnly(element))
                return new(TargetCaptureStatus.ReadOnlyField, null, "読み取り専用の入力欄は対象外です。");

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
                false, // ValuePattern.SetValue replaces the entire value; no caret-safe insertion is implemented yet.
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
            var search = FindFocusedTextElement();
            if (search.Status != TargetCaptureStatus.Captured || search.Element is null)
            {
                reason = search.Message;
                return false;
            }

            var focused = search.Element;
            var current = focused.Current;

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

            if (IsLegacyReadOnly(focused)
                || (focused.TryGetCurrentPattern(ValuePattern.Pattern, out var valueObject)
                    && valueObject is ValuePattern valuePattern
                    && valuePattern.Current.IsReadOnly))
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

    private static (TargetCaptureStatus Status, AutomationElement? Element, string Message) FindFocusedTextElement()
    {
        var focused = AutomationElement.FocusedElement;
        if (focused is null)
            return (TargetCaptureStatus.NoFocusedElement, null, "フォーカス中の入力欄を特定できません。");

        var focusedProcessId = focused.Current.ProcessId;
        var candidate = focused;
        for (var depth = 0; depth < MaxAncestorDepth && candidate is not null; depth++)
        {
            var current = candidate.Current;
            if (current.ProcessId != focusedProcessId)
                break;

            if (current.IsPassword)
                return (TargetCaptureStatus.ProtectedField, null, "パスワード欄は安全のため対象外です。");

            if (!current.IsEnabled)
                return (TargetCaptureStatus.ReadOnlyField, null, "無効化された入力欄は対象外です。");

            var isTextControl = current.ControlType == ControlType.Edit
                || current.ControlType == ControlType.Document
                || current.ControlType == ControlType.ComboBox;
            if (isTextControl
                && (candidate.TryGetCurrentPattern(ValuePattern.Pattern, out _)
                    || candidate.TryGetCurrentPattern(TextPattern.Pattern, out _)))
            {
                return (TargetCaptureStatus.Captured, candidate, "入力先を特定しました。");
            }

            candidate = TreeWalker.ControlViewWalker.GetParent(candidate);
        }

        return (TargetCaptureStatus.NotEditableTextControl, null, "フォーカス先から対応するテキスト入力欄を特定できません。");
    }

    private static bool IsLegacyReadOnly(AutomationElement element) =>
        element.TryGetCurrentPattern(LegacyIAccessiblePattern.Pattern, out var legacyObject)
        && legacyObject is LegacyIAccessiblePattern legacy
        && (legacy.Current.State & StateSystemReadonly) != 0;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
}