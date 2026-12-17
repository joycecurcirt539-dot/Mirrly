# Vendored Upstream: scrcpy

## Current Pin

- `tag`: `v5.1`
- `commit`: `3d624f8bab1295f3e8afc104296024128f62189a`
- `path`: `_dev/third_party/scrcpy`

## Integration Notes (`v5.1`)

- `scrcpy v5.1` relies on `SDL3 >= 3.2.0` (`mingw-w64-x86_64-sdl3`) instead of `SDL2`.
- `sc_decoder` is now asynchronous and queue-driven (`sc_decoder_init(..., hwdec, copy_opaque, cbs, userdata)`, `sc_decoder_start`, `sc_decoder_stop`, `sc_decoder_join`, `sc_decoder_destroy`).
- `sc_demuxer_init` takes an explicit `bool set_recv_date` flag.
- `sc_frame_sink_ops.open` receives `const struct sc_stream_session *session` and `sc_frame_sink_ops.push` returns `enum sc_sink_result`.

## Upgrade Policy

- Keep vendored source unmodified unless strictly isolated behind `Mirrly.Native`.
- Synchronize `MIRRLY_VENDOR.json`, `bootstrap-runtime-inputs.ps1`, `preflight-release.ps1`, `build-portable-release.ps1`, and CI workflows whenever upgrading `scrcpy`.
