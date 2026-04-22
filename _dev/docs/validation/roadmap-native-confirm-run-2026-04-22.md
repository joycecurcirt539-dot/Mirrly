# Roadmap Native Confirm Run

Date: 2026-04-22

Device:

- Xiaomi 2107113SG
- Android 14
- Device codename: `vili`
- Wi-Fi ADB endpoint: `192.168.31.170:40213`

Scope:

- short native-path confirm runs for current roadmap decisions;
- verify product profile candidates on the current Mirrly.Native path;
- compare controlled developer-only audio/video experiments without promoting them to defaults.

Common:

- duration: `30 s`
- native version: `mirrly-native-stage7-hardening`
- all runs exited cleanly with `create=0; start=0; stop=0`
- artifacts: `C:\Users\iplii\OneDrive\Desktop\Mirly dev\_tmp\confirm-runs\2026-04-22-roadmap-native`

## Results

| Scenario | Video | Audio | Options | Video Frames | Audio Packets | Dropped | Underruns | Sync Corrections | Avg Audio Latency | Max Audio Latency |
| --- | --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Low latency baseline | `h265`, `6M`, `120 FPS` | `flac`, `20 ms` | `max-fps-to-encoder=120`, `i-frame-interval=1` | 1,340 | 344 | 30,111 | 0 | 632 | 79 ms | 120 ms |
| Low latency FLAC level 0 | `h265`, `6M`, `120 FPS` | `flac`, `20 ms` | baseline + `flac-compression-level=0` | 1,078 | 1,223 | 2,943 | 0 | 62 | 51 ms | 64 ms |
| Low latency VBR | `h265`, `6M`, `120 FPS` | `flac`, `20 ms` | baseline + `bitrate-mode=vbr` | 951 | 346 | 14,495 | 9 | 312 | 79 ms | 120 ms |
| Low latency RAW | `h265`, `6M`, `120 FPS` | `raw`, `20 ms` | baseline video options | 725 | 1,386 | 1,215 | 0 | 32 | 49 ms | 61 ms |
| Balance | `h264`, `10M`, `60 FPS` | `opus`, `45 ms` | product candidate | 1,206 | 1,487 | 528 | 0 | 11 | 72 ms | 80 ms |
| Max quality baseline | `h265`, `24M`, `120 FPS` | `flac`, `50 ms` | `max-fps-to-encoder=120` | 1,480 | 345 | 16,031 | 2 | 334 | 98 ms | 130 ms |
| Max quality FLAC level 0 | `h265`, `24M`, `120 FPS` | `flac`, `50 ms` | baseline + `flac-compression-level=0` | 1,684 | 1,228 | 4,560 | 0 | 95 | 85 ms | 98 ms |

## 120s Confirmation

| Scenario | Video | Audio | Options | Video Frames | Audio Packets | Dropped | Underruns | Sync Corrections | Avg Audio Latency | Max Audio Latency |
| --- | --- | --- | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Balance 120s | `h264`, `10M`, `60 FPS` | `opus`, `45 ms` | product candidate | 4,484 | 5,967 | 432 | 0 | 9 | 73 ms | 80 ms |
| Low latency FLAC level 0 120s | `h265`, `6M`, `120 FPS` | `flac`, `20 ms` | `max-fps-to-encoder=120`, `i-frame-interval=1`, `flac-compression-level=0` | 4,642 | 4,973 | 10,479 | 0 | 219 | 51 ms | 64 ms |
| Max quality FLAC level 0 120s | `h265`, `24M`, `120 FPS` | `flac`, `50 ms` | `max-fps-to-encoder=120`, `flac-compression-level=0` | 5,335 | 4,983 | 13,680 | 1 | 285 | 85 ms | 99 ms |

## Readout

- `Balance` remains the calm default candidate: stable startup, low corrections, no underruns, and expected latency for the everyday profile.
- `VBR` remains developer-only/experimental. It starts successfully, but it does not improve the low-latency path in this native pass.
- `FLAC compression level 0` now has repeated native evidence as a strong candidate for FLAC-heavy profiles:
  - much fewer dropped audio frames;
  - much fewer sync corrections;
  - lower max audio latency;
  - no quality loss expected from compression-level change because FLAC remains lossless.
- `h265 + raw` is still interesting for aggressive low-latency manual testing, but video frame progress was lower in this short pass, so it should not become the default without subjective validation.
- `Max quality` benefits from FLAC level 0 in this pass, but the profile still needs subjective picture/sound review because its primary goal is quality, not pretty counters.
- The 120s runs strengthen the picture:
  - `Balance` is stable and calm;
  - `Low latency + FLAC level 0` keeps the same low latency band over time;
  - `Max quality + FLAC level 0` remains heavier, but it is much more stable than plain FLAC in the 30s comparison.

## Decision

- Do not promote VBR/CBR to defaults.
- Keep VBR/CBR under `Для разработчиков`.
- Keep FLAC compression level under `Для разработчиков` for now.
- Prioritize a longer confirm run for `FLAC level 0` on:
  - `Low latency`;
  - `Max quality`.
- Keep `Balance` as `h264 + opus`, `10M`, `60 FPS`, `45/45 ms` unless a later long run disproves it.
- Treat `FLAC level 0` as the leading candidate for Mirrly-managed FLAC policy, but still require real UI/session subjective validation before making it a normal default.

## Next

- Add subjective UI/session validation: startup feel, audio feel, visual smoothness.
- After that, decide whether FLAC level 0 graduates from developer experiment into Mirrly-managed policy.
