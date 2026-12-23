# ODBCPROXY-4 (work in progress)

Branch `backup/odbcproxy-4`, started from `backup/trust-2` (PR #704, not merged): the pull request into `dev` waits for #704.

## Built so far

- nothing yet (design below)

## Design being built

- The `odbc_proxy` section names `proxy:` (a joined proxy's name, or its instance id) and `source:`. `address`, `group` and `certificate` are
  refused naming the file and the key.
- The console publishes the joined proxies in the signed policy (`proxies`: name, instance, group, Flight address). A Runner resolves the
  name from the policy it holds, so a read works while the console is down. It checks the proxy's certificate names that kind, group and instance.
- The proxy tells the console its Flight listener at its join (`flight_listen` in the join's listeners); the console records the address
  (`flight:` in instances.yaml) with the host it calls the proxy at.
- The 32-bit program joins under `<machine>-x32`, so the two programs of one machine have different names.

## Open questions / significant choices (to become proposals)

- Where a Runner learns the proxy's address: the signed policy (built) vs. a console call per open vs. a file the console writes into each
  Runner group's configuration.
- Names of the two programs of one machine (`winsrv01`, `winsrv01-x32`).
