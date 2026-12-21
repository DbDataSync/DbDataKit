# CTRHOST-32 (work in progress)

## Built so far
- Seed disk: head entries version, id, action (install | hold); hold seed; seed script installs/upgrades/holds/restores; `seed_script` generation in vm.json, old VMs refused with how to re-create.
- `dbdatakit seed show|rollback` in the guest; `dbdatakit upgrade --release|rollback` on Windows through the keeper.
- Front certificates file in the host (started).

## Not yet
- Config report `front`, Windows serve sends `front served`, console uses the front's thumbprint for joins.
- Tests, docs, CI (second release, upgrade cycle and pinned join in windows-host-hyperv).

## Choices
- Rollback takes two boots: a hold seed keeps the host's service back, `seed rollback` runs through the channel, the next boot puts the previous program back.
