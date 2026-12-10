# DbDataKit.Testing.State

Every test that keeps a state gets a database of its own from this library. The library makes the database, names it in settings and variables,
gives the test a way to look inside it, and drops it when the test ends. A test names an engine only when the test is about the engine.

## The run's engine

`DBDATAKIT_TEST_STATE_ENGINE` chooses the engine of the whole run: `postgres` (when it is not set), `mssql` or `sqlite`. The same suite runs on
another engine with nothing in the tests changed:

```bash
eval "$(testenv/testenv.sh env dbdatakit)"
dotnet test --project tests/DbDataRunner.Tests                                    # PostgreSQL
DBDATAKIT_TEST_STATE_ENGINE=mssql dotnet test --project tests/DbDataRunner.Tests   # SQL Server
```

`sqlite` runs only the suites of local state, such as the state library's own: the console, the Gateway, the Runner and the Workspace server
refuse a SQLite state, so their suites run on `postgres` or `mssql`.

Where each engine comes from:

- `postgres`: the server `DBDATAKIT_TEST_POSTGRES` names (`testenv/testenv.sh up postgres`).
- `mssql`: the server `DBDATAKIT_TEST_SQLSERVER` names (`testenv/testenv.sh up mssql`).
- `sqlite`: a file, which needs nothing on the machine.
- `postgres16` and `mssql2022`, the previous releases the state layer supports: `DBDATAKIT_TEST_POSTGRES16` and `DBDATAKIT_TEST_SQLSERVER2022`.

When a server is not named, a test that needs it is skipped with a message that says how to start it. The test fails instead when its engine is
required: `DBDATAKIT_TEST_REQUIRE_POSTGRES=true` (or `..._SQLSERVER`, `..._POSTGRES16`, `..._SQLSERVER2022`) requires that engine, and
`DBDATAKIT_TEST_REQUIRE_STATE_ENGINE=true` requires the run's engine. `testenv/testenv.sh env` sets the require variables of the engines it started.

## Choosing an engine in a test

- Most tests: `TestStateDatabase.Create()`, the run's engine.
- A theory about the engines: `[MemberData(nameof(TestEngines.All), MemberType = typeof(TestEngines))]` runs on PostgreSQL, SQL Server and SQLite;
  `TestEngines.Servers` runs on the two servers and `TestEngines.OlderServers` on their previous releases.
- A local, single-process use, or a fast test that needs no server: `TestStateDatabase.Create(TestEngines.Sqlite)`.
- Behaviour a file cannot have (two instances of a group, a second login): `TestStateDatabase.Create(TestEngines.AnyServer)`, the run's engine when
  it is a server and otherwise PostgreSQL (or SQL Server when only it is up).

## What a test database gives

- `Connection`: the connection string a product's settings take. On a server its password is `env:<variable>`, a reference to `PasswordVariable`,
  which is set for the process while the database lives, so a settings file written from it holds no password.
- `Settings`, `Yaml`: the same as `StateSettings` and as the `state:` section of a settings file. On SQLite they name the engine alone, so the product
  opens `state.db` in its own folder.
- `Environment(name)` and `ChildVariables`: the variables a command line or a program started by the test reads (`DBDATAKIT_STATE_ENGINE`,
  `DBDATAKIT_STATE_CONNECTION` and the password).
- `Open(modules)`: the state over the database, for a test that writes it directly.
- `Scalar(sql, parameters)`, `Execute(sql, parameters)`, `Tables(like)` and `OpenConnection()`: to look at or damage what the code under test wrote,
  without naming a provider. Parameters are the properties of an object, used as `@name`.
- `Dispose()`: drops the database and clears the connection pool of that database alone.

```csharp
using var db = TestStateDatabase.Create();
// ... the code under test writes its rows
Assert.Equal(1L, Convert.ToInt64(db.Scalar("SELECT COUNT(*) FROM audit WHERE actor = @actor", new { actor = "ana" })));
```

## A service's folder

`TestFolderStates.For(folder)` is the database of a service's folder, the same one each time it is asked for: a host started on the folder, a host
started on it again and a command run on it reach the same state. On SQLite it is the folder's own `state.db`. `TestFolderStates.ChildVariables(folder)`
gives a program started on the folder its variables. `TestFolderStates.Release(folder)` drops the databases of the folder and of the folders under
it. A folder that existed and has been deleted loses its database within seconds, in a sweep that runs while the suite asks for other folders, so
a suite of hundreds of folders keeps few databases at once. A suite that uses folder states makes the class its assembly fixture, which drops what is left when the run ends:

```csharp
[assembly: AssemblyFixture(typeof(TestFolderStates))]
```

## The engines behind it

Each engine is a class behind `ITestStateEngine`: `PostgresTestEngine`, `MsSqlTestEngine` and `SqliteTestEngine`. It makes, connects to and drops
a database, and says whether it is available here. Another engine is one more class.
