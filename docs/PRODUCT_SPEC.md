# VoiceFlow Product & Technical Design

**Status:** Living design specification  
**Repository:** Maguro-JP/VoiceFlow  
**Current implementation branch:** feature/voiceflow-core-sdk  
**Scope:** Windows-first, local-first voice input platform; reusable SDK; future Android/iOS clients.

This document is the product-level source of truth. Architecture, SDK, roadmap, and implementation details must remain consistent with it. A feature is not considered complete merely because a type, UI element, or code path exists: its build, runtime, and integration gates must be recorded separately.

## 1. Product definition

VoiceFlow is a reusable voice-input platform that lets a person dictate into virtually any editable workflow on a supported device. It is not tied to one target application and is not a device-specific dictation utility.

The product has two equally important usage modes:

1. **Global mode:** the user invokes VoiceFlow while working in another application. VoiceFlow identifies the original editable target, captures speech, presents the transcript, and inserts text only after safely revalidating the target.
2. **Embedded mode:** an application integrates the VoiceFlow SDK and owns its microphone button, transcript preview, and insertion destination. VoiceFlow returns recognized text as data; it must not inject keystrokes into another application in this mode.

Windows is the first delivery platform. Android and iOS are separate future clients because their input-method, extension, permission, and lifecycle models differ.

## 2. Product goals and non-goals

### Goals

- Work across common Windows desktop applications, including editors, browsers, chat clients, and productivity tools, subject to supported-control and security boundaries.
- Provide a consistent SDK so AtelIer, MovieMaker, FashionDesigner, CharacterDesigner, 3DDesigner, AIStudio, and third-party applications can integrate without embedding their own speech engine.
- Keep audio and recognition local by default; do not upload audio or transcripts and do not download large models silently.
- Support replaceable recognition engines, language/model configuration, vocabulary hints, cancellation, diagnostics, and explicit error reporting.
- Offer an attractive, unobtrusive Windows experience: tray entry, global shortcut, recording overlay, and settings.
- Provide a safe fallback when an external field cannot be identified or edited reliably: show the transcript for review/copy rather than typing into the wrong place.
- Make mobile expansion possible without coupling the core contract to Windows APIs.

### Non-goals / explicit constraints

- Do not claim that one Windows API can add a native menu item to every third-party application's right-click menu. Each application owns its context menu; native menu support requires a verified per-app adapter.
- Do not promise insertion into password fields, secure desktop, protected controls, or unsupported elevated-process boundaries.
- Do not force global keyboard injection on SDK-integrated applications.
- Do not silently use a cloud recognizer, send telemetry, or download a model.
- Do not equate transcription completion with insertion success.
- Do not treat a successful compile as proof of microphone, model, accuracy, focus, or application compatibility.

## 3. User experience

### 3.1 Global Windows workflow

1. The user invokes VoiceFlow using the global shortcut, tray command, or a verified application-specific menu adapter.
2. Before showing an overlay, the host captures a target snapshot: process/window identity, UI Automation element identity where available, control type, supported patterns, password/protected state, and selection/caret metadata where exposed.
3. The overlay displays the target application/control and microphone state. If the target is ambiguous, protected, or unsupported, VoiceFlow clearly switches to transcript-only mode.
4. The user explicitly starts recording. A persistent but unobtrusive visual state indicates listening.
5. The user stops or cancels. Recognition may have a processing phase; stop-to-transcribe engines must show that state rather than pretending recognition is live.
6. Before insertion, the host revalidates the original target identity and editability. It must not insert into whichever control happens to have focus after the overlay closes.
7. If direct insertion is supported, insert without replacing unrelated content. Otherwise use a carefully controlled clipboard/paste fallback only when safe.
8. Report inserted, copied/manual-review, cancelled, or failed as distinct outcomes.

### 3.2 Embedded SDK workflow

- The application displays its own microphone affordance and owns the destination field.
- The user explicitly starts and stops/cancels capture.
- The app receives partial/final transcript data and structured errors.
- The app decides whether and where to apply the transcript.
- App-integrated mode never invokes global target discovery or global keyboard injection unless the user explicitly switches to global mode.

### 3.3 Windows entry points

- Notification-area tray menu: open VoiceFlow, start/stop dictation, settings, exit.
- Global shortcut: initial default Ctrl+Shift+Space; show conflict/unavailable status if registration fails.
- Recording overlay: compact, accessible, keyboard-operable, always clear about listening/processing/cancel state.
- Context menu: only via per-application adapters, each independently tested and documented. A generic Explorer shell verb is not a universal text-field integration.

### 3.4 Visual and interaction principles

