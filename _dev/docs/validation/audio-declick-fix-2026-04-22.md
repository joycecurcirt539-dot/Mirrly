# Audio De-Click Fix

Date: 2026-04-22

## Subjective Finding

The first real UI/session listening pass found audible crackle/popping across:

- audio codec checks;
- VBR experiment;
- CBR experiment.

This blocks promotion of `FLAC level 0`, VBR, CBR or any audio-codec policy based on counters alone.

## Likely Cause

The native WASAPI renderer performed routine sync trims by dropping tiny audio ranges and then forcing a short zero fade-in.

This made counters look acceptable, but frequent small zero ramps can be heard as crackle/popping during real playback.

## Fix Candidate

Changed `mirrly_wasapi_audio_renderer.c` so routine sync trims and full-frame drops no longer queue a zero fade-in.

Fade-in remains useful for real renderer/device start, but it should not be applied after every small sync correction.

## Smoke Checks After Patch

| Scenario | Exit | Video Frames | Audio Packets | Dropped | Underruns | Sync Corrections | Avg Audio Latency | Max Audio Latency |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Low latency FLAC0 30s | 0 | 2,681 | 1,228 | 3,615 | 0 | 76 | 51 ms | 64 ms |
| Low latency VBR + FLAC0 20s | 0 | 1,651 | 802 | 2,799 | 0 | 59 | 51 ms | 64 ms |
| Low latency CBR + FLAC0 20s | 0 | 1,356 | 805 | 2,991 | 0 | 63 | 51 ms | 64 ms |

## Adaptive Trim Tuning

The first de-click patch removed the forced zero fade after trims, but frequent
1 ms sync trims could still be audible. The renderer now uses adaptive trim
behavior:

- low-buffer/low-latency audio allows more natural drain time before trimming;
- normal buffers keep the tighter behavior so everyday latency does not drift too high;
- routine trims remain rare and do not queue a zero fade-in.

Final smoke point:

| Scenario | Exit | Video Frames | Audio Packets | Dropped | Underruns | Sync Corrections | Avg Audio Latency | Max Audio Latency |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Low latency FLAC0 30s | 0 | 1,615 | 1,218 | 336 | 0 | 7 | 60 ms | 72 ms |
| Low latency VBR + FLAC0 20s | 0 | 889 | 783 | 240 | 0 | 5 | 60 ms | 72 ms |
| Low latency CBR + FLAC0 20s | 0 | 796 | 809 | 240 | 0 | 5 | 60 ms | 72 ms |
| Balance Opus 30s | 0 | 970 | 1,433 | 336 | 0 | 7 | 75 ms | 82 ms |

Intermediate note:

- a more conservative clean-audio pass reduced corrections to `2-3`, but pushed low-latency audio to about `75/88 ms`;
- the final adaptive point keeps corrections low while returning low-latency audio closer to the target range.

## Bitrate-Mode Audio Guard

The follow-up UI listening pass confirmed that normal audio crackle was fixed,
but VBR/CBR still produced audible artifacts.

This points to `bitrate-mode` as a separate video-side experiment that can make
the shared media path burstier. Mirrly now applies a stable-audio guard whenever
`bitrate-mode` is present in resolved video codec options:

- low-latency profiles keep their normal `20 ms` output buffer when no
  `bitrate-mode` is used;
- VBR/CBR experiments are lifted to a `35 ms` audio output buffer;
- the native renderer treats `26..35 ms` as a stable experiment range with
  more drain time before trimming.

Smoke point:

| Scenario | Exit | Video Frames | Audio Packets | Dropped | Underruns | Sync Corrections | Avg Audio Latency | Max Audio Latency |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Normal low-latency FLAC0 20s | 0 | 540 | 801 | 288 | 0 | 6 | 61 ms | 73 ms |
| VBR + FLAC0 guarded 20s | 0 | 733 | 806 | 144 | 0 | 3 | 90 ms | 102 ms |
| CBR + FLAC0 guarded 20s | 0 | 775 | 820 | 96 | 0 | 2 | 91 ms | 103 ms |

Decision:

- VBR/CBR remain developer-only.
- VBR/CBR should be treated as quality/encoder-behavior experiments, not
  low-latency candidates.
- The extra latency is acceptable for developer-only safety, but not for product
  defaults.

Invalid note:

- one parallel VBR/CBR run caused scrcpy server connection interference and is intentionally ignored.

## Decision

- Counters are still useful, but subjective audio is now a hard gate.
- The rebuilt portable UI/session listening pass was completed after the de-click and adaptive-trim changes.
- VBR/CBR remain developer-only.
- VBR/CBR now use a stable-audio guard because they still produced subjective
  crackle without it.
- `FLAC level 0` remains a controlled product candidate rather than a broad default.

## Closure

- The UI/session listening gate is closed for this release candidate.
- The de-click/adaptive-trim renderer patch is accepted for the current native runtime.
- VBR/CBR stay guarded and developer-oriented; they are not product defaults.
