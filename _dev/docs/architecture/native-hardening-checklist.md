# Native Hardening Checklist

Status: active hardening pass after the scrcpy-to-Mirrly runtime migration.

This checklist is for long-running/manual scenarios that are hard to fake safely from the desktop app itself. The goal is to keep one repeatable harness and one repeatable set of operator steps.

## Current Baseline

- 2026-04-21: 60-second Wi-Fi native smoke passed on Xiaomi 2107113SG / Android 14.
- Normal stop no longer emits `session-faulted`; the expected shutdown sequence is `control-receiver-stopped`, `video-eos`, `audio-eos`, `server-disconnected`, `engine-stopped`, `session-stopped`.
- Portable Mirrly launched from `_release/Mirrly-Portable/Mirrly.exe`, detected the Wi-Fi device on ADB `5037`, rendered the phone through native surface, and did not start `scrcpy.exe`.
- Pre-hardening audio counters were not release-quality: a 60s Wi-Fi sample reported 175788 dropped audio frames and 560 underruns.
- 2026-04-21 audio wait-before-trim pass: 60s Wi-Fi at 45 ms reported 384 dropped audio frames, 1 underrun, 8 sync corrections, 74 ms average latency, and 81 ms max latency. Run the full 3-5 minute matrix before calling this release-ready.

## Harness

Use the native smoke harness with live samples enabled:

```powershell
& .\_dev\_native\Mirrly.Native\smoke-native-session.ps1 `
  -Flavor ScrcpyEngine `
  -HoldSeconds 180 `
  -StatsIntervalSeconds 5 `
  -AudioOutputBufferMs 45 `
  -ExerciseInput `
  -ScenarioLabel soak
```

The script now prints:

- final session summary
- `native-event:*` lifecycle events
- `native-sample[*]` periodic counters:
  - decoded video frames
  - decoded audio packets
  - rendered audio frames
  - dropped audio frames
  - audio underruns
  - audio sync corrections
- current/average/max audio latency
- control message count

Start normal soak runs with `-AudioOutputBufferMs 45`. Use `20` only for
explicit low-latency comparison runs, and record whether underruns or sync
corrections start growing continuously.

## Scenarios

### Cable Pull

1. Start the harness with `-ScenarioLabel cable-pull`.
2. Let the session stabilize for 20-30 seconds.
3. Physically disconnect the USB cable.
4. Wait for `server-disconnected` / `session-faulted` or reconnect handling.
5. Reconnect the same device.
6. Record whether Mirrly resumes automatically, requires manual relaunch, or leaves stale native state behind.

Watch for:

- stale embedded surface
- black preview after reconnect
- session stuck in running state after transport loss
- duplicated audio device open/close cycles

### Wi-Fi Loss

1. Start a TCP/IP-backed device session with `-ScenarioLabel wifi-loss`.
2. Let the stream stabilize.
3. Disable Wi-Fi on the phone or drop the access point.
4. Wait 30-60 seconds.
5. Restore network connectivity.

Watch for:

- reconnect path recovering without app restart
- surface staying attached after temporary network loss
- audio latency climbing without recovery after network return

### Sleep/Wake

1. Start the harness with `-ScenarioLabel sleep-wake`.
2. Let playback stabilize.
3. Turn the phone display off and back on.
4. Optionally also lock/unlock the Windows host once during the run.

Watch for:

- preview staying black until mouse movement
- renderer losing the first frame after wake
- session surviving display-power toggles without false fault events

### Default Audio Device Change

1. Start the harness with `-ScenarioLabel audio-device-change`.
2. While playback is active, change the default Windows output device.
3. If testing pinned-device behavior, set `audio.output_device` first and confirm Mirrly stays on that endpoint.
4. Change the default device back.

Watch for:

- `audio-renderer-device-fallback`
- unexpected reopen spikes
- latency growth after endpoint changes
- muted audio while session still reports healthy playback

## Exit Criteria

Hardening is considered acceptable when:

- no stale native session survives a transport break
- embedded/detached preview recovers without black-frame limbo
- audio underruns stay bounded during a normal 3-minute soak
- sync corrections stay occasional rather than continuously growing
- pinned `audio.output_device` behaves predictably across default-device changes
