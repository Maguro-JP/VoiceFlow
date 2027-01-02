# VoiceFlow Product & Technical Design

Status: Living design specification  
Repository: Maguro-JP/VoiceFlow  
Current implementation branch: feature/voiceflow-core-sdk  
Scope: Windows-first, local-first voice input platform; reusable SDK; future Android/iOS clients.

This document is the product-level source of truth. Architecture, SDK, roadmap, and implementation details must remain consistent with it. A feature is not considered complete merely because a type, UI element, or code path exists: its build, runtime, and integration gates must be recorded separately.

## 1. Product definition

VoiceFlow is a reusable voice-input platform that lets a person dictate into virtually any editable workflow on a supported device. It is not tied to one target application and is not a device-specific dictation utility.

The product has two equally important usage modes:

1. Global mode: the user invokes VoiceFlow while working in another application. VoiceFlow identifies the original editable target, captures speech, presents the transcript, and inserts text only after safely revalidating the target.
2. Embedded mode: an application integrates the VoiceFlow SDK and owns its microphone button, transcript preview, and insertion destination. VoiceFlow returns recognized text as data; it must not inject keystrokes into another application in this mode.

Windows is the first delivery platform. Android and iOS are separate future clients because their input-method, extension, permission, and lifecycle models differ.

## 2. Product goals and non-goals

### Goals

- Work across common Windows desktop applications, including editors, browsers, chat clients, and productivity tools, subject to supported-control and security boundaries.
- Provide a consistent SDK so AtelIer, MovieMaker, FashionDesigner, CharacterDesigner, 3DDesigner, AIStudio, and third-party applications can integrate without embedding their own speech engine.
- Keep audio and recognition local by default; do not upload audio or transcripts and do not download large models silently.
- Support replaceable recognition engines, language/model configuration, vocabulary hints, cancellation, diagnostics, and explicit error reporting.
- Offer an attractive, unobtrusive Windows experience: tray entry, global shortcut, recording overlay, and settings.
- Provide a safe fallback when an external field cannot be identified or edited reliably: show the transcript and copy it for the user rather than typing into the wrong place.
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
2. The host starts capturing a target snapshot first, before anything can move the focus: process/window identity, UI Automation element identity where available, control type, value-pattern support, password/enabled/read-only state, and whether the target process is elevated. The content of the control is never read. The recording starts without waiting for the capture to finish. Selection and caret metadata are not captured; insertion acts at the control's own caret or selection.
3. The overlay displays the target application and microphone state, including the input level and a hint when no sound arrives. It does not take the keyboard focus. If the target is ambiguous, protected, or unsupported, VoiceFlow says so, and the dictation will end in a copy instead of an insertion.
4. Invoking VoiceFlow is the explicit start of recording. A persistent but unobtrusive visual state indicates listening.
5. The user stops (by pressing the shortcut again or with the overlay) or cancels. Recording also stops by itself after 10 minutes or when the microphone is lost, and what was recorded until then is recognized. Recognition may have a processing phase; stop-to-transcribe engines must show that state rather than pretending recognition is live.
6. Before insertion, the host revalidates the original target identity and editability. It must not insert into whichever control happens to have focus after the overlay closes.
7. If the target can be inserted into and is still the focused one, the text is inserted automatically, without replacing unrelated content. Otherwise the transcript is copied automatically and the overlay says so, with the reason. The exception is a clipboard that must not be overwritten (section 7): then the transcript stays on the overlay and is copied only on request. An empty transcript is neither inserted nor copied.
8. Report inserted, paste sent, copied, cancelled, or failed as distinct outcomes.

A dictation started from the microphone button in the main window is transcript-only: the click has already moved the focus into VoiceFlow, so no target is captured, nothing is inserted, and nothing is copied automatically.

### 3.2 Embedded SDK workflow

- The application displays its own microphone affordance and owns the destination field.
- The user explicitly starts and stops/cancels capture.
- The app receives partial/final transcript data and structured errors.
- The app decides whether and where to apply the transcript.
- App-integrated mode never invokes global target discovery or global keyboard injection unless the user explicitly switches to global mode.

### 3.3 Windows entry points

