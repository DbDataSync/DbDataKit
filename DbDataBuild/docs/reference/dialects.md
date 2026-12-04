# Dialects

<!-- Generated from Build's catalogs by ReferencePagesTests; change the catalog and run the test with UPDATE_GOLDEN=1. -->

A dialect tells Build what SQL a system takes when Build only reads from it: an ODBC source, a Flight SQL server, or a proxy in front of several systems. The dialect belongs to the system a connection reaches, and the driver or server in front of it does not change it. Build renders nothing for a dialect.

Which dialect a connection has:

- Its `engine` names a dialect keyword (`readonly flightsql postgres`): that dialect.
- An `odbc` or `flightsql` connection names none: `ansi`. `project update` asks a Flight SQL server what it is and commits the answer in `dialects.lock.yml`; a keyword written in `engine` always wins.
- A `sqlserver`, `postgres`, `fabric` or `duckdb` connection: the engine's own.

## Fields

A profile is written under `dialects:` in `dbdatabuild.yml`.

| Field | Choices | Default | What it means | Used by |
| --- | --- | --- | --- | --- |
| `extends` | `ansi`, `duckdb`, `fabric`, `postgres`, `sqlserver`, `another profile of the project` | `ansi` | The dialect this one starts from. Each field a profile does not name is the base's. | every field below. |
| `quote` | `"`, `` ` ``, `[ ]` | `"` | How an identifier is quoted in the SQL the tool writes for this origin (a copy's read). | the read of a copy; a native query is sent as written. |
| `parameters` | `named_at`, `positional`, `numbered` | `positional` | How a parameter is written: `@name`, `?` bound by position, or `$1`. ODBC and Flight SQL always bind by position, so `named_at` is read as `positional` there. | the read of a copy (the watermark) and a native query; the plan records the order the values are bound in. |
| `ping` | `one SELECT` | `SELECT 1` | What `connection inspect` sends to see that the connection answers. | `connection inspect`, and the check before an origin's turn in a refresh. |
| `catalog` | `information_schema`, `odbc`, `none` | `information_schema` | Where the tables, columns and keys are read from. `information_schema`: the standard views. `odbc`: the ODBC driver's own catalog functions (SQLTables, SQLColumns, SQLPrimaryKeys, SQLForeignKeys, SQLStatistics), for a system with no information_schema; an `odbc` connection only. `none`: nothing is read, declare the tables by hand. A Flight SQL server is asked its metadata calls first, then information_schema. | `project import`, the structure check of a copy (DDB-230), `connection inspect`. |
| `identifier_case` | `preserve`, `upper`, `lower` | `preserve` | What a name written without quotes becomes in the system (Oracle: upper, PostgreSQL: lower). | the structure check finds a declared table stored in the other case and says how to spell the declaration; a copy still reads the name as declared, quoted. |
| `limit` | `limit`, `top`, `fetch` | `fetch` | How a bounded read is written: `LIMIT n`, `SELECT TOP n`, `FETCH FIRST n ROWS ONLY`. | the zero-row read that learns the columns of a native query when the driver cannot say them without running it. Nothing else reads an origin with a bound. |
| `types` | `catalog type name: logical type` | `the base's` | The names the catalog uses for types (lower case) and the logical type each is read as: BIGINT, INTEGER, SMALLINT, BOOLEAN, DECIMAL, DOUBLE, FLOAT, DATE, TIMESTAMP, TIME, TIMESTAMP WITH TIME ZONE, UUID, BLOB, VARCHAR. A decimal and a varchar take precision, scale and length from the catalog. | `project import` and the structure check; a copy converts by the declared type and never needs them. |

## Built-in dialects

| Dialect | quote | parameters | catalog | identifier_case | limit | types |
| --- | --- | --- | --- | --- | --- | --- |
| `ansi` | `"` | positional | information_schema | preserve | fetch | 24 |
| `duckdb` | `"` | positional | information_schema | preserve | limit | 29 |
| `fabric` | `[ ]` | named_at | information_schema | preserve | top | 37 |
| `postgres` | `"` | named_at | information_schema | lower | limit | 35 |
| `sqlserver` | `[ ]` | named_at | information_schema | preserve | top | 37 |

The rows of the engines are the SQL Build writes for them. A `postgres` connection is not read through this table. On `odbc` and `flightsql` a dialect is read with positional parameters.

## Adding a dialect

Name a system that has no built-in dialect after the system, with a lower-case name that is not a keyword of `engine`. Write `extends:` with the nearest dialect and change only what differs. A profile that is not valid is reported as DDB-456 when the project loads. A system behind a proxy is described by its own dialect, because the proxy reaches many.

```yaml
dialects:
  clickhouse_sql:                # a backend with no built-in: named after the backend
    extends: ansi
    quote: '`'
    limit: limit
    types: { uint64: BIGINT, string: VARCHAR, datetime64: TIMESTAMP }

connections:                     # one proxy is several connections, each with the dialect of the system behind it
  erp:        { engine: readonly flightsql postgres }
  sales:      { engine: readonly flightsql sqlserver }
  clicks:     { engine: readonly flightsql clickhouse_sql }
  legacy:     { engine: readonly odbc ansi }

# each connection has its own login; the proxy picks the system behind it from a header
#   DBDATAKIT_BUILD_ERP_READ    = grpc+tls://proxy.example.com:7821;token_env=PROXY_TOKEN;header.x-datasource=erp
#   DBDATAKIT_BUILD_SALES_READ  = grpc+tls://proxy.example.com:7821;token_env=PROXY_TOKEN;header.x-datasource=sales
```
