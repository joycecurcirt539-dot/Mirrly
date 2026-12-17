# Third-Party Source

This directory contains vendored upstream sources that Mirrly depends on for migration work.

Current entries:

- `scrcpy` pinned to `v5.1` / `3d624f8bab1295f3e8afc104296024128f62189a`

Rules:

- Keep vendored sources pinned.
- Record upgrades in `_dev/docs/architecture/upstream-scrcpy-vendor.md`.
- Keep Mirrly-specific integration code outside the vendored tree whenever possible.
