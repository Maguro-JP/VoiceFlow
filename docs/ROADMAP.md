# VoiceFlow Delivery Roadmap

| Phase | Scope | Exit criteria |
|---|---|---|
| 1 | Core architecture, versioned IPC protocol, .NET SDK contract and initial host ping/status endpoint | Contract documented; SDK and host build verified |
| 2 | Windows host service, engine abstraction, health/status | Host starts reliably; SDK ping/status verified |
| 3 | Streaming transcription and cancellation | Partial/final events and cancellation tested |
| 4 | Global shortcut, tray, safe target capture and insertion | Notepad and supported controls pass manual test matrix |
| 5 | App SDK integration | AtelIer first, then MovieMaker and Designer apps |
| 6 | App-specific context menu adapters | Each named app independently verified |
| 7 | Android / iOS clients | Android IME and iOS-supported keyboard/app workflow tested |

## Follow-up implementation issues

- [#3 Local Whisper backend](https://github.com/Maguro-JP/VoiceFlow/issues/3)
- [#4 Tray, global shortcut and recording overlay](https://github.com/Maguro-JP/VoiceFlow/issues/4)
- [#5 Safe external text insertion](https://github.com/Maguro-JP/VoiceFlow/issues/5)
- [#6 AtelIer SDK integration](https://github.com/Maguro-JP/VoiceFlow/issues/6)
- [#1 Native text-field context-menu integration](https://github.com/Maguro-JP/VoiceFlow/issues/1)

## Status discipline

Every item must be labeled as one of:
- Implemented
- Build-verified
- Runtime-verified
- App-integration-verified
- Not implemented

Never promote an item to verified based only on code presence.