- Notification-area tray menu: open VoiceFlow, start/stop dictation, settings, exit, and, while another application records through the SDK, an entry that stops that recording.
- Global shortcut: the first combination that can be registered out of Ctrl+Shift+Space, Ctrl+Alt+Space and Ctrl+Shift+F9. The registered combination is shown in the main window, the tray menu and the tray tooltip; the user is told at startup when a fallback is in use or when nothing could be registered. A user-selectable shortcut is not implemented.
- Recording overlay: compact, accessible, keyboard-operable, always clear about listening/processing/cancel state. Current state: the overlay is a non-activating window whose buttons are operated with the mouse; keyboard operation of the overlay is not implemented. Starting and stopping a dictation needs only the shortcut.
- Starting `VoiceFlow.exe` again shows the main window of the running instance. `VoiceFlow.exe --exit` asks the running instance to shut down.
- Context menu: only via per-application adapters, each independently tested and documented. A generic Explorer shell verb is not a universal text-field integration.

### 3.4 Visual and interaction principles

- Modern, restrained, polished visual language; clear typography, spacing, hierarchy, and state transitions.
- Do not place persistent system/debug information or frequently changing controls over the user's work canvas. Put configuration in Settings.
- Light/dark appearance follows Windows system preference, with an explicit user override if implemented.
- Overlay must be movable or position-aware, avoid covering the caret/active content where possible, and support keyboard navigation and high-contrast/accessibility behavior.
- Tray icon and application icon must be purpose-designed assets, not generic system placeholders, before release.
- Settings should group General, Appearance, Audio & Microphone, Recognition & Models, Shortcuts, Integrations, Privacy, and Diagnostics.
- User-visible messages are Japanese and say what happened and what to do next. A dictation failure, wherever the dictation was started, is shown in the overlay, never in a dialog that would take the focus from the user's text field. A message box is used only when the app itself cannot start.

## 4. Platform and compatibility strategy

### Windows

- First-class host: Windows desktop, .NET 10 WPF.
- Local IPC: named pipes, restricted to the current machine and the current user.
- Global entry points: tray and RegisterHotKey.
- External control inspection: UI Automation and Win32 window state, with app-specific adapters where these are insufficient.
- Text insertion: a direct "replace selection" message for standard edit controls; one verified Ctrl+V with clipboard preservation for other text fields that report a writable value; copy for everything else. Always after target revalidation. See section 7.
- Native right-click menu support: app-specific only.
- The current Whisper CPU runtime has stricter runtime prerequisites than the WPF host itself. The bundled runtime currently requires Windows 11 / Windows Server 2022 or later and the documented CPU instruction-set / VC++ runtime prerequisites. Do not describe Whisper as available on every Windows 10 system. Detect capabilities and offer a supported engine/fallback. The operating system and CPU are checked when the engine is selected, and Windows Speech is used when they do not qualify. The Visual C++ runtime is not bundled; whether the native library loads is checked before every recording starts, and the user is told where to get the runtime.
- Distribution: a self-contained zip for 64-bit Windows. An installer and code signing are not done.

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
- explicit cancellation and diagnostics;
- recorder rules (keep the audio when the device fails, time limit, reason why capture ended) and speech detection;
- insertion decisions over observed facts, and the rules for setting the clipboard aside. These call nothing in the operating system, so that the refusal of password fields and elevated targets is covered by tests on any platform.

The core must not depend on WPF, Win32 focus APIs, UI Automation, or application-specific UI.

### 5.2 Recognition engines

Initial local adapters:
- Windows System.Speech: depends on installed Windows speech recognizers/language resources; runtime availability must be checked.
- Whisper.net / whisper.cpp CPU: local model file required; current implementation records 16 kHz mono audio in memory and transcribes after stop. Segment events during inference are not live streaming. Before recording it checks that the native library can be loaded. While the user speaks it loads the model. After stop it looks for speech in the recording and gives only that part to the model; a recording without speech yields an empty transcript without using the model.

Engine contract should expose:
- stable engine identifier and display name;
- availability and prerequisite diagnostics;
- supported languages and relevant capabilities;
- start, stop/finalize, cancel, and disposal;
- partial/final transcript events;
- errors with stable codes and actionable messages;
- the input level, and a signal when capture ends by itself (device lost, time limit).