- Modern, restrained, polished visual language; clear typography, spacing, hierarchy, and state transitions.
- Do not place persistent system/debug information or frequently changing controls over the user's work canvas. Put configuration in Settings.
- Light/dark appearance follows Windows system preference, with an explicit user override if implemented.
- Overlay must be movable or position-aware, avoid covering the caret/active content where possible, and support keyboard navigation and high-contrast/accessibility behavior.
- Tray icon and application icon must be purpose-designed assets, not generic system placeholders, before release.
- Settings should group General, Appearance, Audio & Microphone, Recognition & Models, Shortcuts, Integrations, Privacy, and Diagnostics.

## 4. Platform and compatibility strategy

### Windows

- First-class host: Windows desktop, .NET 10 WPF.
- Local IPC: named pipes, restricted to the current machine and authorized local users/processes.
- Global entry points: tray and RegisterHotKey.
- External control inspection: UI Automation, with app-specific adapters where UIA is insufficient.
- Text insertion: supported UIA patterns first; controlled clipboard/paste fallback only after target revalidation.
- Native right-click menu support: app-specific only.
- The current Whisper CPU runtime has stricter runtime prerequisites than the WPF host itself. The bundled runtime currently requires Windows 11 / Windows Server 2022 or later and the documented CPU instruction-set / VC++ runtime prerequisites. Do not describe Whisper as available on every Windows 10 system. Detect capabilities and offer a supported engine/fallback.

### Android (future)

- Separate Android client using the platform input-method framework (IME) for system-wide text entry where permitted.
- Provide a standalone app workflow when the IME is unavailable or restricted.
- Respect Android microphone permissions, foreground-service requirements, keyboard lifecycle, and OEM behavior.
- Share protocol concepts and transcript/session models, not Windows UI Automation or named-pipe implementation.

### iOS (future)

- Separate iOS app and, if technically viable, custom keyboard extension.
- Treat custom-keyboard restrictions, microphone/network entitlements, secure text fields, and host-app lifecycle as first-class limitations.
- Provide app-based dictation as a reliable fallback; never promise universal insertion into every iOS field.
- Share the platform-neutral SDK contract and recognition service abstractions where practical.

## 5. Logical architecture

### 5.1 VoiceFlow Core

Platform-neutral responsibilities:
- recognition-engine contract and lifecycle;
- engine discovery/selection and capability reporting;
- session state machine;
- language, vocabulary, and model configuration;
- transcript segments, normalization, punctuation, and structured errors;
- explicit cancellation and diagnostics.

The core must not depend on WPF, Win32 focus APIs, UI Automation, or application-specific UI.

### 5.2 Recognition engines

Initial local adapters:
- **Windows System.Speech:** depends on installed Windows speech recognizers/language resources; runtime availability must be checked.
- **Whisper.net / whisper.cpp CPU:** local model file required; current implementation records 16 kHz mono audio in memory and transcribes after stop. Segment events during inference are not live streaming.

Engine contract should expose:
- stable engine identifier and display name;
- availability and prerequisite diagnostics;
- supported languages and relevant capabilities;
- start, stop/finalize, cancel, and disposal;
- partial/final transcript events;
- errors with stable codes and actionable messages.

Engine selection must be explicit and observable. Environment overrides are development controls, not a substitute for user-facing settings. Never silently switch to a remote provider.

### 5.3 Windows Host

Responsibilities:
- application lifecycle, tray, global shortcut, settings, and recording overlay;
- microphone permission/device diagnostics and visible capture state;
- external target capture and revalidation;
- safe insertion and clipboard preservation;
- named-pipe server;
- privacy/security enforcement and logs without transcript/audio leakage.

### 5.4 SDK and local IPC

- SDK clients communicate with the host through a versioned named-pipe protocol.
- Initial protocol supports ping/status/start/poll/stop/cancel.
- Protocol messages carry version, request/session identifiers, and structured success/error results.
- Validate command names, payload sizes, session ownership, and state transitions.
- Use restrictive pipe ACLs; no TCP/network listener by default.
- Polling is the current delivery model. Push/event streaming is a planned improvement, not a current capability.
- SDK surface must remain independent of WPF and the recognition engine implementation.

### 5.5 Application adapters

First-party integration order:
1. AtelIer
2. MovieMaker
3. FashionDesigner
4. CharacterDesigner
5. 3DDesigner
6. AIStudio

Each app uses a small adapter around the SDK, maps its own domain vocabulary, owns the target text field, and presents clear listening/processing/error states. A shared integration package may be introduced only after the first app proves the contract.

## 6. Session and data contracts

