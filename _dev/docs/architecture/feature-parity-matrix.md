# Mirrly Feature Parity Matrix

## Scope

This matrix tracks the migration from the current external `scrcpy.exe` runtime to a Mirrly-owned engine layer.

Legend:

- `Current` means the shipping WinUI app as of the vendored `scrcpy` baseline.
- `Target` means the native Mirrly architecture after the `Mirrly.Native` transition.
- `Gap` captures the migration problem we must solve before removing `scrcpy.exe` from runtime.

## Matrix

| Capability | Current | Target | Gap / Migration Note |
| --- | --- | --- | --- |
| USB discovery | Mirrly-owned via normal ADB `5037` by default | Mirrly-owned | Private ADB remains available only via `MIRRLY_ADB_SERVER_PORT=private` for development isolation |
| Wi-Fi pairing | Mirrly-owned via normal ADB `5037` by default + QR/code flow | Mirrly-owned | Keep current implementation; move under `TransportManager` |
| Wi-Fi reconnect | Mirrly-owned | Mirrly-owned | Keep current implementation; unify state and retry policy |
| Profiles (`standard`, `hidden`, `low-latency`) | Mirrly resolves product + legacy INI layers | Mirrly product profile model | Stage 6 is complete; legacy translator remains for backward compatibility |
| Session launch | External `scrcpy.exe` process | In-process `Mirrly.Native` session | Stage 7 makes native default when the DLL is present |
| Embedded preview | True in-app D3D surface in the native path | True in-app D3D surface | Legacy HWND overlay path remains only as fallback debt |
| Separate window mode | Mirrly-owned secondary window in the native path | Optional Mirrly-owned secondary window | Aspect/stretch/fullscreen parity is in place; long-run stress remains |
| Video decode | `scrcpy` client binary | Reused `scrcpy` client code inside `Mirrly.Native` | Keep upstream demux/decode, remove SDL window creation |
| Audio playback | Mirrly-owned WASAPI output in native path | Mirrly-owned WASAPI output | Buffer/source/volume/mute are now product-controlled; drift/device-selection hardening remains |
| Audio capture source selection | Mirrly profile + native session options | Mirrly profile + native session options | Native ABI now carries audio source explicitly |
| Control input | Mixed: ADB shell input + `scrcpy` control socket + hotkeys | Single Mirrly session control plane | Eliminate HWND hotkeys first |
| Clipboard sync | `scrcpy` control socket | Reused control socket via `Mirrly.Native` | Expose clipboard events through callbacks |
| Screen off / on | Hotkeys sent to external window | Session API call | Replace with `set_display_power` ABI call |
| Screenshots | ADB `exec-out screencap` | Keep ADB path initially | Can stay outside the session engine in phase 1 |
| Recording | Mirrly-owned session recording API in native path | Mirrly-owned session recording API | Core parity is complete; container/codec policy can evolve later |
| Rotation handling | Managed inside `scrcpy` stream reset | Managed inside vendored engine | Surface resize and first-frame events must be explicit |
| Multi-device | Mirrly list + one active session | Mirrly list + session abstraction | Legacy fallback still carries isolated PID/HWND state |
| Logging / diagnostics | Mirrly-owned app logs + native callbacks | Mirrly-owned structured diagnostics | Phase D now records last native event and session stats on fault; stress/reconnect coverage remains |
| Packaging | Portable app + vendored engine/native DLL | Portable app + vendored engine/native DLL | Stage 7 release builder ships native runtime and excludes `scrcpy.exe` |

## Exit Criteria For Removing `scrcpy.exe`

- Embedded preview and detached window both use Mirrly-owned rendering surfaces in the native path.
- Input, clipboard, screen-off, audio, recording, and lifecycle commands no longer depend on `scrcpy.exe`.
- Legacy fallback is isolated and no primary UI surface depends on PID/HWND contracts.
- Stress matrix passes on Android 11-15 for USB and Wi-Fi, including reconnect and long-run fault handling.
