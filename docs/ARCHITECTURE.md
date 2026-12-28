# VoiceFlow Architecture

## Product direction

VoiceFlow is a local-first voice input platform, not only a standalone dictation window. It has one reusable recognition core and multiple platform/application adapters.

## Product layers

1. **VoiceFlow Core** — recognition orchestration, engine selection, language/model configuration, normalization, punctuation, vocabulary and command routing.
2. **Windows Host** — tray lifecycle, global shortcut, recording overlay, UI Automation target inspection, text insertion and local IPC server.
3. **SDK / IPC** — versioned request/response protocol so first-party and third-party applications can invoke the host without embedding an ASR engine.
4. **Application adapters** — native integration in AtelIer, MovieMaker, FashionDesigner, CharacterDesigner, 3DDesigner and AIStudio.
5. **Mobile clients** — Android IME and iOS custom keyboard/app-extension strategy; platform-specific permission and lifecycle handling.

## Windows input strategy

Windows does not expose a supported universal extension point for inserting a custom command into every application's native text-field context menu. VoiceFlow therefore offers:
- a Windows notification-area command and Ctrl+Shift+Space global hotkey as the universal host entry points (implemented; registration and lifecycle still require Windows runtime verification);
- UI Automation inspection to identify editable targets and reject password/protected controls;
- direct text insertion when the target exposes a supported automation pattern;
- a clipboard-preserving paste fallback only when direct insertion is unavailable;
- optional per-application adapters for native context-menu integration where an application supports it.

Do not claim native context-menu support for an application until it has passed a real integration test. Preserve the original target identity and selection/caret before opening the overlay, then revalidate the target before insertion. If focus or target identity cannot be verified, show the transcript for manual copy rather than typing into an unrelated window.

## IPC and security

- Local machine only; no network listener by default.
- Use a named pipe with a stable product-specific name and restrictive Windows ACLs in the host implementation.
- Version every protocol message.
- Validate command names, payload sizes and session IDs.
- Never capture or insert into password fields, secure desktop, elevated processes across unsupported integrity boundaries, or controls identified as protected.
- No telemetry by default. Audio remains local unless the user explicitly configures a remote engine.
- Keep microphone capture state visible and provide immediate cancellation.

## Recognition engine abstraction

The UI and SDK must not depend on one speech engine. Define an engine contract supporting availability, languages, partial/final result events, cancellation and diagnostics. The recognition service receives an engine factory so backends can be replaced and fakes can be injected for tests. The host now includes two local adapters: Windows System.Speech and a Whisper.net/whisper.cpp CPU backend. The default factory prefers Whisper when a model is present and otherwise falls back to Windows Speech; VOICEFLOW_ENGINE=whisper or windows can force a backend. Whisper captures 16 kHz mono PCM into a temporary local WAV file and deletes it after processing or cancellation. Inference currently runs on stop, so segment events are emitted during post-capture processing rather than true live streaming. The bundled CPU runtime requires Windows 11 / Windows Server 2022 or later, AVX/AVX2/FMA/F16C support on x64, and the Microsoft Visual C++ 2022 Redistributable. The default model path is %LOCALAPPDATA%\MaguroJP\VoiceFlow\models\ggml-small.bin; VOICEFLOW_WHISPER_MODEL_PATH overrides it. An explicit small-model download service supports resumable transfers and SHA-256 verification; it is only run when an application explicitly calls it. No model is downloaded automatically. IPC exposes a polling snapshot while push-based event streaming is pending. Engine availability must be detected at runtime; never assume a Japanese language pack/model exists.

## Application SDK

Applications should be able to:
- check whether the VoiceFlow host is available;
- start a transcription session with language and vocabulary hints;
- receive partial/final text and structured errors;
- cancel a session;
- choose whether the result is inserted by the host or returned to the calling app.

SDK calls must not silently insert text into an unrelated foreground control. App-integrated mode returns text to the caller; global mode targets the captured external control.

## Delivery phases

- Phase 1: protocol and SDK contract, Windows host service foundation.
- Phase 2: stable local recognition engine abstraction and Windows service lifecycle.
- Phase 3: global shortcut, tray, target capture and safe text insertion.
- Phase 4: app SDK integration, starting with AtelIer and then other first-party apps.
- Phase 5: verified per-app context-menu adapters and browser integration.
- Phase 6: Android and iOS clients.

## Verification gates

Track implementation, build verification, runtime verification and per-application integration separately. A successful compile is not proof of microphone availability, recognition quality, text insertion correctness or native context-menu support.
