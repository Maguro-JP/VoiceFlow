# VoiceFlow.E2E

A console program that checks the Windows app from end to end, the way a person uses it: it starts `VoiceFlow.exe`, presses the app's global shortcut while a real input control has the keyboard focus, and then looks at what arrived in the control and what happened to the clipboard.

It runs on Windows only. Other systems compile it as part of `dotnet build VoiceFlow.sln`, which keeps the code checked, but cannot run it.

## Before you run it

The program takes over the desktop while it runs:

- it presses keys and, when a window refuses to come to the front, clicks with the mouse;
- it replaces the content of the clipboard several times and does not put the earlier content back;
- it starts and ends VoiceFlow, Notepad and Microsoft Edge (Edge with a temporary profile of its own).

Use a machine nobody is working on, such as a CI runner or a virtual machine. Close VoiceFlow and Notepad first: the program ends only the processes it started, so it does not run a scenario that would need to end yours.

## How to run it

```powershell
./scripts/get-whisper-model.ps1 -Destination artifacts/model/ggml-small.bin
./scripts/package-windows.ps1
./scripts/run-e2e.ps1 -App artifacts/VoiceFlow/VoiceFlow.exe -Model artifacts/model/ggml-small.bin `
    -Wav tests/assets/ja-sample-16k.wav -Expect 公園を散歩
```

`run-e2e.ps1` builds the driver and starts it with these arguments:

| Argument | Meaning |
|---|---|
| `--app` | The `VoiceFlow.exe` to check |
| `--wav` | 16 kHz mono 16-bit WAV that the app uses instead of a microphone |
| `--model` | Whisper model file (GGML) |
| `--expect` | Phrase that the transcript must contain |
| `--out` | Folder for the results |
| `--external` | `report` (default), `required` or `skip`: how Notepad and Edge count, see below |

The exit code is 0 when every required scenario passed, 1 when one did not, and 2 when the arguments are unusable.

If Windows says that running scripts is disabled, first run `Set-ExecutionPolicy -Scope Process RemoteSigned`. It applies to that window only.

## How it works

The driver never looks inside the app. It talks to it through the keyboard and follows it through the event log that the app writes when `VOICEFLOW_DEV_EVENT_LOG` is set. That log holds event names and a few fields, never the recognized text.

```mermaid
sequenceDiagram
    participant D as Driver
    participant C as Input control
    participant A as VoiceFlow
    participant L as Event log

    D->>A: start with model, WAV file and event log
    A->>L: app-ready (shortcut, engine, model)
    D->>C: fill, give keyboard focus, place caret
    D->>A: press shortcut
    A->>L: recording-started, target-captured
    D->>A: press shortcut again
    A->>L: transcribing, transcribed
    A->>C: insert text, or copy it when the field must be refused
    A->>L: insert-result or copied, clipboard-restore, idle
    D->>C: read the content
    D->>D: compare control, clipboard and events with the expectation
```

Every wait has a time limit. When it runs out, the failure message lists the events seen so far. The run as a whole is limited as well: no further dictation is started after 5 minutes, and after 8 minutes the driver stops, writes the report and exits with code 1. A run without problems takes two to three minutes.

## Scenarios

| Scenario | Target | What has to happen |
|---|---|---|
| `startup` | | The app reports `app-ready` with a registered shortcut, the Whisper engine and the model |
| `native-edit` | Win32 `EDIT` holding "AB", caret between the letters | Text is inserted at the caret without any use of the clipboard |
| `native-edit-limit` | The same `EDIT`, limited to 10 characters | Nothing is inserted, because the text would be cut off; copied |
| `winforms-textbox` | Windows Forms `TextBox` | Same |
| `wpf-textbox` | WPF `TextBox` | Text is pasted at the caret; the earlier clipboard text is back afterwards |
| `wpf-textbox-image-clipboard` | WPF `TextBox`, a picture on the clipboard | Same; the clipboard still offers a picture afterwards |
| `wpf-password` | WPF `PasswordBox` | Refused as protected; the box stays empty; the transcript is copied instead |
| `winforms-password` | Windows Forms password box | Refused as protected; the box stays empty; copied |
| `wpf-readonly` | Read-only WPF `TextBox` | Refused as read-only; the text is unchanged; copied |
| `focus-moved` | Focus moves to another box while the app transcribes | Neither box changes; copied |
| `notepad` | Notepad | The text area contains the expected phrase; the earlier clipboard text is there afterwards |
| `edge-textarea` | `<textarea>` in Microsoft Edge | The complete text arrives; the password field of the page stays empty; the earlier clipboard text is back |
| `edge-password` | `<input type=password>` in Microsoft Edge | Refused as protected; the field stays empty; copied |
| `second-instance` | Starting `VoiceFlow.exe` again | The new process exits with code 0; one VoiceFlow process remains |
| `exit` | `VoiceFlow.exe --exit` | Both processes exit with code 0 |
| `log-privacy` | The app's `events.log` and `error.log` | Neither holds the expected phrase, a title of the driver's windows or the driver's clipboard text |

Notepad and Edge are not part of the driver, so their scenarios fail the run only with `--external required`. An application that is not installed is reported as "not installed", never as a pass.

## Results

Everything is written to the `--out` folder:

| File | Content |
|---|---|
| `results.md`, `results.json` | One row per scenario: required, result, details. `results.md` is also printed |
| `events.log` | The app's event log of this run |
| `error-log-tail.txt` | The last lines of the app's `error.log`, when that file exists |
| `failed-<scenario>.png` | The whole screen right after a failed scenario |
| `stopped-at-time-limit.png` | The whole screen when the run was stopped by its time limit |
| `main-window.png`, `settings.png`, `overlay-listening.png`, `overlay-result.png` | Pictures of the app's windows for the documentation |
| `windows-application-events.txt` | Crash entries from the Windows application log; written by `run-e2e.ps1` when the check failed and there are any |

A picture that could not be taken is listed in the report and does not fail the run.

## Source layout

| File | Role |
|---|---|
| `Program.cs`, `Options.cs` | Entry point and command-line arguments |
| `E2ERun.cs`, `Session.cs`, `RunDeadline.cs` | Order of the run, startup, cleanup, time limit |
| `OutputFolder.cs` | The files in the `--out` folder |
| `Dictation.cs` | One dictation: press, listen, press, wait for `idle` |
| `EventLog.cs` | Reader for the app's event log |
| `Scenarios/` | The expectations for the driver's own controls, other applications, start and exit, and the log files |
| `Targets/` | The driver's own windows: Win32, Windows Forms and WPF, all on one window thread |
| `Foreground.cs`, `KeyboardInput.cs` | Bringing a window to the front, synthetic keys and clicks |
| `ClipboardProbe.cs`, `ClipboardState.cs` | Known clipboard content before a dictation and what is there afterwards |
| `AppUnderTest.cs`, `WindowFinder.cs`, `Uia.cs` | The app's process and windows; UI Automation for other applications |
| `Screenshots.cs`, `AppWindowPictures.cs`, `Report.cs` | Pictures and the content of the result files |
| `NativeMethods.cs` | Win32 declarations |
| `Support.cs` | Failure types, the time limits of all waits, small helpers |
