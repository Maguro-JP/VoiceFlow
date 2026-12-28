# VoiceFlow Architecture

The normative product and technical decisions are maintained in [PRODUCT_SPEC.md](PRODUCT_SPEC.md). This document describes the implementation boundaries and runtime data flow. When this document conflicts with the product specification, update both and treat the product specification as the source of truth.

## Component boundaries

```text
                 +---------------------------+
                 |     Application Clients   |
                 | AtelIer / MovieMaker / ...|
                 +-------------+-------------+
                               | .NET SDK
                               | versioned local IPC
+------------------------------v-------------------------------+
|                       Windows Host                            |
|  Tray / Hotkey / Overlay / Settings / UIA Target / Insertion   |
|                              |                                |
|                       Recognition Service                     |
|                              |                                |
|              IVoiceRecognitionEngine                          |
|                  /                    \                       |
|        System.Speech                 Whisper.net               |
|        Windows resources             local GGML model          |
+---------------------------------------------------------------+
```

## Responsibilities

### VoiceFlow Core
- Engine contract, engine selection/capability checks, and session lifecycle.
- Language and vocabulary configuration.
- Transcript segments, finalization, cancellation, and structured errors.
- Normalization and diagnostics, without WPF or target-window dependencies.

### Windows Host
- WPF shell, tray lifecycle, global hotkey, overlay, settings.
- Microphone capture state and user-visible lifecycle.
- UI Automation target snapshot and revalidation (initial identity/capability capture; no text content is read).
- Conservative synchronous WM_PASTE insertion for verified native Win32 Edit/RichEdit controls, with clipboard backup and sequence-number race checks.
- Unsupported browser/Electron/custom controls remain copy-only; generalized insertion and non-native caret/selection handling are not implemented.
- Named-pipe server and local security policy.

### SDK / IPC
- Versioned request/response contract.
- Ping/status/start/poll/stop/cancel in the initial implementation.
- Structured session IDs and errors.
- Polling is current; push/event streaming is planned.
- No audio is sent through IPC unless a future, separately specified feature explicitly requires it.

### Application adapters
- A thin SDK adapter inside each app.
- The app owns its microphone button, transcript preview, domain vocabulary, and destination field.
- Embedded mode returns text as data and never sends global keystrokes to a foreground control.
- Integrate AtelIer first, then MovieMaker and Designer applications.

## Recognition engine flow

1. Host checks engine availability and prerequisites.
2. Recognition service creates one active session and starts capture.
3. Engine emits provisional transcript updates where supported.
4. Stop finalizes the session; cancel discards it.
5. Service returns a stable final transcript or a structured failure.

Current local engines:
- **System.Speech:** depends on installed Windows speech recognition resources for the requested language.
- **Whisper.net / whisper.cpp CPU:** captures 16 kHz mono audio into a temporary local WAV and runs inference after stop. It is stop-to-transcribe, not true live streaming. The small model is installed only through an explicit download operation and SHA-256 is checked before installation.

Engine selection must be observable and fail with actionable diagnostics. Do not silently switch to a cloud engine. The bundled Whisper runtime has stricter OS/CPU/VC++ prerequisites than the WPF host; detect them rather than assuming every Windows host can load it.

## Global target and insertion flow

Current code captures the focused UIA element's process ID, root window handle, runtime ID, control type, password/enabled state, and ValuePattern/TextPattern capability before recording. It deliberately does not read the input value. Password and read-only fields are rejected. After transcription, the focused element is reacquired and process/window/runtime identity is compared. This is an initial capture/revalidation layer, not yet a complete compatibility implementation.

1. Capture the original focused process/window and UIA element identity before presenting the overlay.
2. Record supported edit patterns and protected/read-only state; selection/caret capture is not yet implemented.
3. Reject password/protected controls and disabled/read-only controls.
4. After transcription, reacquire and revalidate the original target. Never trust the overlay's current foreground focus.
5. Current insertion is restricted to a whitelist of native Edit/RichEdit controls. It sends synchronous WM_PASTE to the captured child HWND so the control consumes the clipboard before restoration.
6. Clipboard backup is restored only if the clipboard sequence number and dictated text still match the value VoiceFlow placed. If another app changes the clipboard, VoiceFlow leaves that new clipboard content untouched.
7. Browser/Electron/custom controls, uncertain target identities, and unsupported controls remain manual-copy only. Do not use generic SendInput as a fallback.

A UIA ValuePattern write that replaces an entire field is not a valid substitute for inserting at the caret. SendInput is not a universal or security-boundary bypass.

## Windows context-menu constraint

There is no supported universal Windows extension point that inserts a VoiceFlow command into every third-party text-field context menu. The universal entry points are tray and global hotkey. Native context-menu support is a separate adapter per application and is claimed only after a real application test. Do not use a generic Explorer shell verb as evidence of text-field integration.

## IPC and security

- Named pipe only; no network listener by default.
- Restrictive pipe ACLs and local-user/process authorization.
- Version every message and validate payload size, command, request/session ID, and state transition.
- No transcript/audio logging by default.
- Explicit microphone activation, visible capture state, and immediate cancellation.
- Temporary audio files are local, access-restricted, and cleaned up on success, failure, and cancellation.
- Unsupported or ambiguous insertion paths fail closed.

## Platform expansion

Android and iOS are independent native clients. Reuse platform-neutral session, transcript, engine, and SDK concepts. Do not port Windows UI Automation, Win32 hotkeys, or named pipes as if they were cross-platform abstractions. Android IME and iOS custom-keyboard/app workflows require platform-specific permission and lifecycle designs.

## Verification discipline

Keep implementation, build verification, automated tests, runtime verification, and per-app integration verification separate. A compile does not prove microphone availability, recognition accuracy, safe insertion, or context-menu compatibility. See [PRODUCT_SPEC.md](PRODUCT_SPEC.md) for the required test matrix and release gates.


## Main-window invocation limitation

Starting dictation by clicking the visible VoiceFlow main-window microphone button cannot reliably identify the external control that was focused before the click: the click has already moved focus into VoiceFlow. The main-window button therefore starts transcript/copy-only mode and deliberately does not capture a global target. Global target capture is reserved for invocation paths that do not activate the VoiceFlow window (global hotkey and tray command). Do not change this behavior unless the implementation first preserves and securely revalidates the previously focused external target.