A transcription session follows this conceptual state machine:

`Idle -> Starting -> Recording -> Finalizing -> Completed`

Alternative terminal paths:
- `Starting/Recording/Finalizing -> Cancelling -> Cancelled`
- any active state -> `Failed`

Rules:
- One active microphone capture session per host unless a future multi-input design explicitly supports otherwise.
- A session has an opaque ID, requested/resolved language, engine ID, timestamps, and state.
- Transcript updates are ordered segments with text and optional timing/metadata. Confidence is omitted or marked unknown when the engine cannot provide a calibrated value.
- Partial text is provisional; final text is immutable for that completed session.
- Stop and cancel are idempotent where practical; invalid transitions return structured errors.
- Do not persist audio/transcripts by default. Temporary capture files must be access-restricted and cleaned up on success, failure, and cancellation.

## 7. External target capture and safe insertion

This is a security- and correctness-critical subsystem.

### Target snapshot

Capture, when available:
- process ID and executable identity;
- top-level window handle and stable window identity;
- UIA element identity/runtime ID;
- control type and supported patterns;
- password/protected/readonly status;
- selection range and caret position;
- integrity level / elevation boundary;
- target timestamp and focus context.

### Revalidation

Immediately before insertion:
- confirm the target process/window still exists and matches;
- reacquire the element and verify its identity;
- confirm it remains editable and is not a password/protected control;
- confirm the user has not intentionally moved to another target;
- verify selection/caret state can be applied without destructive replacement.

If any check fails, do not insert. Present transcript with copy/manual-paste action.

### Insertion order

1. Use a supported UIA edit pattern only when semantics preserve the existing content and selection correctly.
2. If direct UIA insertion is unavailable, use clipboard/paste only after target revalidation and with a clipboard backup/restore strategy.
3. If clipboard ownership changes during the operation, restoration is unsafe, focus is uncertain, or UIPI blocks the operation, abort and show manual-copy mode.
4. SendInput is not a universal safe fallback and must not be used to bypass security boundaries.

Never use a ValuePattern write that replaces the entire field when the intended operation is insertion at a caret/selection. Password fields and secure controls are always excluded.

## 8. Recognition and model management

- Local-first default. No model auto-download.
- Model download is an explicit user action with progress, cancellation, resumability, checksum verification, and clear storage location.
- Model catalog records model ID, source, revision, license, size, checksum, supported languages, runtime requirements, and install status.
- Model selection and storage controls belong in Settings, not hidden environment variables.
- Report disk-space requirements before download.
- Verify downloaded content before atomic installation; keep partial files resumable but never load them as models.
- Current pinned small model is a prototype default, not the final model catalog. Benchmark quality, latency, RAM, CPU compatibility, and language coverage before recommending a default.
- GPU acceleration, VAD, chunked streaming, and low-latency incremental inference are future work.

## 9. Privacy, security, and reliability

- No telemetry by default.
- No network listener by default; named pipe is local and ACL-restricted.
- Audio remains local unless a user explicitly chooses a future remote provider.
- Do not log raw audio, full transcripts, credentials, or sensitive field contents.
- Never record or insert into password fields, secure desktop, protected controls, or unsupported elevated contexts.
- Microphone use is explicit, visible, and cancellable.
- Temporary files are cleaned up deterministically.
- Model downloads are opt-in and integrity-checked.
- Errors are structured and actionable; unsupported scenarios fail closed rather than guessing.
- Settings and diagnostics must clearly distinguish OS permission problems, missing language resources, missing model files, unsupported CPU/runtime, device errors, and recognition errors.

## 10. Verification and release gates

Track each feature through distinct statuses:
1. **Designed** — requirements and behavior documented.
2. **Implemented** — code exists.
3. **Build-verified** — clean build on a supported environment.
4. **Unit/integration-tested** — automated tests cover the relevant behavior.
5. **Runtime-verified** — tested on actual supported OS/hardware/microphone.
6. **Application-verified** — tested in each named target application and control type.
7. **Release-ready** — security, UX, packaging, upgrade, and documentation gates pass.

Minimum Windows external-input test matrix:
- Notepad / standard Win32 edit control;
- modern Windows text control;
- Chromium browser text input and contenteditable;
- Discord or another Electron application;
- Office-style rich text editor;
- multiline input, selected text, empty field, and non-empty field;
- target focus changed while overlay is open;
- app closes/restarts during recording;
- password and readonly fields;
- elevated target / integrity-level mismatch;
- clipboard changes concurrently;
- shortcut conflict and microphone unavailable.

