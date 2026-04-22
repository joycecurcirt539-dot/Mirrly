# Mirrly Native Runtime Manifest

This file records the release-runtime contract for the native-first Mirrly build.
It is meant to keep source, binary artifacts, and verification notes aligned after
the migration away from launching an external `scrcpy.exe`.

## Build

- Build time: 2026-04-22 09:14:52 +08:00
- Builder script: `_dev/scripts/build-portable-release.ps1`
- WinUI project: `_dev/_app/Mirrly/Mirrly.csproj`
- Native source root: `_dev/_native/Mirrly.Native`
- Portable root: `_release/Mirrly-Portable`
- Portable archive: `_release/Mirrly-Portable-win-x64.zip`
- Packaging policy: public portable zip does not ship `Mirrly.pdb`

## Runtime Contract

The portable runtime must include:

- `_bin/scrcpy/adb.exe`
- `_bin/scrcpy/AdbWinApi.dll`
- `_bin/scrcpy/AdbWinUsbApi.dll`
- `_bin/scrcpy/libusb-1.0.dll`
- `_bin/scrcpy/scrcpy-server`
- `_native/scrcpy-engine/Mirrly.Native.dll`
- `_support/config/mirrly-settings.ini`
- `_support/config/scrcpy-settings.ini`
- Wi-Fi QR/debug support assets

The portable runtime must not include:

- `_bin/scrcpy/scrcpy.exe`
- `Mirrly.pdb`

`scrcpy-server` and vendored scrcpy client code inside `Mirrly.Native.dll` remain
intentional dependencies. The removed dependency is the external desktop
`scrcpy.exe` process/window.

## ADB Contract

- Product default ADB server port: `5037`
- Optional private development mode: set `MIRRLY_ADB_SERVER_PORT=private`
- Optional explicit port override: set `MIRRLY_ADB_SERVER_PORT=<1-65535>`

The product default is `5037` so Mirrly shares the normal Android debug server
and sees phones that users already authorized. Private ADB is a development
isolation mode, not the default release behavior.

## Artifact Hashes

| Artifact | SHA-256 |
| --- | --- |
| `_release/Mirrly-Portable/MirrlyRuntime/_native/scrcpy-engine/Mirrly.Native.dll` | `7D308B20E6800413BED2DE04CFA2564A72A95525475CB803AC87C09D23BAC85F` |
| `_release/Mirrly-Portable/MirrlyRuntime/_bin/scrcpy/scrcpy-server` | `7E70323BA7F259649DD4ACCE97AC4FEFBAE8102B2C6D91E2E7BE613FD5354BE0` |
| `_release/Mirrly-Portable-win-x64.zip` | `CF1BDA48EB9236F839A3B1A3C5409CC037DE7652CC2B767835B230A97BE6F1EA` |

## Verification Log

| Check | Result | Notes |
| --- | --- | --- |
| `dotnet build _dev/_app/Mirrly/Mirrly.csproj -c Debug -p:Platform=x64` | Pass | 0 warnings, 0 errors |
| `dotnet build _dev/_app/Mirrly/Mirrly.csproj -c Release -p:Platform=x64` | Pass | 0 warnings, 0 errors |
| `_dev/scripts/build-portable-release.ps1` | Pass | Rebuilt native DLL and refreshed portable zip |
| Portable runtime excludes `scrcpy.exe` | Pass | `_bin/scrcpy` contains ADB/runtime support files and `scrcpy-server`, not `scrcpy.exe` |
| Portable zip excludes `Mirrly.pdb` | Pass | Public portable package ships the executable and runtime, not debug symbols |
| Portable app launch | Pass | `_release/Mirrly-Portable/Mirrly.exe` opened a responsive `Mirrly` window after the full rebuild |
| Post-lifecycle-patch native smoke | Pass | 60s Wi-Fi run, `start=0`, `stop=0`, no `session-faulted` during normal stop |

## Release Gate Closure

- Real portable app launch and in-app streaming were re-run during the manual release validation pass.
- The lifecycle-fault follow-up did not leave a known release-blocking `session-faulted` case.
- 3-5 minute USB and Wi-Fi streaming passes with audio counters were completed during manual validation.
- Visual/audio matrix listening was completed; Diagnostics remains intentionally visible for users.

## Latest Native Smoke Sample

- Scenario: `product-wifi-baseline`
- Duration: 60 seconds
- Device: Xiaomi 2107113SG, Android 14, Wi-Fi ADB endpoint
- Result: `create=0`, `start=0`, `stop=0`
- Video: 1929 rendered frames, 1080x2400 stream
- Audio: 2983 packets, 2775786 rendered frames, 175788 dropped frames, 560 underruns
- Latency: average audio 17 ms, max audio 23 ms
- Lifecycle: normal stop emitted `control-receiver-stopped`, `video-eos`, `audio-eos`, `server-disconnected`, `engine-stopped`, `session-stopped`; no `session-faulted`
