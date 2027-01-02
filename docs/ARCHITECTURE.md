# VoiceFlow Architecture

The normative product and technical decisions are maintained in [PRODUCT_SPEC.md](PRODUCT_SPEC.md). This document describes the implementation boundaries and runtime data flow. When this document conflicts with the product specification, update both and treat the product specification as the source of truth.

Statements about Windows behaviour in this document describe what the code does. Whether that behaviour has been observed on Windows is tracked separately; see "Verification discipline" below and section 11 of the product specification.

## Component boundaries

```text
                 +---------------------------+
                 |    Application clients    |
                 | AtelIer / MovieMaker / ...|
                 +-------------+-------------+
                               | VoiceFlow.SDK (.NET 8)
                               | versioned named pipe, current user only
+------------------------------v---------------------------------+
|               VoiceFlow.exe (Windows host, WPF)                 |
|  Tray / Hotkey / Overlay / Settings / Single instance           |
|  Target capture (UI Automation, Win32) / Insertion / Clipboard  |
|  Microphone (wave input) / Windows Speech adapter               |
|                               |                                 |
|  +----------------------------v------------------------------+  |
|  |          VoiceFlow.Core (no Windows-only API)             |  |
|  |  Recognition service and session / Pipe server            |  |
|  |  Whisper engine / Speech detector / Recorder rules        |  |
|  |  InsertionPolicy / ClipboardBackupPolicy / Model manager  |  |
|  +-----------------------------------------------------------+  |
+-----------------------------------------------------------------+
```

| Project | Target | Role |
|---|---|---|
| `src/VoiceFlow` | net10.0-windows | The Windows host: windows, tray, hotkey, microphone, target capture, insertion |
| `src/VoiceFlow.Core` | net10.0 | Platform-neutral core: sessions, Whisper engine, speech detection, recorder rules, insertion decisions, pipe server, model download |
| `src/VoiceFlow.SDK` | net8.0 | Client library and wire contract for other applications |
| `samples/VoiceFlow.SDK.Sample` | net10.0 | Console example of the SDK flow |
| `tests/VoiceFlow.Core.Tests` | net10.0 | Automated tests; they run on any operating system |
| `tests/VoiceFlow.E2E` | net10.0-windows | End-to-end driver for the Windows app; runs on Windows only |

## Responsibilities

### VoiceFlow Core
- Engine contract (`IVoiceRecognitionEngine`), the single active session (`VoiceFlowRecognitionService`, `VoiceFlowRecognitionSession`), cancellation, and failures with a reason (`VoiceFlowRecognitionException`, `VoiceFlowErrorReason`).
- The Whisper engine, the speech detector, transcript clean-up, and the explicit model download.
- Recorder rules (`CaptureDeviceRecorder`): keep the audio when the device fails, stop at the time limit, report why capture ended.
- Insertion decisions (`InsertionPolicy`, `TargetFacts`) and the rules for setting the clipboard aside (`ClipboardBackupPolicy`). They call nothing in the operating system, so they are covered by tests on any platform.
- The named-pipe server for SDK clients.
- No WPF, no Win32 focus API, no UI Automation.

### Windows Host
- WPF shell, single instance, tray lifecycle, global hotkey with fallback combinations, recording overlay, settings.
- Microphone capture through the Windows wave input API (`MicrophoneRecorder`) and the Windows Speech adapter.
- Target capture and revalidation (`ExternalTextTargetCapture`): gathers the facts about the focused control through UI Automation and Win32. Only identity and state are read; the content of the control is never read.
- Insertion (`TextInsertionService`) by the method the policy chose, clipboard snapshot and restore (`ClipboardSnapshot`, `ClipboardText`).
- Japanese user-facing messages. Exception messages from the core stay English because SDK clients receive them.
- Error log and the diagnostic event log.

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

