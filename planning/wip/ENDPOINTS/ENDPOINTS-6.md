# ENDPOINTS-6: reserve the PostgreSQL wire listener (draft)

## Built

- `GatewayModules.Pgwire` (`pgwire`) and `GatewayModules.Reserved`; `GatewayOptions.Pgwire` (`PgwireListenerOptions`, `pgwire: { listen }` in
  `server.yaml`), empty by default (no fixed port, 5432 included).
- `GatewayConfigValidator.ValidateModules`: `pgwire` in `modules` is an error on `Modules` saying the protocol is not built and the Gateway does not
  start with it (no longer "is not a module of this server"); the fix names `server.yaml` by file name only. `pgwire.listen` joins the port clash check.
- `GatewayListeners.Choose` takes a free port of the block for `pgwire.listen` when the module is listed and has no address (never reached while the
  start refuses the module); `AllConfigured`, `Cli` (port check) and `ServiceCli` read `pgwire.listen` like the others.
- Docs: the `pgwire` row of `docs/serving-layer.md`'s module table, a sentence in `docs/install.md` ("The Gateway's listeners"), an entry in
  `docs/release-notes-pending.md`.
- Tests: `Config/PgwireModuleTests` (3: the refusal, no fixed port, a block value from `Choose`), passing.

## Left

- `scripts/check_default_ports.py` has no `GATEWAY_LISTENERS` row for `pgwire.listen`. Its Flight SQL row's pattern already matches any non-empty
  `List<string> Listen` default in `GatewayOptions.cs`, which covers this listener too. Add a named row if the reviewer wants one per listener.
- The whole Gateway suite was not run; the console's settings screen (`Shared/web/gateway/src/settings.ts`) has no field for `pgwire.listen`. A
  reserved setting probably needs none until the protocol exists.

## Defaults taken

- **The refusal is a configuration error on `modules`, not a start step.** Example: an administrator writes `modules: [flightsql, pgwire]`; the
  Gateway exits with code 2, like any configuration error, and the message reads "`pgwire` (the PostgreSQL wire listener) is in `modules`, and its
  protocol is not built in this version of the Gateway, so the Gateway does not start with it." Option: refuse at the listeners step of the start (the
  startup-failure file) instead. Recommendation: the configuration error, as built: it is found before any port is bound, and `config check` reports it.
- **`pgwire` is not listed among the modules a hint suggests** ("Use flightsql, identity, ..."). Example: a typo `modules: [flighsql]` gets a hint
  without `pgwire`. Recommendation: keep it out until it can run.
- **The scheme of a chosen `pgwire.listen` is `https`**, because `ListenUrl` reads only `http` and `https`. Example: with the protocol built, a first
  start would pin `pgwire: { listen: https://0.0.0.0:7823 }`. The PostgreSQL wire protocol negotiates TLS on a plain TCP port, so the scheme is a
  placeholder; the task that builds the protocol decides how the address is written (a `tcp` scheme in `ListenUrl`, or `https` meaning TLS required).

## Needs from other subjects

- ERRORDETAILS-11: every configuration error of the Gateway starts with the location the binder gives, which is the absolute path of `server.yaml`
  (`error DBP-140 Gateway:Modules (/var/lib/.../config/server.yaml:1:1)`). The new message and fix name no folder, but the prefix does.
  `PgwireModuleTests` checks the message and the fix only.
