# 決定の記録

日付は日本時間（JST）。古くなった行は消さず「置き換え済み」と印を付ける。

| 日付 | 決めたこと | 理由 | 触る場所 |
|---|---|---|---|
| 2027-01-01 | 本体を .NET 10 に上げる。VoiceFlow.SDK は .NET 8 のまま | Whisper.net 1.9.6 は .NET 8 用の部品を持たず、Linux の .NET 8 では文字起こし時にライブラリの読み込みに失敗した。.NET 8 は 2026-11-10 にサポート終了。SDK は既存アプリから参照できるよう据え置く。見送った案: Whisper.net を旧版に下げる | 各 csproj の TargetFramework |
| 2027-01-01 | 認識の中核を VoiceFlow.Core に分ける | Windows 専用の処理と切り離すと、どの OS でも自動テストできる | src/VoiceFlow.Core |
| 2027-01-01 | 録音は一時ファイルに書かずメモリに置く | 異常終了しても音声がディスクに残らない | MicrophoneRecorder.cs |
| 2027-01-01 | ほぼ無音の録音は Whisper に渡さず、空の結果にする | Whisper は無音に対して定型句を作り出すことがある。小さな声が消える場合は値を下げる | WhisperRecognitionEngine.cs の SilencePeak |
| 2027-01-01 | 文字起こしの待ち時間は SDK 側で既定10分とし、通常の要求（20秒）と分ける | 長い録音の確定は数分かかることがある | VoiceFlowClient.cs の transcriptionTimeout |
| 2027-01-01 | LegacyIAccessible による読み取り専用判定を外す | .NET の UI Automation に存在せずビルドできない。直接挿入する Edit / RichEdit は、ウィンドウスタイルの判定で引き続き保護される | ExternalTextTargetCapture.cs |
| 2027-01-01 | 通信の待ち受けは、処理を始める前に次の1本を用意する | 待ち受けが途切れる一瞬に、接続待ちの相手が切断されていた | VoiceFlowPipeServer.cs の RunAsync |
| 2027-01-01 | SDK で録音を始めたアプリが終了したら、録音を破棄してマイクを放す | アプリが落ちても録音が続いていた。見送った案: 一定時間問い合わせが無ければ止める（問い合わせをしない正常なアプリまで止まる） | VoiceFlowPipeServer.cs の CancelWhenClientExitsAsync |
| 2027-01-01 | Windows でのビルド、テスト、起動と終了を GitHub Actions で確認する。Draft の PR でも動かす | Windows 専用の不具合は他の OS では見つからず、Draft を外す条件が Windows での検証のため。公開リポジトリの標準環境は無料。非公開に戻すと月の枠を使うので、そのときは動かす条件を見直す。見送った案: 文書だけの push を自動で見分ける（GitHub は PR 全体の差分で判定するため別のジョブが要る。コミットメッセージの [skip ci] で足りる） | .github/workflows/windows.yml |