Start failures that the user can act on carry a reason: another session is active, the engine is unavailable (for example the model is missing), the model file is damaged, cut off or not a whisper.cpp model, the native Whisper runtime cannot be loaded, or the microphone is unavailable.

Engine selection must be explicit and observable. Environment overrides are development controls, not a substitute for user-facing settings. Never silently switch to a remote provider.

### 5.3 Windows Host

Responsibilities:
- application lifecycle (single instance, tray, clean exit), global shortcut with fallback combinations, settings, and recording overlay;
- microphone permission/device diagnostics and visible capture state;
- external target capture and revalidation, off the UI thread;
- safe insertion and clipboard preservation;
- named-pipe server;
- privacy/security enforcement and logs without transcript/audio leakage.

### 5.4 SDK and local IPC

- SDK clients communicate with the host through a versioned named-pipe protocol.
- Initial protocol supports ping/status/start/poll/stop/cancel.
- Protocol messages carry version, request/session identifiers, and structured success/error results.
- Validate command names, payload sizes, session ownership, and state transitions.
- The pipe is created for the current user only; no TCP/network listener by default.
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
- Do not persist audio/transcripts by default. Audio is held in memory only; no temporary capture files are written.
- A recording is limited to 10 minutes. At the limit, and when the microphone is lost, capture ends by itself, the audio recorded so far is kept, and the session reports why capture ended. In the desktop UI the recording is then finalized automatically; an SDK session stops growing and returns its transcript when the client stops it.
- A recording that holds no speech, or for which the model only describes sounds, completes with an empty transcript. This is a successful result, not an error.

## 7. External target capture and safe insertion

This is a security- and correctness-critical subsystem. Every rule is a gate: a fact that could not be read, or two facts that disagree, means that nothing is inserted.

### Target snapshot

Capture, when available:
- process ID and executable identity;
- top-level window handle and stable window identity;
- the window that has the keyboard focus, its class, and for standard edit controls its password and read-only state;
- UIA element identity/runtime ID;
- control type and supported patterns;
- password/protected/readonly status;
- whether the target process is elevated;
- target timestamp and focus context.

Only the focused element itself is examined, never an ancestor. The value or text of the control is never read. UI Automation runs off the UI thread under a time limit; a late or failed answer means "do not insert".

