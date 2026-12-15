# CTRIMAGE-8 (fix): the install legs of the suite dry run give the services a state database

## Built so far

- Windows legs (Scoop, setup single-server): `dist/tests/suite-state.ps1` makes a database per service on the runner's PostgreSQL
  (`.github/actions/windows-postgres`), names it in the machine variables `DBDATAKIT_STATE_<SERVICE>_ENGINE` / `_CONNECTION` with
  `Password=secret:dbdatakit:server:state:host`, and stores the password in each service's store with `secret set` as the administrator.
  A probe on windows-latest showed a machine variable set after boot reaches a service at its next start (LocalSystem and a virtual account).
- Linux leg: a PostgreSQL container on 127.0.0.1:15432, `/etc/<program>/state.env` (root, 0600) with engine, connection and
  `DBDATAKIT_STATE_LOGIN_PASSWORD`, read by each unit through a drop-in; `setup single-server` runs with the console's file sourced.
- Temporary workflow `tmp-install-legs.yml` (runs the legs on run 49500976207's packages); to be removed.

## Not yet

- green legs; the dry run of suite-release.yml on the branch; docs (install.md, dist/README.md, suite-single-server-install.md);
  proposal; ci-lessons entry; release note?

## Choices

- Linux: per-service path kept (session suggested the host install). Why: the leg tests install.sh --system and setup single-server,
  still documented in docs/install.md; the host install from a release is checked by dbdatakit-ci's images job (check-install.sh).
- Linux password in an env file, not the service's store: root's `setup single-server` reads the console's state, and the key ring
  refuses a key file another user owns (KeyPermissionException, also exits 134 unhandled from `setup link` as root).
- Windows: machine variables, not `state init`: state init writes the Gateway's config\server.yaml as the administrator, and git then
  refuses the Gateway's configuration repository (another account owns it).
