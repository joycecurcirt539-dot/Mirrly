# Third-Party Source

This directory contains vendored upstream sources that Mirrly depends on for migration work.

Current entries:

- `scrcpy` pinned to `v3.3.3` / `e5e58b1b307d92cbe3432431a9e22cd648f8d4d1`

Rules:

- Keep vendored sources pinned.
- Record upgrades in `_dev/docs/architecture/upstream-scrcpy-vendor.md`.
- Keep Mirrly-specific integration code outside the vendored tree whenever possible.
