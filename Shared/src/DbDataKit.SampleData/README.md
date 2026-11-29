# DbDataKit.SampleData

Sample data for the tables of a project: rows that look like the real ones and keep the table's columns, types and key, made the same way for every
kind of project. Build uses it for its sources (`dbdatabuild project sample-data`, `project sample`, `connection sample-data`).

## Sample queries

A project keeps one DuckDB query per table in its `samples/` folder, at `samples/<schema>/<table>.sql`, and the helpers the queries share in
`samples/macros.sql`. A query returns the rows of its table and is deterministic: it reads the variables `seed` and `scale`
(`getvariable('seed')`, `getvariable('scale')`), so the same two numbers give the same rows on every platform. A query may read the tables of other
queries; they run in the order of the table names each query mentions, and a cycle is refused.

```sql
-- samples/macros.sql
SET VARIABLE scale = coalesce(getvariable('scale'), 100);
CREATE OR REPLACE MACRO rnd(i, salt) AS (hash(i, salt, getvariable('seed')) % 1000000) / 1000000.0;
CREATE OR REPLACE MACRO pick(i, salt, n) AS CAST(floor(rnd(i, salt) * n) AS INTEGER);

-- samples/sales/orders.sql
SELECT i AS order_id, 1 + pick(i, 'customer', getvariable('scale')) AS customer_id
FROM range(1, getvariable('scale') * 5 + 1) AS t(i)
```

- `TableQueryLoader.Load(root)` reads the folder into a `TableQuerySet`. The folder is a parameter, so another folder of the same layout reads
  the same way.
- `TableQueryRunner.Load(connection, tables, set, only, seed, scale)` runs the set on an open DuckDB connection. Each table is created from the
  `TableShape` the project declares for it (columns, types, NOT NULL) and filled with the query's rows cast to those types. A query that returns
  another column than its table declares, a query for a table the project does not declare and a query DuckDB refuses each fail with a
  `SampleDataException` that names the file. Two sets loaded one after the other on the same connection see each other's tables, so a sample query
  can read a table filled first.
- `TableQueryRunner.WriteFile(path, ...)` writes the tables to a DuckDB file; `TableQueryData.Run(...)` keeps them in memory and reads them back in
  batches (`Batches`), for loading into another engine. Both run with extension loading and external access off, so a query cannot read a file or
  an address.

## The generator

`SampleGenerator.Rows(shape, count, seed)` fills a table with no query from its columns alone: SQL literals, the same for the same table name,
columns, count and seed. The values are awkward on purpose: NULLs in nullable columns, strings that differ only by case, accent or trailing space,
empty strings and quotes, decimals on rounding boundaries, doubles whose decimal text is not exact, month-end dates. Key columns are unique (a
composite key as a combination, its first columns repeating so joins and GROUP BYs find matches). A type it has no values for throws
`UnsupportedSampleTypeException` with the table, the column and the type, and the caller tells its user how to supply the rows.
