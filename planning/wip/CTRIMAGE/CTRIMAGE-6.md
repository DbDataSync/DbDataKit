# CTRIMAGE-6 (extended): release tags, packages and install folders renamed

The owner, 2026-12-07: the release tags, packages and install folders are renamed to `dbdatakit-<service>` too ("Yes, that rename is correct"); a
clean break, no migration code.

## Built so far

- `dist.json` and `dist/suite.json`: each suite service's `product` is its program's name; `dist.py` accepts a hyphenated name and finds the
  service by its release name (`suite_services.by_release`).
- `install.ps1` and the MSI install into `%ProgramFiles%\<product>` (was the display name); `install.sh` already used `/opt/<product>`.
- Release workflows: tags, zips, MSIs, artifacts, images (`ghcr.io/<owner>/dbdatakit-console`, `dbdatakit-gateway`), `dist-republish.yml`,
  `dist-msi-ci.yml` (the transitional mapping to the proxy's releases is gone).
- Code: `SuiteService.ReleaseName`; the Gateway's and the Runner's own upgrade look under it; the console maps a server's product id to it
  (`ConsoleUpgrades.ReleaseName`); the export component's zip and mirror folder; `/opt/<release name>` in units and `setup single-server`.
- `scripts/check_program_names.py` and its tests: old tags, zips, artifacts, images, dist.json products, install folders.
- `scripts/check_compatibility.py`: the renamed products' earlier tags count as their releases (default, below).
- Docs and the release note.

## Not built yet

- the build and test runs; the proposals in the subject file

## Defaults taken

- The product id a server reports and joins with stays (`dbdatagateway`), and so do the data and client folders under `%LOCALAPPDATA%`
  named after it, the workflow file names, the testenv profiles and the compose instance names. Example: `dbdatakit-console instance list`
  still shows `dbdatagateway` beside a Gateway installed from `dbdatakit-gateway-v...zip`.
- The compatibility check reads `dbdatagateway/v...` as an earlier release of `dbdatakit-gateway`. Example: the first release
  `dbdatakit-gateway/v2026.12.10.1200` is checked against `dbdatagateway/v2026.12.1.100`.
- `dist-msi-ci.yml` (run by hand) builds the Gateway's MSI from the newest stable `dbdatakit-gateway/v...` release, and fails naming it until
  the first one exists. Example: started today, the job stops with "has no stable release dbdatakit-gateway/v<version> yet".
