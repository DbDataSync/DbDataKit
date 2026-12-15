# DbDataKit.Testing.State

Every test that keeps a state gets a database of its own from this library. The library makes the database, names it in settings and variables,
gives the test a way to look inside it, and drops it when the test ends. A test names an engine only when the test is about the engine.

## The run's engine

`DBDATAKIT_TEST_STATE_ENGINE` chooses the engine of the whole run: `postgres` (when it is not set), `sqlserver` or `sqlite`. The same suite runs on
another engine with nothing in the tests changed:

```bash
eval "$(testenv/testenv.sh env dbdatakit)"
dotnet test --project tests/DbDataRunner.Tests                                    # PostgreSQL
DBDATAKIT_TEST_STATE_ENGINE=sqlserver dotnet test --project tests/DbDataRunner.Tests   # SQL Server
```

`sqlite` runs only the suites of local state, such as the state library's own: the console, the Gateway, the Runner and the Workspace server
refuse a SQLite state, so their suites run on `postgres` or `sqlserver`.

Where each engine comes from:

- `postgres`: the server `DBDATAKIT_TEST_POSTGRES` names (`testenv/testenv.sh up postgres`).
- `sqlserver`: the server `DBDATAKIT_TEST_SQLSERVER` names (`testenv/testenv.sh up mssql`).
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
- A theory whose test writes the engine into a product's settings or passes it to a command (`state move --to-engine`):
  `TestEngines.ServerNames`, the server engines as a settings file names them (`postgres`, `sqlserver`).
- A test that covers every engine that is up, and skips the others itself: `TestEngines.Available(engine)`.
- A test that makes more than one database, or one per theory row: a `TestStateDatabases` field. `Create(engine)` makes a new one, and the
  class's `Dispose` drops them all.

```csharp
public sealed class RunStoreTests : IDisposable
{
    private readonly TestStateDatabases _databases = new();

    public void Dispose() => _databases.Dispose();

    [Theory]
    [MemberData(nameof(TestEngines.Servers), MemberType = typeof(TestEngines))]
    public void A_run_is_read_back(string engine)
    {
        var state = _databases.Create(engine).Open([RunsModule.Module], StateScope.Install, time: new StateTestClock(Start));
        // ...
    }
}
```

`StateTestClock` is a clock the test moves (`Advance`), for code that reads "now" from the state.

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
- `Login`: the server's host and port, the database's name, and the user and password, for a test that writes them into a file of another format
  (a `connection/1` file, a data source of the Gateway) or hands the password to a program. SQLite has no login, so `Login` fails there.
- `ConnectionWith(database, user, password)`: the connection string with another database on the same server, another user or another password,
  such as `env:STATE_TEST_PASSWORD`. Each part not given stays as it is.
- `CreateLogin(password)`: a new login that may connect to the database and holds no rights in it yet. The test grants it what it needs, and
  `OpenConnection(login, password)` connects as it. The login is dropped with the database.
- `OpenConnection(connectionString)`: connects with a connection string the test made from `RealConnection`, such as one that adds PostgreSQL's
  `SSL Mode=Require`, so the test can see whether the server takes it before handing it to the code under test. It fails on SQLite.
- `Dispose()`: drops the database and the logins made on it, and clears the connection pool of that database alone.

```csharp
using var db = TestStateDatabase.Create();
// ... the code under test writes its rows
Assert.Equal(1L, Convert.ToInt64(db.Scalar("SELECT COUNT(*) FROM audit WHERE actor = @actor", new { actor = "ana" })));
```

A test that checks that no secret was written into a product's files reads them back with `TestFiles.EverythingUnder(folder)`: the text of every
file under the folder, gzip files decompressed, leaving out the secret store.

## What a test does not do

A test reaches its database through the library and never through a provider's own types:

- It does not open `NpgsqlConnection` or `SqlConnection` on the database. `Scalar`, `Execute`, `Tables` and `OpenConnection` work on every
  engine.
- It does not parse the connection string with `NpgsqlConnectionStringBuilder` or `SqlConnectionStringBuilder`. `Login` and `ConnectionWith` give
  its parts.
- It does not call `ClearAllPools`. In a suite that runs tests in parallel, that closes every other test's idle connections, and the suite runs
  slower. `Dispose` clears the pool of its own database.

`scripts/check_test_state_access.py` fails on a test file that uses the library and does either. A file that also reaches a database of another
kind (the source or the target of a replication) is listed in `scripts/test_state_access_baseline.txt` with the reason.

## A service's folder

`TestFolderStates.For(folder)` is the database of a service's folder, the same one each time it is asked for: a host started on the folder, a host
started on it again and a command run on it reach the same state. On SQLite it is the folder's own `state.db`. `TestFolderStates.ChildVariables(folder)`
gives a program started on the folder its variables. `TestFolderStates.Release(folder)` drops the databases of the folder and of the folders under
it. A folder that existed and has been deleted loses its database within seconds, in a sweep that runs while the suite asks for other folders, so
a suite of hundreds of folders keeps few databases at once. A suite that uses folder states makes the class its assembly fixture, which drops what is left when the run ends:

```csharp
[assembly: AssemblyFixture(typeof(TestFolderStates))]
```

## A suite on another test framework

The library is two packages. `DbDataKit.Testing.State.Core` has no test framework in it: the engines (`TestStateEngines`), `TestStateDatabase`,
`TestStateDatabases`, `TestFolderStates`, `TestFiles` and `StateTestClock`. `DbDataKit.Testing.State` adds `TestEngines`, the theory data of an
xunit v3 suite, and is what an xunit v3 suite references.

When an engine is not available, `TestStateDatabase.Create` throws `TestStateEngineUnavailableException`. Its message starts with the token by which
xunit v3 reports a skip, so an xunit v3 test is skipped with the reason. When the engine is required, the test fails instead.

xunit v2 cannot skip a test while it runs. A Sync or Build suite, which tests on xunit v2, references the core and does one of these:

- It lists only the engines that are up in its theory: `TestStateEngines.AllIds.Where(TestStateEngines.Available)`. Sync's `RunnerRig` does this.
- It calls `TestStateDatabase.TryCreate(engine)`, which returns null when the engine is not up and not required, and returns from the test.

## The engines behind it

Each engine is a class behind `ITestStateEngine`: `PostgresTestEngine`, `MsSqlTestEngine` and `SqliteTestEngine`. It makes, connects to and drops
a database, and says whether it is available here. Another engine is one more class.
