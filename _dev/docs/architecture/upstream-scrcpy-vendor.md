# Vendored Upstream: scrcpy

## Current Pin

- `tag`: `v3.3.3`
- `commit`: `e5e58b1b307d92cbe3432431a9e22cd648f8d4d1`
- `path`: `_dev/third_party/scrcpy`

## Why This Version

Mirrly currently ships binaries and settings based on `scrcpy 3.3.3`, so this pin is the lowest-risk baseline for the migration away from the external executable.

## Upgrade Policy

- Do not update the vendored upstream casually.
- Upgrades must be recorded as a dedicated change with:
  - new tag and commit
  - summary of protocol/runtime changes that affect Mirrly adapters
  - parity checklist rerun

## Local Rules

- Mirrly product code must not reach directly into vendored source from random locations.
- All upstream-touching integration belongs in `Mirrly.Native` or thin adapters directly next to it.
- Any Mirrly-specific notes for vendored source should go in machine-readable metadata or Mirrly-authored docs, not as random edits inside upstream files unless required.
