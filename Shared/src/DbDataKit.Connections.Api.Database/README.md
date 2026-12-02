# DbDataKit.Connections.Api.Database

The database connection API, version 1 (`database/1`): `IDatabaseConnection`, for a database. Rows travel as Apache Arrow record batches in both
directions. The shipped connectors open it for SQL Server, PostgreSQL, MySQL and MariaDB, Oracle, DuckDB, an Arrow Flight SQL server and an ODBC data source
(`DbDataKit.Connectors`).

| Call | What it does |
| --- | --- |
| `QueryAsync(command, batchRows)` | Runs a query. The result's `Schema` is known at once, and `ReadBatchesAsync` streams its rows as record batches of at most `batchRows` rows. |
| `WriteAsync(table, batches)` | Adds the rows of the batches to a table that exists, matching columns by name. Returns the number of rows written. |
| `ExecuteAsync(command)` | Runs a statement that returns no rows, such as an `UPDATE` or a `CREATE TABLE`, and returns the rows it changed, or -1 when the database does not say. |
| `ReadCatalogAsync(request)` | The tables and views of a schema, or one table, with their columns as Arrow fields and their primary key. |

`Engine` names the database (`sqlserver`, `postgres`, `mysql`, `oracle`, `duckdb`, `flightsql`, `odbc`). The SQL is the database's own, and so
is the way a parameter is written in it: `@since` for SQL Server, PostgreSQL and MySQL, `:since` for Oracle, `$since` for DuckDB. A Flight SQL
server and an ODBC driver take positional `?` markers, so on those two the text writes `@since` and the connector sends `?` with the values in
order. The parameter's name is given without its sign.

```csharp
var command = new DatabaseCommand("select id, total from sales.orders where changed > @since",
    new Dictionary<string, object?> { ["since"] = new DateTime(2026, 11, 1) });
await using var result = await erp.QueryAsync(command, batchRows: 10_000);
await foreach (var batch in result.ReadBatchesAsync()) { /* each batch is a RecordBatch with the columns id and total */ }
```

- One result is open at a time on a connection. A second query while one is open fails with `Unsupported` and the code `result-open`. Read the
  result to its end or dispose it first.
- A column's Arrow type follows the type the database reports: whole numbers as `Int8` to `Int64` (unsigned where the database says so),
  `decimal(p,s)` as `Decimal128` up to 38 digits, dates as `Date32`, times as `Time64` in microseconds, timestamps as `Timestamp` in
  microseconds (with the time zone `UTC` when the column has one), binary as `Binary`, and GUIDs and anything else as text.
- A column with no name gets `column1`, `column2` and so on by its position. A repeated name gets `_2`, `_3`.
- A catalog entry's columns carry the database's own type under the field metadata key `dbdatakit.native_type` (`DatabaseApi.NativeTypeKey`),
  for example `nvarchar(40)`.
- A write or a statement on a read-only connection fails with `Permission` before it reaches the database.
