# VoiceFlow SDK Integration

## Purpose

Use the VoiceFlow host as the shared microphone and speech-recognition service. Applications should not each implement their own microphone capture or speech engine.

## Current SDK surface

The initial .NET SDK project is `src/VoiceFlow.SDK`. It defines a versioned local named-pipe protocol and a `VoiceFlowClient` with:
- `PingAsync`
- `GetStatusAsync`
- `StartTranscriptionAsync`
- `GetTranscriptionResultAsync`
- `CancelTranscriptionAsync`
- `StopTranscriptionAsync`

The Windows desktop host now handles ping/status, transcription start/stop and transcript polling. Start returns a session ID; polling returns confirmed segments plus the current hypothesis; stop returns the final transcript. The first recognition adapter uses Windows System.Speech and requires the requested language recognizer to be installed. Push-based IPC streaming and a local Whisper backend are still pending.

## Intended application UX

Applications should use a native microphone button in their own input surfaces. Examples:
- AtelIer: prompt composer, layer/name fields, artwork metadata and drawing instructions.
- MovieMaker: script editor, subtitle editor, narration notes and editing prompt.
- FashionDesigner / CharacterDesigner / 3DDesigner: design descriptions, dimensions, material notes and revision instructions.
- AIStudio: prompt editor and parameter descriptions.

The application should receive recognized text as data and decide where to place it. Do not force global keyboard injection for app-integrated mode. For this first protocol version, call `StartTranscriptionAsync`, poll `GetTranscriptionResultAsync(sessionId)` while the user speaks, then call `StopTranscriptionAsync(sessionId)` to finalize, or `CancelTranscriptionAsync(sessionId)` to discard and cancel the session. Check `Success` and `ErrorCode` on every response.

## Minimal .NET usage

```csharp
var voice = new VoiceFlow.SDK.VoiceFlowClient();
var start = await voice.StartTranscriptionAsync("ja-JP", vocabulary);
if (!start.Success || start.SessionId is null)
    throw new InvalidOperationException(start.ErrorMessage ?? start.ErrorCode);

while (userIsRecording)
{
    var current = await voice.GetTranscriptionResultAsync(start.SessionId);
    if (current.Success)
        transcriptPreview.Text = current.Text ?? "";
}

var final = await voice.StopTranscriptionAsync(start.SessionId);
if (final.Success)
    promptTextBox.Text = final.Text ?? "";
```

This is polling-based and intended as an initial SDK surface. Push-based events and richer session state are planned. Cancellation is available through `CancelTranscriptionAsync`.

## Integration principles

1. Detect host availability and show a clear disabled/unavailable state if it is not running.
2. Request microphone capture only after an explicit user action.
3. Display listening, processing, partial-result (polling), final-result and error states.
4. Allow cancellation and never discard already confirmed text without user intent.
5. Pass domain vocabulary hints (project names, tool terminology, character names) without changing the global dictionary.
6. Keep voice commands separate from dictated text; require explicit mode selection or a clearly signaled command mode.
7. Do not send audio or transcripts to external services unless the user has explicitly selected that provider.

## First-party rollout

Start with AtelIer after the host protocol and streaming implementation are verified. Then reuse the same SDK in MovieMaker and the Designer applications.
