# VoiceFlow SDK Console Sample

This sample demonstrates the embedded SDK flow. It receives transcript text as data and does not inject text into another application's focused control.

## Run

1. Start the VoiceFlow Windows host.
2. Ensure a local recognition engine is available.
3. From this directory, run:

```powershell
dotnet run
```

Press Enter to stop and print the final transcript. Press Ctrl+C to cancel.

## Integration pattern

Applications should:
- create one `VoiceFlowClient` instance;
- call `StartTranscriptionAsync`;
- poll `GetTranscriptionResultAsync` or use a future event transport;
- call `StopTranscriptionAsync` to finalize, or `CancelTranscriptionAsync` to discard;
- bind the returned text to their own UI and destination field.

Do not use global keyboard injection in embedded mode. The application owns focus, caret, selection, preview, undo, and insertion semantics.

This sample is source-level guidance. It builds with the .NET 10 SDK. Runtime verification is pending on Windows with a configured recognition engine.
