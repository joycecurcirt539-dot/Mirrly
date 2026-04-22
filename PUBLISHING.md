# Mirrly 2A Publishing Workflow

This output is intended for the public showcase repository only.

## Allowed Public Content

- `README.md`
- `CHANGELOG.md`
- `THIRD_PARTY_NOTICES.md`
- `screenshots/*`

## Allowed Public Release Assets

- `Mirrly-Portable-win-x64.zip`
- optional `SHA256SUMS.txt`

## Do Not Publish

- `_dev/`
- `_release/` as repository content
- source code
- native source
- build scripts
- internal docs
- validation notes
- runtime internals

## Release Flow

1. Refresh the showcase export.
2. Update the public repository with showcase files only.
3. Upload `Mirrly-Portable-win-x64.zip` to GitHub Releases.
4. Optionally upload `SHA256SUMS.txt`.
