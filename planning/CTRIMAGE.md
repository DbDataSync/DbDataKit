# CTRIMAGE: one image for the four services

## Goal

The console, the Workspace, the Runner and the Gateway run from one Linux container image, with configuration on a host folder and data on volumes,
state on SQL Server or PostgreSQL, and the old install paths gone. The overall design is the plan [CONTAINERS](plans/CONTAINERS.md) and its
[direction](plans/CONTAINERS/DIRECTION.md).

## What exists today

- Docker Compose quickstart (`dist/compose`) with one image per service for the console and the Gateway; INSTALLER-26 (images for the Runner and the
  Workspace) is queued.
- The sandbox runtime image and wslc support (`DbDataKit.Sandbox.Wslc`), run in CI by `sandbox-wslc.yml`.
- State engines: SQLite, SQL Server and PostgreSQL (`DbDataKit.State*`, about 90 files touch SQLite).
- Installs: MSI (`dist/msi.py`, `dist-msi-ci.yml`), `install.sh`, `install.ps1 -InstallService`, Scoop; Windows and systemd hosting per service.
- The development instance runs the four services as processes (`scripts/dev-instance.sh`), with SQLite state.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CTRIMAGE-1 | Check wslc for production use: a session on `C:\ProgramData\DbDataKit\WslcData` under a service account with Full Control, a volume created at start and its directories put in with the image user's UID and GID through `CopyTo`, a host folder mounted for configuration, and two containers talking over a Unix socket on a shared volume and over container networking. The findings go into the plan's direction file | none | S | a job of `sandbox-wslc.yml` runs the check and passes |
| CTRIMAGE-2 | One image: the four services and every native part they need (DuckDB, the Build library, Bun, Linux ODBC drivers, krb5, libsmbclient), an unprivileged `USER`, the service chosen by the container's configuration. It replaces the per-service images and INSTALLER-26 | CTRIMAGE-1 | M | CI builds the image, and `dist/compose/check.sh` starts four containers from it that join the console |
| CTRIMAGE-3 | Configuration and backups on a host folder, state files, git workspaces, run folders, caches and sockets on volumes; every path comes from configuration so no service code depends on running in a container; the development docs say Windows development runs in WSL with the checkout in the distro's file system | CTRIMAGE-2 | M | the image test starts each service with its host folder and volume; `scripts/dev-instance.sh start` still runs the four services as processes |
| CTRIMAGE-4 | SQLite removed as a state engine: SQL Server and PostgreSQL only; the development instance and the quickstart use a PostgreSQL container; a configuration that names SQLite fails at start, naming the setting | none | M | the State suites pass with the SQLite engine gone, and a test starts a service with `engine: sqlite` and checks the message |
| CTRIMAGE-5 | The old install paths removed: the MSI and its jobs, the per-service installs and the per-service Windows and systemd hosting of the four services, and the Windows CI runs of their suites. The shared service code stays for the host service and the proxy. It lists the tasks and documents it voids (INSTALLER, SANDBOX) and updates them | CTRIMAGE-1, KERBEROS-1 | M | CI passes with those jobs gone, and `scripts/checks.py` passes |
| CTRIMAGE-6 | The programs renamed: the console's `dbdatakit` becomes `dbdatakit-console`, so the host service can take `dbdatakit`; `dbdatagateway`, `dbdatarunner` and `dbdataworkspace` become `dbdatakit-gateway`, `dbdatakit-runner` and `dbdatakit-workspace`. The release notes list the new names | CTRIMAGE-2 | M | the image starts each service under its new name, and `scripts/checks.py` passes with no old program name left in the docs and scripts |

## Open designs

## Needs from other subjects

- CTRHOST-1: the host service starts the image on Linux, so the install tests use it.

## Proposed decisions

## Shared areas touched

- `dist/`, `testenv/`, `scripts/dev-instance.sh`, `DbDataKit.State*`, `DbDataKit.Hosting*`, `.github/workflows/`.