Not captured in the current implementation: the selection range and caret position (the insertion methods act at the control's own caret or selection, as typing or pasting would), and the integrity level beyond token elevation.

### Revalidation

Immediately before insertion:
- confirm the target process/window still exists and matches;
- reacquire the element and verify its identity;
- confirm it remains editable and is not a password/protected control;
- confirm the user has not intentionally moved to another target;
- confirm that the insertion method chosen at capture still applies.

If any check fails, do not insert. Copy the transcript for the user and say why.

### Insertion order

The decision is made by one function in the core from the observed facts, and returns one of three methods: replace selection, Ctrl+V, or none.

1. Standard edit controls (the classic edit control and the rich edit generations, including the one in Windows 11 Notepad, and controls built on them such as Windows Forms text boxes): send the control the "replace selection" message (`EM_REPLACESEL`) once, with a time limit. The text goes in at the caret, replaces the selection if there is one, is one undo step, and the clipboard is not touched. A UI Automation pattern write is not used, because no supported pattern inserts at the caret.
2. Text fields other than standard edit controls whose UI Automation control type is Edit and that report a writable value (browser text fields, WPF text boxes); one with a window of its own must hold the keyboard focus: use clipboard/paste only after target revalidation and with a clipboard backup/restore strategy. The text is placed on the clipboard marked as excluded from clipboard history and cloud synchronization, one Ctrl+V is sent, and the earlier content is restored about one second later, but only if the clipboard still holds what VoiceFlow wrote. Line breaks and other control characters in the text are replaced by spaces, so that a paste can never submit a message or run a command.
3. If focus is uncertain or UIPI blocks the operation, abort and copy the transcript for the user. If the clipboard changed during the operation, or its main content cannot be saved, abort and leave the clipboard alone: the transcript stays on the overlay and is copied only when the user presses the copy button. A target that is elevated while VoiceFlow is not, or whose rights cannot be read, is refused before anything is sent.
4. SendInput is not a universal safe fallback and must not be used to bypass security boundaries. This rule stands. The Ctrl+V method does call `SendInput`, and it satisfies the rule because it differs from typing text with `SendInput` in each respect the rule is about:
   - What is sent. The transcript never travels as keystrokes. Exactly four key events (Ctrl down, V down, V up, Ctrl up) are sent in one call, and Windows must report that it accepted all four. Typing the text would send a pair of events per character over a noticeable time; if the focus moved half-way, the rest would arrive in another control and be interpreted there, possibly as commands. With a single paste shortcut there is no rest that could go astray.
   - When it is sent. It is not a fallback for controls that could not be understood. It is used only for a control that passed every gate: identified, in the foreground, holding the keyboard focus, enabled, not a password field, reporting a writable value, and not running with higher rights. Documents, terminals, custom controls that do not report this and anything unreadable receive nothing.
   - What is checked last. On the UI thread, with nothing awaited between the checks and the send: the same window is in front, the same window has the keyboard focus, the clipboard has not changed since the transcript was placed on it, and no modifier key is held.
   - Security boundaries. An elevated target is refused before the clipboard is touched. VoiceFlow never requests elevation or UI access rights, so the keystrokes are never used to reach across a boundary.
   - What is claimed. The outcome is reported as "paste sent", not "inserted", because the receiving application gives no confirmation. The transcript stays visible and can still be copied.
5. Everything else (documents, combo boxes, terminals, custom controls that do not report a writable value, VoiceFlow's own windows) is not inserted into. The transcript is copied instead.

Never use a ValuePattern write that replaces the entire field when the intended operation is insertion at a caret/selection. Password fields and secure controls are always excluded.

Known limits of the current implementation: an application that runs at a higher integrity level without being elevated is not detected, so a paste sent to it would be dropped by Windows while VoiceFlow reports "paste sent"; an input method composition in progress in the target is not taken into account; and ending the process forcibly (Task Manager, a crash) within about a second after a paste skips the clipboard restore.

## 8. Recognition and model management

- Local-first default. No model auto-download.
- Model download is an explicit user action with progress, cancellation, resumability, checksum verification, and clear storage location. The model is stored under `%LOCALAPPDATA%\MaguroJP\VoiceFlow\models`.
- Model catalog records model ID, source, revision, license, size, checksum, supported languages, runtime requirements, and install status.
- Model selection and storage controls belong in Settings, not hidden environment variables.
- Report disk-space requirements before download.
- Verify downloaded content before atomic installation; keep partial files resumable but never load them as models.
- Current pinned small model is a prototype default, not the final model catalog. Benchmark quality, latency, RAM, CPU compatibility, and language coverage before recommending a default.
- The model is loaded while the user speaks and released when the recognition ends, so it does not occupy memory while the app is idle.
- Speech detection decides whether a recording holds speech and where, from the energy of short frames relative to the recording's own noise floor. It is a signal-level gate that runs after recording, not a trained voice-activity model and not streaming.
- GPU acceleration, model-based VAD, chunked streaming, and low-latency incremental inference are future work.

## 9. Privacy, security, and reliability

- No telemetry by default.
- No network listener by default; named pipe is local and restricted to the current user.
- Audio remains local unless a user explicitly chooses a future remote provider.
- Do not log raw audio, full transcripts, credentials, or sensitive field contents. The error log holds exception type, code, message and stack only. The diagnostic event log, written only when a development variable is set, holds event names and a few identifiers, never transcript text, window titles or field content.
- Never record or insert into password fields, secure desktop, protected controls, or unsupported elevated contexts.
- Microphone use is explicit, visible, and cancellable.
- No temporary audio files are created; audio is held in memory and dropped when the session ends.
- Text that VoiceFlow places on the clipboard for a paste, and the content it restores afterwards, are excluded from the Windows clipboard history and from cloud synchronization. A transcript copied for the user stays in the local history and is excluded from cloud synchronization.
- Model downloads are opt-in and integrity-checked.
- Errors are structured and actionable; unsupported scenarios fail closed rather than guessing.
- Settings and diagnostics must clearly distinguish OS permission problems, missing language resources, missing model files, unsupported CPU/runtime, device errors, and recognition errors.

## 10. Verification and release gates

Track each feature through distinct statuses:
1. Designed — requirements and behavior documented.
2. Implemented — code exists.
3. Build-verified — clean build on a supported environment.
4. Unit/integration-tested — automated tests cover the relevant behavior.
5. Runtime-verified — tested on actual supported OS/hardware/microphone.
6. Application-verified — tested in each named target application and control type.
7. Release-ready — security, UX, packaging, upgrade, and documentation gates pass.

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

### How the matrix is covered today

Three kinds of evidence are kept apart: automated tests that run on any operating system (run on Linux), the Windows workflow with its end-to-end check on GitHub Actions, and checks that need a real PC. The end-to-end check passed in [run 53259861660](https://github.com/Maguro-JP/VoiceFlow/actions/runs/53259861660) for commit 1584d41 (Windows Server 2025, classic Notepad).

| External-input item | Automated tests (Linux) | Windows end-to-end scenario (passed) | Not covered |
|---|---|---|---|
| Notepad / standard Win32 edit control | Decision for every standard edit class, including superclassed controls | `native-edit`, `native-edit-limit`, `winforms-textbox` (required); `notepad` (reported only) | Windows 11 Notepad on a real PC |
| Modern Windows text control | Decision for a windowless text field with a writable value | `wpf-textbox` | WinUI and UWP controls |
| Chromium browser text input and contenteditable | Same decision; a document surface is refused | `edge-textarea`, `edge-password` (reported only) | Other browsers; contenteditable is not verified and ends in a copy unless it is reported as a writable text field |
| Discord or another Electron application | None | None | Not verified |
| Office-style rich text editor | A document surface is refused | None | Word is not verified; a document surface ends in a copy by design |
| Multiline input, selected text, empty field, non-empty field | Paste text never contains a line break | `native-edit`, `winforms-textbox` and `wpf-textbox` insert at the caret between two existing characters | Replacing selected text; multiline fields; an empty field (tried only in the Notepad and Edge scenarios, which are reported only) |
| Target focus changed while overlay is open | A changed identity is a different target | `focus-moved` | |
| App closes/restarts during recording | None | None | Not covered |
| Password and readonly fields | Password, unreadable password flag, read-only and disabled gates | `wpf-password`, `winforms-password`, `wpf-readonly`, `edge-password` | |
| Elevated target / integrity-level mismatch | Elevated and unreadable-token gates | None | A real elevated application; a higher integrity level without elevation is not detected |
| Clipboard changes concurrently | Rules for what a restore covers | `wpf-textbox`, `wpf-textbox-image-clipboard` check that text and a picture come back | A change made by another application during a paste |
| Shortcut conflict and microphone unavailable | Device failures with a substitute device; the failure reason reaches the caller | `startup` checks that a shortcut is registered | The fallback under a real conflict; a PC without a microphone |

| Recognition item | Automated tests (Linux) | Not covered |
|---|---|---|
| Japanese and English | Japanese synthetic speech, when a model is configured | English; human voices |
| Quiet and noisy environments | Synthetic noise before and after the speech adds nothing; steady noise, hum and single clicks yield no text | Real rooms and real microphones |
| Short phrases and long dictation | A 7-second sample | Long dictation |
| Punctuation, numbers, proper nouns, vocabulary hints | Vocabulary hints are accepted | Quality is not measured |
| Cancellation during capture and finalization | Cancel during finalization; a recording is discarded when the client process exits | A cancel requested by the user during capture |
| Missing model, corrupt model, insufficient disk, unsupported CPU, missing Windows speech resources | Missing model; a model that is damaged, cut off or cannot be loaded; a native library that cannot be loaded | Insufficient disk, unsupported CPU, missing Windows speech resources |

## 11. Current implementation snapshot

As of the current feature branch review. The statuses below use three separate kinds of evidence; none substitutes for another.

### Implemented in code

Host and lifecycle:
- WPF host with a single instance: starting it again shows the running window; `VoiceFlow.exe --exit` ends the running instance.
- Tray resident mode and a global hotkey with fallback combinations (Ctrl+Shift+Space, Ctrl+Alt+Space, Ctrl+Shift+F9); the registered combination is shown to the user.
- Compact non-activating recording overlay with listening, finalizing, result and error states, an input level bar, a hint when no sound arrives, stop and cancel.
- Settings window reachable from the main window and tray; explicit Whisper small-model download with progress, cancellation, resume support, and post-download SHA-256 verification.
- Japanese messages with the next step for each start failure; failures of a dictation are shown in the overlay instead of a dialog.
- Log of unhandled exceptions and of failed dictations and downloads, without transcript or clipboard content; one earlier file is kept as `error.log.old`.
- Diagnostic controls for development and automated checks: an audio file in place of the microphone, and an event log.

Recognition:
- Recognition-engine abstraction and Windows System.Speech adapter.
- Whisper.net / whisper.cpp CPU adapter with in-memory capture and stop-to-transcribe behavior.
- Check that the native Whisper library loads before recording; model loading during recording; release after each recognition.
- Speech detection before transcription; transcripts that only describe sounds count as empty.
- Recorder rules: the audio is kept when the microphone fails, or falls silent without an error, recording stops at 10 minutes, the reason is reported; the Windows default input device is used.
- Start failures carry a reason (session busy, engine unavailable, model damaged, Whisper runtime missing, microphone unavailable).
- Explicit resumable small-model downloader with SHA-256 verification.

SDK and IPC:
- Versioned named-pipe protocol and .NET SDK client.
- Host ping/status/start/poll/stop/cancel operations.
- A session is discarded when the client process that started it exits or gives up before it knows the session ID. The user sees such a recording in the tray and can stop it there.

Target capture and insertion:
- UI Automation and Win32 target capture of the focused element itself, off the UI thread and under a time limit, without reading input contents.
- Insertion decisions in the core: password, disabled, read-only, elevated, own-window and uncertain-identity rejection; process/window/runtime-ID revalidation after transcription.
- Direct insertion into standard edit controls with `EM_REPLACESEL`, without the clipboard; text that exceeds the length limit of a classic edit control is copied instead of being cut off.
- One verified Ctrl+V for other text fields with a writable value, with clipboard snapshot and restore decided by the clipboard sequence number, and with exclusion from clipboard history and cloud synchronization.
- Automatic insertion after a shortcut or tray dictation; automatic copy with the reason when insertion is not possible, unless that would overwrite clipboard content the user could not get back.

Packaging and checks:
- Self-contained zip for 64-bit Windows with a read-me, third-party notices and a SHA-256 file; a workflow that drafts a release from a version tag.
- End-to-end driver for Windows and the workflow that runs it.

### Covered by automated tests (run on Linux)

- Insertion decisions for every gate and every standard edit class; identity comparison; paste text clean-up; clipboard backup rules.
- Speech detection (silence, steady noise, hum, single clicks, quiet speech-like sound, margins).
- Recorder rules with a substitute device (device lost, device that cannot be stopped, time limit, input level).
- The audio-file recorder used for diagnostics.
- Recognition service: one session at a time, failure reasons, cancellation, disposal.
- Pipe server and SDK client: polling and cancelling during a long transcription, disconnecting clients, release when the client process exits, refusal reasons.
- Whisper engine: no model use for recordings without speech, missing model, native library or model that cannot be loaded, and, when a model and a sample are configured, transcription of Japanese synthetic speech, vocabulary hints and cancellation.
- Model download resume and verification against a simulated server.

These tests say nothing about behaviour that needs Windows to run.

### Checked by the Windows workflow (passed for commit 1584d41)

- Build and automated tests on Windows; start of the built app, a ping over the pipe, and a clean exit.
- Packaging: required files present, notices complete, zip and SHA-256 produced.
- End-to-end check against the packaged app: startup with a registered shortcut; insertion at the caret into a Win32 edit control and a Windows Forms text box without any use of the clipboard; a copy instead of a cut-off text when the control has a length limit; paste into a WPF text box with the earlier clipboard text or picture restored; refusal of WPF and Windows Forms password boxes and of a read-only box, with the transcript copied instead; no insertion when the focus moves during transcription; second instance; `--exit`; no private text in the log files.
- Reported only, not required to pass: Notepad, and a text area and a password field in Microsoft Edge.

### Not implemented

- Keyboard operation of the recording overlay.
- Microphone picker; the Windows default input is always used.
- User-selectable shortcut and a settings file.
- Complete Settings experience (engine selection, microphone/device controls, shortcut configuration, appearance, integrations, privacy/diagnostics pages); current settings UI only manages the Whisper small model.
- Insertion into document surfaces (Word, contenteditable), combo boxes, terminals and custom controls that do not report a writable value; these end in a copy.
- Caret/selection capture and restoration.
- Detection of targets that run at a higher integrity level without being elevated.
- Persistent push/event streaming.
- Model catalog, model selection, and storage management UI.
- Live chunked recognition, model-based VAD, GPU acceleration.
- Per-application native context-menu adapters.
- AtelIer/MovieMaker/Designer/AIStudio SDK integrations.
- Android and iOS clients.
- Installer, code signing and an update flow. The repository has no LICENSE file for VoiceFlow itself.

### Not verified

- Everything listed under "Designed to be checked by the Windows workflow" until that workflow has run.
- Microphone capture on real hardware: the default device is opened, a missing or blocked microphone is reported, unplugging keeps the audio, recording stops at 10 minutes.
- The guidance shown on a PC without the Visual C++ runtime. The GitHub runner has the runtime, so this cannot be checked there.
- Whisper accuracy with real microphones and human voices. The engine transcribes synthesized Japanese speech correctly on Linux.
- Speech detection thresholds with real laptop microphones and rooms.
- Hotkey registration under conflict and different desktop states.
- Real Windows 11 Notepad and other everyday applications; how each application exposes its focused element to UI Automation.
- Elevated applications: the refusal is tested as a decision only.
- Electron applications and Word.
- Whether every application has read the clipboard within the one-second delay before it is restored, and whether third-party clipboard managers honour the exclusion markers.
- Model download/resume behavior against real network interruptions.
- Any named application integration.

## 12. Delivery priorities

1. Keep the Windows workflow with the end-to-end check passing for every change; keep the Windows build reproducible.
2. Verify on a real PC what the runner cannot show: a real microphone, device loss, the 10-minute limit, a PC without the Visual C++ runtime, Windows 11 Notepad, a browser, and an elevated application.
3. Expand safe insertion to further control types (documents, Electron, custom controls) only when target identity, caret/selection semantics, and clipboard behavior can be proven; otherwise retain the copy fallback.
4. Verify UI Automation capture/revalidation and the global workflow against the Windows application test matrix.
5. Deliver polished Settings, keyboard operation of the overlay, and refine the recording overlay from real-machine feedback.
6. Complete SDK event/session ergonomics and integrate AtelIer as the first-party reference app.
7. Roll out the same adapter pattern to MovieMaker and Designer applications.
8. Add individually verified context-menu adapters where the target app supports them.
9. Build model catalog/management and improve low-latency streaming.
10. Before the first published release: a LICENSE file for VoiceFlow itself, and a decision on an installer and code signing.
11. Design and implement Android and iOS clients under their native platform constraints.

## 13. Decision log

- Windows-first; mobile is a separate platform-client phase.
- Local-first; remote recognition is never an implicit fallback.
- SDK-integrated apps receive text as data and own insertion.
- Global mode must capture and revalidate the original target before insertion.
- Native context-menu integration is per-app, never a universal Windows promise.
- Whisper current implementation is stop-to-transcribe, not live streaming.
- No auto model download.
- Draft PRs remain unmerged until build, runtime, and integration evidence is reviewed.
- Insertion has three methods (none, replace selection, Ctrl+V); the choice is made in the core so that it is tested on every platform.
- Standard edit controls are inserted into with a direct message and no clipboard; other writable text fields get one verified Ctrl+V; everything else is copied.
- A dictation started by the shortcut or the tray inserts automatically when that is safe and copies automatically otherwise; a dictation started in the main window does neither.
- Clipboard text placed for a paste never enters clipboard history or cloud synchronization.
- Whether a recording holds speech is decided from frame energy before the model is used.
- The Visual C++ runtime is not bundled; its presence is checked before recording.
- Recording stops at 10 minutes and on device loss, keeping the audio.
- Windows behaviour is checked by an end-to-end driver on GitHub Actions; distribution is a self-contained zip, with a draft release created from a version tag and published by a person.

The dated record of decisions, with reasons and rejected alternatives, is kept in [decisions.md](decisions.md).

Verification tracking: [Issue #7 — Windows verification and first-party SDK integration gate](https://github.com/Maguro-JP/VoiceFlow/issues/7). PR #2 remains Draft until the documented build/runtime/application gates pass.
