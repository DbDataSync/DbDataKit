# RELEASES-5: work in progress

## Plan

1. Sync's built-in drivers create their connections with the shared providers (`IDbProvider.Create`), from a shared `ConnectionDefinition`.
2. In a Runner task, a Sync connection is the bound connection's shared definition (from the grant's `Definition`): its engine, address,
   TLS, timeouts and properties; Sync's file adds only Sync's own settings. `ChannelBoundConnection` is deleted.
3. A slot bound to an `odbc` connection with an `odbc_proxy` section opens as a hosted connection (the Runner routes it through the proxy);
   Sync reads it with a source-only `Odbc` driver over an ADO.NET adapter of the database connection API.
4. Build's openers (DuckDB, ODBC, Flight SQL) go through the shared providers; Flight SQL's `token_command` and `token_env` become a proposal.
5. A repository check refuses a Build or Sync source file that makes a database connection itself.

## Built so far

Nothing yet.

## Open questions

None yet.

## Choices made

None yet.
