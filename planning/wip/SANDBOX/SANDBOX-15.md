# SANDBOX-15: Flight SQL and ODBC behind the database connection API

## Built so far

- `ShippedConnectors.Databases` registers `FlightSqlProvider` and `OdbcProvider`; `ShippedConnectors.All` lists `flightsql` and `odbc` as `database/1`.
- ODBC: `@name` markers rewritten to `?` (queries, statements, batch inserts); the catalog read with `OdbcCatalogReader` on a connection of its own.
- Flight SQL: a query hands over the server's Arrow batches (cut to `batchRows`); the catalog read with `FlightSqlMetadataReader`; a statement or a write is refused (`Unsupported`, `engine-read-only`).
- `ReadEndpoint` for the ODBC and Flight SQL composers, so the Runner's outbound check reads their address.

## Not built yet

- Runner runtime test for the outbound checks of the two engines; README updates; subject file.

## Defaults taken

- Flight SQL writes refused (see proposal to write).
