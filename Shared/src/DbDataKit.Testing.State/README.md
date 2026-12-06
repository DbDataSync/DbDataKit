# DbDataKit.Testing.State

A state database of its own for each test, on the shared PostgreSQL or SQL Server of the test environment, dropped when the test ends.

- `TestStateDatabase.Create()` makes a new, empty database on PostgreSQL; `Create("mssql")` makes it on SQL Server. The server is the one
  `DBDATAKIT_TEST_POSTGRES` (`DBDATAKIT_TEST_SQLSERVER`) names. Start it with `testenv/testenv.sh up postgres`, then
  `eval "$(testenv/testenv.sh env dbdatakit)"`.
- When the variable is not set, the test is skipped. With `DBDATAKIT_TEST_REQUIRE_POSTGRES=true` (`DBDATAKIT_TEST_REQUIRE_SQLSERVER`), as CI
  sets it, the test fails instead, naming the variable.
- `Connection` is the connection string a product's settings take. Its password is `env:<variable>`, a reference to a variable set for the process
  while the database lives, so a settings file written from it holds no password. `Yaml` is the `state:` section for a settings file, and
  `Settings` is the same as `StateSettings`.
- `Open(modules)` opens the state over the database for a test that writes it directly. `Scalar(sql)` and `Tables(like)` look at it outside
  the state layer.
- `Dispose` drops the database, closing the connections still open to it.

Example: a test starts a service whose state is on PostgreSQL.

```csharp
using var state = TestStateDatabase.Create();
File.WriteAllText(Path.Combine(directory, "server.yaml"), "schemaVersion: 2\n" + state.Yaml);
```
