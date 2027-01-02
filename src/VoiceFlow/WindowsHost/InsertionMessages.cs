using VoiceFlow.Insertion;

namespace VoiceFlow.WindowsHost;

/// <summary>
/// The wording shown to the user about the input target, the insertion and the clipboard, kept in one place
/// so that it stays consistent. Each message states what happened in one short sentence and is meant to be
/// shown as it is; the screen that shows it adds the next step it offers (usually the copy button).
/// </summary>
internal static class InsertionMessages
{
    internal const string CaptureUnavailable = "入力先を確認できませんでした。";
    internal const string TargetStillFocused = "元の入力欄が選ばれたままです。";
    internal const string TargetChanged = "入力先が変わりました。";

    internal const string Inserted = "入力欄に挿入しました。";

    // Ctrl+V gives no confirmation, so this says "sent" and not "inserted".
    internal const string PasteSent = "貼り付けを送信しました。";

    internal const string NothingToInsert = "挿入する文章がありません。";
    internal const string UnsupportedTarget = "この入力欄には挿入できません。";
    internal const string NotInsertedTargetChanged = "入力先が変わったため、挿入しませんでした。";
    internal const string ModifiersHeld = "Ctrl・Shift・Alt・Windows キーのいずれかが押されたままのため、貼り付けを中止しました。";
    internal const string ClipboardNotSaved = "今のクリップボードの内容を残せないため、挿入を中止しました。";
    internal const string ClipboardNotWritten = "クリップボードを使用できないため、挿入を中止しました。";
    internal const string ClipboardChanged = "クリップボードが変更されたため、挿入を中止しました。";
    internal const string SendFailed = "貼り付けを送信できませんでした。";
    internal const string InsertionRefused = "入力欄に挿入できませんでした。";
    internal const string TooLong = "入力欄の文字数の上限を超えるため、挿入しませんでした。";
    internal const string InsertedIncompletely = "文章の一部が入力欄に入らなかった可能性があります。入力欄を確認してください。";
    internal const string NoResponse = "入力欄から応答がありません。文章が入ったか確認してください。";
    internal const string Busy = "前の挿入を処理中です。少し待ってからもう一度お試しください。";
    internal const string WrongThread = "挿入を実行できませんでした。";

    internal const string CopyFailed = "クリップボードにコピーできませんでした。少し待ってからもう一度お試しください。";
    internal const string NothingToCopy = "コピーする文章がありません。";

    /// <summary>Message for a target that was identified and can be inserted into.</summary>
    internal static string TargetConfirmed(string processName) => $"入力先を確認しました（{processName}）。";

    /// <summary>Message that explains why the focused control is not inserted into.</summary>
    internal static string ForBlockedTarget(InsertionBlockReason reason) => reason switch
    {
        InsertionBlockReason.Protected => "パスワード欄には挿入しません。",
        InsertionBlockReason.Elevated => "管理者として実行中のアプリには挿入できません。",
        InsertionBlockReason.ReadOnly => "読み取り専用の欄には挿入できません。",
        InsertionBlockReason.Disabled => "入力できない状態の欄には挿入できません。",
        InsertionBlockReason.NoFocusedElement => "入力欄が選ばれていません。",
        InsertionBlockReason.NotEditable => "文字を入力する欄が選ばれていません。",
        InsertionBlockReason.OwnWindow => "VoiceFlow の画面には挿入しません。",
        InsertionBlockReason.Unsupported => "この入力欄への自動挿入には対応していません。",
        _ => CaptureUnavailable
    };

    /// <summary>Message that tells what became of the clipboard content VoiceFlow set aside for a paste.</summary>
    internal static string ForClipboardRestore(ClipboardRestoreOutcome outcome) => outcome switch
    {
        ClipboardRestoreOutcome.NothingToRestore => "クリップボードを元の空の状態に戻しました。",
        ClipboardRestoreOutcome.Restored => "クリップボードを元に戻しました。",
        ClipboardRestoreOutcome.RestoredPartially => "クリップボードは主な形式だけ復元しました。",
        ClipboardRestoreOutcome.LeftUserChange => "クリップボードは新しくコピーされた内容のままにしました。",
        _ => "元のクリップボードの内容を戻せませんでした。"
    };

    /// <summary>
    /// Adds a note about the clipboard to a failure message, but only when the user's earlier clipboard
    /// content did not come back completely. A clean restore needs no mention.
    /// </summary>
    internal static string WithClipboardNote(string message, ClipboardRestoreOutcome outcome) =>
        outcome is ClipboardRestoreOutcome.RestoredPartially or ClipboardRestoreOutcome.Failed
            ? $"{message}{ForClipboardRestore(outcome)}"
            : message;
}
