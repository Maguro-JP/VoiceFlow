using VoiceFlow.Recognition;

namespace VoiceFlow.WindowsHost;

/// <summary>What the user can open from an error message with one click.</summary>
internal enum UserErrorAction
{
    None,
    OpenSettings,
    OpenMicrophonePrivacy,
    OpenRuntimeDownload
}

/// <summary>
/// A failure in words for the user: what happened and what to do next. Messages in VoiceFlow.Core stay
/// English because SDK clients receive them, so this is the one place that translates them.
/// </summary>
/// <param name="Reason">Name for the diagnostic event log.</param>
/// <param name="Message">User-facing text.</param>
/// <param name="Action">What to offer next to the message.</param>
internal sealed record UserError(string Reason, string Message, UserErrorAction Action = UserErrorAction.None)
{
    internal const string MicrophonePrivacyUri = "ms-settings:privacy-microphone";
    internal const string RuntimeDownloadUri = "https://aka.ms/vc14/vc_redist.x64.exe";

    // The exception's own text is English and technical. It is in the error log.
    private const string TryAgain = "もう一度お試しください。続く場合は VoiceFlow を起動し直してください。";

    internal string? ActionLabel => Action switch
    {
        UserErrorAction.OpenSettings => "設定を開く",
        UserErrorAction.OpenMicrophonePrivacy => "マイクの設定を開く",
        UserErrorAction.OpenRuntimeDownload => "ダウンロードする",
        _ => null
    };

    /// <summary>Describes a failure to start, or to finish, a dictation.</summary>
    /// <param name="exception">The failure.</param>
    /// <param name="whatFailed">Sentence for failures without a known reason.</param>
    /// <param name="engine">The engine selection at this moment.</param>
    internal static UserError From(Exception exception, string whatFailed, EngineSelection engine)
    {
        if (exception is not VoiceFlowRecognitionException { Reason: var reason })
            return new("Other", $"{whatFailed}{TryAgain}");

        return reason switch
        {
            VoiceFlowErrorReason.SessionBusy => new(
                reason.ToString(), "ほかのアプリが音声入力を使用中です。終わるのを待つか、通知領域の VoiceFlow のメニューから止めてください。"),
            VoiceFlowErrorReason.EngineUnavailable when engine is { ModelFileFound: false, WhisperRuntimeSupported: true } => new(
                reason.ToString(), "音声モデルが未導入です。設定からダウンロードしてください（約488MB）。", UserErrorAction.OpenSettings),
            VoiceFlowErrorReason.EngineUnavailable => new(
                reason.ToString(),
                "日本語を認識できる音声認識が見つかりません。設定で必要な環境を確認してください。",
                UserErrorAction.OpenSettings),
            VoiceFlowErrorReason.ModelInvalid => new(
                reason.ToString(),
                "音声モデルのファイルが壊れているか、対応していないものです。設定からダウンロードし直してください。",
                UserErrorAction.OpenSettings),
            VoiceFlowErrorReason.WhisperRuntimeMissing => new(
                reason.ToString(),
                "Whisper の実行に必要な Microsoft Visual C++ 再頒布可能パッケージ (x64) を読み込めません。最新版をインストールしてから VoiceFlow を起動し直してください。",
                UserErrorAction.OpenRuntimeDownload),
            VoiceFlowErrorReason.MicrophoneUnavailable => new(
                reason.ToString(),
                "マイクを使えません。マイクの接続と、設定 > プライバシーとセキュリティ > マイク でデスクトップ アプリの利用が許可されているかを確認してください。",
                UserErrorAction.OpenMicrophonePrivacy),
            _ => new(reason.ToString(), $"{whatFailed}{TryAgain}")
        };
    }
}
