# CLOUDDEV-2: start, stop, status and restart of the development instance

## Built so far

- `scripts/dev-instance.sh start|stop|status [service...]` and `restart <service...>`, with tests (fake servers) in `scripts/tests/test_dev_instance.py`.
- Not yet: the check by hand in this cloud session (four services started, the console lists three, `restart workspace` after a change, `stop`).

## Defaults taken (each becomes a proposed decision when the branch is ready)

- `start` runs `prepare` for the services first, so one command builds what changed and runs it. Example: after a `git pull`, `start` rebuilds the
  Runner and starts it; when nothing changed it prints nothing. A failed prepare starts nothing.
- A running service is left alone by `start`, even when its build is newer; `start` names it and the restart. Example: `prepare runner` while the
  Runner runs, then `start`, prints "runner runs an older build than the one prepared; scripts/dev-instance.sh restart runner serves the new one".
- Whether a service joined is recorded by the script (`.dev/run/<service>.joined`, the checksum of the console's certificate file), not asked of the
  console. Example: `rm -rf .dev/server` then `start` makes a new console, and the three join it again with new tokens.
- Pairing runs the product's own `pair` command, which also restarts an installed service of the same program (systemd unit or Windows service).
  Example: on a developer's machine with the suite installed, `start` would restart the installed `dbdatarunner` service while pairing the dev Runner.
- A start may take 180 s (`DBDATAKIT_DEV_START_SECONDS`); a stop waits 30 s, then kills the process group.
- `status` shows each service's first `listen:` address from its settings file (for the Gateway, its Flight SQL listener).

## Open questions
