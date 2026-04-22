# Stage 3 - Embedded Video Renderer

Status: core complete. Renderer hardening continues in later parity/cleanup slices.

Stage 3 replaces the legacy "move the scrcpy window over Mirrly" preview path with a Mirrly-owned video surface. The completed slices now include the WinUI/native surface seam and a minimal D3D11 presenter: native can create a composition swap chain for `SwapChainPanel`, convert decoded scrcpy `AVFrame` video into BGRA via `libswscale`, upload it into the back buffer, and present it without any top-level `scrcpy` window.

## Completed in slice 3.1

- Dashboard session flow now uses `App.Platform.Sessions` and `MirrlySessionInfo` instead of treating the active session as a `scrcpy.exe` process/window.
- Native sessions no longer call the legacy `EmbedActiveSessionIntoWindowAsync` path.
- `PhonePreviewHost` contains a real WinUI `SwapChainPanel` named `NativeVideoSurfacePanel`.
- `ISessionManager` exposes `SetVideoSurfaceAsync()` and `ResizeVideoSurfaceAsync()`.
- `MirrlyNativeLibrary` loads `mirrly_session_set_surface` and `mirrly_session_resize`.
- `MirrlyNativeSessionManager` forwards surface lifecycle calls to the active native lease.
- `Mirrly.Native` validates and stores embedded surface descriptors and reports surface lifecycle events.

## Completed in slice 3.2

- Added `mirrly_d3d11_renderer`, an isolated native renderer layer.
- The renderer creates a D3D11 device with BGRA support and falls back to WARP if hardware creation fails.
- The renderer queries the WinUI `SwapChainPanel` target for `ISwapChainPanelNative`.
- The renderer uses the Windows App SDK/WinUI 3 `ISwapChainPanelNative` IID (`63aad0b8-7c24-40ff-85a8-640d944cc325`) from `microsoft.ui.xaml.media.dxinterop.idl`.
- The renderer creates a DXGI composition swap chain and attaches it to the panel via `SetSwapChain`.
- Decoded video frames now flow through `AVFrame -> libswscale BGRA -> D3D11 back buffer -> Present`.
- `video_frames_rendered` increments only after a successful `Present`.
- Native build now links `libswscale`, `d3d11`, `dxgi`, and `uuid`.
- Dashboard hides the placeholder overlay once the embedded renderer is connected, so the live phone frame is not covered by setup text.

## Completed in slice 3.3

- Native sessions can now move from the Dashboard `SwapChainPanel` into a Mirrly-owned detached preview window without launching `scrcpy.exe`.
- Detached native preview is a clean phone viewport, not a Mirrly control panel: no Back/Home/App Switch buttons are rendered in the separate window.
- Initial detached window size is derived from the session `DeviceDisplayInfo` collected through ADB, preserving the phone aspect ratio while scaling to a desktop-friendly long edge.
- The detached window remains manually resizable, but the phone surface keeps a fixed device aspect ratio and is letterboxed with black fill when the window ratio does not match the phone.
- Resize events flow back through `ResizeVideoSurfaceAsync()` so the D3D11 swap chain follows the letterboxed phone viewport, not the whole top-level window.
- A product setting, `detached_preview_stretch`, can opt the detached native window back into stretch-to-window mode for cases where distortion is acceptable or useful.
- Native emits `video-size=WIDTHxHEIGHT` when the decoded frame dimensions change, allowing Mirrly to adapt detached and embedded aspect ratios for portrait/landscape rotation instead of relying only on static ADB `wm size`.
- Fullscreen is available through `F11` and `Alt+Enter`, matching the expected scrcpy-style detached window behavior without adding product controls over the phone content.
- Process launch paths keep `CreateNoWindow = true` for non-shell helper starts, and user-facing copy now calls the area "журнал запуска" instead of implying a console window.

## Verification

- Managed build: `dotnet build -c Debug -p:Platform=x64` passed with 0 warnings and 0 errors.
- Native build: `_dev/_native/Mirrly.Native/build-native.ps1 -Flavor ScrcpyEngine` passed.
- Native smoke: `smoke-native-session.ps1 -Flavor ScrcpyEngine` passed with `version=mirrly-native-stage3-d3d11-presenter`, decoded video/audio, sent control, and stopped cleanly.
- App startup smoke: `Mirrly.exe` launched with `MIRRLY_EXPERIMENTAL_NATIVE=1`, showed a responsive main window, and loaded `Mirrly.Native.dll`, `avcodec-62.dll`, `swscale-9.dll`, `d3d11.dll`, and `dxgi.dll`.
- End-to-end Dashboard smoke: launched a native session from `LaunchStandardButton`, app stayed responsive, `PhoneSessionSummaryStatusText` reported `Обычная трансляция • native surface`, no new `ISwapChainPanelNative` errors were written, and frames were visibly presented inside the Mirrly `SwapChainPanel`.
- Visual evidence: `_tmp/stage3-ui-smoke-final.png`.
- Detached native smoke: launched Mirrly with `MIRRLY_EXPERIMENTAL_NATIVE=1` and `MIRRLY_NATIVE_ENGINE_FLAVOR=scrcpy`, opened the native detached preview from `OpenDetachedPhoneWindowButton`, confirmed `Mirrly.exe` stayed responsive, and confirmed `scrcpy.exe` process count stayed `0`.

## Still open for Stage 3

- Handle first-frame signaling explicitly, rotation, DPI changes, resize storms, suspend/resume, and device reconnect.
- Add a managed/native stats path so Dashboard can show presented frame counts instead of inferring success from surface registration and visual smoke.
- Add recovery for device-lost/reset, swap chain resize failure, and unsupported pixel formats.

The important boundary is now in place and verified: native preview no longer depends on a top-level `scrcpy` window. The remaining work is renderer hardening and product polish, not window embedding.
