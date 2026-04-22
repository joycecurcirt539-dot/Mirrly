# Stage 6 - Product Config Migration

Status: complete. Product config is the primary UI/runtime path; legacy translation remains only for backward compatibility.

Stage 6 moves Mirrly away from treating configuration as a direct dictionary of scrcpy CLI flags. The app now has a product-owned settings file, `mirrly-settings.ini`, and keeps `scrcpy-settings.ini` as a legacy compatibility layer.

## Completed

- Added `_support/config/mirrly-settings.ini` as the primary product config.
- Added runtime bootstrap support so fresh portable installs create both:
  - `_support/config/mirrly-settings.ini`
  - `_support/config/scrcpy-settings.ini`
- Added a translator from product keys into the existing legacy settings map.
- Existing profile resolution now merges defaults, legacy settings, and translated Mirrly product settings.
- The Settings page now reads and writes product keys directly in `mirrly-settings.ini`.
- `scrcpy-settings.ini` remains readable/writable only as a compatibility layer for old/manual overrides.

## Product Key Examples

- `preview.detached.stretch` -> `detached_preview_stretch`
- `video.enabled` -> `enable_video`
- `audio.enabled` -> `enable_audio`
- `audio.output_buffer_ms` -> `audio_output_buffer`
- `input.keyboard_mode` -> `keyboard_mode`
- `transport.reconnect_last_device` -> `reconnect_last_device`
- `recording.path` -> `record_path`

## Boundary

The migration is deliberately compatible: Mirrly product config wins when values are present, but old `scrcpy-settings.ini` files still load. This lets us move the product language forward without breaking users who already edited the old file.

## Remaining Follow-up

- Rename the remaining user-facing copy where `scrcpy` still leaks in advanced labels or help text.
- Optionally add a one-shot importer that rewrites old edited legacy values into product keys.

## Verification

- Managed build passed: `dotnet build _dev/_app/Mirrly/Mirrly.csproj -c Debug -p:Platform=x64`.
- Portable release builder included both config files in the embedded runtime and preexpanded release runtime.
