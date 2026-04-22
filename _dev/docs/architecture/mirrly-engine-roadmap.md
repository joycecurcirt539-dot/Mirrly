# Mirrly Engine Roadmap

Updated: 2026-04-22

## Approximate Completion

This is a practical delivery estimate, not a line-count estimate.

- overall project readiness: `78-80%`
- remaining until truly release-ready state: `20-22%`

Breakdown by major area:

- product model and settings hardening: `90-95%`
- native/server foundation: `80-85%`
- video-side tuning: `60-70%`
- audio-side tuning: `55-62%`
- transport and capability policy: `45-55%`
- release validation and physical matrix: `30-35%`

## Most Expensive Remaining Percent

These are the parts most likely to consume the final `25-30%` of work.

1. Audio policy and subjective validation
- this is not just counters;
- it needs real listening validation, startup behavior checks and sync discipline;
- this is one of the biggest remaining quality risks.

2. Confirm-runs on the real native path
- short experiments are already useful, but release decisions require repeatable runs;
- baseline vs VBR and other controlled comparisons still need confirmation;
- this is where "interesting result" becomes "safe product decision".

3. Transport policy and reconnect behavior
- USB vs Wi-Fi profile behavior still needs to be finalized;
- reconnect, forward policy and port pinning need product-level confidence;
- failures here damage the experience even if codec tuning is good.

4. Physical matrix
- cable pull / reconnect;
- phone sleep / wake;
- detached window;
- default audio device change;
- USB/Wi-Fi long-run pass.

This is a real final gate, not cleanup.

5. Conservative final default selection
- some experiments may be good but still not belong in defaults;
- the final release needs calm defaults, not just technically successful tweaks.

## Core Position

Mirrly is not rewriting the streaming stack from zero.

Mirrly safely forks and adapts a strong scrcpy-based foundation under the Mirrly product and engine name.

The product strategy is:

- keep the proven low-level base where it is already strong;
- move orchestration, policy, diagnostics, fallback logic and product behavior into Mirrly;
- only change the scrcpy-derived core where the risk is low, the fallback is clear, and the behavior can be validated on real devices.

## Hard Rules

These are non-goals for the current stage:

- do not rewrite the Android server from scratch;
- do not replace the internal transport/protocol with a brand new protocol;
- do not do a risky deep rewrite of the decode/render core just for ownership;
- do not push AV1 into defaults;
- do not add device-specific hard requirements without confirmed fallback;
- do not ship risky tuning without launch safety and runtime proof.

## Confirmed Facts

These are already validated and should be treated as durable context:

- native launch is no longer hardcoded to `h264 + opus`;
- Mirrly now passes codec, bitrate, fps, codec options, encoder override and transport settings through `managed -> native ABI -> scrcpy server`;
- native launch has a soft fallback ladder:
  - `requested`
  - `safe-codec-options-off`
  - `safe-encoders-default`
  - `safe-transport-default`
- runtime negotiated codec proof exists in the Mirrly native launch transcript;
- live device verification confirmed that the server really switches codecs:
  - `h265 + flac`
  - `h264 + opus`
- Mirrly video policy is already active for safe high-FPS tuning;
- live device verification confirmed these video options on `h265 + flac`:
  - `max-fps-to-encoder:float=120`
  - `i-frame-interval:float=1`

## Current Product Intent

- `Balance` stays the calm everyday profile;
- `Low latency` is allowed to be more aggressive, but only with soft fallback;
- `Max quality` is optimized for picture and sound quality first, not for pretty counters;
- UI is not the current priority;
- physical matrix remains the final release gate after server-side tuning is confirmed.

## Done

- Product profiles and baseline settings model stabilized.
- Native path extended to pass real server-side settings.
- Codec-aware guards and partial codec-specific persistence are in place.
- Unsupported codec-related settings are hidden more safely.
- Launch transcript now exposes requested and negotiated codec data.
- Mirrly streaming tuning was separated into its own policy layer.
- Mirrly video policy v1 currently applies:
  - high-FPS encoder pacing for high-FPS H.264/H.265 paths;
  - low-latency keyframe cadence for the low-latency profile.

## Next

These are the next tasks in strict practical order.

1. Diagnostics polish
- keep expanding launch transcript and test artifacts;
- record which Mirrly tuning rules fired;
- keep requested vs negotiated behavior obvious.
- persist confirmed encoder observations from real native runs for future Mirrly policy.

2. Controlled video experiments
- test `bitrate-mode` safely;
- use `mirrly.video.bitrate_mode_experiment` as the explicit config gate;
- expose VBR/CBR only in `Для разработчиков` as experimental toggles, never as default profile behavior;
- test `i-frame-interval` variants only as controlled experiments;
- compare startup, stability, subjective feel and counters.

3. Encoder-aware Mirrly policy
- capture real encoder names from runtime;
- build on `encoder-observations.log`, not on memory or one-off console logs;
- use soft preference hints before any hard override logic;
- add soft preferred encoder logic only where validated;
- always preserve fallback to system default encoder.

4. Audio policy v1
- keep `opus` as the balance baseline;
- compare `flac` and `raw` for low-latency by both counters and subjective feel;
- test safe codec options only where supported;
- use `mirrly.audio.flac_compression_experiment` only as a controlled gate, not as a default;
- expose FLAC compression levels only in `Для разработчиков` as experimental toggles.

5. Transport policy v1
- formalize USB vs Wi-Fi behavior per profile;
- keep `force_adb_forward` and `port_range` policy product-aware;
- log why Mirrly chose a transport strategy.

6. Capability-aware guards
- avoid applying unsafe rules on unsupported combinations;
- prefer soft skip over risky launch behavior;
- expose skipped rules in diagnostics.

7. Confirm runs
- repeat target Wi-Fi runs for all three product profiles using the current native path;
- compare against the validated baseline, not against memory.
- first low-latency controlled server-side confirm run is captured in `docs/validation/low-latency-confirm-run-2026-04-22.md`.
- first low-latency Mirrly.Native smoke confirm pass is captured in the same validation note.
- roadmap native confirm pass for current product candidates and developer experiments is captured in `docs/validation/roadmap-native-confirm-run-2026-04-22.md`.
- first UI/session listening pass found audio crackle/popping; de-click renderer patch and follow-up smoke are captured in `docs/validation/audio-declick-fix-2026-04-22.md`.

8. Physical matrix
- cable pull / reconnect;
- phone sleep / wake;
- detached window;
- default audio device change;
- USB/Wi-Fi long-run pass.

## Later

Only after the `Next` block is complete:

- broader device-aware encoder preferences;
- more advanced audio tuning;
- more nuanced per-profile policy layers;
- additional developer-only and experimental toggles where the product value is proven.

## Safe Areas To Extend

These are acceptable places to keep evolving Mirrly:

- launch path;
- diagnostics;
- fallback behavior;
- video codec option policy;
- audio codec option policy;
- encoder preference logic with fallback;
- transport policy;
- capability-aware guards.

## Unsafe Areas To Avoid For Now

These are intentionally out of scope:

- brand new protocol design;
- from-scratch Android capture server;
- hard fork of all scrcpy internals with no validation path;
- large speculative rewrites driven by ownership alone.

## Working Memory Notes

If context gets lost, resume from these truths:

- Mirrly is building a new engine safely on top of a proven base, not restarting from zero.
- The right current path is safe Mirrly-owned policy around the server/native/transport path.
- Every tuning step must be:
  - observable;
  - reversible;
  - device-validated;
  - product-aligned.
- Default profiles must stay conservative unless live runs prove otherwise.
- Experimental wins are not defaults until confirmed by repeated real-device runs.
