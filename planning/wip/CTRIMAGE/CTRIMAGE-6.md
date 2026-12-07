# CTRIMAGE-6 (extended): release tags, packages and install folders renamed

The owner, 2026-12-07: the release tags, packages and install folders are renamed to `dbdatakit-<service>` too ("Yes, that rename is correct"); a
clean break, no migration code.

## Built so far

- nothing yet

## Plan

- `dist/suite.json` and the four `dist.json`: `product` becomes the program's name (`dbdatakit-console`, `dbdatakit-gateway`, `dbdatakit-runner`,
  `dbdatakit-workspace`). It is the tag prefix, the zip and MSI prefix, the install folder and the Scoop manifest's file name; the product id a server
  reports (`/version`, joins, `ServerProducts`) is not it and stays.
- Windows: `install.ps1` and the MSI install into `%ProgramFiles%\dbdatakit-gateway` (the release name, not the display name).
- The upgrade feed reads `dbdatakit-gateway/v...`: the servers pass their program name as the release name; the console maps a server's product to
  its release name through `SuiteServices`.
- Images: `ghcr.io/<owner>/dbdatakit-console` and `dbdatakit-gateway`.
- `scripts/check_program_names.py` widened to the old tag, zip, folder and image forms.

## Defaults taken

- (none yet)

## Open questions

- (none yet)
