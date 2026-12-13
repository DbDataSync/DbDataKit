# CTRIMAGE-10 (work in progress)

## Built so far

- `suite-release.yml`: job `images` (dist/images base, four services, runtime, export layer; checks; console health on PostgreSQL; push to GHCR,
  or to a registry on the runner in a dry run; `images.json` by `dist/release_images.py`), job `host` (DbDataHost zip + images.json), runner and
  workspace get `runtime_image`; verify checks the host's zip and images.json. A snapshot dry run builds the images.
- Old Dockerfiles deleted; docs, formats.json, ui-editors, release notes, planning rows updated.

## Left

- the dry run in CI: run 49139681553 on b243fb7ea.

## Open questions and defaults

Written as CTRIMAGE-P57 to P60 in the subject file.
