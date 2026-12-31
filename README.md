# VoiceFlow

VoiceFlow is a local-first, Windows-first voice input platform. It is designed to work across supported desktop applications and to provide a reusable speech interface for first-party and third-party applications through an SDK. Android and iOS are planned as separate native clients.

## Start here

- **[Product & Technical Design](docs/PRODUCT_SPEC.md)** — product requirements, user flows, platform constraints, architecture, security, verification gates, implementation status, and priorities. This is the source of truth.
- [Architecture](docs/ARCHITECTURE.md) — technical component boundaries and data flow.
- [SDK Integration](docs/SDK_INTEGRATION.md) — how applications integrate with the host.
- [Roadmap](docs/ROADMAP.md) — staged delivery and exit criteria.

## Product principles

- **Global mode:** invoke VoiceFlow from another application, capture and revalidate the original editable target, then insert only when safe.
- **Embedded mode:** applications use the SDK, receive transcript data, and decide where it belongs. No global keyboard injection is required.
- **Local-first:** audio stays local by default. No telemetry or automatic model downloads.
- **Fail closed:** never insert into password/protected fields, uncertain targets, or unsupported security boundaries.
- **Honest compatibility:** Windows does not expose one universal API for adding a native item to every third-party text-field context menu. Context-menu integration is per application and must be verified individually.

## Repository layout

- `src/VoiceFlow` — Windows WPF host: UI, microphone, tray, shortcut and text insertion.
- `src/VoiceFlow.Core` — platform-neutral sessions, Whisper transcription, model download and SDK server.
- `src/VoiceFlow.SDK` — .NET SDK and versioned local IPC contract.
- `samples/VoiceFlow.SDK.Sample` — runnable console example for embedded SDK start/poll/stop/cancel flow.
- `tests/VoiceFlow.Core.Tests` — automated tests.
- `docs/PRODUCT_SPEC.md` — consolidated product and technical specification.
- `docs/ARCHITECTURE.md` — implementation architecture.
- `docs/SDK_INTEGRATION.md` — application integration guide.
- `docs/ROADMAP.md` — delivery phases and verification gates.

## How dictation works

```mermaid
flowchart LR
    Trigger["Mic button / tray / Ctrl+Shift+Space"] --> Record["Record microphone in memory"]
    SDK["App using VoiceFlow.SDK"] -->|named pipe| Record
    Record --> Silent{"Silent?"}
    Silent -->|yes| Nothing["No text"]
    Silent -->|no| Whisper["Transcribe locally with Whisper"]
    Whisper --> Overlay["Show transcript"]
    Overlay --> Paste["Insert into Edit / RichEdit controls"]
    Overlay --> Copy["Copy for all other apps"]
    Whisper --> SDK
```

If the Whisper model is not installed, VoiceFlow uses Windows Speech Recognition instead.

## Usage

1. Open "設定" and download the Whisper small model (about 488 MB). This is needed only once.
2. Put the cursor in the target text field and press `Ctrl+Shift+Space`.
3. Speak, then press the shortcut again or select "停止して確定". "キャンセル" also works while transcribing.
4. Select "入力欄に挿入" if it is offered, or "コピー" and paste the text yourself.

## Requirements

- Windows 11 or Windows Server 2022 or later for Whisper, with the VC++ 2022 runtime. On x64, the CPU must support AVX2. Windows 10 is limited to Windows Speech Recognition.
- .NET 10 SDK to build. `VoiceFlow.SDK` itself targets .NET 8, so existing apps can reference it.

## Current status

| Area | Status |
|---|---|
| Build of all projects | Verified (cross-compiled on Linux) |
| Sessions, cancellation, SDK communication, download resume | Covered by automated tests |
| Whisper transcription of Japanese | Verified on Linux with synthesized speech |
| Windows app: microphone, tray, shortcut, overlay, insertion | Not verified on Windows yet |
| Direct insertion into browsers, Electron and other custom controls | Not implemented; use copy |

Remaining Windows checks are tracked in [Issue #7](https://github.com/Maguro-JP/VoiceFlow/issues/7).

## Development

```powershell
dotnet build VoiceFlow.sln
dotnet test tests/VoiceFlow.Core.Tests
dotnet run --project src/VoiceFlow   # Windows only
```

`scripts/verify-windows.ps1` runs the build and tests in one step on Windows. Building and testing also work on Linux with the Microsoft .NET SDK; the Ubuntu package lacks the WPF build files.

| Environment variable | Purpose | Required |
|---|---|---|
| `VOICEFLOW_ENGINE` | Force `whisper` or `windows` | No |
| `VOICEFLOW_WHISPER_MODEL_PATH` | Use another GGML model file | No; needed for real-speech tests |
| `VOICEFLOW_TEST_WAV` | 16 kHz mono 16-bit WAV with a 44-byte header | Only for real-speech tests |
| `VOICEFLOW_TEST_EXPECTED` | Text that must appear in its transcript | Only for real-speech tests |

Real-speech tests are skipped unless all three of their variables are set.

See the [Product & Technical Design](docs/PRODUCT_SPEC.md) before changing architecture or implementation scope.
