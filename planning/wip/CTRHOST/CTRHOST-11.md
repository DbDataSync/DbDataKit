# CTRHOST-11: the install on Linux (work in progress)

## Built so far

- the Gateway's image listens on 7822 on the container's addresses; the host's fixed variable is removed
- `dbdatakit service unit`, `dbdatakit settings init --images`; install.sh's host block; the self-contained zip
- `DbDataHost/tests/check-install.sh` and its step in the images job; `dist/compose` and its CI steps deleted; docs

## Not built yet

- a CI run of the images job (the install test has run here only with stand-in images, up to the services' start)

## Open questions and defaults

- CTRHOST-P14 to P17 in the subject file
