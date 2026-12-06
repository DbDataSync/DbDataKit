# CTRHOST: the host service

## Goal

One small program, versioned apart from the image, runs outside the containers on Linux and on Windows. It starts, stops and upgrades the service
containers, hands them the master key, writes their lifecycle to the system log and finds every other command through the console. An end user
sees it as DbDataKit: the program is `dbdatakit`, the Windows service and the systemd unit are named DbDataKit, and so is its event-log source. In
the docs and planning it is "the host service". The overall
design is the plan [CONTAINERS](plans/CONTAINERS.md) and its [direction](plans/CONTAINERS/DIRECTION.md).

## What exists today

- The sandbox launcher `dbdatakit-sandbox` already runs as a service, holds the Docker or Podman socket on Linux and the wslc session on Windows,
  starts containers, has its own event-log source and installs with `install.sh` and Scoop. The host service grows from it.
- The console's host is the program `dbdatakit` today; CTRIMAGE-6 renames it `dbdatakit-console` so the host service can take `dbdatakit`.
- The shared service code installs Windows services and systemd units (`ServiceProvisioner`, `DbDataKit.Hosting.Systemd`).
- The secret store wraps its keys with `IKeyProtector`; `DbDataKit.Secrets.Windows` protects them with DPAPI in each service.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CTRHOST-1 | The host service on Linux, as the program `dbdatakit`: it starts the service containers this machine runs (Docker or Podman), checks their health, restarts a container that stops, and can start a PostgreSQL or SQL Server container for state; `install.sh` installs it as one systemd unit | CTRIMAGE-2, CTRIMAGE-6 | M | an install test on Linux installs with `install.sh`, and the four services answer their health checks and join the console |
| CTRHOST-2 | The host service on Windows with wslc: the session on `C:\ProgramData\DbDataKit\WslcData` with Full Control for the service's account only, the antivirus exclusion for its `.vhdx` files where Defender is used, volumes prepared through `CopyTo`; Scoop calls the program's service-install command. A SQL Server or PostgreSQL container in wslc is offered for development and test only | CTRHOST-1, CTRIMAGE-1 | M | a job of `sandbox-wslc.yml` installs with Scoop and the four services answer their health checks |
| CTRHOST-3 | The master key: the host keeps one master key (DPAPI on Windows; a root-only file, or `systemd-creds` with a TPM, on Linux) and hands it to each container at its start; a new `IKeyProtector` in the services asks for it | CTRHOST-1 | M | a test starts a service container that opens its secret store with the handed key, and the key is on no file inside the container |
| CTRHOST-4 | Upgrades by image: the host pulls a new image pinned by digest, backs up the state before its first start, and a rollback restores the backup with the old image | CTRHOST-1 | M | a test upgrades a service to a newer image that migrates its state, then rolls back, and the old image starts on the restored state |
| CTRHOST-5 | The host API versioned: the calls between the host and the image (start, stop, key, logs) are a format in `docs/formats.json`, and an image works with the host's current and previous versions; any other command the host is given is asked of the console, which says what it offers | CTRHOST-3 | M | a test runs the image against the previous host version; a command the host does not know is answered through the console |
| CTRHOST-6 | The event log and the host's commands: the host writes each container's start, stop, crash and image change to its event-log source (the journal on Linux); `config show`, `config backup` and `logs` read a service's host folder and output | CTRHOST-2 | S | tests of each command, and a test that a crashed container's entry is written |
| CTRHOST-7 | The plan's waiting text copied into the protected files (`docs/architecture.md`, `CLAUDE.md`, `planning/ROLES.md`) in one change for the owner's approval, and the plan's direction file reduced to what is still open | every other task of the plan CONTAINERS | S | the owner approves the pull request, and `scripts/checks.py` passes |

## Open designs


## Needs from other subjects

## Proposed decisions

## Shared areas touched

- `DbDataKit.Sandbox*`, `DbDataKit.Hosting*`, `DbDataKit.Secrets*`, `dist/`, `docs/formats.json`, `.github/workflows/sandbox-wslc.yml`.
