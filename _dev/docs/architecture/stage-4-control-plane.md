# Stage 4 - Unified Input and Control Plane

Status: core complete. Pointer/text hardening continues in later parity/cleanup slices.

Stage 4 moves the embedded preview input path away from a mixed model of `adb shell input` commands and hotkeys posted into a `scrcpy.exe` window. The native session is now the primary control plane: WinUI gestures and command buttons flow through `ISessionManager`, into `Mirrly.Native`, and then through scrcpy's control socket.

## Completed

- `ISessionManager` now exposes product-level input commands:
  - `SendAndroidKeyAsync()`
  - `SendTextAsync()`
  - `SendPointerAsync()`
  - `SendScrollAsync()`
- `MirrlyNativeSessionManager` routes Back, Home, App Switch, arbitrary Android keycodes, text, pointer events, scroll, and display power through the active native session lease.
- Legacy `scrcpy.exe` keeps only compatibility fallbacks for old detached-window flows. It no longer owns the embedded preview input contract.
- `NativeVideoSurfacePanel` now captures WinUI pointer, wheel, key, and character input and forwards normalized coordinates/text/keycodes to the session API.
- Bottom phone navigation buttons have explicit automation names/ids and use the same session control plane as embedded preview input.
- Native scroll ABI now receives normalized cursor coordinates directly, avoiding "scroll wherever the last touch happened" behavior.
- Pointer injection now uses scrcpy-style mouse semantics for WinUI mouse input: `SC_POINTER_ID_MOUSE` (`-1`), primary-button state during down/move, and explicit action-button mapping for down/up in the native scrcpy control message.
- `smoke-native-session.ps1` can optionally exercise key/tap/scroll with `-ExerciseInput`; default smoke remains non-mutating except for display wake.
- Native version now reports `mirrly-native-stage4-control-plane`.

## Verification

- Native build: `_dev/_native/Mirrly.Native/build-native.ps1 -Flavor ScrcpyEngine` passed.
- Managed build: `dotnet build -c Debug -p:Platform=x64` passed with 0 warnings and 0 errors.
- Native smoke: `smoke-native-session.ps1 -Flavor ScrcpyEngine` passed with `version=mirrly-native-stage4-control-plane`, decoded video/audio, sent a control message, and stopped cleanly.
- Native input smoke: `smoke-native-session.ps1 -Flavor ScrcpyEngine -NoAudio -ExerciseInput` passed with `controlMessages=3`.
- Dashboard smoke: launched Mirrly with native backend enabled, started a session from `LaunchStandardButton`, confirmed `Обычная трансляция • native surface`, found `PhoneBackButton`/`PhoneHomeButton`/`PhoneAppSwitchButton` by AutomationId, clicked `PhoneHomeButton`, and confirmed the app stayed responsive with `Mirrly.Native.dll`, `d3d11.dll`, `dxgi.dll`, and `swscale-9.dll` loaded.

## Still Open

- Add richer control telemetry to Dashboard so we can show sent/dropped input counts.
- Harden pointer edge cases: multi-touch, mouse-button mapping, drag cancellation after app/window focus loss, and scroll direction tuning per device.
- Add an automated UI interaction smoke that can safely validate pointer/text without mutating the user's phone state.
- Move screenshot capture off the legacy ADB helper path when native frame capture lands in Stage 7 cleanup.

The key boundary is now in place: embedded preview control is Mirrly-owned and session-based. Legacy ADB/window hotkey control remains only as a fallback for old detached `scrcpy.exe` sessions.
