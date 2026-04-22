# RFC: Mirrly Engine Migration

## Status

- `Stage`: accepted for implementation
- `Current baseline`: Mirrly portable runtime with vendored `scrcpy` source pinned to `v3.3.3`
- `Primary goal`: replace the external `scrcpy.exe` + fake embedded HWND preview with a Mirrly-owned session engine

## Problem

Mirrly currently owns discovery, pairing, reconnect, settings, and the desktop shell, but it does not own the media/session runtime. The active preview is an external `scrcpy` window positioned over the WinUI surface. This creates:

- unstable z-order and DPI behavior
- focus and keyboard ambiguity
- a split control model between ADB commands and `scrcpy` hotkeys
- public session state that depends on process/window handles instead of product-level session identity

## Decision

We will not rewrite `scrcpy` from scratch.

We will vendor upstream `scrcpy` and gradually internalize the engine behind a Mirrly-owned native ABI:

1. Keep the current WinUI app and ADB/Wi-Fi flows.
2. Keep upstream video/audio/control protocol handling, demux, decode, and server launch logic where it helps.
3. Remove SDL window ownership from the runtime path used by Mirrly.
4. Render inside Mirrly with D3D11 + `SwapChainPanel`.
5. Expose a stable session contract through `Mirrly.Native`.

## Why Pin To `v3.3.3` First

- The shipping Mirrly runtime and settings were already built around `scrcpy 3.3.3`.
- Matching the local behavior first lowers migration risk and debugging noise.
- Upgrading to `3.3.4` is still desirable, but it should be isolated from the architectural rewrite.

## Architecture

### Product Layer

- `DeviceManager`
- `TransportManager`
- `SessionManager`
- `ProfileResolver`
- `DiagnosticsManager`

These types are the public orchestration boundary for the WinUI app.

### Legacy Compatibility Layer

- `ScrcpyWorkspaceService`
- `LegacyScrcpy*` adapters

This layer keeps the app working while new surfaces migrate to Mirrly-owned contracts.

### Native Engine Layer

- `Mirrly.Native`
- vendored upstream `scrcpy` client/server code
- Mirrly adapters for rendering, audio sink, callbacks, and product-level session lifecycle

## Phase Plan

### Phase 0: Foundation

- vendor upstream `scrcpy`
- add feature parity matrix
- create new product-facing managers and session contracts
- add `Mirrly.Native` ABI scaffold

### Phase 1: Headless Engine Integration

- build a `Mirrly.Native` session that launches server, opens sockets, and reuses upstream demux/decode/control logic
- do not create an SDL top-level window
- keep the current external runtime path available behind the legacy adapters

### Phase 2: Embedded Video Surface

- introduce D3D11 rendering to `SwapChainPanel`
- handle resize, DPI, rotation, first-frame, suspend/resume
- expose stats and video events back to C#

### Phase 3: Unified Input And Control

- route back/home/app-switch/text/pointer/scroll through session control APIs
- remove HWND shortcuts
- stop mixing `adb shell input` with session-level device control where session control exists

### Phase 4: Audio

- reuse upstream audio path where practical
- replace SDL audio output with WASAPI
- surface drift/buffer stats to diagnostics

### Phase 5: Config Migration

- keep temporary translation from `scrcpy-settings.ini`
- define a Mirrly product schema that does not mirror CLI flags directly

### Phase 6: Parity And Cleanup

- recording
- clipboard sync
- hidden mode
- crash recovery
- packaging changes
- remove `scrcpy.exe` from the shipped runtime only after parity gates pass

## Non-Goals

- clean-room replacement of the scrcpy protocol
- immediate upgrade to a newer scrcpy baseline during the first migration step
- preserving HWND-based embed behavior as a permanent fallback

## Risks

- upstream internals are not a stable public SDK
- Windows-native rendering and audio paths add cross-language debugging complexity
- hidden assumptions in current profile flags may not map cleanly to product-level settings

## Mitigations

- isolate all upstream-touching code inside `Mirrly.Native` and thin adapters
- pin a specific upstream commit and record it in vendoring metadata
- keep legacy adapters alive until parity is verified
- maintain an explicit regression matrix across Android versions and transport modes
