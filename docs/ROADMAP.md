# VoiceFlow Delivery Roadmap

The [Product & Technical Design](PRODUCT_SPEC.md) is the source of truth for scope, security constraints, and acceptance criteria. This roadmap orders delivery work; it does not imply that a phase is complete merely because code has been committed.

## Status vocabulary

- **Designed** — behavior and acceptance criteria documented.
- **Implemented** — code exists.
- **Build-verified** — clean build on a supported environment.
- **Test-verified** — automated unit/integration tests pass.
- **Runtime-verified** — exercised on supported Windows hardware/OS.
- **Application-verified** — tested in the named application and control types.
- **Release-ready** — packaging, security, UX, upgrade, and documentation gates pass.

Never promote a status without corresponding evidence.

## Current snapshot

| Area | Code status | Verification |
|---|---|---|
| WPF host scaffold | Implemented | Build-verified; runtime unverified |
| Versioned named-pipe protocol and .NET SDK | Implemented | Test-verified on Linux; Windows integration unverified |
| Runnable .NET SDK console sample | Implemented | Build-verified; runtime unverified |
| Initial Settings window and explicit model download UI | Implemented | Build-verified; runtime unverified |
| System.Speech adapter | Implemented | Runtime depends on installed language resources; unverified |
| Whisper CPU adapter | Implemented; stop-to-transcribe | Test-verified on Linux with synthesized Japanese speech; Windows runtime and real-voice accuracy unverified |
| Explicit resumable model downloader + SHA-256 | Implemented | Resume test-verified with a simulated server; real interruption unverified |
| Tray and Ctrl+Shift+Space hotkey | Implemented | Windows lifecycle/hotkey conflict unverified |
| Recording overlay | Implemented in code | Runtime/UX verification unverified |
| UIA target capture/revalidation | Initial implementation in code | Runtime and app compatibility unverified |
| Native Edit/RichEdit paste adapter | Implemented in code | Runtime/clipboard-race verification unverified |
| Generalized insertion for browser/Electron/custom controls | Not implemented | — |
| Settings UI | Not implemented | — |
| Push/event IPC streaming | Not implemented | — |
| Model catalog and management UI | Not implemented | — |
| AtelIer and other app integrations | Not implemented | — |
| Per-app native context menus | Not implemented | — |
| Android / iOS clients | Not implemented | — |

The solution builds with the .NET 10 SDK. The build was cross-compiled on Linux, so nothing in the WPF host is runtime-verified yet.

## Delivery phases

| Phase | Scope | Exit criteria |
|---|---|---|
| 0 | Stabilize current host, engines, IPC and lifecycle | Reproducible clean Windows build; session, cancellation, shutdown, and disposal tests pass |
| 1 | Complete and verify recording overlay; build Settings foundation | Clean build; visible listening/finalizing/cancel states; system theme behavior; accessible keyboard interaction |
| 2 | Verify UI Automation target capture | Process/window/element snapshot, protected-field rejection, and target revalidation tests pass on real apps |
| 3 | Expand safe external insertion | Verify native Edit/RichEdit paste and clipboard restoration; add other control adapters only with proven caret/selection and focus semantics; fail closed elsewhere |
| 4 | Global Windows compatibility | Manual test matrix passes for Notepad, browser, Electron/chat, rich text, multiline, focus changes, and security boundaries |
| 5 | SDK ergonomics and AtelIer integration | AtelIer receives transcript data via SDK; no global keystroke injection; runtime verified |
| 6 | MovieMaker and Designer integrations | Each app has a tested adapter, vocabulary mapping, and UX states |
| 7 | Context-menu adapters | Each named application individually supports and passes its own native menu test; no universal claim |
| 8 | Model management and streaming improvements | Model catalog/license/checksum/storage UI; VAD/chunked inference measured for latency and quality |
| 9 | Mobile clients | Android IME/app workflow and iOS-supported keyboard/app workflow independently tested |

## Tracked implementation issues

- [#1 Native text-field context-menu integration](https://github.com/Maguro-JP/VoiceFlow/issues/1)
- [#3 Local Whisper backend](https://github.com/Maguro-JP/VoiceFlow/issues/3)
- [#4 Tray, global shortcut and recording overlay](https://github.com/Maguro-JP/VoiceFlow/issues/4)
- [#5 Safe external text insertion](https://github.com/Maguro-JP/VoiceFlow/issues/5)
- [#6 AtelIer SDK integration](https://github.com/Maguro-JP/VoiceFlow/issues/6)

Issue titles may predate the current implementation state. Reconcile each issue with the snapshot above before closing it; code presence alone is not verification.

## Immediate priority

1. Establish a reproducible Windows build and review current resource/session disposal paths, including the SDK sample.
2. Verify overlay non-activation, cancel/stop lifecycle, and UIA target identity on real Windows apps.
3. Verify native Edit/RichEdit insertion, clipboard restoration, and HWND/process revalidation; add caret/selection-aware adapters only after per-control tests.
4. Verify the global workflow on real Windows applications.
5. Integrate AtelIer as the reference SDK client.

Tracking issue: [#7 Windows verification and first-party SDK integration gate](https://github.com/Maguro-JP/VoiceFlow/issues/7). Keep PR #2 Draft until the Windows build, runtime, and application verification evidence is recorded.