1. The host chooses the engine (`VoiceFlowEngineFactory`). `VOICEFLOW_ENGINE=windows` selects Windows Speech. Otherwise Whisper is selected when the model file exists and the operating system and CPU can run the bundled library, or when `VOICEFLOW_ENGINE=whisper` is set. In every other case Windows Speech is selected. `Inspect()` reports the same choice without loading anything (a file lookup plus operating system and CPU checks), so the UI can show the engine and a missing model cheaply.
2. The recognition service creates one active session, shared by the desktop UI and SDK clients, and starts capture. Engine work runs on the thread pool.
3. The engine emits provisional transcript updates where supported.
4. Stop finalizes the session; cancel discards it.
5. The service returns a stable final transcript or a failure with a reason.

Current local engines:
- System.Speech (`windows-system-speech`): depends on installed Windows speech recognition resources for the requested language. Results below a confidence of 0.35 are dropped. It listens to the default audio device itself. The adapter applies the same 10-minute limit as the recorder and reports a recognition that ends by itself as a lost device. At the limit it stops listening by itself. When the device is lost, the text confirmed until then is returned; when stopping itself fails, the failure is reported, and the incomplete text is offered for copying instead of being inserted. None of this has been exercised on Windows.
- Whisper.net / whisper.cpp CPU (`whisper.cpp-local`): captures 16 kHz mono audio in memory and runs inference after stop. It is stop-to-transcribe, not true live streaming. The small model is installed only through an explicit download operation and SHA-256 is checked before installation.

Engine selection must be observable and fail with actionable diagnostics. Do not silently switch to a cloud engine. The bundled Whisper runtime has stricter OS/CPU/VC++ prerequisites than the WPF host; they are detected rather than assumed.

### Whisper start and stop

Start, in this order:
1. The model file must exist, begin like a whisper.cpp model and not be cut off, and the operating system and CPU must be supported (Windows 11 or Windows Server 2022 or later; on x64, AVX, AVX2 and FMA). At the default location the size must be that of the downloaded model. The check comes first because whisper.cpp ends the whole process when a file stops within its first part. A model that fails the check is reported as `ModelInvalid`.
2. Runtime probe: the native Whisper library is loaded before anything is recorded. The outcome is kept for the life of the process, including a failure. A failed load is reported as `WhisperRuntimeMissing` and nothing is recorded. The usual cause on Windows is a missing Microsoft Visual C++ Redistributable, which is not bundled. The probe runs before recording because a failure after the user has finished speaking would lose what was said.
3. The recorder starts.
4. Model preload: the model file is read on the thread pool while the user speaks, so stopping does not have to wait for it. A preload failure is reported by the transcription that needs the model, and not at all when the recording holds no speech.

