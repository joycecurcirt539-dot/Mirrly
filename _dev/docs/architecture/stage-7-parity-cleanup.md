# Stage 7 - Parity, Cleanup, and Release Runtime

Status: native-default runtime complete, with audio hardening, selectable WASAPI output device routing, and stress-run telemetry in place. Long-tail stress parity remains tracked below.

Stage 7 makes the normal app path native-first and updates portable packaging so release users receive the same engine that development smoke tests exercise.

## Completed

- Native backend is now the default when `Mirrly.Native.dll` is available.
- `MIRRLY_DISABLE_NATIVE=1` can force the old legacy path for debugging.
- `MirrlyNativeLibrary` prefers `_native/scrcpy-engine/Mirrly.Native.dll` without needing `MIRRLY_EXPERIMENTAL_NATIVE=1`.
- Runtime bootstrap no longer requires `scrcpy.exe`; it requires:
  - `_bin/scrcpy/adb.exe`
  - `_bin/scrcpy/scrcpy-server`
  - `_native/scrcpy-engine/Mirrly.Native.dll`
  - Wi-Fi QR assets
- Added `_dev/scripts/build-portable-release.ps1` to rebuild native, rebuild embedded runtime, publish the app, preexpand `MirrlyRuntime`, and refresh `_release/Mirrly-Portable-win-x64.zip`.
- The portable release runtime intentionally excludes `scrcpy.exe`.
- Legacy external-process fallback now fails cleanly if `scrcpy.exe` is absent instead of throwing a raw process-start error.
- `recording.path` / `record_path` now stays on the native path: Mirrly reuses vendored scrcpy recorder code in-process and writes recordings without `scrcpy.exe`.
- Native audio runtime now honors product-configured `audio.source`, `audio.output_buffer_ms`, `audio.volume_percent`, and `audio.muted`.
- Native audio runtime now honors `audio.output_device` so Mirrly can pin playback to a конкретный Windows render endpoint instead of only following the default device.
- WASAPI playback now reports rendered/dropped frames, underruns, device reopen count, sync corrections, current/average/max latency, and applies soft queue correction before latency runs away.
- Unexpected native disconnect/error paths now raise `session-faulted` and persist the last native event plus session counters into Mirrly diagnostics.
- `_dev/_native/Mirrly.Native/smoke-native-session.ps1` now doubles as a stress harness via `-StatsIntervalSeconds` and `-ScenarioLabel`, so cable pull / Wi‑Fi loss / sleep-wake / audio-device-change sessions can be sampled live without a separate tool.

## Parity Notes

- Normal streaming, embedded rendering, detached Mirrly window, input/control, clipboard events, display power, audio output, Wi-Fi discovery/reconnect, and screenshots have non-scrcpy-window paths.
- Recording is native-owned and runs from the same headless packet pipeline as preview/audio.
- Detached preview, embedded preview, and dashboard session details all reflect native-owned session/display state.
- Screenshot capture still uses ADB `exec-out screencap`; this is acceptable for the current target because it does not depend on a scrcpy UI process.

## Remaining Cleanup Risks

- Run the long scenarios from `native-hardening-checklist.md` and close the remaining reconnect/sleep-wake/device-change bugs that show up there.
- Remove more legacy process/window state models once no UI surface references PID/HWND fallbacks.

## Verification

- Native smoke passed with audio and control input: `_dev/_native/Mirrly.Native/smoke-native-session.ps1 -Flavor ScrcpyEngine -HoldSeconds 5 -ExerciseInput`.
- Native smoke passed with real recording output: `_dev/_native/Mirrly.Native/smoke-native-session.ps1 -Flavor ScrcpyEngine -HoldSeconds 5 -ExerciseInput -RecordPath <...> -RecordFormat mp4`.
- Native smoke still passes after audio hardening and resiliency diagnostics changes.
- Native smoke/stress harness passes with live samples: `_dev/_native/Mirrly.Native/smoke-native-session.ps1 -Flavor ScrcpyEngine -HoldSeconds 30 -StatsIntervalSeconds 5 -ScenarioLabel soak`.
- Portable release builder passed: `_dev/scripts/build-portable-release.ps1`.
- Embedded runtime zip contains `_native/scrcpy-engine/Mirrly.Native.dll`, `adb.exe`, `scrcpy-server`, config files, and QR assets.
- Release runtime does not contain `_bin/scrcpy/scrcpy.exe`.
- Portable `Mirrly.exe` launched from `_release/Mirrly-Portable`, showed a responsive `Mirrly` window, and loaded `Mirrly.Native.dll` from the release runtime.
- Product ADB discovery now defaults to the normal ADB server port `5037`; private per-workspace ADB remains available only through `MIRRLY_ADB_SERVER_PORT=private`.
- Runtime artifact hashes and the latest release contract are tracked in `docs/release/native-runtime-manifest.md`.
