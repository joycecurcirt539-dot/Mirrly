Mirrly GitHub Release

How to run:
1. Open Mirrly.bat from this folder.
2. Keep the runtime folder next to Mirrly.bat.
3. Do not launch files from inside runtime unless you are debugging.

Folder structure:
- Mirrly.bat
  Root launcher for users.
- runtime\_app\Mirrly
  Published self-contained WinUI application.
- runtime\_bin\scrcpy
  scrcpy, adb and native runtime files required by Mirrly.
- runtime\_support
  Mirrly launch scripts, Wi-Fi pairing scripts, qrcodejs and config.
  Runtime-only WebView2 cache may appear here after launch.

Notes:
- This folder is intended for GitHub Releases, not for source control.
- Build folders such as bin and obj should stay out of git.
- The runtime\_support\wifi-debug\state folder is intentionally empty in the release.
- Do not include runtime\_support\webview2-user-data in uploaded source archives.