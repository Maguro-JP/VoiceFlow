# Test assets

## ja-sample-16k.wav

A short Japanese speech sample for the automated checks: 7.1 seconds, 16 kHz, mono, 16-bit PCM with a 44-byte header.

The Whisper small model transcribes it as:

> 今日は天気がいいので、午後から公園を散歩します。明日の会議は10時に始まります。

The checks look for the phrase `公園を散歩` in the transcript.

### Where it is used

| Check | How the file is passed |
|---|---|
| Windows end-to-end check (`tests/VoiceFlow.E2E`) | `--wav`; the app reads it through `VOICEFLOW_DEV_AUDIO_FILE` instead of a microphone |
| Real-speech tests (`tests/VoiceFlow.Core.Tests`) | `VOICEFLOW_TEST_WAV`, with `VOICEFLOW_TEST_EXPECTED=公園を散歩` |

### Origin and licence

The file is synthetic speech. It is not a recording of a person.

It was generated with [Open JTalk](https://open-jtalk.sourceforge.net/) using the HTS voice "nitech_jp_atr503_m001" (HTS Voice "NIT ATR503 M001", version 1.05), and resampled to 16 kHz.

The voice is licensed under the [Creative Commons Attribution 3.0](https://creativecommons.org/licenses/by/3.0/) licence:

- Copyright 2003-2012 Nagoya Institute of Technology, Department of Computer Science
- Copyright 2003-2008 Tokyo Institute of Technology, Interdisciplinary Graduate School of Science and Engineering

Changes made for this repository: the voice was used to synthesize the two sentences above, and the result was converted to 16 kHz mono.
