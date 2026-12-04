# SANDBOX-28: sandboxed tasks on a Runner on Windows over wslc (work in progress)

## Choice of channel

A relay inside the session, over the relay process's standard input and output: the launcher starts each run's container with a small relay
program as its first process (no network: networking `None`), and runs the task as a second process in the same container once the relay listens.
The relay listens on a Unix socket inside the container (`/tmp/dbdatakit-relay/runner.sock`) and carries each connection, framed, over its own
stdin and stdout to the launcher, which connects each one to the Runner's socket in the run's folder (Windows AF_UNIX). The port mapping was not
taken: a port mapping needs the container on a network (bridged), so the container would have an interface and a route to the host's loopback,
where every other local service listens; the relay keeps the container with only its loopback.

## Built so far

- (filled in as commits land)

## Not built yet

- everything

## Open questions and defaults

- (filled in as they come up)
