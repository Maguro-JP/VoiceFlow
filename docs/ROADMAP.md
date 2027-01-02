# VoiceFlow Delivery Roadmap

The [Product & Technical Design](PRODUCT_SPEC.md) is the source of truth for scope, security constraints, and acceptance criteria. This roadmap orders delivery work; it does not imply that a phase is complete merely because code has been committed.

## Status vocabulary

- Designed — behavior and acceptance criteria documented.
- Implemented — code exists.
- Build-verified — clean build on a supported environment.
- Test-verified — automated unit/integration tests pass.
- Runtime-verified — exercised on supported Windows hardware/OS.
- Application-verified — tested in the named application and control types.
- Release-ready — packaging, security, UX, upgrade, and documentation gates pass.

Never promote a status without corresponding evidence.

The table below keeps these kinds of evidence apart:

- "Compiles on Linux": the solution builds there. This is not the "Build-verified" status, which needs a supported environment, and it says nothing about behaviour.
- "Test-verified on Linux": automated tests in `tests/VoiceFlow.Core.Tests`, which run on any operating system. They cover logic, not Windows behaviour.
- "Windows end-to-end": a scenario of the driver in `tests/VoiceFlow.E2E`, run by the Windows workflow on GitHub Actions against the packaged app. This check exists and has not yet run on Windows.
- "Unverified": needs a real PC (a microphone, everyday applications, a PC without the Visual C++ runtime) and has not been done.

## Current snapshot

| Area | Code status | Verification |
|---|---|---|
| WPF host, single instance, `VoiceFlow.exe --exit` | Implemented | Compiles on Linux. Start, pipe ping and exit passed on Windows for the revision before the current insertion, recognition and lifecycle code; not yet run on Windows for the current code. Second instance and `--exit`: Windows end-to-end (`second-instance`, `exit`), not yet run on Windows |
| Versioned named-pipe protocol and .NET SDK | Implemented | Test-verified on Linux; on Windows only the ping in the workflow, not yet run for the current code |
| Runnable .NET SDK console sample | Implemented | Compiles on Linux; built on Windows by the workflow for that earlier revision; runtime unverified |
| Settings window with explicit model download | Implemented (model download only) | Compiles on Linux; runtime unverified |
| System.Speech adapter | Implemented | Runtime depends on installed language resources; unverified |
| Whisper CPU adapter with runtime check before recording and model loading during recording | Implemented; stop-to-transcribe | Test-verified on Linux with synthesized Japanese speech. Windows end-to-end (every dictation scenario), not yet run on Windows. Real-voice accuracy and a PC without the Visual C++ runtime unverified |
| Speech detection; transcripts that only describe sounds count as empty | Implemented | Test-verified on Linux; real microphones and rooms unverified |
| Recorder rules: audio kept on device loss, 10-minute limit | Implemented | Test-verified on Linux with a substitute device; real microphone unverified |
| Explicit resumable model downloader + SHA-256 | Implemented | Resume test-verified with a simulated server; real interruption unverified |
| Tray and global hotkey with fallback combinations | Implemented | Registered shortcut: Windows end-to-end (`startup`), not yet run on Windows. Fallback under a real conflict unverified |
| Recording overlay: listening, finalizing, result and error states, input level | Implemented; keyboard operation not implemented | Runtime/UX unverified |
| Target capture and revalidation off the UI thread | Implemented | Decisions test-verified on Linux. Capture on Windows: every Windows end-to-end dictation scenario, not yet run on Windows. Per-application compatibility unverified |
| Insertion into standard edit controls with `EM_REPLACESEL` | Implemented | Decision test-verified on Linux. Windows end-to-end (`native-edit`, `winforms-textbox`), not yet run on Windows. Notepad is reported only |
| One Ctrl+V for other writable text fields, with clipboard snapshot and restore | Implemented | Decision and backup rules test-verified on Linux. Windows end-to-end (`wpf-textbox`, `wpf-textbox-image-clipboard`), not yet run on Windows. Microsoft Edge is reported only |
| Refusal of password, read-only, disabled, elevated and own-window targets | Implemented | Test-verified on Linux as decisions. Windows end-to-end (`wpf-password`, `winforms-password`, `wpf-readonly`, `focus-moved`), not yet run on Windows. Real elevated applications unverified |
| Automatic insertion after a shortcut or tray dictation, automatic copy otherwise | Implemented | Windows end-to-end, not yet run on Windows |
| Insertion into document surfaces (Word, contenteditable), combo boxes, terminals and custom controls that do not report a writable value | Not implemented; these end in a copy | Decision test-verified on Linux |
| Electron applications | No specific support; handled by the same rules as any other control | Unverified |
| Error log; diagnostic audio file and event log | Implemented | Audio-file recorder test-verified on Linux. The event log is what the Windows end-to-end check reads, not yet run on Windows |
| Windows end-to-end driver and workflow | Implemented | Compiles on Linux; not yet run on Windows |
| Packaging as a self-contained zip with SHA-256; draft release from a version tag | Implemented | Packaging: not yet run on Windows. The release workflow has never run; no release exists |
| Microphone picker, user-selectable shortcut, settings file | Not implemented | — |
| Installer, code signing, update flow | Not implemented | — |
| Full Settings UI (engine, microphone, shortcut, appearance, privacy, diagnostics) | Not implemented | — |
| Push/event IPC streaming | Not implemented | — |
| Model catalog and management UI | Not implemented | — |
| AtelIer and other app integrations | Not implemented | — |
| Per-app native context menus | Not implemented | — |
| Android / iOS clients | Not implemented | — |

