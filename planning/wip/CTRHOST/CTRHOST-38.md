# CTRHOST-38 work in progress

## Built so far

- `OperationMessages` (DbDataKit.Operations) and `LocalOperationChannel`/`LocalOperationClient` (DbDataKit.Hosting.Local): operations by name on a
  socket in the service's volume. `SecretOperations` (DbDataKit.Secrets.Cli): secret set/list/delete/check; `SecretNoun` with a channel and `--recovery`.
- The console, the Runner and the Workspace start the channel at the end of the folder step (before the state, so the host's `secret set` of the
  state password reaches a service that waits for it). The console adds `invite create` once its app is built; `user invite` calls it.
- The host: `dbdatakit <service> <words>`, helper-container commands with `--recovery`; check-images.sh runs `runner secret set` through the host.
- Docs: host-service.md "A service's own commands", READMEs, release notes.

## Not built

- Tests of the console, Runner and Workspace suites not yet run; Docker check not yet run.

## Choices (into docs)

- The other secret verbs need `--recovery` (they open the files). Written in host-service.md.
- An invitation made on the command line has no creator (the account is the service's own). Written: audit `invite.create`.
- The Gateway's `secret` keeps opening its files directly: its channel is its management channel, off by default and started after the state.
  Reported, outside the row's three services.
