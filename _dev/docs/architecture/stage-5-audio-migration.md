# Stage 5 - Mirrly-Owned Audio Migration

Status: core native output path complete. Audio hardening continues in parity/cleanup.

Stage 5 removes the last "decoded but not owned" gap in the native media graph. Mirrly now reuses scrcpy's reliable server launch, audio socket, demuxer, and decoder path, but the decoded PCM frames are rendered by Mirrly.Native through WASAPI instead of being delegated to an external `scrcpy.exe`/SDL window.

## Completed

- Added `src/audio/mirrly_wasapi_audio_renderer.*` as an isolated native audio adapter.
- The renderer opens the default Windows render endpoint with WASAPI shared mode.
- Decoded FFmpeg audio frames are converted into interleaved 32-bit float PCM for WASAPI.
- Common decoded sample formats are supported: `u8`, `s16`, `s32`, `flt`, `dbl`, and their planar variants.
- The headless scrcpy engine now connects `audio-decoder-opened`, decoded frame `push`, and decoder close into the WASAPI renderer.
- Audio output failure is non-fatal: video/control sessions keep running if there is no output device or WASAPI rejects a format.
- Native events now expose the audio renderer lifecycle:
  - `audio-renderer-opened`
  - `audio-renderer-started`
  - `audio-renderer-closed`
  - `audio-renderer-unavailable`
  - `audio-renderer-frame-failed`
- Native version now reports `mirrly-native-stage5-audio-wasapi`.

## Current Boundaries

- Stage 5 intentionally keeps scrcpy's upstream audio demux/decode logic. That is the stable reuse point.
- Mirrly owns only the final audio output sink, matching the migration principle: upstream code stays isolated, product-owned integration happens at the boundary.
- The first WASAPI renderer supports mono/stereo decoded streams. Multichannel layouts are rejected safely for now.
- The renderer writes available WASAPI buffer space and drops when the shared buffer is full instead of blocking the decode path.

## Still Open

- Add audio drift telemetry and correction once long-running sessions are part of the parity matrix.
- Add product settings for audio enablement, output device selection, and volume.
- Add richer stats beyond `audio_packets_decoded`, for example rendered/dropped audio frames.
- Validate sleep/wake, default audio device changes, Bluetooth output, and long Wi-Fi sessions.
- Decide whether recording should reuse decoded PCM, encoded packets, or a dedicated product recording pipeline in Stage 7.

## Verification

- Native build: `_dev/_native/Mirrly.Native/build-native.ps1 -Flavor ScrcpyEngine` passed.
- Native smoke with audio enabled: `_dev/_native/Mirrly.Native/smoke-native-session.ps1 -Flavor ScrcpyEngine -HoldSeconds 5 -ExerciseInput` passed.
- Managed build: `dotnet build _dev/_app/Mirrly/Mirrly.csproj -c Debug -p:Platform=x64` passed with 0 warnings and 0 errors.
- Smoke output confirmed decoded video/audio/control and renderer lifecycle: `version=mirrly-native-stage5-audio-wasapi`, `audioPackets=212`, `audio-renderer-opened`, and `audio-renderer-started`.

The important architectural shift is complete: audio playback is now a Mirrly-owned native output path, not a side effect of an external scrcpy UI runtime.
