# Low-Latency Confirm Run

Date: 2026-04-22

Device:

- Xiaomi 2107113SG
- Android 14
- Wi-Fi ADB endpoint: `192.168.31.170:40213`

Scope:

- low-latency server-side tuning check;
- direct `scrcpy.exe` headless recording was used as a controlled server/encoder proxy;
- this is not a full Mirrly UI/native subjective latency pass.

Common settings:

- video codec: `h265`
- audio codec: `flac`
- video bitrate: `6M`
- max fps: `120`
- transport: `force_adb_forward`
- port range: `27184:27199`
- audio output buffer: `20 ms`
- recording format: `mkv`
- graceful stop: `--time-limit=30`

## Results

| Scenario | Codec Options | Exit | Streams | Size | Duration | Container Bitrate | Encoders |
| --- | --- | ---: | --- | ---: | ---: | ---: | --- |
| baseline | `max-fps-to-encoder:float=120,i-frame-interval:float=1` | 0 | `hevc,flac` | 8,670,787 bytes | 29.824 s | 2,325,854 bps | `c2.qti.hevc.encoder` + `c2.android.flac.encoder` |
| VBR | baseline + `bitrate-mode:int=1` | 0 | `hevc,flac` | 11,548,605 bytes | 29.824 s | 3,097,801 bps | `c2.qti.hevc.encoder` + `c2.android.flac.encoder` |
| FLAC level 0 | baseline + `flac-compression-level:int=0` | 0 | `hevc,flac` | 5,669,429 bytes | 29.595 s | 1,532,536 bps | `c2.qti.hevc.encoder` + `c2.android.flac.encoder` |

Artifacts:

- `C:\Users\iplii\OneDrive\Desktop\Mirly dev\_tmp\confirm-runs\2026-04-22-low-latency\summary-graceful.json`
- `C:\Users\iplii\OneDrive\Desktop\Mirly dev\_tmp\confirm-runs\2026-04-22-low-latency\ll-baseline-30s-graceful.stdout.log`
- `C:\Users\iplii\OneDrive\Desktop\Mirly dev\_tmp\confirm-runs\2026-04-22-low-latency\ll-vbr-30s-graceful.stdout.log`
- `C:\Users\iplii\OneDrive\Desktop\Mirly dev\_tmp\confirm-runs\2026-04-22-low-latency\ll-flac-level0-30s-graceful.stdout.log`

## Readout

- All three scenarios started cleanly and completed with `ExitCode=0`.
- Server-side option application was confirmed in logs for every scenario.
- `VBR` is compatible, but in this pass it produced a larger container bitrate than baseline.
- `FLAC compression level 0` is compatible and produced the smallest file in this pass, but this is not yet enough to declare it a default.

## Decision

- Keep `bitrate-mode` as a controlled experiment, not a default.
- Keep `flac-compression-level` as a controlled experiment, not a default.
- Do not promote VBR or FLAC level 0 to product defaults until a real Mirrly native run confirms startup feel, audio behavior and latency.

## Next

- Run the same scenarios through Mirrly native path once UI/session observation is available.
- Compare audio startup losses, underruns and sync corrections.
- Perform subjective audio/video feel check before default selection.

## Mirrly.Native Smoke Confirm Pass

Native smoke was initially blocked by a Windows timing assert in the vendored
`sc_cond_timedwait()` helper. Mirrly now retries early SDL timeout returns until
the requested monotonic deadline is actually reached, instead of aborting on a
too-strict assert.

Artifacts:

- `C:\Users\iplii\OneDrive\Desktop\Mirly dev\_tmp\confirm-runs\2026-04-22-mirrly-native-low-latency\summary-native.json`
- `C:\Users\iplii\OneDrive\Desktop\Mirly dev\_tmp\confirm-runs\2026-04-22-mirrly-native-low-latency\native-ll-baseline-30s.combined.log`
- `C:\Users\iplii\OneDrive\Desktop\Mirly dev\_tmp\confirm-runs\2026-04-22-mirrly-native-low-latency\native-ll-vbr-30s.combined.log`
- `C:\Users\iplii\OneDrive\Desktop\Mirly dev\_tmp\confirm-runs\2026-04-22-mirrly-native-low-latency\native-ll-flac-level0-30s.combined.log`

Common native settings:

- video codec: `h265`
- audio codec: `flac`
- video bitrate: `6M`
- max fps: `120`
- transport: `force_adb_forward`
- port range: `27184:27199`
- audio output buffer: `20 ms`
- hold time: `30 s`
- stats interval: `10 s`

| Scenario | Exit | Negotiated | Video Frames | Audio Packets | Dropped | Underruns | Sync Corrections | Avg Audio Latency | Max Audio Latency |
| --- | ---: | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| native baseline | 0 | `h265,flac` | 452 | 347 | 15,903 | 8 | 337 | 78 ms | 120 ms |
| native VBR | 0 | `h265,flac` | 22 | 347 | 14,847 | 15 | 319 | 78 ms | 120 ms |
| native FLAC level 0 | 0 | `h265,flac` | 2,112 | 1,224 | 6,399 | 3 | 134 | 51 ms | 64 ms |

Native readout:

- `VBR` is compatible but looks poor for low-latency in this native pass because video frame progress stalled heavily.
- `FLAC compression level 0` is compatible and looks promising for low-latency audio:
  - fewer dropped audio frames;
  - fewer underruns;
  - fewer sync corrections;
  - lower average and max audio latency.
- Do not promote yet from one native smoke pass, but prioritize repeating `FLAC level 0` through the real Mirrly UI/session path.