The solution builds with the .NET 10 SDK. A build on Linux proves only that the code compiles; it is not Windows runtime evidence. For the current code, nothing in the WPF host is runtime-verified yet.

## Delivery phases

| Phase | Scope | Exit criteria |
|---|---|---|
| 0 | Stabilize current host, engines, IPC and lifecycle | Reproducible clean Windows build; session, cancellation, shutdown, and disposal tests pass; start, exit, second instance and `--exit` pass in the Windows workflow |
| 1 | Complete and verify recording overlay; build Settings foundation | Clean build; visible listening/finalizing/cancel states; system theme behavior; accessible keyboard interaction, which is not implemented yet |
| 2 | Verify UI Automation target capture | Process/window/element snapshot, protected-field rejection, and target revalidation pass in the Windows end-to-end check and on real apps |
| 3 | Verify and expand safe external insertion | Direct insertion into standard edit controls, and the single Ctrl+V with clipboard restoration, pass the Windows end-to-end check and a real PC; add other control adapters only with proven caret/selection and focus semantics; fail closed elsewhere |
| 4 | Global Windows compatibility | Manual test matrix passes for Notepad, browser, Electron/chat, rich text, multiline, focus changes, and security boundaries |
| 5 | SDK ergonomics and AtelIer integration | AtelIer receives transcript data via SDK; no global keystroke injection; runtime verified |
| 6 | MovieMaker and Designer integrations | Each app has a tested adapter, vocabulary mapping, and UX states |
| 7 | Context-menu adapters | Each named application individually supports and passes its own native menu test; no universal claim |
| 8 | Model management and streaming improvements | Model catalog/license/checksum/storage UI; model-based VAD and chunked inference measured for latency and quality |
| 9 | Mobile clients | Android IME/app workflow and iOS-supported keyboard/app workflow independently tested |
| 10 | Distribution | A LICENSE file for VoiceFlow itself; installer and code signing decided; the first release published by the owner from a checked draft |

## Tracked implementation issues

- [#1 Native text-field context-menu integration](https://github.com/Maguro-JP/VoiceFlow/issues/1)
- [#3 Local Whisper backend](https://github.com/Maguro-JP/VoiceFlow/issues/3)
- [#4 Tray, global shortcut and recording overlay](https://github.com/Maguro-JP/VoiceFlow/issues/4)
- [#5 Safe external text insertion](https://github.com/Maguro-JP/VoiceFlow/issues/5)
- [#6 AtelIer SDK integration](https://github.com/Maguro-JP/VoiceFlow/issues/6)

Issue titles may predate the current implementation state. Reconcile each issue with the snapshot above before closing it; code presence alone is not verification.

## Immediate priority

1. Run the Windows workflow (build, tests, start and exit, packaging, end-to-end check) on the current code and fix what it finds.
2. Add the screenshots that the end-to-end check produces to the README.
3. Verify on a real PC what the GitHub runner cannot show: a real microphone, device loss and the 10-minute limit, a PC without the Visual C++ runtime, Windows 11 Notepad, a browser, an elevated application, an Electron application and Word.
4. Make the recording overlay operable from the keyboard.
5. Integrate AtelIer as the reference SDK client.

Tracking issue: [#7 Windows verification and first-party SDK integration gate](https://github.com/Maguro-JP/VoiceFlow/issues/7). Keep PR #2 Draft until the Windows build, runtime, and application verification evidence is recorded.
