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

- `src/VoiceFlow` — Windows WPF host and recognition implementation.
- `src/VoiceFlow.SDK` — .NET SDK and versioned local IPC contract.
- `samples/VoiceFlow.SDK.Sample` — runnable console example for embedded SDK start/poll/stop/cancel flow.
- `docs/PRODUCT_SPEC.md` — consolidated product and technical specification.
- `docs/ARCHITECTURE.md` — implementation architecture.
- `docs/SDK_INTEGRATION.md` — application integration guide.
- `docs/ROADMAP.md` — delivery phases and verification gates.

## Current implementation snapshot

**Implemented in code (build/runtime not yet verified):**
- WPF host scaffold and initial UI.
- Versioned named-pipe protocol and .NET SDK client.
- Host ping/status/start/poll/stop/cancel operations.
- Recognition-engine abstraction, Windows System.Speech adapter, and local Whisper.net/whisper.cpp CPU adapter.
- Explicit resumable Whisper small-model download with SHA-256 verification; no automatic download.
- Tray resident mode and Ctrl+Shift+Space global shortcut registration logic.
- Initial Settings window with explicit Whisper model download, progress, cancellation, and checksum verification.

**Implemented in code, not build/runtime verified:** compact non-activating recording overlay; UI Automation target capture and revalidation; conservative synchronous WM_PASTE adapter for verified native Win32 Edit/RichEdit controls with clipboard backup and sequence-number race checks. Unsupported controls (including browser/Electron/custom controls) remain copy-only. **Not implemented:** generalized insertion for other controls, complete Settings pages (engine/audio/appearance/shortcuts/integrations), push-based IPC streaming, full model catalog/selection UI, live chunked inference/VAD, GPU acceleration, per-app context-menu adapters, first-party app integrations, Android/iOS clients, and release packaging.

**Not verified:** clean Windows build, host runtime lifecycle, microphone capture, Whisper native runtime and Japanese accuracy, model-download interruption recovery, or application integration. The current development environment does not have the .NET SDK, so code presence must not be reported as a successful build.

## Windows build verification

On Windows with the .NET 8 SDK installed, run the repository verification script from PowerShell:

```powershell
.\\scripts\\verify-windows.ps1
```

The script restores and builds both the WPF host and SDK console sample. A successful build does not replace the runtime and per-application checks listed in [Issue #7](https://github.com/Maguro-JP/VoiceFlow/issues/7).

## Development baseline

- Host: .NET 8 WPF / C#
- SDK: .NET 8
- Local IPC: Windows named pipes
- Windows host target: Windows 10/11 x64; the current bundled Whisper CPU runtime has stricter prerequisites (Windows 11 / Windows Server 2022 or later, supported x64 CPU instruction sets, and VC++ 2022 runtime).
- No telemetry by default.

See the [Product & Technical Design](docs/PRODUCT_SPEC.md) before changing architecture or implementation scope.
