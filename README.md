# PhoneDeck

PhoneDeck is a Windows desktop control panel for [scrcpy](https://scrcpy.dev/) that makes Android screen mirroring easier to use from a clean WinUI interface. It keeps the power of scrcpy, ADB, USB debugging, Wi-Fi debugging, launch profiles, audio/video settings and logs in one app instead of forcing users to remember terminal commands.

The project is built for people who want scrcpy to feel like an app: open PhoneDeck, choose a device, launch a profile, pair over Wi-Fi with a QR code when needed, and troubleshoot errors from inside the interface.

## Credits

PhoneDeck stands on top of the upstream scrcpy project.

- Upstream project: [scrcpy](https://scrcpy.dev/)
- Upstream GitHub: [Genymobile/scrcpy](https://github.com/Genymobile/scrcpy)
- Previous developer / original core technology: the scrcpy developers and maintainers
- Current developer of this PhoneDeck build: [joycecurcirt539-dot](https://github.com/joycecurcirt539-dot)
- Current developer Telegram: [@WhyOKyHb](https://t.me/WhyOKyHb)
- Support the current author: [daLink](https://dalink.to/cartneyzix)

PhoneDeck is not an official scrcpy project. It is a separate desktop shell and workflow layer that bundles and automates scrcpy/ADB for convenience.

## What PhoneDeck Can Do

- Detect Android devices connected through USB.
- Detect and connect Android devices available through Wi-Fi debugging.
- Pair a phone over Wi-Fi using a QR code from inside the app.
- Pair manually by IP:port and pairing code.
- Launch scrcpy sessions with different profiles.
- Start a regular screen mirroring session.
- Start a low-latency / gaming-oriented session.
- Start a hidden/background-oriented session.
- Edit scrcpy settings from the UI without manually editing every command.
- Configure video codec, bitrate, FPS and size.
- Configure audio codec, source, duplication and buffers.
- Configure keyboard and mouse modes, including UHID-oriented workflows.
- Configure window behavior such as always-on-top, borderless, fullscreen and screen-off behavior.
- Open the project/runtime folder and config file quickly.
- Keep app-level error logs and show only real errors in the logs page.
- Show author/support information in the app.

## Download For Users

The recommended user version is the portable zip from GitHub Releases.

1. Open the repository Releases page.
2. Download `PhoneDeck-GitHubRelease-win-x64.zip`.
3. Extract the zip into a normal folder, for example `C:\Apps\PhoneDeck`.
4. Run `PhoneDeck.bat` from the root of the extracted folder.
5. Keep the `runtime` folder next to `PhoneDeck.bat`.

Do not move only `PhoneDeck.exe` out of the runtime folder. The app needs its WinUI resources, scrcpy binaries, ADB, scripts and config files next to it.

## Release Folder Structure

The portable release is intentionally structured like this:

```text
PhoneDeck-GitHubRelease/
  PhoneDeck.bat
  README.txt
  SIZE-REPORT.txt
  runtime/
    _app/
      PhoneDeck/
        PhoneDeck.exe
        App.xbf
        MainWindow.xbf
        PhoneDeck.pri
        Pages/
        Assets/
        *.dll
    _bin/
      scrcpy/
        scrcpy.exe
        adb.exe
        scrcpy-server
        *.dll
    _support/
      config/
      launchers/
      wifi-debug/
```

`PhoneDeck.bat` is the user-facing launcher. It starts the app from the correct working directory and keeps runtime state, including WebView2 data, away from the app files.

## Requirements

For the portable release:

- Windows 10 or Windows 11 x64.
- A phone or tablet with Android debugging enabled.
- A USB cable for USB mode.
- A shared local network for Wi-Fi mode.
- Microsoft Edge WebView2 Runtime. It is already installed on most modern Windows systems.

For building from source:

- Windows.
- .NET SDK that can build `net10.0-windows10.0.26100.0`.
- Windows App SDK compatible toolchain.
- PowerShell.
- Git.

## Quick Start: USB Connection

Use USB when you want the simplest and most stable connection.

1. On Android, open Settings.
2. Enable Developer options. Usually this is done by tapping Build number several times.
3. In Developer options, enable USB debugging.
4. Connect the phone to the PC with a USB cable.
5. Confirm the RSA debugging prompt on the phone.
6. Launch `PhoneDeck.bat`.
7. Open `USB Хаб`.
8. Click refresh if the device did not appear immediately.
9. Select the device.
10. Click `Запустить трансляцию`.

If multiple devices are connected, select the exact device in the list before launching a session.

## Quick Start: Wi-Fi With QR Code

Use QR pairing when you want cable-free connection and your Android version supports wireless debugging.

1. Make sure the PC and phone are on the same local network.
2. On Android, enable Developer options.
3. Open Developer options.
4. Enable Wireless debugging.
5. Open the wireless debugging pairing screen.
6. Choose pairing with QR code.
7. Launch `PhoneDeck.bat`.
8. Open `Wi‑Fi Хаб`.
9. Scan the QR code shown in PhoneDeck with the phone.
10. Wait while PhoneDeck pairs the phone, detects the connect service and connects ADB.
11. When the device appears as connected, start the Wi-Fi session.

The QR code refreshes automatically. If the phone does not react, click `Обновить код` and scan the new code.

## Quick Start: Wi-Fi With Pairing Code

Use pairing code mode when QR pairing is not convenient.

1. Make sure the PC and phone are on the same local network.
2. On Android, open Wireless debugging.
3. Choose pairing with code.
4. PhoneDeck may auto-detect the pairing IP:port. If not, copy it manually into the address field.
5. Enter the pairing code shown on the phone.
6. Click `Связать устройство`.
7. Wait for PhoneDeck to pair and connect to the main Wi-Fi debug port.
8. Launch the Wi-Fi profile after the device appears.

## Main Screens

### USB Хаб

The USB hub is the main screen for wired devices.

- Shows connected devices.
- Shows whether the selected device is ready.
- Starts standard scrcpy mirroring.
- Starts the low-latency / gaming profile.
- Starts the hidden/background profile.
- Opens the runtime folder.
- Opens the config file.

### Wi‑Fi Хаб

The Wi-Fi hub handles wireless debugging.

- Shows an animated QR code for pairing.
- Auto-pairs when the phone scans the QR code.
- Searches for mDNS pairing and connect services.
- Lets you connect to discovered Wi-Fi debug services.
- Lets you manually enter IP:port and pairing code.
- Can disconnect one or all Wi-Fi devices.
- Refreshes the ADB state in the background.

### Настройки

The settings page edits `scrcpy-settings.ini` through the app UI.

Profiles:

- `global`: base settings shared by all profiles.
- `standard`: everyday mirroring.
- `hidden`: hidden/no-console oriented launch behavior.
- `low-latency`: lower-latency profile for gaming and fast interaction.
- `wifi`: Wi-Fi-specific settings.

Setting groups:

- Video and screen.
- Audio and recording.
- Input and keyboard.
- Window and interface.
- Advanced options.

When you save settings, PhoneDeck writes only real overrides where possible, so profiles can inherit from global/default values.

### Поддержать автора

The support page contains attribution and author links.

- Previous developer / upstream: scrcpy and its maintainers.
- Current PhoneDeck developer: [joycecurcirt539-dot](https://github.com/joycecurcirt539-dot).
- Telegram: [@WhyOKyHb](https://t.me/WhyOKyHb).
- Donations: [daLink](https://dalink.to/cartneyzix).

### Логи

The logs page shows app errors.

PhoneDeck records only errors, not normal informational events. This keeps the log useful when something actually breaks.

Typical logged sources:

- WinUI unhandled exceptions.
- AppDomain unhandled exceptions.
- Unobserved task exceptions.
- ADB/scrcpy workflow errors.
- Wi-Fi pairing and QR automation errors.

## Configuration File

The runtime config is stored here:

```text
_support/config/scrcpy-settings.ini
```

In a portable release, the same path exists under:

```text
runtime/_support/config/scrcpy-settings.ini
```

You can edit the config through PhoneDeck or open the file manually. If a setting is empty, PhoneDeck/scrcpy usually falls back to the profile default.

## Build From Source

Clone the repository and build the WinUI app:

```powershell
git clone https://github.com/joycecurcirt539-dot/PhoneDeck.git
cd PhoneDeck
dotnet build _app\PhoneDeck\PhoneDeck.csproj -p:Platform=x64
```

Run the development launcher:

```powershell
.\PhoneDeck.bat
```

Force rebuild and launch:

```powershell
.\PhoneDeck.bat --rebuild
```

The development launcher builds and starts:

```text
_app/PhoneDeck/bin/x64/Debug/net10.0-windows10.0.26100.0/win-x64/PhoneDeck.exe
```

## Creating A Portable Release

The current release package is prepared outside git under `_release`.

The important rule is: the GitHub source repository should not store `bin`, `obj` or generated release folders. The ready-to-run zip should be uploaded as a GitHub Release asset instead.

Current measured size:

- Clean release folder: about `132 MB`.
- Compressed release zip: about `53 MB`.
- Source app without `bin/obj`: about `7 MB`.
- Build output folders were the reason the local workspace looked close to `578 MB`.

## Troubleshooting

### The app says it cannot find `MainWindow.xaml`

Use the latest release zip and extract the whole archive. Do not copy only `PhoneDeck.exe`. The app needs `.xbf`, `.pri`, `Pages`, `Assets` and runtime DLL files next to the executable.

### USB device does not appear

- Reconnect the USB cable.
- Confirm the RSA prompt on the phone.
- Check that USB debugging is enabled.
- Try another cable or port.
- Click refresh in `USB Хаб`.

### Wi-Fi pairing does not work

- Make sure PC and phone are on the same network.
- Disable VPN temporarily if local discovery is blocked.
- Keep the Android wireless debugging pairing screen open while scanning.
- Regenerate the QR code in PhoneDeck.
- Try pairing code mode if QR mode fails.

### Wi-Fi device connects twice or appears duplicated

ADB can expose the same physical phone through different network serials, ports or mDNS aliases. PhoneDeck already collapses some mDNS aliases, and deeper physical-device matching is planned so IP/QR paths are recognized as the same phone more reliably.

### SmartScreen warns about the app

Portable unsigned Windows apps can trigger SmartScreen warnings. This does not automatically mean the app is malicious. Download releases only from the official repository and verify that the archive structure matches this README.

### Logs are needed

Open the `Логи` tab in PhoneDeck. The app stores error logs under the current Windows user profile, in the local application data area.

## Repository Layout

```text
PhoneDeck/
  PhoneDeck.bat
  README.md
  THIRD_PARTY_NOTICES.md
  _app/
    PhoneDeck/
      App.xaml
      MainWindow.xaml
      Models/
      Pages/
      Services/
      Assets/
  _bin/
    scrcpy/
  _support/
    config/
    launchers/
    wifi-debug/
```

## What Should Stay Out Of Git

The repository intentionally ignores:

- `_app/PhoneDeck/bin/`
- `_app/PhoneDeck/obj/`
- `_release/`
- WebView2 runtime cache folders.
- Wi-Fi state files.
- Logs and build diagnostics.

These files are generated locally and can make the project look hundreds of megabytes larger than it really is.

## Third-Party Components

PhoneDeck uses and bundles third-party components. See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

Most importantly, scrcpy is the upstream mirroring engine and ADB/scrcpy are required for the app to do useful work.

## Project Status

PhoneDeck is an actively iterated desktop shell around scrcpy. Expect UI, Wi-Fi workflows and device identity handling to keep improving.

Planned or likely next improvements:

- Better duplicate-device detection when the same phone is connected by IP and QR/mDNS paths.
- More polished release automation.
- Cleaner diagnostics for Wi-Fi pairing failures.
- More detailed user-facing status for ADB and scrcpy processes.

