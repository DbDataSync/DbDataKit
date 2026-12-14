# CTRHOST-4: upgrades by image, with a way back (work in progress)

## Built so far

- `HostRelease`: images.json checked against SHA256SUMS beside it; each pulled image checked against the digest the release names.
- `HostUpgrade`: upgrade, rollback, finish; record `<folders>/rollback/rollback.json` (`host-rollback/1`); host folders copied with owner and mode;
  settings file rewritten line by line; `HostLock` (serve holds it; upgrade and rollback need the host service stopped).
- `IStateWayBack`: PostgreSQL copy (state container through psql, external server through Npgsql and an administrator's login), SQL Server
  snapshot (SqlClient and an administrator's login).
- CLI: `dbdatakit upgrade --images`, `upgrade rollback`, `upgrade finish`, `--admin <login>` with the password on standard input; status line.
- install.sh keeps images.json and SHA256SUMS in /opt/dbdatakit/release.

## Not built yet

- tests, docs, formats.json and ui-editors entries, subject file.

## Defaults taken (to become proposals)

- The console asking for a release is not built (needs the host API of CTRHOST-5 and a fetch of the release by version).
- The upgrade and the rollback need the host service stopped.
- Every service is stopped and upgraded together (one state database).
- Volumes are not copied.
- No way back without the host's `state` section: the upgrade refuses.
- An external server needs an administrator's login (`--admin`, password on standard input).
- The way back stays until `upgrade finish` or the next upgrade.
