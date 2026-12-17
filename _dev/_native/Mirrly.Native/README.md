# Mirrly.Native

`Mirrly.Native` is the future native engine boundary between the WinUI product shell and the vendored `scrcpy` runtime internals.

Short-term purpose:

- define a stable C ABI
- isolate upstream integration
- replace `scrcpy.exe` process orchestration with in-process sessions

Planned responsibilities:

- server launch and socket orchestration
- video/audio/control pipeline hosting
- Mirrly-owned rendering surface integration
- Mirrly-owned WASAPI audio output
- native callbacks for logs, clipboard, stats, and frame lifecycle
- native-owned recording via the vendored scrcpy packet pipeline

Non-goals for the current native migration slice:

- immediate removal of the legacy `scrcpy.exe` fallback
- advanced audio device selection and drift correction
- replacing the current ADB-based screenshot path

## Local Build

The repeatable local build entrypoint is `build-native.ps1` (defaults to `-Configuration Release`; pass `-Configuration Debug` or `RelWithDebInfo` when needed for local debugging):

```powershell
powershell -ExecutionPolicy Bypass -File _dev/_native/Mirrly.Native/build-native.ps1 -Flavor Scaffold
powershell -ExecutionPolicy Bypass -File _dev/_native/Mirrly.Native/build-native.ps1 -Flavor ScrcpyEngine
powershell -ExecutionPolicy Bypass -File _dev/_native/Mirrly.Native/build-native.ps1 -Flavor ScrcpyEngine -Configuration Debug
```

`ScrcpyEngine` expects MSYS2 mingw64 packages for `gcc`, `cmake`, `pkg-config`, `SDL3`, and `FFmpeg`. MSYS2 is discovered automatically via `-Msys2Root`, `MIRRLY_MSYS2_ROOT` / `MSYS2_ROOT`, `PATH`, the Windows Registry, or standard install paths (such as `C:\msys64`, `D:\msys64`, `%LOCALAPPDATA%\msys64`). It creates a local runtime bundle at `_dev/_native/scrcpy-engine`, which is intentionally ignored by git.
