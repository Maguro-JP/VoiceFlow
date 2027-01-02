# VoiceFlow SDK Integration

The [Product & Technical Design](PRODUCT_SPEC.md) defines the product contract and security rules. This guide covers the current .NET SDK and the intended application integration pattern.

## Purpose and ownership

Use the VoiceFlow host as the shared microphone and speech-recognition service. Applications should not each implement their own microphone capture or speech engine.

In embedded mode, the application owns its microphone button, listening/processing UI, transcript preview, and destination field. VoiceFlow returns text as data. Do not use global keyboard injection to populate an SDK-integrated app.

In global mode, the Windows host captures and revalidates an external target before attempting insertion. These are separate flows and must not be conflated. A session started through the SDK never captures a target, never inserts and never touches the clipboard.

## Current SDK surface

The initial SDK project is `src/VoiceFlow.SDK`. It targets .NET 8 so that existing applications can reference it. Its `VoiceFlowClient` currently exposes:
- `PingAsync`
- `GetStatusAsync`
- `StartTranscriptionAsync`
- `GetTranscriptionResultAsync`
- `StopTranscriptionAsync`
- `CancelTranscriptionAsync`

The host implements ping/status, start/stop, cancellation, and polling. Start returns a session ID; polling returns the current transcript snapshot (confirmed text plus the current hypothesis); stop finalizes and returns the final transcript. Stopping a long recording can take minutes, so it uses a separate `transcriptionTimeout` (10 minutes by default); every other request uses the ordinary timeout (20 seconds by default). Polling and cancelling keep working meanwhile; a cancelled stop returns the error code `transcription_cancelled`. The current transport is polling-based; push/event streaming is not implemented.

`GetStatusAsync` returns `host-ready;engine=<engine id>;languages=<list>` when the selected engine is available, and `host-ready;recognition-unavailable` when it is not, for example because the model has not been downloaded yet. "Available" means that the model file exists and the operating system and CPU qualify (Whisper), or that a Windows recognizer is installed (Windows Speech). It does not cover the microphone, the native Whisper library, or a session that is already active; those are reported by the start request.

The host contains two local recognition adapters:
- Windows System.Speech (`windows-system-speech`), which depends on installed Windows speech resources for the requested language.
- Whisper.net / whisper.cpp CPU (`whisper.cpp-local`), which requires an installed local GGML model. The current adapter records locally and transcribes after stop; it is not true live partial recognition. While recording, polling returns an empty text; text appears while the stop request is being processed.

The host chooses the engine, not the client: Whisper when its model is installed and the operating system and CPU can run it, otherwise Windows Speech.

The small Whisper model downloader is an explicit operation with resumable transfer and SHA-256 verification. It is not automatically invoked, and an SDK client cannot trigger it: the user downloads the model in the VoiceFlow settings window. Runtime availability depends on OS, CPU instruction-set, VC++ runtime, model, and microphone prerequisites. The host checks that the native Whisper library can be loaded before it starts recording, so a missing Visual C++ runtime is reported by the start request and not after the user has spoken.

## Host behaviour that clients rely on

- One host per user: starting `VoiceFlow.exe` while it is already running shows the running window and exits, so there is never a second pipe server. The pipe is created for the current user only; a client that runs as a different user cannot connect.
- One session at a time, shared with the desktop UI. While the user is dictating with the VoiceFlow shortcut, or another client holds a session, a start request is refused.
- The user is told when a client starts a recording: VoiceFlow shows a notification, and its tray menu offers to stop the recording. Stopping it there discards the session; the next poll or stop returns `session_not_found`.
- A start whose client gives up before the response arrives does not leave a recording behind.
- While another signed-in user of the same PC runs VoiceFlow, the pipe of the second user cannot be opened, and clients cannot connect.
- A connection carries one request and one response. The host serves up to four connections at the same time and expects the request within 15 seconds. A request that is empty, is not valid JSON, has no request ID, or is longer than 65,536 characters is dropped: the host closes the connection without a response. The length limit also bounds the size of a vocabulary list.
- The microphone is the Windows default input device. Audio is held in memory in the host and is never sent over the pipe.
- A recording is limited to 10 minutes. The host does not end an SDK session at the limit: the audio stops growing, and the transcript of what was recorded is returned when the client stops the session. The same applies when the microphone is lost during a recording.
- A recording without speech completes successfully with an empty `Text`. The host looks for speech before it uses the model, and a result in which the model only describes sounds counts as empty too. Treat an empty final text as "nothing was said", not as an error.

## Recommended app UX

- AtelIer: prompt composer, layer/name fields, artwork metadata, and drawing instructions.
- MovieMaker: script editor, subtitle editor, narration notes, and editing prompts.
- FashionDesigner / CharacterDesigner / 3DDesigner: design descriptions, dimensions, material notes, and revision instructions.
- AIStudio: prompt editor and parameter descriptions.

Each app should:
1. Detect host availability and show a clear unavailable/disabled state.
2. Start microphone capture only after an explicit user action.
3. Display listening, finalizing/processing, partial-result, final-result, cancelled, and error states distinctly.
4. Allow cancellation and avoid discarding confirmed text without user intent.
5. Pass domain vocabulary hints (project names, tool terminology, character names) for that request/session only.
6. Keep voice commands separate from dictated text; require an explicit mode or clear command affordance.
7. Apply the returned final text to the app-owned destination field, preserving its own caret/selection behavior.
8. Never send audio or transcripts to an external provider unless the user explicitly selects that provider.

## Minimal .NET usage

