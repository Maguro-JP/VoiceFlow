# VoiceFlow

作業前に必ず読む: `docs/decisions.md`、`docs/PRODUCT_SPEC.md`、`.worklog/` の最新分（手元にある場合）。

- 応答は日本語、です・ます調。コードとコード内コメントは英語。
- 決めたことは、その場で `docs/decisions.md` に追記する。

## 構成

- `src/VoiceFlow`: Windows 専用の WPF 本体。画面、マイク、トレイ、入力先の確認、挿入。
- `src/VoiceFlow.Core`: 認識の中核と、挿入してよいかの判断。Windows 専用 API を入れない。
- `src/VoiceFlow.SDK`: 他アプリ向けクライアント。.NET 8 のまま保つ。
- `samples/VoiceFlow.SDK.Sample`: SDK の使用例。
- `tests/VoiceFlow.Core.Tests`: 自動テスト。どの OS でも動く。
- `tests/VoiceFlow.E2E`: Windows の実機確認用プログラム。Windows でだけ動く。
- `tests/assets`: テスト用の合成音声。人の声を入れない。
- `scripts`: Windows での確認、モデル取得、パッケージ作成、リリース下書きの PowerShell。
- `packaging`: 配布 zip に入れる説明書と第三者ライセンス表示。
- `.github/workflows`: `windows.yml`（プルリクエストの確認）と `release.yml`（タグからのリリース下書き）。

## 確認

- `dotnet build VoiceFlow.sln -c Release` を警告 0、エラー 0 で通す。
- `dotnet test tests/VoiceFlow.Core.Tests -c Release` を通す。
- 実音声のテストは `VOICEFLOW_WHISPER_MODEL_PATH`、`VOICEFLOW_TEST_WAV`、`VOICEFLOW_TEST_EXPECTED` の 3 つを設定したときだけ動く。未設定ならスキップされる。
- Linux でも通る。ただし Microsoft 配布の SDK が必要（Ubuntu のパッケージには WPF 用の部品が無い）。
- Linux のビルドが示すのは、コンパイルできることだけ。Linux での成功を Windows での動作確認として書かない。
- Windows でだけ動く挙動は、Windows ワークフローの「End-to-end check on Windows」ステップの結果で確認する。そのステップが実行されるまでは「Windows ではまだ実行していません」と書く。
- 実機が要る項目（本物のマイク、Visual C++ ランタイムの無い PC、管理者として実行中のアプリなど）は、確認するまで「未確認」と書く。

## 作法

- UI スレッドで待ち合わせ（`.Result`、`.Wait()`）をしない。認識処理はスレッドプールで動かす。
- UI Automation を UI スレッドで呼ばない。スレッドプールで、制限時間を付けて呼ぶ。
- 確信が持てない入力先には挿入しない。コピーに切り替える。読み取れなかった情報は「挿入しない」として扱う。
- 挿入の可否と方式の判断は `VoiceFlow.Core` の `InsertionPolicy` に書き、`InsertionPolicyTests` の表に行を足す。`src/VoiceFlow` 側に判断を書かない。
- Windows でだけ動く挙動を足したら、`tests/VoiceFlow.E2E` にシナリオを足す。
- パスワード欄、読み取り専用の欄、管理者として実行中のアプリ、VoiceFlow 自身の画面には挿入しない。
- 文章をキー入力として 1 文字ずつ送らない。キー操作を送るのは、確認済みの入力欄への Ctrl+V 1 回だけ。
- クリップボードを一時的に使ったら元の内容に戻す。一時的に置く文章は、履歴とクラウド同期から除外する。
- ユーザーに見せるエラーは日本語で、次に何をすればよいかを添える。`VoiceFlow.Core` の例外メッセージは英語のままにする（SDK の利用側に届くため）。
- 音声入力の失敗は、どこから始めた場合もオーバーレイに出す。メッセージボックスは、アプリ自体が起動できないときだけ使う。
- `DevEventLog` とエラーログに、認識した文章、ウィンドウのタイトル、入力欄の内容、クリップボードの内容を渡さない。
- `DevEventLog` のイベント名と項目名を変えるときは、`tests/VoiceFlow.E2E` も同時に直す。
- 音声と認識結果を外部に送らない。ファイルにも保存しない。モデルを自動でダウンロードしない。
- タグの push とリリースの公開は、持ち主から依頼されたときだけ行う。
- 配布物に入るパッケージを足したり更新したりしたら、`packaging/THIRD-PARTY-NOTICES.txt` も直す。
