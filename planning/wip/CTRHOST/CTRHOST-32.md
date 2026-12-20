# CTRHOST-32: the Windows service on the keeper's VM (work in progress)

## Built so far

- `platform: vm` in host.yaml on Windows (`C:\ProgramData\DbDataKit\host.yaml`): the machine's settings hold only schema, platform, folders,
  watch_seconds and front; every other setting is the inner host's and is refused naming its line.
- `dbdatakit` on Windows: `service install|uninstall`, `serve` (the Windows service), `check`, `status`; every other command passes through the
  keeper's channel to the host in the VM, secrets prompted on the Windows side with hidden input and piped on standard input.
- The service starts the VM if it is off, reads the front plan from the inner host (`front show`), serves the front at the VM's address, and
  stops the VM (bounded) when it stops.
- `dbdatakit logs <service> [--lines n]` on the Linux host.

## Not built yet

- tests (vm settings, front plan, secret prompts), the windows-2025 CI job, docs, release notes, subject file.

## Choices

- The service runs as LocalSystem (proposal to write: P61).
- `upgrade --images` is refused on Windows; upgrades go through the console or `dbdatakit vm run` (proposal to write: P62).
