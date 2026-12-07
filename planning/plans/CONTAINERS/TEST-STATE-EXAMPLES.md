# CTRIMAGE-4: how tests choose their state engine, by example

What the changes proposed in [CTRIMAGE-4-REVIEW.md](CTRIMAGE-4-REVIEW.md) would look like to someone writing a test, one use case at a time. The
names are proposals; the shape is what the owner is asked to approve. Today's code on `backup/ctrimage-4` is shown where it differs.

## The rule

- **A test says which engine it needs only when the test is about the engine.** Otherwise it takes the run's engine.
- **The run's engine is one setting**, `DBDATAKIT_TEST_STATE_ENGINE`: `postgres` (the default), `mssql` or `sqlite`.
- **Every way of making, naming, filling and dropping a test database lives in `DbDataKit.Testing.State`,** behind one interface with an
  implementation per engine. Harnesses and product helpers call the library and never name an engine.

## 1. An ordinary test: it does not care

Most tests. The harness takes the run's engine.

```csharp
[Fact]
public async Task Parts_are_set_and_removed_from_the_version_read()
{
    await using var h = new RunnerHarness();          // the run's engine
    h.Install(SamplePackage.Task("ok"));
    await h.StartAsync();
    // ... the test, unchanged
}
```

Today the same test says `new RunnerHarness(StateEngineIds.Postgres)`, and before the branch it said `StateEngineIds.Sqlite`. That one line is what
about 190 tests carry.

## 2. One run on another engine

The same suite, all of it, on SQL Server or on SQLite, with nothing in the tests changed:

```bash
DBDATAKIT_TEST_STATE_ENGINE=mssql dotnet test --project tests/DbDataRunner.Tests
DBDATAKIT_TEST_STATE_ENGINE=sqlite dotnet test --project tests/DbDataRunner.Tests
```

A CI job sets the same variable once:

```yaml
env:
  DBDATAKIT_TEST_STATE_ENGINE: postgres     # testenv starts the engine this names, and the tests require it
```

A test that cannot run on the chosen engine (case 5) still gets the engine it asks for.

## 3. A test that is about the engines: a theory over them

The state library's own tests, the engine conformance tests, and migrations: one run per engine, from one list in the library.

```csharp
[Theory]
[MemberData(nameof(TestEngines.All), MemberType = typeof(TestEngines))]       // postgres, mssql, sqlite
public void A_module_migrates_from_empty(string engine)
{
    using var db = TestStateDatabase.Create(engine);
    using var state = db.Open([new StateModule("runs", Migrations)]);
    Assert.Equal(3, state.Version("runs"));
}

[Theory]
[MemberData(nameof(TestEngines.Servers), MemberType = typeof(TestEngines))]   // postgres, mssql
public async Task Two_instances_share_one_group_state(string engine) { ... }
```

Today five suites keep their own `Engines` list, and some still create databases themselves.

## 4. A test pinned to SQLite because SQLite suits it

For a local, single-process use (Sync's run state, an author's job test through `RunSimulator`, Build's local results), or a fast unit test that
needs no server and is not about one.

```csharp
[Fact]
public void A_replication_resumes_from_its_last_checkpoint()
{
    using var db = TestStateDatabase.Create(TestEngines.Sqlite);   // a temp file, deleted at the end
    var runs = new SyncRunState(db.Open(SyncRunState.Modules));
    // ...
}
```

Today `Create("sqlite")` throws, and SQLite lives only in older helpers.

## 5. A test that needs a server engine

Behaviour that SQLite cannot have: a Gateway group of two instances, row locks between processes, a second login on the same database.

```csharp
[Fact]
public async Task A_second_gateway_joins_the_group_and_serves_its_data_sources()
{
    using var db = TestStateDatabase.Create(TestEngines.AnyServer);   // the run's engine if it is a server, else PostgreSQL
    // ...
}
```

A run with `DBDATAKIT_TEST_STATE_ENGINE=sqlite` then runs this test on PostgreSQL, or skips it when no server is up.

## 6. A test that reaches into the database

To check what was stored, or to damage a row and check the recovery. The test uses the library's connection and plain, portable SQL, never
`NpgsqlConnection` or `SqlConnection`.

```csharp
using var db = TestStateDatabase.Create();
// ... the code under test writes its rows
Assert.Equal(1L, db.Scalar("SELECT COUNT(*) FROM dbdatakit_runner_main_runs.run WHERE status = 'failed'"));
db.Execute("UPDATE dbdatakit_runner_main_runs.run SET lease_until = NULL WHERE id = @id", new { id });
Assert.Equal(12, db.Tables("dbdatakit_runner_main_%"));
```

Where an answer differs by engine on purpose, the test says so in one place:

```csharp
Assert.Equal(db.EngineId switch { "postgres" => "tsvector", "mssql" => "fulltext", _ => "fts5" }, index.Kind);
```

Today four test files open `Npgsql` directly on the state database, one appends `SSL Mode` to its connection string, and others clear every pool
in the process.

## 7. A product host built over a folder

The Gateway, the console and the Workspace each start from a folder. The library gives a folder its database and writes the `state:` section of
the folder's settings file; the product helper only knows its own keys and builder.

```csharp
// in DbDataGateway.Tests/Support/TestGateway.cs: product-specific, small
public static WebApplication Build(string folder, Action<IConfigurationBuilder>? more = null)
{
    var state = TestFolderStates.For(folder);         // the library: makes or reuses the folder's database
    return GatewayHost.Build(folder, config => config.AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Gateway:State:Engine"] = state.Engine,
        ["Gateway:State:Connection"] = state.Connection,
    }));
}

// in a test
var gateway = TestGateway.Build(folder);
```

Today the Gateway's and the console's helpers each carry their own copy of the folder logic, and the two copies already differ.

## 8. A real program started as a child process

The Servers suite starts the real programs. The library gives a child the variables of its folder's database, including the password by
reference, so the child opens the same state the test reads.

```csharp
var runner = RealProcess.Start("dbdatakit-runner", ["server", "run", "--repo", folder],
    TestFolderStates.ChildVariables(folder));
```

## 9. Asserting on the engine

```csharp
Assert.Equal(db.EngineId, settings.Engine);     // not: Assert.Equal("postgres", settings.Engine)
```

## 10. No engine on the machine

- **On a developer's machine with no PostgreSQL up:** a server test skips and says which engine it wanted and how to start it.
- **In CI:** `DBDATAKIT_TEST_REQUIRE_STATE_ENGINE=true` turns that skip into a failure, so a job never passes by skipping.
- **SQLite** needs nothing and never skips.

## The library's seam

```csharp
public interface ITestStateEngine
{
    string Id { get; }                                   // "postgres", "mssql", "sqlite"
    bool IsServer { get; }
    TestStateDatabase Create(string name);               // a new, empty database or file
    void Drop(TestStateDatabase database);               // and clears only that database's pool
    string Connection(TestStateDatabase database);       // with the password as an env: reference
    DbConnection Open(TestStateDatabase database);       // for Scalar, Execute and Tables
    string? Unavailable();                               // null, or why this engine cannot run here
}
```

The three implementations live in the library. Adding an engine is one more class, not eight more branches.
