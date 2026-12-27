# VoiceFlow

VoiceFlow is a Windows-first, cross-platform voice input utility. The Windows edition is the first target; mobile keyboard/input integrations are planned as separate platform clients.

## Windows MVP

- Polished WPF desktop shell (initial scaffold committed).
- Japanese speech-recognition prototype using Windows Speech API.
- Planned: system-tray resident mode and global shortcut.
- Planned: context-menu launch for editable controls through UI Automation and app-specific integrations.
- Planned: caret-safe Unicode insertion with clipboard preservation.
- Speech engine abstraction is a follow-up so offline Whisper/Vosk engines can be integrated.

## Important Windows integration constraint

Windows does not provide one universal API for adding a native menu item to every third-party application's text-box context menu. Each application owns its own menu. VoiceFlow will use a layered strategy: app-specific context-menu integration where supported, UI Automation for editable-control detection, and a global shortcut/tray entry as the reliable fallback. It will not register an Explorer file-menu command and claim that it works in every text field.

## Current implementation status

- [x] Initial WPF UI and project scaffold
- [x] Basic Japanese dictation prototype
- [ ] Context-menu integration for editable controls
- [ ] Caret-aware insertion into the originating application
- [ ] Clipboard preservation and restoration
- [ ] Tray resident mode and global shortcut
- [ ] Build and runtime verification on Windows 10/11

Tracking issue: [#1](https://github.com/Maguro-JP/VoiceFlow/issues/1)

## Development

- Target: Windows 10/11 x64
- UI: .NET 8 WPF
- Language: C#
- No telemetry by default