Recognition test matrix:
- Japanese and English;
- quiet and noisy environments;
- short phrases and long dictation;
- punctuation, numbers, proper nouns, and vocabulary hints;
- cancellation during capture and finalization;
- missing model, corrupt model, insufficient disk, unsupported CPU, and missing Windows speech resources.

No feature may be marked runtime-verified without test evidence from a supported Windows machine. A compile check or a test run on Linux does not count as Windows runtime evidence.

## 11. Current implementation snapshot

As of the current feature branch review:

### Implemented in code (builds cleanly; Windows runtime not yet verified)
- WPF host scaffold and initial UI.
- Versioned named-pipe protocol and .NET SDK client.
- Host ping/status/start/poll/stop/cancel operations.
- Recognition-engine abstraction and Windows System.Speech adapter.
- Whisper.net / whisper.cpp CPU adapter with in-memory capture and stop-to-transcribe behavior.
- Explicit resumable small-model downloader with SHA-256 verification.
- Tray resident mode and Ctrl+Shift+Space hotkey registration logic.
- Initial Settings window reachable from the main window and tray; explicit Whisper small-model download with progress, cancellation, resume support, and post-download SHA-256 verification.
- Compact non-activating recording overlay with listening, finalizing, stop, cancel, and transcript states.
- Initial UI Automation target capture through focused-element ancestors, without reading input contents.
- Password/disabled/known-read-only rejection and process/window/runtime-ID revalidation after transcription.
- Conservative synchronous WM_PASTE insertion for a whitelist of native Win32 Edit/RichEdit classes, with clipboard backup and sequence-number checks before restoration. Unsupported controls remain copy-only.

### Not implemented
- Complete Settings experience (engine selection, microphone/device controls, shortcut configuration, appearance, integrations, privacy/diagnostics pages); current settings UI only manages the Whisper small model.
- Generalized external text insertion for browser/Electron/WPF/WinUI/custom controls.
- Caret/selection capture and restoration for non-native controls.
- Full Settings categories for Appearance, Audio, Shortcuts, Integrations, Privacy, and Diagnostics; the initial Recognition & Models panel is implemented but not runtime-verified.
- Persistent push/event streaming.
- Model catalog, model selection, and storage management UI.
- Live chunked recognition, VAD, GPU acceleration.
- Per-application native context-menu adapters.
- AtelIer/MovieMaker/Designer/AIStudio SDK integrations.
- Android and iOS clients.
- Release packaging and update flow.

### Not verified
- Windows host startup/shutdown and tray lifecycle on a real machine.
- Hotkey registration under conflict and different desktop states.
- Microphone capture on supported hardware.
- Whisper native runtime loading on Windows, and Japanese accuracy with real microphones and speakers. On Linux, the same engine code transcribes synthesized Japanese speech correctly.
- Model download/resume behavior against real network interruptions.
- UI Automation target capture/revalidation (code implemented, runtime and per-app compatibility unverified).
- Generalized external insertion for browser/Electron/custom controls and non-native caret/selection handling (not implemented).
- Any named application integration.

## 12. Delivery priorities

1. Reconcile and test current host/engine/IPC lifecycle; establish a reproducible Windows build.
2. Verify native Edit/RichEdit paste and clipboard restoration on real Windows controls.
3. Expand safe insertion to browser/Electron/custom controls only when target identity, caret/selection semantics, and clipboard behavior can be proven; otherwise retain copy-only fallback.
4. Verify UI Automation capture/revalidation and the global workflow against the Windows application test matrix.
5. Deliver polished Settings and refine the recording overlay from real-machine feedback.
6. Complete SDK event/session ergonomics and integrate AtelIer as the first-party reference app.
7. Roll out the same adapter pattern to MovieMaker and Designer applications.
8. Add individually verified context-menu adapters where the target app supports them.
9. Build model catalog/management and improve low-latency streaming.
10. Design and implement Android and iOS clients under their native platform constraints.

## 13. Decision log

- Windows-first; mobile is a separate platform-client phase.
- Local-first; remote recognition is never an implicit fallback.
- SDK-integrated apps receive text as data and own insertion.
- Global mode must capture and revalidate the original target before insertion.
- Native context-menu integration is per-app, never a universal Windows promise.
- Whisper current implementation is stop-to-transcribe, not live streaming.
- No auto model download.
- Draft PRs remain unmerged until build, runtime, and integration evidence is reviewed.

**Verification tracking:** [Issue #7 — Windows verification and first-party SDK integration gate](https://github.com/Maguro-JP/VoiceFlow/issues/7). PR #2 remains Draft until the documented build/runtime/application gates pass.
