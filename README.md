# VoiceFlow

VoiceFlow is a local-first, Windows-first voice input platform designed to work across desktop applications and to provide a shared voice interface for first-party applications. Android and iOS clients are planned as separate platform-specific front ends.

## Product architecture

- **VoiceFlow Core** — speech-engine abstraction, language/model selection, text normalization, vocabulary and command handling.
- **Windows Host** — tray app, global shortcut, recording overlay, UI Automation target inspection, safe text insertion and local IPC.
- **SDK / IPC** — versioned local protocol for applications to request transcription and receive text.
- **Application adapters** — native integrations for AtelIer, MovieMaker, FashionDesigner, CharacterDesigner, 3DDesigner and AIStudio.
- **Mobile clients** — Android IME and iOS keyboard/app integration, subject to platform restrictions.

## Windows integration constraint

Windows does not provide one universal API for adding a native menu item to every third-party application's text-field context menu. Each application owns its own menu. VoiceFlow uses a layered strategy: global shortcut and tray entry, UI Automation for editable-control inspection, safe text insertion where supported, and per-application context-menu adapters where possible. It will not register an Explorer file-menu command and claim that it works in every text field.

## Repository layout

- `src/VoiceFlow` — Windows WPF host shell and current speech-recognition prototype.
- `src/VoiceFlow.SDK` — .NET client SDK and versioned local IPC message contract.
- `docs/ARCHITECTURE.md` — platform and security architecture.
- `docs/SDK_INTEGRATION.md` — first-party application integration guide.
- `docs/ROADMAP.md` — staged delivery and verification gates.

## Current implementation status

- [x] Initial WPF UI and project scaffold
- [x] Basic Japanese dictation prototype (runtime availability depends on installed Windows speech resources)
- [x] Versioned IPC request/response contract
- [x] Initial .NET SDK client project
- [x] Windows named-pipe host endpoint (ping/status/start/poll/stop/cancel)
- [x] Engine abstraction and Windows System.Speech adapter (partial/final events inside host)
- [x] Transcript polling over SDK IPC (confirmed segments + current hypothesis)
- [x] Explicit transcription cancellation through SDK IPC
- [ ] Persistent push/event streaming over SDK IPC
- [x] Initial local Whisper backend (CPU, stop-to-transcribe; model must be installed manually)
- [x] Explicit resumable Whisper small-model download with SHA-256 verification (no automatic download)
- [ ] Model catalog UI, model selection and storage management
- [x] Windows tray resident mode and Ctrl+Shift+Space global shortcut (code implemented; runtime unverified)
- [ ] UI Automation target capture and safe text insertion
- [ ] Native context-menu adapters for individually verified applications
- [ ] AtelIer and other first-party SDK integrations
- [ ] Android and iOS clients
- [ ] Windows build and runtime verification

Tracking issue: [#1](https://github.com/Maguro-JP/VoiceFlow/issues/1)

## Development

- Windows target: Windows 10/11 x64
- Host UI: .NET 8 WPF
- SDK: .NET 8
- Language: C#
- Local IPC: Windows named pipes
- No telemetry by default

See [Architecture](docs/ARCHITECTURE.md), [SDK integration](docs/SDK_INTEGRATION.md), and [Roadmap](docs/ROADMAP.md).


## Local Whisper backend

VoiceFlow can use a local Whisper GGML model through Whisper.net (whisper.cpp). The host captures 16 kHz mono audio locally and performs transcription when recording stops. No audio is uploaded and no model is downloaded automatically.

Default model location:

`%LOCALAPPDATA%\MaguroJP\VoiceFlow\models\ggml-small.bin`

The host also includes an explicit `WhisperModelManager.DownloadSmallModelAsync` operation for the pinned upstream small model. It resumes partial downloads and verifies SHA-256 before installing; it is not called automatically. Alternatively set `VOICEFLOW_WHISPER_MODEL_PATH` to an existing GGML model file. Set `VOICEFLOW_ENGINE=whisper` to require Whisper, or `VOICEFLOW_ENGINE=windows` to force the Windows Speech adapter. If no model is installed and no engine is forced, VoiceFlow falls back to Windows Speech.

The current Whisper adapter is stop-to-transcribe, not true live partial recognition. Captured audio is written to a temporary local WAV file and deleted after processing or cancellation. The bundled CPU runtime requires Windows 11 / Windows Server 2022 or later, AVX/AVX2/FMA/F16C support on x64, and the Microsoft Visual C++ 2022 Redistributable. Model acquisition, checksum model catalog UI, model selection, GPU acceleration and live chunked inference remain follow-up work.