```csharp
using VoiceFlow.SDK;

var voice = new VoiceFlowClient();
var ping = await voice.PingAsync();
if (!ping.Success)
    throw new InvalidOperationException(ping.ErrorMessage ?? ping.ErrorCode);

var start = await voice.StartTranscriptionAsync("ja-JP", vocabulary);
if (!start.Success || start.SessionId is null)
    throw new InvalidOperationException(start.ErrorMessage ?? start.ErrorCode);

while (userIsRecording)
{
    var current = await voice.GetTranscriptionResultAsync(start.SessionId);
    if (!current.Success)
        throw new InvalidOperationException(current.ErrorMessage ?? current.ErrorCode);

    transcriptPreview.Text = current.Text ?? "";
}

var final = await voice.StopTranscriptionAsync(start.SessionId);
if (!final.Success)
    throw new InvalidOperationException(final.ErrorMessage ?? final.ErrorCode);

promptTextBox.Text = final.Text ?? "";
```

The sample is illustrative: production apps must handle cancellation, host disconnects, session timeouts, and user edits that occur while recording. Verify the actual SDK signatures in the current source before copying the sample into a production project.

When the host is not running, a call does not return a failed response. The client waits for the pipe until its timeout elapses and then throws. A connection that closes without a response, or a response that does not match the request, is reported as an exception as well. Catch these around every call and show the unavailable state.

The timeout covers the whole exchange, including the wait for the pipe. For the stop request that is the transcription timeout, so a stop sent after the host has exited waits for up to 10 minutes by default. Pass a cancellation token to every call so that the user can leave earlier.

## Error and lifecycle rules

- Check `Success` and structured error fields on every response.
- Treat session IDs as opaque and do not reuse them.
- Stop and cancel are distinct: stop finalizes; cancel discards the active operation.
- Handle host shutdown/restart and pipe disconnection without losing application state.
- Do not assume that a session is recording merely because the start request was sent; confirm the returned state.
- Do not assume partial text is final or immutable.
- The client sends its process ID when starting. If that process exits, the host discards the session and releases the microphone. This cannot be detected when the host may not observe the process, for example when the app runs elevated.
- Do not keep microphone capture alive after the user leaves/cancels the relevant UI unless the user explicitly expects it.

Response statuses are `host-ready` (ping and status), `listening` (start and poll), `completed` (stop) and `cancelled` (cancel, and a stop that was cancelled).

Error codes:

| `ErrorCode` | Returned by | Meaning |
|---|---|---|
| `protocol_version_unsupported` | any request | The request used a protocol version other than 1 |
| `unknown_command` | any request | The command is not part of the protocol |
| `recognition_start_failed` | start | Recording could not start; `ErrorMessage` says why |
| `session_id_required` | poll, stop, cancel | The request carried no session ID |
| `session_not_found` | poll, stop, cancel | The session does not exist or has already ended |
| `transcription_cancelled` | stop | The session was cancelled while it was being finalized |
| `recognition_stop_timeout` | stop | Windows Speech only: the recognizer did not finish within 10 seconds. `Text` holds what was recognized so far, if anything |
| `recognition_stop_failed` | stop | Finalizing failed, or, with Whisper, the microphone failed or could not be stopped and nothing had been recorded; `ErrorMessage` says why, and `Text` holds what was recognized so far, if anything |

A start can be refused for these reasons. The wire protocol carries the reason as an English `ErrorMessage` only, so show the message or a general text rather than parsing it:

| Reason | What the user can do |
|---|---|
| Another session is already active | Finish the dictation in progress, then try again |
| The engine is unavailable or does not support the language | Open the VoiceFlow settings and download the model, or install the Windows speech resources for the language |
| The model file is damaged or not a whisper.cpp model | Download the model again in the VoiceFlow settings |
| The native Whisper library cannot be loaded | Install the Microsoft Visual C++ Redistributable (x64), then restart VoiceFlow |
| The microphone is unavailable | Connect a microphone and allow desktop apps to use it in the Windows privacy settings |

The desktop UI shows Japanese messages for the same reasons. The messages that reach SDK clients stay English.

## Testing an integration without a microphone

For development and automated checks, the host can read a WAV file in place of the microphone: start `VoiceFlow.exe` with the environment variable `VOICEFLOW_DEV_AUDIO_FILE` set to a 16 kHz mono 16-bit PCM WAV file. It applies to the Whisper engine only. Stop then returns the transcript of the whole file. This is a diagnostic control of the host, not part of the SDK contract.

## First-party rollout

AtelIer is the reference integration. Validate the SDK contract and app UX there before rolling the same thin adapter pattern into MovieMaker and the Designer applications. Track implementation, build, runtime, and app-integration verification separately.

## Runnable sample

A minimal console client is available at [`samples/VoiceFlow.SDK.Sample`](../samples/VoiceFlow.SDK.Sample/README.md). It demonstrates host discovery, Japanese transcription start, interim-result polling, finalization on Enter, and cancellation on Ctrl+C.

The sample is an integration reference, not proof of successful runtime behavior. It must be built and exercised on Windows with the VoiceFlow host and a configured recognition engine.

## Verification status

- The protocol, the pipe server and the client are covered by automated tests that run on any operating system (run on Linux): polling and cancelling during a long transcription, a stop that outlasts the ordinary timeout, clients that disconnect, release of the microphone when the client process exits, and the refusal message for a second session.
- On Windows, the workflow is designed to check only that the running app answers a ping over the pipe. That step passed for the revision before the current insertion, recognition and lifecycle code, and has not yet run on Windows for the current code.
- A complete SDK session against the Windows host with a real microphone, and the sample application, are not verified.
