# Mirrly win-x64 release notes

## Download

Download `Mirrly-Portable-win-x64.zip` from GitHub Releases.

## Install

1. Extract the zip.
2. Run `Mirrly.exe`.
3. On first launch the app creates `MirrlyRuntime` next to `Mirrly.exe` automatically.

## Included

- Mirrly WinUI desktop app.
- scrcpy 3.3.3.
- ADB platform-tools 36.0.0.
- Built-in Wi-Fi debugging flow inside the app.
- Native QR rendering inside the app.
- QR pairing support.
- Default scrcpy settings.
- Embedded private runtime bootstrap for adb/scrcpy.
- Mirrly.Native headless engine for normal streaming.
- Mirrly-owned D3D11 video surface and WASAPI audio output.
- Native in-process recording using the vendored scrcpy recorder pipeline.
- Product-owned `mirrly-settings.ini` with legacy `scrcpy-settings.ini` compatibility.
- Local portable runtime folder created next to `Mirrly.exe`.

## Main features

- USB device hub.
- Wi-Fi device hub.
- QR pairing for Android wireless debugging.
- Manual pairing by code.
- Standard, hidden and low-latency Mirrly profiles.
- Editable video, audio, input, window and advanced settings.
- Error-only logs page.
- Support/credits page.

## Credits

- Upstream scrcpy project: https://scrcpy.dev/
- Upstream GitHub: https://github.com/Genymobile/scrcpy
- Current Mirrly developer: https://github.com/joycecurcirt539-dot
- Telegram: https://t.me/WhyOKyHb
- Support: https://dalink.to/cartneyzix

## Important

`Mirrly.exe` is now the only required user-facing file. The app restores its private runtime automatically on first launch and stores it in `MirrlyRuntime` next to the executable. The normal runtime path is Mirrly.Native; preview, audio, input, and recording all work without shipping `scrcpy.exe` as the user-facing streaming process.
