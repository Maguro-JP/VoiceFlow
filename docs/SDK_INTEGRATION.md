# VoiceFlow SDK Integration

The [Product & Technical Design](PRODUCT_SPEC.md) defines the product contract and security rules. This guide covers the current .NET SDK and the intended application integration pattern.

## Purpose and ownership

Use the VoiceFlow host as the shared microphone and speech-recognition service. Applications should not each implement their own microphone capture or speech engine.

In **embedded mode**, the application owns its microphone button, listening/processing UI, transcript preview, and destination field. VoiceFlow returns text as data. Do not use global keyboard injection to populate an SDK-integrated app.

In **global mode**, the Windows host captures and revalidates an external target before attempting insertion. These are separate flows and must not be conflated.

## Current SDK surface

The initial SDK project is `src/VoiceFlow.SDK`. Its `VoiceFlowClient` currently exposes:
- `PingAsync`
- `GetStatusAsync`
- `StartTranscriptionAsync`
- `GetTranscriptionResultAsync`
- `StopTranscriptionAsync`
- `CancelTranscriptionAsync`

The host implements ping/status, start/stop, cancellation, and polling. Start returns a session ID; polling returns the current transcript snapshot (confirmed text plus the current hypothesis); stop finalizes and returns the final transcript. Stopping a long recording can take minutes, so it uses a separate `transcriptionTimeout` (10 minutes by default). Polling and cancelling keep working meanwhile; a cancelled stop returns the error code `transcription_cancelled`. The current transport is polling-based; push/event streaming is not implemented.

The host contains two local recognition adapters:
- Windows System.Speech, which depends on installed Windows speech resources for the requested language.
- Whisper.net / whisper.cpp CPU, which requires an installed local GGML model. The current adapter records locally and transcribes after stop; it is not true live partial recognition.

The small Whisper model downloader is an explicit operation with resumable transfer and SHA-256 verification. It is not automatically invoked. Runtime availability depends on OS, CPU instruction-set, VC++ runtime, model, and microphone prerequisites.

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

## Error and lifecycle rules

- Check `Success` and structured error fields on every response.
- Treat session IDs as opaque and do not reuse them.
- Stop and cancel are distinct: stop finalizes; cancel discards the active operation.
- Handle host shutdown/restart and pipe disconnection without losing application state.
- Do not assume that a session is recording merely because the start request was sent; confirm the returned state.
- Do not assume partial text is final or immutable.
- The client sends its process ID when starting. If that process exits, the host discards the session and releases the microphone. This cannot be detected when the host may not observe the process, for example when the app runs elevated.
- Do not keep microphone capture alive after the user leaves/cancels the relevant UI unless the user explicitly expects it.

## First-party rollout

AtelIer is the reference integration. Validate the SDK contract and app UX there before rolling the same thin adapter pattern into MovieMaker and the Designer applications. Track implementation, build, runtime, and app-integration verification separately.

## Runnable sample

A minimal console client is available at [`samples/VoiceFlow.SDK.Sample`](../samples/VoiceFlow.SDK.Sample/README.md). It demonstrates host discovery, Japanese transcription start, interim-result polling, finalization on Enter, and cancellation on Ctrl+C.

The sample is an integration reference, not proof of successful runtime behavior. It must be built and exercised on Windows with the VoiceFlow host and a configured recognition engine.
