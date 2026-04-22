# Stage 2 Headless Integration Cut

## Goal

Use vendored `scrcpy` internals to start converging on an in-process Mirrly engine path without creating an SDL top-level window.

## Upstream Module Cut

### Keep For Headless Engine Path

- `adb/*`
- `server.*`
- `demuxer.*`
- `decoder.*`
- `controller.*`
- `receiver.*`
- `control_msg.*`
- `device_msg.*`
- `frame_buffer.*`
- `packet_merger.*`
- `trait/*`
- `util/*`

These files own transport, sockets, packet flow, device control, and decoding logic that we want to reuse.

### Replace Or Bypass

- `screen.*`
- `display.*`
- `audio_player.*`
- `input_manager.*`
- `mouse_capture.*`
- SDL event-loop parts from `scrcpy.c`

These parts are coupled to SDL window creation, renderer ownership, clipboard-on-main-thread semantics, or SDL-driven input handling.

### Needs Mirrly Adapters

- clipboard sink
- frame sink / video surface bridge
- audio sink
- diagnostics/log callbacks
- main-thread/runloop posting

## Practical Stage-2 Result

At the end of this stage slice, Mirrly should have:

- a native ABI that already models headless sessions
- source files for a native backend
- C# loader/fallback path
- backend selection logic that can adopt `Mirrly.Native` incrementally without breaking the legacy runtime

This slice does not yet claim full in-process playback parity. It prepares the seam where the headless engine will land.

## Current Seam Status

The current Stage-2 implementation now includes:

- a persistent managed `MirrlyNativeSessionLease` instead of probe-and-destroy behavior
- callback plumbing for native log, clipboard, and session events
- a native stub session that owns copied options, tracks lightweight session state, and emits lifecycle events
- a C# session manager that can keep native session metadata separate from legacy `ProcessId/WindowHandle`
- an optional `MIRRLY_NATIVE_WITH_SCRCPY_ENGINE` native build path
- a first headless `scrcpy` adapter that wires `server -> demuxer -> decoder -> Mirrly frame sinks`
- direct `control_msg`-based display power/key/text control over the control socket
- direct `control_msg`-based pointer and scroll injection once the video decoder has reported stream dimensions
- a Mirrly-owned control receiver thread that reads `device_msg` packets and forwards clipboard events through Mirrly callbacks instead of SDL clipboard APIs
- managed interop methods for `send_key`, `send_text`, `send_pointer`, and `send_scroll`
- a repeatable MSYS2/CMake build script for scaffold and experimental scrcpy-engine native DLLs
- a local `_dev/_native/scrcpy-engine` runtime bundle that the Debug WinUI loader can discover

What remains beyond Stage 2:

- full controller replacement for queueing, ACK sync, UHID, and advanced bidirectional device messages
- real renderer/audio sinks beyond stats-counting decode sinks
- profile-to-native option mapping for low-latency/hidden/Wi-Fi-specific behavior

These items move into the later renderer, control-plane, audio, and parity stages.

## Build Switch

The default native build stays conservative and compiles only the stable ABI scaffold. Use the helper script for repeatable local builds:

```powershell
powershell -ExecutionPolicy Bypass -File _dev/_native/Mirrly.Native/build-native.ps1 -Flavor Scaffold
powershell -ExecutionPolicy Bypass -File _dev/_native/Mirrly.Native/build-native.ps1 -Flavor ScrcpyEngine
```

`ScrcpyEngine` currently builds through MSYS2 mingw64 and expects `gcc`, `cmake`, `pkg-config`, `SDL2`, and `FFmpeg` packages.

## Verified Locally

- `Mirrly.Native.dll` scaffold builds and loads through P/Invoke.
- `Mirrly.Native.dll` with `MIRRLY_NATIVE_WITH_SCRCPY_ENGINE=ON` builds successfully.
- The dev runtime bundle loads through `NativeLibrary.Load`.
- Device-connected native smoke test reached Android without launching `scrcpy.exe`.
- `mirrly_session_start` returned `MIRRLY_RESULT_OK`.
- The headless engine received video frames, audio packets, and sent a control message.
- A Debug `Mirrly.exe` started with `MIRRLY_EXPERIMENTAL_NATIVE=1` and `MIRRLY_NATIVE_ENGINE_FLAVOR=scrcpy` loads:
  - `_dev/_native/scrcpy-engine/Mirrly.Native.dll`
  - `_dev/_native/scrcpy-engine/SDL2.dll`
  - `_dev/_native/scrcpy-engine/avcodec-62.dll`
  - `_dev/_native/scrcpy-engine/avutil-60.dll`

Latest acceptance output:

```text
version=mirrly-native-stage2-scrcpy-headless-engine; create=0; start=0; stop=0; videoFrames=201; audioPackets=73; controlMessages=1
```

## Stage Status

Stage 2 is closed for its intended scope: Mirrly can now build and load an in-process headless native engine based on vendored `scrcpy`, and that engine has passed a real device smoke test for server launch, socket connection, video decode, audio decode, control send, and clean stop/destroy.
