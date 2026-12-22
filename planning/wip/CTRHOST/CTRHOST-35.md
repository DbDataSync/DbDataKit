# CTRHOST-35: the host as a container, the switch-over (work in progress)

## Built so far

- nothing yet; started from origin/dev at 10f9a214d

## Plan

1. images.json names `host` in every release; the rollback record keeps the host image before and after.
2. Upgrade, rollback and finish run in the host's container through its control socket, with a handover to the release's host image.
3. The unit, `service unit`, the journalctl reader and the join's systemctl restart go.
4. install.sh --system installs from the host image; the wrapper is the machine's command.
5. The keeper's VM: no dbdatakit.service, no dbdatakit-channel.service, the seed carries images and settings, the host applies a newer seed by a handover.
6. Docs and CI.

## Choices (each written into the product doc before the branch is ready)

## Open questions
