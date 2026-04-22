# Visual + Audio Check Plan

Date: 2026-04-22

Goal:

- run Mirrly.Native scenarios automatically;
- show the live phone picture while each scenario runs;
- listen for crackle, popping, startup audio loss and sync drift;
- watch visual smoothness at the same time;
- avoid manual profile switching and repeated reconnects.

Runner:

- script: `C:\Users\iplii\OneDrive\Desktop\Mirly dev\_dev\scripts\run-visual-audio-matrix.ps1`
- app tab: `Диагностика`, directly under `Логи`
- portable script: `_release\Mirrly-Portable\MirrlyRuntime\_support\tools\run-visual-audio-matrix.ps1`
- runtime: current portable release under `_release\Mirrly-Portable\MirrlyRuntime`
- device endpoint default: `192.168.31.170:40213`
- output logs: `_tmp\visual-audio-matrix`

Status:

- 2026-04-22: Diagnostics tab added to Mirrly.
- 2026-04-22: portable release rebuilt with the runner included.
- 2026-04-22: settings navigation smoke-tested after the previous `TestBeaker` icon crash; Settings opens and the app stays responsive.
- 2026-04-22: Diagnostics navigation smoke-tested; the tab opens and the app stays responsive.
- 2026-04-22: Diagnostics tab moved from external WinForms phone window to an embedded WinUI `SwapChainPanel`, using the same Mirrly.Native surface handoff pattern as the USB hub.
- 2026-04-22: The app button now runs the visual/audio matrix in-process through Mirrly.Native diagnostic scenarios; the PowerShell runner remains a fallback/dev CLI tool.
- 2026-04-22: Final visual/audio matrix was completed as a manual subjective release gate. No remaining release-blocking crackle, popping, startup loss, sync drift, stutter or picture-quality issue is tracked from that pass.
- The matrix remains in the app intentionally as a user-visible diagnostics tool, not as hidden developer-only UI.

Recommended command:

```powershell
.\_dev\scripts\run-visual-audio-matrix.ps1 -Matrix quick -HoldSeconds 45
```

Longer pass:

```powershell
.\_dev\scripts\run-visual-audio-matrix.ps1 -Matrix full -HoldSeconds 90
```

## Quick Matrix

| Order | Scenario | Video | Audio | Options | Buffer | Purpose |
| ---: | --- | --- | --- | --- | ---: | --- |
| 1 | Balance | `h264`, `10M`, `60 FPS` | `opus`, `128K` | none | `45 ms` | Everyday calmness and baseline stability |
| 2 | Low latency | `h265`, `6M`, `120 FPS` | `flac` | `max-fps-to-encoder=120`, `i-frame-interval=1`, `flac-compression-level=0` | `20 ms` | Main low-latency product candidate |
| 3 | Max quality | `h265`, `24M`, `120 FPS` | `flac` | `max-fps-to-encoder=120`, `flac-compression-level=0` | `50 ms` | Quality-first profile check |
| 4 | VBR guarded | `h265`, `6M`, `120 FPS` | `flac` | low-latency options + `bitrate-mode=1`, `flac-compression-level=0` | `35 ms` | Developer-only VBR audio guard check |
| 5 | CBR guarded | `h265`, `6M`, `120 FPS` | `flac` | low-latency options + `bitrate-mode=2`, `flac-compression-level=0` | `35 ms` | Developer-only CBR audio guard check |

## Full Matrix Additions

| Order | Scenario | Video | Audio | Options | Buffer | Purpose |
| ---: | --- | --- | --- | --- | ---: | --- |
| 6 | Low latency aggressive RAW | `h265`, `6M`, `120 FPS` | `raw` | `max-fps-to-encoder=120`, `i-frame-interval=1` | `20 ms` | Manual aggressive candidate |
| 7 | Balance H.265 stress | `h265`, `10M`, `60 FPS` | `opus`, `128K` | none | `45 ms` | Verify Balance should stay H.264 |

## What To Watch

Audio:

- crackle or popping;
- first 5-10 seconds of startup;
- short dropouts when the picture changes quickly;
- audio delay becoming unpleasant;
- sync drifting over time.

Video:

- first-frame startup time;
- obvious stutter;
- orientation changes;
- motion smoothness;
- visual quality in Max quality.

Counters:

- `audioUnderruns`;
- `audioSyncCorrections`;
- `audioFramesDropped`;
- `avgAudioLatencyMs`;
- `maxAudioLatencyMs`;
- `videoFrames`.

## Product Decisions

- Balance can only pass if it feels calm and boring.
- Low latency can accept slightly lower quality, but not unpleasant sound.
- Max quality can accept higher latency, but must feel clean and premium.
- VBR/CBR are not defaults even if they pass; they remain developer-only.
- RAW remains manual/aggressive until subjective video smoothness is proven.
