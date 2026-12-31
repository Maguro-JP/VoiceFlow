# VoiceFlow

作業前に必ず読む: `docs/decisions.md`、`docs/PRODUCT_SPEC.md`、`.worklog/` の最新分（手元にある場合）。

- 応答は日本語、です・ます調。コードとコード内コメントは英語。
- 決めたことは、その場で `docs/decisions.md` に追記する。

## 構成

- `src/VoiceFlow`: Windows 専用の WPF 本体。画面、マイク、トレイ、挿入。
- `src/VoiceFlow.Core`: 認識の中核。Windows 専用 API を入れない。
- `src/VoiceFlow.SDK`: 他アプリ向けクライアント。.NET 8 のまま保つ。
- `tests/VoiceFlow.Core.Tests`: 自動テスト。

## 確認

- `dotnet build VoiceFlow.sln` と `dotnet test tests/VoiceFlow.Core.Tests` を通す。
- Linux でも通る。ただし Microsoft 配布の SDK が必要（Ubuntu のパッケージには WPF 用の部品が無い）。
- Linux での成功を Windows での動作確認として書かない。

## 作法

- UI スレッドで待ち合わせ（`.Result`、`.Wait()`）をしない。認識処理はスレッドプールで動かす。
- 確信が持てない入力先には挿入しない。コピーに切り替える。
- 音声と認識結果を外部に送らない。モデルを自動でダウンロードしない。