Stop, in this order:
1. The recorder returns everything it captured.
2. Speech detection (`SpeechDetector`): the recording is measured in 30 ms frames after a high-pass filter. A frame counts as loud when its level reaches three times the recording's own noise floor (the 10th-percentile frame), with the threshold kept between 0.0015 and 0.02. Speech is present when some window of about one second contains at least five loud frames. A recording without speech yields an empty transcript and the model is not used at all. This matters because the model invents stock phrases when it is given silence or steady noise.
3. The speech is trimmed to the first and last such frame with a 500 ms margin, padded to at least 1.5 seconds, and transcribed. The thread count follows half of the logical processors, is limited to 8, and does not fall below 4 on a machine that has at least four.
4. A transcript that consists only of bracketed annotations (the model's descriptions of sounds, such as applause or music) counts as empty, for partial results as well.
5. The model is released when the recognition ends.

### Recorder rules

`CaptureDeviceRecorder` in the core holds the rules; `MicrophoneRecorder` in the host only connects it to the wave input device that Windows uses by default (16 kHz, mono, 16-bit, 100 ms blocks). There is no microphone picker.

- Audio is kept in memory only. Nothing is written to disk.
- When the device fails or cannot be stopped, the audio captured so far is kept and transcribed. The failure is reported (`MicrophoneUnavailable`) only when nothing was recorded.
- Capture stops by itself at `MicrophoneRecorder.MaxDuration` (10 minutes) and keeps the audio.
- A device that has delivered audio and then delivers nothing for three seconds counts as lost. Some drivers stop without reporting an error.
- `Ended` completes with `CaptureEndReason.DeviceLost` or `CaptureEndReason.MaxDurationReached` when capture ends by itself, and never faults. The session passes it on as `CaptureEnded`; the host then runs the normal stop path and tells the user why.
- `InputLevel` is the peak (0 to 1) of the most recent block. The overlay shows it as a level bar and shows a hint when no sound arrives for about three seconds.

### Failure reasons

Failures that the user can act on are thrown as `VoiceFlowRecognitionException` with a `VoiceFlowErrorReason`:

| Reason | Meaning |
|---|---|
| `SessionBusy` | Another session, from the UI or an SDK client, is already active |
| `EngineUnavailable` | The selected engine cannot run (for example the model file is missing) or does not support the language |
| `WhisperRuntimeMissing` | The native Whisper library could not be loaded |
| `ModelInvalid` | The model file is damaged, cut off or not a whisper.cpp model |
| `MicrophoneUnavailable` | No microphone, the microphone could not be opened, or it failed before delivering any audio |

The host maps each reason to a Japanese message with the next step (open Settings, install the Visual C++ runtime and restart, open the Windows microphone privacy settings). SDK clients receive the English message with the error code `recognition_start_failed`.

## Global target and insertion flow

This subsystem decides whether recognized text may be put into another application's input field, and how. Every rule is a gate: a fact that could not be read, or two facts that disagree, means "do not insert". Text that lands in the wrong place cannot be taken back, while text that is only copied costs the user one keystroke.

### Target capture

1. A dictation started by the global hotkey or the tray command starts `ExternalTextTargetCapture.CaptureFocusedTargetAsync()` first, before anything can move the focus. The recording starts without waiting for the result. The overlay is a non-activating window, so showing it does not take the focus from the target.
2. UI Automation calls cross into the other application and can be slow, fail or hang. They run on a thread-pool thread, never on the UI thread, under a time limit. An answer that arrives after the limit is ignored.
3. Only the focused element itself is examined, never an ancestor. The observations (`TargetFacts`) are: whether an element was found; its process, control type, runtime identifier and own window handle; its password, enabled and keyboard-focus flags; whether it offers a value pattern and whether that value is read-only; the foreground window; the keyboard focus window with its process, top-level window, class name, real class name, and for standard edit controls its style bits and password character; whether the receiving process is elevated; and VoiceFlow's own process and elevation. Each value is read on its own, and a value that could not be read stays "unknown". A UI Automation provider that answers "not supported" for the password, enabled or focus flag counts as unknown, not as "no".
4. A browser builds its accessibility tree only after the first request, so a refusal other than "password field" is asked again for up to 500 ms while the same window stays in front.
5. The result always carries a snapshot, also for a control that cannot be inserted into, so that the reason can be shown and logged. Only when nothing could be observed within the limit is there no snapshot.

### Decision

`InsertionPolicy.Decide(TargetFacts)` in the core returns one of three methods, `None`, `ReplaceSelection` or `CtrlV`, and for `None` the reason. The gates, in order:

1. A password field is refused first, so that no other reason can hide it.
2. Rights: the target must not be elevated unless VoiceFlow is elevated too. Rights that cannot be read count as elevated whenever a window is in front.
3. VoiceFlow's own windows are refused.
4. There must be a focused element, and a control that is plainly not a text input (a button, a list, a pane) is reported as such.
5. Identity: the keyboard focus window must belong to the element's process and sit inside the foreground window; the element must have the keyboard focus and a runtime identifier.
6. The password and enabled flags must have been read, and the control must be enabled.
7. Standard edit control (window class or real class `Edit`, `RichEdit20W`, `RICHEDIT50W`, `RICHEDIT50WPT` or `RichEditD2DPT`; the real class covers superclassed controls such as Windows Forms text boxes; the control is asked for its kind with `WM_GETOBJECT`, because Windows does not name the standard class for controls with visual styles): its own window state decides. A password style or password character refuses it as protected, the read-only style refuses it as read-only, a UI Automation value that is read-only does so as well, and unreadable state refuses it. When the focused element is that window, the method is `ReplaceSelection`.
8. Anything else is pasted into only when the focused element's control type is Edit, it offers a value pattern, and that value is not read-only. An element with a window of its own must be the keyboard focus window. The method is then `CtrlV`.
9. Documents, combo boxes, terminals, custom controls that do not report this and everything unreadable stay `None`.

### Methods

| Method | Used for | How the text is inserted |
|---|---|---|
| `ReplaceSelection` | Standard edit controls | The message `EM_REPLACESEL` is sent once to the control, with a time limit and marked as undoable. The text goes in at the caret, replaces a selection if there is one, and the clipboard is not touched |
| `CtrlV` | Other text fields with control type Edit that state their value can be changed (browser text fields, WPF text boxes). One with a window of its own must hold the keyboard focus | The text is placed on the clipboard for a moment, one Ctrl+V is sent, and the earlier clipboard content is put back about one second later |
| `None` | Everything else | Nothing is sent. The transcript is copied for the user instead |

`EM_REPLACESEL` is used rather than a paste message because it needs no clipboard at all, acts at the caret, and is one undo step. A value-pattern write is not used because it replaces the whole field. Typing the text as individual keystrokes is not used because a focus change half-way would put the rest into another field.

Before `EM_REPLACESEL` is sent, the target is revalidated, and on a worker thread the focus is checked once more and the edit control's password and read-only state is read again. The control is also asked for its length and its selection, never for its content. A classic `Edit` control is asked for its limit as well: text that does not fit is not sent and is copied instead (`TooLong`). The message is sent once. Afterwards the length is read again, and a shortfall is reported as `InsertedIncompletely`; for rich edit controls this is the only check, and it needs an empty selection. When the control does not answer in time, the result is "no response" and the text is never sent again, because it may still arrive.

### Ctrl+V gates and sequence

The text for this path has every run of line breaks and other control characters turned into one space (`InsertionPolicy.SanitizeForPaste`), because a pasted line break can send a chat message or run a command in the receiving application.

1. Wait up to one second until Ctrl, Shift, Alt and the Windows keys are physically up. The shortcut that stopped the dictation may still be held. Keys are never released on the user's behalf.
2. Take a detached copy of the clipboard. If its main content cannot be saved, the clipboard is not overwritten and the attempt ends. The transcript is then not copied automatically either, because that would destroy the same content; the user can press the copy button.
3. Write the text to the clipboard with the marker that keeps it out of the clipboard history and the cloud clipboard, and remember the clipboard sequence number.
4. Revalidate the target off the UI thread.
5. Back on the UI thread, with nothing awaited in between: the same window is in front, the same window has the keyboard focus, the clipboard sequence number is unchanged, and the modifier keys are up. Then exactly four keyboard events (Ctrl down, V down, V up, Ctrl up) are sent in one `SendInput` call, and Windows must report that it accepted all four.
6. The result is "paste sent", not "inserted": whether the application pasted cannot be confirmed. The overlay keeps the transcript and the copy button.
7. About one second later the earlier clipboard content is put back, but only if the clipboard sequence number is still the one VoiceFlow produced. If the user or another application copied something in the meantime, that newer content is left alone.

On any failure before the keys are sent, the clipboard is restored immediately and nothing is sent. If somebody copied something in the meantime, that content is left alone and the transcript is not copied automatically. If Windows accepts only part of the four events, the keys that were pressed are released, the attempt is reported as failed, and the clipboard is restored after the same delay. Only one insertion runs at a time; a call made while another insertion or its clipboard restore is pending returns "busy" without touching anything.

### Clipboard snapshot, restore and history exclusion

- The snapshot holds the main formats only: Unicode text, HTML, rich text, PNG and device-independent bitmap images, and file lists, up to 64 MB in total. Other application formats are left out on purpose, because reading them can be slow and can have side effects in the application that owns them.
- The restore outcome is reported as one of: nothing to restore (the clipboard was empty), restored, restored partially (formats that are not saved were lost), left the user's newer content, or failed.
- The decision to restore uses the clipboard sequence number only. It is read without opening the clipboard, so another application that happens to hold the clipboard open cannot make it look as if the content had changed.
- Text placed for a paste, and the content that is put back afterwards, carry the marker that excludes them from the Windows clipboard history and from cloud synchronization.
- A transcript copied for the user (by the copy button or automatically) stays in the local clipboard history but carries the marker that keeps it from being uploaded to the cloud clipboard.

### Elevated targets

Windows silently drops messages and keystrokes sent to a process with higher rights, so such an insertion could never be confirmed. Elevation is read from the token of the process that receives the input. A target that is elevated while VoiceFlow is not, or whose token cannot be read, is refused and the transcript is copied. VoiceFlow never asks for elevation and never tries to bypass the boundary. Applications that run at a higher integrity level without being elevated are not detected by this check.

### After a dictation

| Dictation started by | When the transcript is ready |
|---|---|
| Hotkey or tray | If the captured control can be inserted into and is still the focused one, the text is inserted automatically. Otherwise the transcript is copied automatically and the overlay says so, with the reason |
| Microphone button in the main window | Nothing is inserted and nothing is copied automatically. The user copies with the copy button |

An empty transcript is neither inserted nor copied. The transcript is shown in the main window and its copy button is enabled before insertion is attempted, so the text stays available whatever happens next.

### Time limits

| Step | Limit |
|---|---|
| Target capture | 2 s |
| Revalidation | 1.5 s |
| Repeated capture while an application finishes describing itself | up to 500 ms, every 75 ms |
| Waiting for modifier keys to be released | 1 s, checked every 25 ms |
| `EM_REPLACESEL` answer | 2 s |
| Password-character query to an edit control | 300 ms |
| Delay before the clipboard is restored after a paste | 1 s |

## Application lifecycle

- Single instance: the first process creates a named event. A second `VoiceFlow.exe` signals it and exits with code 0, and the first process shows its main window. When the running instance has higher rights, a second start ends without showing its window. No second tray icon, hotkey or pipe server is created.
- `VoiceFlow.exe --exit` signals a second named event. The running process shuts down through the same path as the tray's exit command, and both processes exit with code 0. The requesting process returns once a new VoiceFlow could start. Without a running process it exits with code 0 and creates nothing. It exits with code 1 when the running instance has higher rights and cannot be asked, or does not end within 12 seconds.
- Global hotkey: the first combination that can be registered out of Ctrl+Shift+Space, Ctrl+Alt+Space and Ctrl+Shift+F9. The registered name is shown in the main window, the tray menu and the tray tooltip. When a fallback is in use, or nothing could be registered, the user is told at startup. There is no user-selectable shortcut and no settings file.
- Closing the main window hides it; the app keeps running in the notification area and says so the first time.
- Failures of a dictation are shown in the overlay, which does not take the focus, together with a button for the next step where there is one (open Settings, open the microphone permission page, download the Visual C++ runtime). A modal message box appears only when the app itself cannot start.
- Settings is a modeless window, so that the overlay stays usable while it is open.
- An exit request waits for a clipboard restore that is still due after a paste. Whatever ends the app, signing out included, the restore is done at the latest when it exits.
- A shortcut press while a dictation is still starting takes it back: the dictation is cancelled as soon as the microphone is open.
- A recording started by an SDK client is announced with a notification and in the tray tooltip, and the tray menu offers to stop it, which discards it.
- Unhandled exceptions and the failures of a dictation, a model download or a cleanup are written to `%LOCALAPPDATA%\MaguroJP\VoiceFlow\error.log` with their type, HRESULT, message and stack. Transcript text and clipboard content are never written, and when the log passes about 1 MB it is kept once as `error.log.old` and a new one is started. The app keeps running only when startup had completed, and shows one short message at a time.

## Diagnostics

Two environment variables exist for development and automated checks. Without them the app does nothing extra.

| Variable | Effect |
|---|---|
| `VOICEFLOW_DEV_AUDIO_FILE` | The Whisper engine reads this 16 kHz mono 16-bit PCM WAV file instead of the microphone. The input level follows the file by elapsed time, and stop returns the whole file however short the wait. A missing or unusable file is reported as `MicrophoneUnavailable` |
| `VOICEFLOW_DEV_EVENT_LOG` | The app appends one UTF-8 line per event to this file and flushes it immediately. The format is a UTC timestamp, a tab, the event name, a tab, and `key=value` fields separated by semicolons. Transcript text, window titles and field content are never written |

Events:

| Event | When | Fields |
|---|---|---|
| `app-ready` | Tray, hotkey and pipe server are up | `hotkey`, `engine`, `model` |
| `second-instance` | Another process asked this one to show its window | |
| `exit-requested` | `--exit` was received | |
| `recording-started` | The microphone session started | `source` (`hotkey`, `tray` or `main`) |
| `target-captured` | Capture finished (hotkey and tray only) | `status`, `method`, `reason`, `process`, `class`, `controlType` |
| `transcribing` | Stop was requested | |
| `transcribed` | The transcript is available | `chars` (length only) |
| `insert-result` | Insertion returned | `status`, `method` |
| `copied` | The transcript was put on the clipboard | `mode` (`auto` or `manual`) |
| `clipboard-restore` | The delayed restore finished | `outcome` |
| `cancelled` | The dictation was cancelled | |
| `error` | A failure was shown to the user | `reason` |
| `idle` | Everything for this dictation is finished, including the clipboard restore, and a new one can start | |

Within one dictation, `recording-started` and `target-captured` usually come first, in either order. `target-captured` is written when the lookup finishes, so it can come after `transcribing` or `transcribed` when the other application answers slowly; it always precedes `insert-result`, `copied` and `idle`. `transcribing` and `transcribed` follow the recording, then `insert-result` when an insertion was attempted and `copied` when the transcript was copied, then `clipboard-restore` after a paste, and `idle` is last. If a new dictation starts before the clipboard restore of the previous one, `clipboard-restore` appears within the new dictation and the previous one has no `idle` of its own. The end-to-end driver follows the app through this log, which is why the event and field names are a fixed interface.

## Windows context-menu constraint

There is no supported universal Windows extension point that inserts a VoiceFlow command into every third-party text-field context menu. The universal entry points are tray and global hotkey. Native context-menu support is a separate adapter per application and is claimed only after a real application test. Do not use a generic Explorer shell verb as evidence of text-field integration.

## IPC and security

- Named pipe only; no network listener by default.
- The pipe is created for the current user only.
- The number of pipe instances is not limited; at most four connections are served at once. A request must arrive within 15 seconds; a request longer than 65,536 characters is dropped without a response and without being read to its end.
- The pipe name is the same for every user of the PC. While another signed-in user runs VoiceFlow, the pipe cannot be opened; this is written to `error.log`, retried every five seconds, and affects SDK clients only.
- Every message carries a version. Command, request ID, session ID and state transition are validated.
- No transcript or audio is logged.
- Explicit microphone activation, visible capture state, and immediate cancellation.
- Audio is held in memory only and is never written to disk.
- When an SDK client that started a recording exits, or gives up before it has received the session ID, the session is discarded and the microphone is released.
- Unsupported or ambiguous insertion paths fail closed.

## Windows end-to-end check

`tests/VoiceFlow.E2E` is a console program that checks the packaged app the way a person uses it. It starts `VoiceFlow.exe` with a Whisper model, a WAV file of synthetic speech in place of a microphone and the event log, presses the global shortcut while a real input control has the keyboard focus, and then compares the control, the clipboard and the logged events with the expectation. It never looks inside the app.

- Its own controls (Win32 edit control, Windows Forms text box, WPF text box, password boxes, a read-only box) are required scenarios: text arrives at the caret, the clipboard is untouched for standard edit controls and restored after a paste, password and read-only fields stay unchanged and the transcript is copied instead, and a focus change during transcription prevents insertion.
- Lifecycle scenarios check the second instance and `--exit`. A last scenario looks for recognized text, window titles and clipboard content in the log files.
- Notepad and a page in Microsoft Edge are tried as well. Their outcome is reported and does not fail the run unless it is asked to.
- Every wait has a time limit. The run starts no new dictation after 5 minutes and stops after 8 minutes, so that a report is always written.

The Windows workflow (`.github/workflows/windows.yml`) runs on pull requests: build and tests, start and exit of the built app, the test model (cached), packaging, and this check against the package that was just built. The results and the package are uploaded as workflow artifacts. Details are in [tests/VoiceFlow.E2E/README.md](../tests/VoiceFlow.E2E/README.md).

The runner has no microphone and already has the Visual C++ runtime, so a real microphone and the guidance for a PC without that runtime cannot be checked there.

## Packaging and release

- `scripts/package-windows.ps1` publishes the host as a self-contained app for 64-bit Windows (not trimmed, not a single file), adds the read-me and the third-party notices from `packaging/`, checks that every required file is present and that the notices name every bundled NuGet package and version, and produces the folder, a zip that contains that folder, and the SHA-256 of the zip.
- The Visual C++ runtime is not bundled. The app checks for it before recording and tells the user where to get it.
- `.github/workflows/release.yml` runs when a tag that starts with "v" is pushed. It repeats build, tests, packaging and the end-to-end check, and attaches the zip and its SHA-256 to a draft release (`scripts/draft-release.ps1`). A published release is never changed by the script; a person publishes the draft.
- There is no installer and no code signing yet.

## Platform expansion

Android and iOS are independent native clients. Reuse platform-neutral session, transcript, engine, and SDK concepts. Do not port Windows UI Automation, Win32 hotkeys, or named pipes as if they were cross-platform abstractions. Android IME and iOS custom-keyboard/app workflows require platform-specific permission and lifecycle designs.

## Verification discipline

Keep implementation, build verification, automated tests, runtime verification, and per-app integration verification separate. A compile does not prove microphone availability, recognition accuracy, safe insertion, or context-menu compatibility. See [PRODUCT_SPEC.md](PRODUCT_SPEC.md) for the required test matrix and release gates.

Three kinds of evidence exist, and they are not interchangeable:

| Evidence | What it covers | State |
|---|---|---|
| Automated tests on any operating system (`tests/VoiceFlow.Core.Tests`) | Insertion decisions, paste text clean-up, clipboard backup rules, speech detection, recorder rules, the WAV recorder, the recognition service, the pipe server, the model download, and Whisper with synthetic speech when a model is configured | Run on Linux |
| Windows workflow with the end-to-end check | Build and tests on Windows, start and exit, packaging, insertion into real controls, clipboard restore, refusal of password and read-only fields, second instance and `--exit` | Not yet run on Windows for the current code. The build, test, start and exit steps passed for the revision before the insertion, recognition and lifecycle changes |
| A real PC | A real microphone, device loss and the 10-minute limit with real hardware, Windows 11 Notepad and other everyday applications, a PC without the Visual C++ runtime, elevated applications, Electron applications, Word, accuracy with human voices | Not verified |

A Linux build proves only that the code compiles.

## Main-window invocation limitation

Starting dictation by clicking the visible VoiceFlow main-window microphone button cannot reliably identify the external control that was focused before the click: the click has already moved focus into VoiceFlow. The main-window button therefore starts transcript-only mode: it does not capture a target, never inserts and never copies automatically. Global target capture is reserved for invocation paths that do not activate the VoiceFlow window (global hotkey and tray command). Do not change this behavior unless the implementation first preserves and securely revalidates the previously focused external target.

A dictation started from the tray menu does capture a target, but opening the menu moves the keyboard focus away from the text field, so such a dictation is expected to end in a copy.
