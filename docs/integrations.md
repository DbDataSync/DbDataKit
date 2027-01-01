# Integrations (DbDataIntegration)

An **integration** is ordinary code that moves data between the suite and a system that is not one of its databases (a web API, a file share, object storage), published to the Runner as a package and run by it on a schedule, by a trigger, or by hand. This page is the one place that says what an integration is, how one is written, built, tested and published, and **which parts exist today and which do not**. Each part is marked **built** or **not built**; the unbuilt parts name the task of [planning/KNOWLEDGE.md](../planning/KNOWLEDGE.md) that owns them; the run-time side is documented in [`DbDataRunner/README.md`](../DbDataRunner/README.md) and [`Shared/src/DbDataKit.Jobs/README.md`](../Shared/src/DbDataKit.Jobs/README.md).

**The name.** DbDataIntegration is not a service or a program of its own. It is the *product shape*: authoring in the Workspace server (the `integration` project kind), running on the Runner, with the console as the place people sign in and see runs. The words that are fixed: **connection**, **integration** (a package), **task**, **action**, **script**. Notebooks (a .NET notebook run headless) stay **parked** (plan 28 open question 1): nothing here builds them.

## What is built and what is not

| Part | State |
| --- | --- |
| Run-time: the Runner, its task host, schedules, triggers (schedule, after another run, webhook into the inbox, local-folder file arrival, by hand), limits, retries, progress store, run history, lineage of packages and runs | **built** (plan 28a R01 to R20; [`DbDataRunner/README.md`](../DbDataRunner/README.md)) |
| `DbDataKit.Jobs`, the library a .NET job writes against (typed progress, steps and units, connection slots, logs with secrets redacted) and `RunSimulator` to test it | **built** (`DbDataKit.Jobs`, `DbDataKit.Jobs.Testing`) |
| The package manifest `package/1` and publishing it to a Runner (the Workspace's publish with a Runner target, or "Publish a package from files" on the Runner's Packages screen) | **built** (`DbDataKit.Runner.Abstractions`, `DbDataKit.Runner.Client`) |
| Outside systems as connections: kinds `http` and `model-provider` in `connection/2`, sign-in by API key, basic, OAuth 2 client credentials and client certificate, failure classification | **built** (IX01, IX02; `DbDataKit.Connections.Http`) |
| **csx integrations built with no .NET SDK**: `package build` and `package test` (this page, section 6) | **built** (IX20, `DbDataKit.Runner.Packaging`) |
| The `integration` project kind in the Workspace server: template, check and build in the server's process (csx and compiled projects, no .NET SDK, no child program), NuGet restores through the server's outbound gate, publish to a Runner | **built** (`IntegrationProjectKind`, `WorkspaceIntegrationKindTests`) |
| Native libraries of NuGet packages for one platform, stored once by hash; downloaded dependencies (`downloaded-dependencies.yaml`: natives, system libraries a Runner lacks, folders a library expects), downloaded through the outbound gate, checked against their SHA-256, unpacked and copied into the package | **built** ([Native libraries](#native-libraries), [Downloaded dependencies](#downloaded-dependencies)) |
| Running an integration's tests from the Workspace, in its sandbox, with connection fakes | **built** (`test run`; this page, [Running the tests in the sandbox](#running-the-tests-in-the-sandbox)) |
| The integration editor in the Workspace's web screens (manifest as form and text, code files, build, publish) | **built, minimal** (IX24, `IntegrationPanel.tsx`: manifest as form and YAML, tasks, code and tests listed with their errors, new task, build the package, publish on the Builds tab; vitest 12 tests; the Playwright story `integration-editor.spec.ts` is written and not run) |
| Project templates "pull pages from a REST API into a staging table" and "pick up CSV files from a share" | **built** (IX21; the Workspace's New project offers them; section 9) |
| `DbDataKit.Jobs` services for outside systems: file formats (CSV, TSV, JSON, JSON Lines, XML, fixed width, Excel, Parquet, gzip, zip, OpenPGP) and the HTTP client with paging, rate limits and retries | **built** (IX08 to IX10; `DbDataKit.Jobs.Formats`, `DbDataKit.Jobs.Http`) |
| SFTP, SCP and FTPS as connections (`DbDataKit.Connections.Files`: list, read, write without a partial file, host-key and certificate pinning) | **built** (IX04) |
| SMB with Windows sign-in (Kerberos), `smb` connections: the interface and a Windows-only implementation | **built, proven on Linux for everything but the share itself** (IX05) |
| Object storage: `s3` (Amazon and S3-compatible servers) and `azure-blob`, signed without an SDK | **built** (IX06) |
| The file connections feed the file trigger (`DbDataKit.Runner.FileConnections`: the source follows the connection the slot is bound to in the channel) | **built as a library, not wired into a runner host** (IX07: the host passes the delegate that answers the binding) |
| Landing helpers: rows into a staging table through `DbDataKit.Transfer` and into DbDataStore's tables through the Store's write path, idempotent | **built** (IX11; `DbDataKit.Jobs.Landing`; the Store route is in process, not through the Store's HTTP API; files into DbDataStore documents wait for plan 15's documents) |
| Change detection with no change feed (a row-hash snapshot kept as a checkpoint, compared with the next run) | **built** (IX13; `DbDataKit.Jobs.Changes`) |
| Refused-record listing and replay (the `DbDataKit.Jobs` library's surface over the dead letters; the runner's API and screens are plan 28a R25) | **built** in `DbDataKit.Jobs` (IX14; `RefusedRecords`) |
| Outbound patterns: a table, view, query or DbDataStore entity sent to an API or a file, resumable, nothing sent when nothing changed, with idempotency keys | **built** (IX22; `DbDataKit.Jobs.Outbound`; no semantic-query source yet) |
| Hosted connections: a slot typed as a connection API (`IFilesConnection`, `IDatabaseConnection`, `IHttpConnection`) opens as a handle the Runner serves, so the task never holds the login; every call is checked against the binding and the outbound list, traced and audited (section 5) | **built** (`DbDataKit.Runner.Connectors`) |
| A task written for hosted connections runs in the sandbox launcher's container on the Runner, with no network, no login and only its own folders; any other version of author code runs only when an administrator allows it, labelled Unsandboxed (allowed) and audited ("How a package runs") | **built** on Linux, and on Windows in the VM keeper's VM |
| Lineage nodes for outside systems | **not built** (IX12) |
| Recorded HTTP responses and a fake file share for tests | **built** (IX15; `RecordedHttp` and `FakeFileShare` in `DbDataKit.Jobs.Testing`; the recording format `http-recording/1` is in `docs/formats.json`) |
| Recordings made by a run on a Runner and added to a draft's tests | **built** ([Recordings of a run](#recordings-of-a-run)) |
| Dry run (`--dry-run`, `DbDataKit.Jobs` refuses writes) and the trial run before promotion | **built** (IX16; section 8) |
| Outbound steps in a non-production channel use the channel's connection or are refused | **built** for the runner (IX17; section 8) and for the console's delivery channels, also when `bindings.yml` is edited by hand (section 5) |
| OAuth 2 authorization code (consent once on the console, the refresh token a secret, refresh, revoke, an unhealthy connection when the provider revoked the grant) | **built** (IX03; `OAuthAuthorizationCode`, the Authorize and Disconnect buttons of the Connections screen) |
| The serving layer's end of webhooks (IX18: the runner's end refuses replays, built; the Gateway's public endpoint is not), the DbDataStore change trigger (IX19: the engine's half is built, a Store feed client is not) | **partly built** |
| Notebooks | **parked**; no row is built |
| Agents in integrations and agents that write them | **not built** (AG27; plan 27 section 4.9) |
| Approval of a trusted integration version by an administrator before it serves | **not built** (plan 27 section 4.7; the Runner stages a version and an administrator activates it, which is the approval point today) |

## 1. What an integration is

A package of the kind `integration` (every package the Runner takes is published as that kind): a **manifest** (`package.yaml`, format `package/1`) listing **tasks**, each with its schedule, triggers, inputs, connection slots, progress declaration and limits, and the **code** the tasks run. The Runner runs each task in a process of its own, with the limits the manifest sets, under the service account of the identity home. Nothing in it is a generic engine: Sync replicates database to database and Build models inside a database; an integration covers what is outside them (plan 27 section 4.8).

Directions it covers: **inbound pull** (read an API or share on a schedule, incrementally), **inbound push** (a webhook calls in), **outbound push** and **outbound file** (send suite data out), **requested** (an action enqueues a task), **chained** (a task starts when another run ends).

## 2. Package kinds and languages

The Runner starts two things (`Shared/src/DbDataKit.Runner/README.md`): a .NET **assembly** through the task host, or an **executable** that speaks the runner protocol. What an author writes maps onto them:

| Kind | What the author writes | What is published | Needs to build | State |
| --- | --- | --- | --- | --- |
| **csx** | C# files in `src/*.csx` with `#r "nuget: Id, 1.2.3"` lines: the job classes | one assembly in `bin/`, the packages' run-time assemblies beside it, `package.yaml` | the .NET **runtime** only (Roslyn and the NuGet client run inside `dbdatakit-runner`) | **built** (IX20) |
| **Compiled .NET project** | a `.csproj` (root or `src/`) of job classes, NuGet dependencies by the usual means | the output of `dotnet publish`, `package.yaml` | the **.NET SDK** | **built** for the build and publish route; the Workspace says so when the SDK is missing |
| **Any executable** | a program in any language that speaks the runner protocol (`DbDataKit.Runner.Protocol`, gRPC over the runner's socket) with a hand-written manifest; `launch: { kind: executable, command: ..., args: [...] }` | the files as they are | whatever the author's toolchain needs | **built** at the Runner (it starts executables); **no** Workspace build step: it is published as files, not authored here |
| **Notebook** | a .NET notebook over a project's APIs, run headless | | | **parked** |

The csx and the compiled kind end the same way: the Runner never compiles (plan 28 section 4), it receives built assemblies. A `.csx` file here is **ordinary C# source** (types, namespaces, `using`s; no top-level statements) with NuGet directives at the top; all files of `src/` compile together into one library. It is not Roslyn's interactive "script" with `Submission#0` types: a job class is a normal public class the task host finds by `[RunnerTask("name")]`, and a test can name it.

**Numbers and dates in a .NET job.** The task host runs a job with the culture of the Runner's machine, as any .NET program there does. It keeps .NET's
culture data on (it does not run in invariant globalization mode), because the SQL Server client, Microsoft.Data.SqlClient, refuses to open a connection
without it. Where the culture comes from:

- Windows: the regional settings of the account the Runner's service runs under.
- Linux: the `LANG` or `LC_ALL` variable the service starts with. The task host needs ICU (`libicu`), which the Runner's server needs too.

A job that formats or parses a number or a date without naming a culture follows those settings. The same line of code writes different text on two
Runners:

- The service account has the culture `de-DE`: `1234.5.ToString()` gives `1234,5`, and `new DateTime(2026, 3, 17).ToString("d")` gives `17.03.2026`.
- The service account has the culture `en-US`: the same calls give `1234.5` and `3/17/2026`.

When a program reads what the job writes (a CSV file, a JSON body, a file name, a query's text), name the culture in each call, so every Runner writes
the same text: `1234.5.ToString(CultureInfo.InvariantCulture)`, `date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)`, and
`decimal.Parse(text, CultureInfo.InvariantCulture)` to read it back. On a `de-DE` Runner, `decimal.Parse("1234.5")` without the culture reads `12345`.

## 3. The manifest

`package.yaml` is the `package/1` manifest and is hand-written; for a .NET job the C# types (the input record, the `Progress` and `Slots` classes, the steps, units and counters) are the source of truth and the Runner's staging check compares them with the manifest. The format and every key are in [`DbDataKit.Runner.Abstractions`'s README](../Shared/src/DbDataKit.Runner.Abstractions/README.md); the shape of one:

```yaml
schema: package/1
name: orders-pull
launch: { kind: assembly, assembly: bin/orders-pull.dll }     # a csx project: bin/<name>.dll, the file the build writes
built_against: { dotnet: "10.0", jobs: "1", protocol: dbdatakit.runner.v1 }
tasks:
  - name: pull
    entry: { type: Orders.Pull }
    schedule: { cron: "0 2 * * *", time_zone: Europe/Berlin }
    triggers: [ { webhook: { source: shop } }, { manual: true } ]    # also: after another task, file arrival, store change (not built)
    inputs:      [ { name: since, type: date, default: "2024-01-01" } ]
    connections: [ { name: shop_api, kind: http }, { name: staging, kind: database } ]   # the slots; bound per channel on the Runner
    limits: { timeout: 30m, memory_mb: 512, concurrency: 1, attempts: 3, backoff: 30s }
```

**Slots** are the connections a task names. The code asks `Slots.ShopApi.OpenAsync()`; the Runner binds the slot to a connection of the channel the version runs in, so the job never holds a secret and a preview never reaches production by accident. A secret is always a reference named `dbdatakit:<service>:<kind>:<name>[:<part>]`, never a value in a file.

## 4. `DbDataKit.Jobs`

What the job writes against is `DbDataKit.Jobs` (**built**): one base class `RunnerJob<TInput, TProgress, TSlots>`, steps that the Runner remembers across retries (with a stated recovery), units for fan-out, typed checkpoints saved with the run's outcome, counters, the file ledger and inbox, dead letters, logs with secrets redacted. Test it with `RunSimulator<TJob>` (**built**), which runs a job over the real stores on SQLite and injects crashes, cancellations and failed units.

A job uses two namespaces:

- `DbDataKit.Jobs` holds what a job is written with: `RunnerJob`, the `Progress` and `Slots` classes, `Step.Value`, `Step.Stream` and `Unit.Of`, and the attributes such as `[RunnerTask]`.
- `DbDataKit.Jobs.Api` holds the services the job calls on the Runner, as interfaces (`IRun`, the step calls, the file ledger, the inbox, the work queue, the tracking copy and the quality results), the records they pass (`ValueStep`, `StreamStep`, `Unit<T>`, `Counter`) and the exceptions a job sees (`TaskFailureException`). It is a package of its own, `DbDataKit.Jobs.Api`, that references only the .NET framework, the logging abstractions and the connection APIs, so a library a job calls can take its interfaces without referencing `DbDataKit.Jobs` ([its README](../Shared/src/DbDataKit.Jobs.Api/README.md)).

A compiled job writes `using DbDataKit.Jobs;` and `using DbDataKit.Jobs.Api;`. A csx file and a test script have both namespaces without a `using`.

What plan 27 section 4.3 adds for outside systems (clients and formats, landing, change detection, lineage, dry runs) is **not built** and is the work of IX08 to IX16. Until then an integration brings its own packages for HTTP and file formats through `#r "nuget:"` (any package the allow-list and the lock file admit).

## 5. Connections to outside systems and channel bindings

An outside system is a **connection** like a database (plan 27 section 4.6): `connection/2` with `kind: http` (endpoint, `sign_in` with secret *references*, TLS options) or `model-provider`. **Built** (IX01, IX02): the format and its refusals, the HTTP client that signs requests in (API key, basic, OAuth 2 client credentials with a cached and once-refreshed token, client certificate) and the shared failure classification (`ConnectionFailure`: temporary or permanent, so retries know the difference). The OAuth 2 authorization code sign-in (IX03), the file servers and object stores (IX04 to IX06), the mail server and the report servers are kinds of the same format (the table at the top of this page). Bindings, and the Bindings page that sets them per release channel, are described in [`docs/channel-bindings.md`](channel-bindings.md); the console's form per kind is described below, in "The form of a connection".

A task's slot is bound **per channel**; the sandbox rule is: an outbound step in a non-production channel uses the connection bound for that channel (a sandbox endpoint) or is refused when there is none, and an administrator may bind a production endpoint to a non-production channel as an explicit, recorded, confirmed choice. The Runner checks it when a run starts (section 8), and the console checks it for its delivery channels (a webhook, an email) each time it takes or tries a message, so a `bindings.yml` edited by hand is held to it too ([`docs/channel-bindings.md`](channel-bindings.md), "Production's connection in a non-production release channel").

### The form of a connection

The console's Connections page shows a form for the kinds `sftp`, `scp`, `ftps`, `smb`, `s3`, `azure-blob` and `smtp`, and for a database
connection by its engine, above the text of the connection's file. A field writes its key into that text, and a change made in the text shows in the fields, so the file stays the one thing
saved and the loader's diagnostics stay the one check. A connection of the kinds `http`, `model-provider` and `report-catalog` is edited as text.

The sign-in method decides which secrets the file names. Choosing `basic` for an SFTP server writes `sign_in.password_secret` and takes
`private_key_secret` out; choosing `ssh_key` again does the reverse. The reference the form writes is the one the console keeps the typed value
under (`secret:dbdatakit:server:connection:<name>:<field>`). The console sends these references with the template and with each saved
connection (`secretReferences`), so the screen never makes one itself. A reference written by hand to another store, such as `env:SFTP_KEY`, is
kept as it is. A private key is pasted whole into a text area under the form once the file is saved, and the console keeps it in its secret store.

Example: an administrator makes the connection `drop` to a partner's SFTP server.

1. On the Connections page, they type `drop`, choose SFTP and press **Start from a template**.
2. In the form they fill Host `sftp.partner.example`, Port `22`, Folder `/outgoing` and User `acme`, and leave "Check the server against the
   pins" off, then press **Save**.
3. They paste the private key into "SSH private key" and press **Keep it**.
4. **Test** answers "Signed in to sftp.partner.example:22 and listed the folder /outgoing: 3 entries. The server shows SHA256:...: confirm it
   with its administrator, pin it (host_keys) and remove `tls.verify: false`."
5. They confirm the fingerprint with the partner, paste it into "Pinned host keys", turn "Check the server against the pins" on, which removes
   the `tls` section, and save. Test now checks the server against the pin.

A key the server does not know makes Test answer that the server did not accept the sign-in, with the sign-in marked rejected.

#### A database connection

The console keeps database connections on the same page, one file each, with a form per engine: SQL Server, PostgreSQL, MySQL, MariaDB, Oracle,
and an ODBC source read through an ODBC proxy. A project names a slot of the engine it needs; a Runner's channel binding fills the slot with one of
these connections. The database is part of the connection, so two databases on one server are two connections.

The form writes these keys:

- The server, its port and its database (`address`), and the access (`readonly` refuses every write login).
- The login (`auth`): with `sql`, a user and the password as a secret reference, such as `vault:corp/db/sales#password`. The Runner or Gateway that
  uses the connection reads the password, so the console never reads it and the editor lists no secret to type for a database.
- With `integrated`, the Kerberos account the service signs in as (`auth.kerberos_account`, [kerberos.md](kerberos.md#connections-that-sign-in-with-an-account)).
  The form offers the accounts the joined Runners and Gateways hold; a Runner or Gateway that does not answer is left out of the list.
- For an ODBC source, the joined proxy and its source (`odbc_proxy`, [odbc-proxy.md](odbc-proxy.md#reading-through-the-proxy)). The form offers the
  proxies the console lists on its Servers page and the sources the picked proxy publishes. Picking a proxy takes the connection's own address,
  connection string and login out of the file and writes `access: readonly`, because the loader refuses them beside a proxy.

The console does not open a database connection itself. **Test** runs on a Runner picked beside the button: the console puts the connection on that
Runner, as it does when a slot is bound to it, and runs the Runner's operation `connection test` as the person. The Runner reads the login in its own
store, as a run would, and says how far it got:

- `connection`: the Runner has the connection and its file reads. A connection read through a proxy stops here, once the proxy is found among the
  joined proxies; its source is tested on the proxy's page.
- `login`: every secret the login names resolves on the Runner. A reference that does not resolve is named, never its value.
- `connect`: the connection opened. A failure is told in the words of its class and the engine's code.

For SQL Server the answer also lists the databases the login can open (online, and the login may enter them), and the form's Database field offers
them.

Example: an administrator makes the connection `budget`, for the database `Budget` on the server `sql01`, where the login `reader` reads two databases.

1. They type `budget`, choose "database: SQL Server" and press **Start from a template**.
2. They fill Server `sql01.example.com`, User `reader` and Password `vault:corp/db/reader#password`, and press **Save**.
3. They pick the Runner `plant` beside **Test** and press it. Test answers "The connection 'budget' opened; its login can open 2 databases." and lists
   `Budget, Sales`.
4. They pick `Budget` under Database and save. A second connection, `sales`, made the same way, names `Sales`.

## 6. Authoring, build, test and publish

### The project

An `integration` project in the Workspace server is a git repository of this layout (the same for the command line):

```
package.yaml        the package/1 manifest (hand-written)
src/*.csx           the C# files of the job classes (csx kind); or src/<name>.csproj (compiled kind)
tests/*.csx         test scripts: each passes when it finishes and fails when it throws
files/              anything else the package carries (copied as it is into the package's files)
package.lock        the pins of the NuGet packages (scripting-lock/1; written by the first build, commit it)
README.md
```

No new file format is introduced: the manifest is `package/1` (registered, frozen), the lock is `scripting-lock/1` (`DbDataKit.Scripting`), the tests are scripts.

### Commands (built)

`dbdatakit-runner package build <project> --out <folder> [--source <feed>]... [--cache <dir>] [--offline] [--locked] [--no-lock-write]` reads the manifest with the Runner's own strict reader, restores the packages, compiles, checks that the manifest's tasks and the `[RunnerTask]` job classes are the same set, and writes `<folder>/package.yaml` and `<folder>/files/` (`bin/<name>.dll`, the packages' assemblies beside it, the project's `files/`), which is the folder "Publish a package from files" on the Runner's Packages screen takes. `dbdatakit-runner package test <project>` builds into a scratch folder and runs each script of `tests/` against the built assembly, `DbDataKit.Jobs` and `RunSimulator`, in a load context of its own; `True`, `Equal`, `Fail` and `Project` (the project's folder, for fixtures) are in scope. Both print findings with file and line (`--format json` for the Workspace); both answer a compiled project by saying the Workspace builds it.

```csharp
// tests/pull.csx
var sim = new RunSimulator<Orders.Pull>(input: new PullInput(new DateOnly(2026, 1, 1)));
await sim.RunAsync();
True(sim.Outcome == DbDataKit.Monitoring.RunOutcome.Succeeded, "the run did not succeed");
Equal(120L, sim.Counted(Orders.PullCounters.Rows));
sim.Dispose();
```

A test script is a *script* (so `using var` at top level is not allowed: dispose by hand) and has 60 seconds. `package test` runs it in the tool's process, which is not a sandbox; the Workspace runs it in its sandbox ([Running the tests in the sandbox](#running-the-tests-in-the-sandbox)).

### Through the Workspace (built, IX20)

The `integration` kind of the Workspace server (`IProjectKind`; `DbDataKit.Authoring.Server`) checks and builds a draft in the server's own process with the same build code as `dbdatakit-runner package build` (`DbDataKit.Runner.Packaging`). The server starts no program for it, needs no .NET SDK, and runs none of the integration's code: the compile reads the job classes and their `[RunnerTask]` names from the compiled symbols, and nothing that was built is loaded.

| Step | What happens |
| --- | --- |
| New project | The template writes a manifest, one job class and one test. |
| Check | The draft is built into a scratch folder and nothing is kept. The compile's errors and the manifest's problems are the check's findings, each with its file and line. |
| Build | The draft is built into `builds/<project>/<id>/artifact/` (`package.yaml` and `files/`), and `package.lock` is written into the draft. The build's result names the package, its tasks and its language (`csx` or `compiled`). |
| Test | **Run tests** runs the draft's tests in the Workspace's sandbox ([Running the tests in the sandbox](#running-the-tests-in-the-sandbox)). A check and a build run none of them; the build still checks the manifest's tasks against the job classes. |
| Version | A commit in the project's git workspace is the version; the Runner numbers what it receives. |
| Publish | `POST .../builds/{build}/publish` with a Runner target and channel stages the package on the channel; files the Runner has are not sent, and `bind` fills the channel's slots. |

### Testing with connection fakes

A test binds the job's slots to connection fakes with `TestConnections` (`DbDataKit.Connectors.Hosted`). The job's code is the one the Runner runs:
each slot opens through the same connectors and the same checks as on a Runner, a read-only binding refuses a write, and every call is recorded.
Nothing reaches a network or a real system, and no secret is involved.

| Slot | Fake | Bound with |
| --- | --- | --- |
| files (`IFilesConnection`) | a `FakeFileShare` the test fills, or a folder of the project | `.Files("inbox", new FakeFileShare().Put("a.csv", "1"))` |
| database (`IDatabaseConnection`) | a DuckDB database, in memory or in a file, that the test fills with `ExecuteAsync` | `.Database("warehouse")` |
| HTTP (`IHttpConnection`) | recorded responses (`RecordedHttp`, format `http-recording/1`), or any `HttpMessageHandler` | `.Http("supplier", recording)` |

Each binding takes `readOnly: true` to test the job against a read-only binding. After the run, `Calls` lists every operation in order and
`CallsOf("warehouse")` the calls on one slot.

```csharp
// tests/count.csx
var connections = new TestConnections("count")
    .Files("inbox", new FakeFileShare().Put("a.csv", "1").Put("b.csv", "2"))
    .Database("warehouse");
await connections.ExecuteAsync("warehouse", "create table counts (n integer)");
var sim = new RunSimulator<Integration.Count>(slots: connections.Opener);
await sim.RunAsync();
True(sim.Outcome == DbDataKit.Monitoring.RunOutcome.Succeeded, "the run did not succeed");
True(connections.Calls.Any(c => c.Operation == "database.execute"), "the job wrote nothing");
sim.Dispose();
await connections.DisposeAsync();
```

The same job, with no change to its code, runs on a Runner where `inbox` is bound to an SFTP connection and `warehouse` to PostgreSQL.

### Recordings of a run

An integration's test in the Workspace's sandbox has no network, so the answers an HTTP test replays are recorded on a Runner. An operator starts a run with recording on, in
any channel. The Runner keeps what each HTTP slot sent and got as an `http-recording/1` file. The run's page then offers each file for review, and from
the review to the tests of the draft the version was published from. Nothing is committed: the file waits in the draft until the person commits it.

How to record a run:

- On the Runner's Tasks screen, open the task, tick **Record the HTTP requests and answers, for a test of the project**, and press **Run now with these inputs**.
- An agent: `task_run_on_<runner>` with `record_http: true`, then `run_recordings_on_<runner>` and `run_recording_on_<runner>` to read what the run
  kept, and `recording_add_on_<workspace>` to add a file to its own draft.
- Through the API: `POST /api/v1/tasks/orders/dev/pull/run` with `{"record_http": true}`.

A recorded run in a production channel starts with a warning, which the Runner writes. It says that the recording holds the answers production's APIs give,
which may be customer data; that it stays on the Runner, where its operators read it, until the Runner group's retention removes it, with the age
that Runner keeps recordings (30 days unless `state.retention` sets another; when it keeps recordings forever, the warning says the retention never removes it); and that once a person reviews it and adds it to a draft, every viewer
of the project reads it and git keeps it after a commit. Where the warning reaches people:

- The task's panel: ticking **Record the HTTP requests and answers, for a test of the project** for a task in a production channel shows the warning before
  **Run now with these inputs**. The panel shows the `recording_warning` of the task's schedule read
  (`GET /api/v1/tasks/<package>/<channel>/<task>/schedule`), which is null for a task in a channel that is not production.
- An agent: the answer of `task run` carries it as `warning`, so an agent and its person read it too.
- The API: the 202 answer of the run route carries it as `warning`.

The run itself goes ahead: a person who may start a run in a production channel may record it.

Example: Ben, an operator of the Runner, ticks the box on `orders/prod/pull`. The panel shows the warning, he presses **Run now with these
inputs**, and the panel says `Run 42 queued.` followed by the warning. The recording of `supplier` stays on the Runner, where Ben can review it, until the Runner group's retention removes it.

What a recording keeps:

- Each request, as its method and its address. The request's headers and body are never kept, so a sign-in header, an API key or a value the job sent
  does not reach the file. The address loses its user name and every query parameter named like a credential (`api_key`, `token`, `signature` and
  the like).
- Each answer, with its status, its headers and its body. A header whose name says it holds a credential or a cookie (`Set-Cookie`, `X-Auth-Token`,
  `X-Api-Key`, any name with `authorization`, `x-auth`, `token`, `secret`, `cookie`, `session`, `password`, `credential`, `signature`, `api-key`, `apikey` or `csrf` in it)
  is dropped, and so are the headers about the transfer itself (`Content-Length`, `Transfer-Encoding`). A text, JSON or XML body is kept as text,
  any other body as base64.
- Every secret value the Runner's process has read (from a vault, its secret store or the environment) is replaced by `***` wherever it appears in
  the address, a header or a body.
- The connection's address, as `endpoint`, so a test replays the file without naming it. An address that holds a secret is left out.
- The run's channel, as `channel` (`"channel": "prod"`), so the review and every later reader of the file see a recording of production as
  such. A test does not read it.

The recorder sits where the job's request enters the connection, above the redirects and the sign-in. A token request of an OAuth sign-in never
passes through it, and a redirect is recorded as the request the job made and the answer it finally got.

A recording keeps at most 640 KiB of bodies, counted before the file is written; a file over 1 MiB cannot be added to a draft and is offered for
**Download** only. The answer that would pass the 640 KiB still reaches the job whole. Recording stops there, and the run's page says why it stopped
early. A slot the run opens twice adds the second
connection's exchanges after the first's, in one file per slot.

The run's detail on the Runner's Runs screen lists each recorded slot under **HTTP recordings**, with how many requests it holds. Reading the list
needs the viewer role. Opening a recording, to review or download it, needs the operator role on the Runner, because a recording holds what the
API answered; a viewer sees the list and asks an operator for the file. Adding it to a draft needs both the operator role on the Runner, to read
the file, and the author role in the project, to write it into a draft (`recording_add_on_<workspace>`, docs/agent-tools.md). Once a recording is
in a project, the project's roles decide who reads it: every viewer of the project does.

Every recording is reviewed before it is added, in any channel. **Review** on a slot opens the whole file: each request's method and address,
each answer's status, kept headers and body (JSON indented; a body that is not text says its size). Each `***` is marked as a secret value the
Runner took out, and the review says what a Runner's recording never keeps (each request's headers and body, credential headers, cookies,
credential query parameters, user names in addresses). A recording whose run was in a production channel is reviewed under a warning that its answers are
production's data and that every viewer of the project reads them once it is in the draft. Only the review offers **Add to the draft's
tests**, under the last answer, where the run's version names the Workspace draft it was published from: the path (`tests/recordings/<slot>.json`
unless the person types another) and the button. The file sent is the one the person reviewed. A version that names no draft offers the review
and **Download** only.

The Workspace writes the file into the draft through the operation `recording add` (`POST /api/v1/workspaces/<workspace>/drafts/<draft>/projects/<project>/recordings`
with `{"path", "content"}`), and does not commit it. It reads the text as a recording first, and refuses one that holds a credential header or a
credential in an address, naming the entry; nothing is written then. The path must be under `tests/`, and the draft must be the caller's own.
The file shows in the draft's changes until the person commits it, and they can still delete it there.

An agent's `recording_add_on_<workspace>` asks the person every time, whatever the install's prompting setting says. The console's approval shows
the same review: every request and answer of the file the agent would add, with the production warning for a recording that names `prod`, above
**Approve**. The step runs only when the person approves it there, and what it writes is the file the approval showed. `run_recording_on_<runner>`
gives an agent the file with its `channel`.

The Runner group's state keeps a recording for 30 days, the standard age of its history. `state.retention` of the Runner's `server.yaml` changes it: `tables: { http_recordings.http_recording: 7 }` keeps a week.

Example: Ben's integration `orders` reads a supplier's API with the slot `supplier`. He runs `orders/dev/pull` once with recording on; in `dev` the
slot is bound to the supplier's test endpoint. The run's detail shows `supplier: 2 requests, 1.4 KB`. Ben presses **Review**, reads both
requests and answers, then presses **Add to the draft's tests**, and the Workspace writes `tests/recordings/supplier.json` into his draft
`supplier-paging`, uncommitted. He commits it with the test that reads it. His test replays it with no network:

```csharp
// tests/pull.csx
var recording = HttpRecording.Load(System.IO.Path.Combine(Project, "tests", "recordings", "supplier.json"));
var connections = new TestConnections("pull").Http("supplier", recording).Database("warehouse");
await connections.ExecuteAsync("warehouse", "create table pulled (n integer)");
var sim = new RunSimulator<Integration.Pull>(slots: connections.Opener);
await sim.RunAsync();
True(sim.Outcome == DbDataKit.Monitoring.RunOutcome.Succeeded, "the run did not succeed: " + sim.Failure?.Message);
```

A request is matched on its method, its address and its query, without the query parameters named like a credential, so the job's own sign-in
parameter does not stop the match. A recording that fits more than one test is replayed in each.

### Running the tests in the sandbox

**Run tests** on the integration panel, the route `POST /api/v1/workspaces/{workspace}/drafts/{draft}/projects/{project}/tests` and the agent tool
`test_run_on_workspace` are one operation, `test run`, for an author in the project. It works in four steps:

1. The Workspace builds the draft into a scratch folder, as a check does, and compiles each script of `tests/` against the built package, the
   job library, the simulator and `TestConnections`. It runs none of this code. The package is built for the platform the tests run on, so its
   native libraries are ones that load there: `linux-x64` when the sandbox launcher answers (its containers run Linux, on Windows too),
   otherwise the Workspace's own machine. The platform of the Runners (`runner_platform:`) applies to a build and a publish only.
2. It puts the package, a copy of the draft (without `.git`, `bin`, `obj` and `.build`), the compiled tests and a request file into a run folder.
3. The sandbox launcher runs the test host, `dbdatakit-testhost`, in a fresh container on that folder ([sandbox.md](sandbox.md)). The container
   has no network and sees no file of the server; it reads the test host and the run folder and writes only the run folder. Its memory,
   processors, processes and time are limited (1 GB, 1 processor, 256 processes, 60 seconds per test and one minute more).
4. The test host runs each test in a load context of its own and writes a result file. The load context finds the package's assemblies and its
   native libraries in the package's folder: each `.dll` with .NET metadata is an assembly, and every other library file (a `.so`, a `.dylib`, a
   `.dll` without metadata) is a native library, which a `DllImport` finds by its name. The Workspace reads it and answers with each test's
   outcome, how long it took, and how the tests ran.

A test that opens a socket fails because the container has no network. A test that reads a file of the server fails because the container cannot
see it. `Project` in a test is the draft's copy, so fixtures under the project's folder are found as with `package test`.

The answer's `isolation` says how the tests ran:

| `isolation` | When |
| --- | --- |
| `sandboxed` | the launcher ran them |
| `refused` | no sandbox answered and `sandbox.missing` is `refuse` (or not set); nothing ran, and the message names the setting |
| `unsandboxed-allowed` | no sandbox answered and `sandbox.missing` is `allow`: the test host ran as a child process of the server with an empty environment and the same time limit; the panel labels the run Unsandboxed (allowed), and the server writes `integration.test.unsandboxed` to its management audit with the project, the draft and the person |
| `not-run` | the package did not build, the draft has no tests, or the test host is not installed beside the server |

No Runner is involved: a test run is not a Runner run, and the Workspace asks no Runner for one. The test host ships in `testhost/` beside the
Workspace's program, and it also runs a Sync script's Test
([authoring-metadata.md](authoring-metadata.md#a-scripts-test-runs-in-the-workspaces-sandbox)).

A test run is its own operation, not a step of a build: a Workspace with no sandbox still checks, builds and publishes the draft, and only its tests
wait for a sandbox or for `sandbox.missing: allow`. The request and result files in the run folder are read only by the Workspace and the test
host, which ship together, so they are not a stored format; a change to them changes both and the version number inside them.

Example: Ben's Workspace has no container platform and `sandbox.missing: refuse`. He presses **Run tests**, and the panel says "This Workspace has
no container platform for its sandbox (neither Docker nor Podman answers). To run author code without a sandbox, set `sandbox.missing: allow`." His administrator installs the launcher, and the next run says
`sandboxed`, 2 of 2 passed.

**Packages come through the outbound gate.** Every NuGet restore of the Workspace server, for an integration and for a Sync project's libraries and drivers, goes through the server's outbound gate with the operation `nuget.restore`. On a server with an outbound list, a package source that is not on the list is refused before anything connects, the refusal is audited, and the check or the install says which address was refused. A folder used as a feed is read from disk and is not checked by the gate. The packages come from nuget.org, and the server keeps them in `integration-cache` in its folder.

**Not built:** the administrator's approval of the exact trusted version (today the Runner stages and an administrator activates), and prompting per step for an agent that writes the integration.

### A compiled project

A draft with one `.csproj` file is a compiled project. The Workspace builds it with the same compiler as a csx project, from the project file's settings and every `.cs` file under the project file's folder (`bin/` and `obj/` left out). The build needs no .NET SDK, because it does not run MSBuild.

The project file is read for these settings:

- `Sdk="Microsoft.NET.Sdk"` and `<TargetFramework>net10.0</TargetFramework>` (the runtime's major version).
- `<PackageReference Include="Id" Version="1.2.3" />` with an exact version. A reference to a `DbDataKit.*` package is left out, because the Runner's task host carries those libraries.
- `<Using Include="Namespace" />`, `<ImplicitUsings>`, `<Nullable>`, `<AllowUnsafeBlocks>`, `<DefineConstants>` and `<TreatWarningsAsErrors>`.

Anything that needs MSBuild to mean something is refused with the finding `DBD-INT-PROJECT`, naming the element and its line: `<Target>`, `<Import>`, `<UsingTask>`, `<Choose>`, a `Condition`, a project or assembly reference, an analyzer, a framework reference, `<Compile>` items, and another SDK. A `Directory.Build.props`, `Directory.Build.targets` or `Directory.Packages.props` in the project file's folder or above it is refused too, because only MSBuild reads it. A `nuget.config` is not read, and the check says so: the packages come from nuget.org. A project that needs one of those is built where the .NET SDK is installed, with `dbdatakit-runner package build` or `dotnet publish`, and its package is published to the Runner from the Runner's Packages screen.

For example, this project builds in the Workspace:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Humanizer.Core" Version="2.14.1" />
    <Using Include="DbDataKit.Jobs" />
  </ItemGroup>
</Project>
```

Adding `<Target Name="Stamp" BeforeTargets="Build" />` to it makes the check answer `DBD-INT-PROJECT` at that line: "`<Target>` needs MSBuild".

### Native libraries

A package can bring native libraries in its `runtimes/<rid>/native/` folders, as `SQLitePCLRaw.lib.e_sqlite3` brings SQLite's engine. The build
takes them for one platform, the platform of the Runners that will run the package:

- The Workspace builds for its own machine's platform. An administrator whose Runners run on another platform sets it in the Workspace's
  `server.yaml`, as `runner_platform: linux-x64` or `runner_platform: win-x64`, and restarts the server; a Sync project's driver libraries are
  restored for the same platform. `dbdatakit-runner package build` builds for the platform of the machine it runs on.
- From each package, the build takes the files of the one `runtimes/<rid>/native/` folder that suits the platform best, as NuGet does: for
  `linux-x64` that is `linux-x64`, else `linux`, else `unix`. Files of two folders are never mixed.
- The build copies the native files into `files/bin/`, beside the assemblies. The task host loads a package's assemblies without a `deps.json`,
  and in that case .NET looks for a native library in the folder of the assembly that asks for it, under the platform's name forms (`e_sqlite3`
  finds `libe_sqlite3.so` on Linux).
- The build writes `platform: linux-x64` (the build's platform) into the package's `package.yaml`. A package without native libraries has no
  `platform:` and runs on every platform.
- A Runner of another platform refuses the package when the version is staged: "'orders' 4 is built for win-x64; this Runner is linux-x64. Build it
  on a Workspace set to linux-x64."

The build refuses, with the finding `DBD-INT-NATIVE`:

- two packages that bring a native library of one file name, naming both packages;
- a native library with the file name of an assembly the package carries (possible on Windows, where both end in `.dll`);
- native libraries for a platform no Runner runs on (the platforms are `linux-x64` and `win-x64`);
- a `package.yaml` that already says another `platform:` than the build's.

The build copies the files and never loads them. Native code runs only where the integration's code runs: on a Runner, in the sandbox or in a
process an administrator allowed. The sandbox mounts the package read-only and lets it load native files from
it.

Some packages need more than their NuGet package brings:

- A native library that needs a system library the Runner's image does not have (SkiaSharp needs fontconfig) fails when the task runs, until a
  downloaded dependency brings that library ([Downloaded dependencies](#downloaded-dependencies)).
- A package that finds its native library with its own code, by a path under its own folder (such as `runtimes/<rid>/native/`), does not find it
  in `files/bin/`. A downloaded dependency with `target_path: bin/runtimes/linux-x64/native/` puts the library where the package looks.
- A package whose native library comes only through MSBuild targets in its `build/` folder brings no native file to this build. A downloaded
  dependency can bring that file.

A test of the draft loads the same native libraries as a task: **Run tests** on a Workspace whose `runner_platform:` is `win-x64` builds the
test run's package for `linux-x64` when the tests run in the sandbox, so a test that calls SQLite's engine finds `libe_sqlite3.so`.

For example, an integration that uses `Microsoft.Data.Sqlite` 10.0.11, built on a Workspace for `linux-x64`, holds `bin/libe_sqlite3.so` from
`SQLitePCLRaw.lib.e_sqlite3`'s `runtimes/linux-x64/native/` folder, and its `package.yaml` ends with `platform: linux-x64`.

#### A native library is stored once

A native library can be large: DuckDB's `libduckdb.so` is about 65 MB. Every place that keeps a package's files keeps each content once, by its
SHA-256, however many builds, versions and packages carry it:

- **The Workspace's builds.** After a build, the files of its `artifact/` folder are hard links to `builds/.objects/<first two hex>/<sha256>` in the
  server's folder. Ten builds of two projects that carry the same `libduckdb.so` hold it once on disk. Where the system refuses a link (a file system
  without links), the build keeps its own copy and works the same.
- **The deploy.** The console reads a package's files from the Workspace server only when the Runner does not hold them, and the Runner is sent only
  what it lacks ([publishing.md](publishing.md#deploying-a-build-from-the-control-service)). The second version that carries the same native reads
  and sends none of its bytes.
- **The Runner group's store.** A file is one payload, found by its hash (`HEAD /api/v1/artifacts/{sha256}`), and every version of every package
  names that payload. Pruning a version removes the payload only when no kept version, of any package, names it.
- **Each Runner's disk.** The artifact cache keeps one object per hash, and each run reads a folder of hard links to the objects. Every ten minutes
  the Runner removes the objects that no active, staged or previous version of any package names, except those a run in progress reads, so a
  pruned or replaced version gives its disk back.
- **A test run on the Workspace.** The package is built once for the run, moved into the run's folder and linked into the sandbox's folder for
  the run where both are on one volume; the run's files are removed when it ends.

A task that runs in the sandbox reads its package from a folder the sandbox shares once per version (`runner/packages/<hash of its files>`). That
folder holds its own copy of each file, so each version that a task has run in the sandbox takes the native's space once more in the launcher's
`shared` folder, or in a volume of the host service.

### Downloaded dependencies

A project names the dependencies it downloads beside its NuGet packages in `downloaded-dependencies.yaml`, in the project's root. Each downloaded
dependency is an archive that the build downloads, checks, unpacks, and copies into the package. It brings what no NuGet package carries:

- a native library that no NuGet package carries for the Runners' platform;
- a system library the Runner's image lacks, such as the fontconfig that SkiaSharp's native library needs;
- files a library expects in a folder of its own, such as a font folder or a `runtimes/<rid>/native/` folder.

The build reads these kinds of archive, and tells which one a file is by its first bytes, never by its name or address:

- `.zip`;
- `.tar`, with no compression, or compressed as `.tar.gz`, `.tar.xz` or `.tar.zst`;
- `.deb`, a Debian package. The build unpacks only the package's files (its `data.tar`). It skips the package's control files and its maintainer
  scripts and runs nothing of the package. It does not read the package's dependencies either: name each package the library needs as a
  dependency of its own, such as `libexpat1` and `libfreetype6` beside `libfontconfig1`.

A library from a Linux distribution's package is built against that distribution's other libraries, so take each package from the distribution
and release of the Runners' image: the Runner's image and the sandbox's runtime image are Ubuntu 24.04 (`noble`), as `/etc/os-release` in them
says. A package of another distribution or release can need a newer C library than the image has, and then fails to load when the task runs.
Ubuntu's snapshot service (`snapshot.ubuntu.com`) keeps every package at an address that does not change when a newer version comes out, so the
address and its hash stay right.

```yaml
schema: downloaded-dependencies/1
dependencies:
  - name: fontconfig
    url: https://snapshot.ubuntu.com/ubuntu/20261201T000000Z/pool/main/f/fontconfig/libfontconfig1_2.15.0-1.1ubuntu2_amd64.deb
    sha256: a2bc05cfef021fdb84285036f98eda5ebec3c4b7a378f5aa2bdba5c4d3d8d586
    platform: linux-x64
    source_path: usr/lib/x86_64-linux-gnu
  - name: freetype
    url: https://snapshot.ubuntu.com/ubuntu/20261201T000000Z/pool/main/f/freetype/libfreetype6_2.13.2+dfsg-1ubuntu0.2_amd64.deb
    sha256: 8c6d3bac5a6197fa2f48b2d56f04f3ffecaa7082eeab91b0939f97a40adc88a6
    platform: linux-x64
    source_path: usr/lib/x86_64-linux-gnu
  - name: expat
    url: https://snapshot.ubuntu.com/ubuntu/20261201T000000Z/pool/main/e/expat/libexpat1_2.6.1-2ubuntu0.7_amd64.deb
    sha256: 780696796d079bd43f559938eb85e57ce2c220f837f363973a250fdebaaac1e0
    platform: linux-x64
    source_path: usr/lib/x86_64-linux-gnu
  - name: png
    url: https://snapshot.ubuntu.com/ubuntu/20261201T000000Z/pool/main/libp/libpng1.6/libpng16-16t64_1.6.43-5ubuntu0.7_amd64.deb
    sha256: 863d6abb089b2820ceba98e6b18f06eaacc55f9b05827001e7b4021a9a7b246c
    platform: linux-x64
    source_path: usr/lib/x86_64-linux-gnu
  - name: brotli
    url: https://snapshot.ubuntu.com/ubuntu/20261201T000000Z/pool/main/b/brotli/libbrotli1_1.1.0-2ubuntu0.1_amd64.deb
    sha256: 70b188a86d81f30d7510aab30e25d638ed5037dded6691af1533952b71ac61de
    platform: linux-x64
    source_path: usr/lib/x86_64-linux-gnu
  - name: fonts
    file: vendor/fonts.zip
    target_path: bin/fonts/
```

Each dependency has these keys:

| Key | What it says |
| --- | --- |
| `name` | The dependency's name in the build's findings: lower-case letters, digits, `.`, `-` and `_`. |
| `url` | The https address the archive is downloaded from. `sha256` is then required. |
| `file` | A file of the project instead of an address. Keep it outside `files/`, because the package carries `files/` as it is. |
| `sha256` | The archive's SHA-256, 64 hexadecimal digits, as its publisher gives it. For a `file`, it is checked when given. |
| `platform` | `linux-x64` or `win-x64`: only a build for that platform takes the dependency. Without it, every build takes it. |
| `source_path` | The folder inside the archive whose files are copied. Only the entries in that folder are unpacked and checked. Without it, every entry of the archive is unpacked, checked and copied. |
| `target_path` | The package's folder the files are copied into, written in full as a task sees the package: `bin/`, `bin/fonts/`. The build writes it under the package's `files/`. Without it, `bin/`, beside the assemblies. |

What a build does with each dependency:

1. It takes the dependencies for its platform and those without a `platform`. A Workspace builds for its `runner_platform`, and a test run builds for
   the platform the tests run on (`linux-x64` in the sandbox).
2. It downloads an archive with a `url` through the Workspace's outbound list, as the operation `dependency.download`. A Workspace with an outbound
   list refuses an address that is not on it before anything connects, and the build's finding names the address. `dbdatakit-runner package build`
   downloads the archive directly.
3. It computes the archive's SHA-256 while the archive downloads. An archive whose hash differs from `sha256` is not kept, and the build fails with a
   finding at the dependency's line. The finding gives both hashes and asks the author to check where the archive comes from before writing its hash.
   No archive from an address is used until a person writes its hash into the file, and the commit shows who did.
4. It keeps the archive once, by its hash, in the build cache (`integration-cache/downloads/` in the Workspace's folder), and unpacks it once beside
   it: the entries of its `source_path` when it has one, the whole archive otherwise. A later build of any project that names the same archive
   downloads nothing; one that also names the same `source_path` unpacks nothing.
5. It copies the files of the archive's `source_path` into the package's `target_path`. A file whose name the build already wrote, or another
   dependency wrote, fails the build with a finding naming both.
6. When a dependency with a `platform` was taken, the package is for that platform: the build writes `platform:` into `package.yaml`, as it does for
   a native library of a NuGet package.

The dependencies live in a file of their own, not in `package.yaml`. The build is the only reader of `downloaded-dependencies.yaml`; the Runner reads
`package.yaml` strictly and never sees the addresses, and a project with no downloaded dependency has no such file.

The build unpacks an archive as untrusted input and runs nothing it unpacks.

- The dependency has a `source_path`: only the entries in that folder are unpacked, and the rules below apply to them. Every other entry counts
  towards the limit of entries, and nothing of it is written. Ubuntu's `libfontconfig1` links its changelog to a file of the package
  `fontconfig-config`; with `source_path: usr/lib/x86_64-linux-gnu` that link is skipped. A link inside the `source_path` to a file of the archive
  outside it stops the build, because that file is not unpacked.
- The dependency has no `source_path`: every entry is unpacked and checked, so that changelog link stops the build.

- An entry whose path is absolute, has a drive letter, or goes up a folder with `..` stops the build with a finding that names the dependency and the
  entry.
- A link in the archive becomes a copy of the file it names, so `libfontconfig.so.1` holds the library that `libfontconfig.so.1.12.1` holds. A link to
  a file outside the archive, to a folder, or to a file the archive lacks stops the build. In a `.deb`, whose files are installed at the system's
  root, a link with an absolute target such as `/usr/lib/x86_64-linux-gnu/libfontconfig.so.1.12.1` names that file of the package; in any other
  archive an absolute target stops the build. Each dependency unpacks into a folder of its own, so a link to a file of another package stops the
  build, even when that package is another dependency of the project.
- An archive larger than 1 GiB, or one that unpacks to more than 1 GiB or has more than 100,000 entries, stops the build. The limit counts the bytes
  as they are written, so an archive cannot claim a small size and unpack to more.
- Devices, pipes and other kinds of entries stop the build.
- These rules hold for every kind of archive, a `.deb`'s `data.tar` included.

When the Runner starts a task of a package launched as an assembly, it puts the folder of the package's assemblies first where the system's loader
looks for the libraries a native library needs: `LD_LIBRARY_PATH` on Linux and in the sandbox, `PATH` on Windows. A native library of the package then
finds the libraries a dependency copied into `bin/` by their plain names. A test run of the Workspace does the same for the test host. The package's
libraries come before the system's for the whole process of the task, so a package that brings its own copy of a system library (an OpenSSL, for
example) uses that copy everywhere in the task.

For example, an integration renders charts with SkiaSharp on Runners of `linux-x64`. Neither the Runner's image nor the sandbox's runtime image has the libraries that SkiaSharp's
`libSkiaSharp.so` (from `SkiaSharp.NativeAssets.Linux`) needs beyond the C library and zlib: `libfontconfig.so.1`, and through it
`libfreetype.so.6`, `libexpat.so.1`, `libpng16.so.16`, `libbrotlidec.so.1` and `libbrotlicommon.so.1`. Its `downloaded-dependencies.yaml` is the
example above: the Ubuntu 24.04 packages `libfontconfig1`, `libfreetype6`, `libexpat1`, `libpng16-16t64` and `libbrotli1` for `amd64`, each with
its hash, `platform: linux-x64` and `source_path: usr/lib/x86_64-linux-gnu`, and a font of the project's own (`vendor/fonts.zip`, holding
`DejaVuSans.ttf`). Both images have `libbz2` and zlib, which `libfreetype6` also needs, so they are not named. The build copies the libraries into
`bin/` beside `libSkiaSharp.so` and the font into `bin/fonts/`, writes `platform: linux-x64`, and the task's `libSkiaSharp.so` loads with every
library found in `bin/`.

CI checks neither the example's hashes nor what the images hold. Both are checked by hand: each package is downloaded from its address and its
hash compared with `sha256sum`, and the two images' `/usr/lib/x86_64-linux-gnu` is listed for `libbz2` and zlib.

The package `fontconfig-config`, which `libfontconfig1` depends on, is not named: its files go in `/etc/fonts`, outside the package, where a task
cannot put them. Without it, fontconfig writes `Fontconfig error: Cannot load default config file` to the task's error output and finds no fonts,
because neither image has any. The integration opens its font by path instead, from the package's `bin/fonts/` folder with `SKTypeface.FromFile`, and
draws text with it.

A second project that names the same archives reuses the cached copies. The Runners store the library once by its hash, and a publish sends it only to a Runner that lacks
it ([A native library is stored once](#a-native-library-is-stored-once)).

`dbdatakit-runner package test` runs the tests in the tool's own process, where the loader's path is fixed when the process starts, so a native
library there finds a downloaded library only when the system has it too. The Workspace's **Run tests** finds it.

The Workspace's integration panel lists the dependencies under **Downloaded dependencies**, each with where it comes from, its platform and its
`target_path`, and opens `downloaded-dependencies.yaml` as a form or as YAML; **Add downloaded-dependencies.yaml** starts the file for a project
that has none.

### What the Runner does with it (built)

It validates the manifest, stages the version, and when every instance is ready and the progress migration loses nothing, activates it; connection slots need a binding in the channel before the version serves. See [`DbDataRunner/README.md`](../DbDataRunner/README.md).

## 7. csx without the .NET SDK: the answer

**Yes, for the csx kind, with the limits below.** A csx integration is compiled and packaged by `dbdatakit-runner` using only the .NET **runtime**, Roslyn (`Microsoft.CodeAnalysis.CSharp`, which `DbDataKit.Scripting` already uses) and the NuGet client libraries (`NuGet.Protocol`, `NuGet.Packaging`, which `DbDataKit.Scripting` already uses for `#r "nuget:"`). It runs no `dotnet`, no MSBuild and no restore.

**Evidence.**

- The pieces already existed: `DbDataKit.Scripting` resolves `#r "nuget: Id, 1.2.3"` into a closure on disk with the runtime only (exact versions, NuGet's version rules, hash pins in a lock file, a folder as an offline feed, source mapping), and `CsxCompiler` compiles against the shared framework found in the running process. Its README says "run with only the .NET runtime installed, no SDK and no MSBuild".
- What was missing was the **package** step. `DbDataKit.Runner.Packaging` (`CsxPackageBuilder`) adds it: manifest, restore, compile (a regular library compilation of all `src/**/*.csx`, deterministic, embedded PDB), the check of manifest against job classes, and the package folder. 17 tests (`DbDataKit.Runner.Packaging.Tests`) pass: a package from a real compiled NuGet package in an offline folder feed, byte-identical output on a second build, compile errors with the file and line of the source, a changed package refused under its pin, a range or two versions refused, files of the project carried, the test scripts run in the simulator (pass, fail with the message, compile error with the line).
- **Without the SDK, by hand (2026-11-11):** the built `dbdatakit-runner` apphost was started with `env -i PATH=/nonexistent DOTNET_ROOT=<folder holding only host/ and shared/ of the install, no sdk/ and no packs/>`; `package build` and `package test` both exited 0 on a project that restores `Humanizer.Core 2.14.1` from an offline feed (the `~/.nuget` cache copied as a folder feed) and counts words in a job. The resulting package was then `package install`ed into a runner, `server run` started, `tasks run proof/dev/hello` queued, and the run **succeeded** through the real task host (`runs list`: `succeeded proof/dev/hello v1 attempt 1`). That run is the proof that a csx-built package is a package the Runner takes without knowing how it was made.

**Limits, and what to do about them.**

| Limit | Detail |
| --- | --- |
| **Reference assemblies** | Reference assemblies (`Microsoft.NETCore.App.Ref`) ship with the SDK. With no SDK the code is compiled against the runtime's *implementation* assemblies (`System.Private.CoreLib`), found in the running process or `DOTNET_ROOT`; the assembly then binds to that implementation and is guaranteed only on the same major version of .NET (a build says so with the finding `DBD-INT-REFS`). With the reference pack on the machine (an SDK install) the build uses it and binds to `System.Runtime`. A package carries `built_against.dotnet`; the Runner checks it. |
| **NuGet restore** | Exact versions, `lib/` and `ref/` assets of the nearest target framework, the `runtimes/<rid>/` assemblies and native libraries of the build's platform. No `build/` props or targets, no content files, no analyzers or source generators run (a package that needs MSBuild to work does not work here). A package's **native libraries** go beside the assemblies, for one platform ([Native libraries](#native-libraries)). Sources are NuGet v3 addresses or folders, with source mapping; the first resolution trusts and pins, later ones must match `package.lock`. |
| **Analyzers** | The `DbDataKit.Jobs` library's analyzer (`DBKR001`, `DBKR002`: step names) is **not run** by the csx build (it would need an analyzer loader); the simulator and the Runner's staging catch the same mistakes at run time. Nullable annotations are on and warnings are reported, not errors. |
| **Debugging** | An embedded portable PDB is written, so stack traces and logs name the file and line of `src/*.csx`. Attaching a debugger to a csx project in an editor is not supported (no project file); run the tests. |
| **Language** | C# 14, the language of .NET 10 (the build's compiler is Roslyn 5.13; a compiled project's `<LangVersion>` is not read). Types and namespaces only; no top-level statements; `#load` is not supported (all files of `src/` are one compilation). Not Roslyn's interactive script with its `Submission#0`. |
| **Trust** | No syntax guard: integration code is trusted code (plan 27 section 4.7). `package test` on the command line runs it in the tool's process. The Workspace's check and build compile it and do not run it; the Workspace runs the tests only in its sandbox. |
| **Footprint** | `dbdatakit-runner` now carries Roslyn (about 10 MB more in a package). |
| **Self-contained hosts** | A single-file, self-contained `dbdatakit-runner` has no runtime folder on disk; the builder then looks for an install in `DOTNET_ROOT`, on `PATH` and in the usual places, and says so if there is none (`DBD-INT-RUNTIME`). The task host is framework-dependent anyway, so a machine that runs tasks has the runtime. |

**Compiled .NET projects** build in the Workspace without the SDK when their project file uses only the settings in [A compiled project](#a-compiled-project). On the command line, `package build` and `package test` build csx projects only, and answer a compiled project by saying the Workspace builds it. A project with analyzers or a project file that needs MSBuild is built with `dotnet publish` on a machine with the .NET SDK, and its package folder is published from the Runner's Packages screen.

## 8. Dry run and trial runs

**Built** (IX16, IX17; the runner's side is in [`DbDataRunner/README.md`](../DbDataRunner/README.md)):

- A **dry run** (`tasks run <task> --dry-run`) is queued only for a task whose manifest declares the capability `dry-run` (`capabilities: [dry-run]`); the Runner refuses it for any other task, naming the task, because that task would run for real. The manifest `DbDataKit.Jobs` generates for an integration does not declare it. A dry run runs the task so that it reads the outside system and `DbDataKit.Jobs` refuses writes. The job sees `Run.DryRun`; progress is not saved, the file ledger and the inbox are not changed, `OutsideHttpOptions.DryRun` refuses a request that is not a read, a `WriteGate` with `DryRun` runs no statement, and the run's log lists what it would have done (`Dry run, would: ...`). A job tells its own clients: `new OutsideHttp(client, new OutsideHttpOptions { DryRun = Run.DryRun, OnWouldSend = Run.WouldDo })`, and calls `Run.WouldDo(...)` where it skips a write of its own. **A job that writes through its own HTTP client or code bypasses the `DbDataKit.Jobs` library's guard: the guarantee holds for the `DbDataKit.Jobs` library's clients and landing helpers only.** A dry run starts no task that follows it. Test a job's dry run with `new RunSimulator<Job>(dryRun: true)`.
- A **recorded run** keeps what each HTTP slot sent and got, without secrets or sign-in headers, for a person to review on the run's page and add to a draft's tests; in a production channel it starts with a warning ([Recordings of a run](#recordings-of-a-run)).
- A **trial run** is a run that succeeded in a channel that is not production, where the slots are bound to that channel's own connections. An administrator may require one before a version is promoted (`package require-trial-run on`, or `PUT /api/v1/settings/require_trial_run`): `activate` and `switch` on a production channel then refuse a version that has had none (a dry run does not count).
- In a **non-production channel** a task is refused the connection a production channel binds the same slot to when its run starts, unless the channel's binding carries an administrator's confirmation (`production_confirmed` of the group's `bindings.yaml`, written by the bind that was confirmed or by `package allow-production-binding`). A read slot the channel leaves unbound uses the binding of the production channel it reads from, with its read login only; a write slot unbound in the channel refuses the run, naming the slot. The manifest does not say which slots send, so every slot is held to the rule, a read-only connection's too.

## 9. Templates

Templates generate ordinary code an author then owns (plan 27 section 4.1: "templates, not an engine"): nothing ties a project to its template once it is made. The `integration` kind offers three starting points in New project (`--template` on `project create`, `template` in the API): the plain one (one task and one test), and (**built**, IX21):

| Template | What it generates |
| --- | --- |
| `rest-api-to-staging` | the task `pull-orders`: `OutsideHttp` with cursor paging (retries, rate limit, failure classes), each page landed by `StagingLander` under the cursor it was asked with, the cursor kept as progress; slots `api` (kind `http`) and `staging` (a database); tests that read the API's answers from `tests/recordings/orders.json` and land into a `MemoryWarehouse` |
| `csv-files-from-share` | the task `pick-up-csv`: finished files only, a content seen before skipped (`Files.ClaimAsync`), `DelimitedReader`, `StagingLander` under the file's hash, bad records collected, the file moved to `/done`; slots `share` (kind `folder`) and `staging`; tests over a `FakeFileShare` and a `MemoryWarehouse` |

Each builds with `dbdatakit-runner package build` and passes `package test` with nothing edited, and with no network and no database (`IntegrationTemplatesTests` proves it with the real build and test code). The templates are files in `Shared/src/DbDataKit.Authoring.Server/IntegrationTemplates/`. A csx project can use the integration libraries of `DbDataKit.Jobs` for integrations (`DbDataKit.Jobs.Http`, `.Formats`, `.Landing`): the build compiles against them and copies them, with what they stand on, into the package's `bin/`.

**What a template does not do for you** (each is said in the generated README and in the code where it matters):

- Open the database connection of the `staging` slot: that needs the engine's driver, which a csx build does not carry offline (add `#r "nuget: Npgsql, <version>"`).
### Hosted connections

A task whose slot is typed as a connection API asks the Runner to open the slot, and gets a handle. The Runner opens the connection the channel
binds the slot to, with the login it holds, and carries out every call the task makes on the handle. The task's process never receives the
connection's address, login or key.

```csharp
public sealed class OrderSlots : Slots
{
    public Slot<IFilesConnection> Inbox { get; } = new("inbox", "sftp");
    public Slot<IDatabaseConnection> Warehouse { get; } = new("warehouse", "postgres");
    public Slot<IHttpConnection> Supplier { get; } = new("supplier", "http");
}

await using var supplier = await Slots.Supplier.OpenAsync(ct);
var page = (await supplier.SendAsync(HttpApiRequest.Get("orders"), ct)).EnsureSuccess();
```

A file the task opens and a query's result are data handles. Their bytes and rows reach the task only when its code reads them. A file read
from one hosted connection and written unread to another is copied by the Runner, so its bytes never pass through the task:
`await archive.WriteAsync("2026/orders.csv", await inbox.OpenReadAsync("orders.csv", ct), ct)`.

The Runner checks each call before anything reaches the system:

- A slot opens only as the connection API its connection serves: a `database` connection as `IDatabaseConnection`, an `http` connection as
  `IHttpConnection`, and `sftp`, `scp`, `ftps`, `smb`, `s3` and `azure-blob` connections as `IFilesConnection`.
- A binding is read-only when the connection says `access: readonly` or the task opens the slot with the `read` login
  (`Slots.Warehouse.OpenAsync("read", ct)`). On a read-only binding, a query must be a single `SELECT`, and a statement, a write, a file write,
  move or delete, and an HTTP request other than `GET`, `HEAD` or `OPTIONS` are refused.
- The Runner checks a query on a read-only binding twice before it sends it. First it reads the words: one statement that starts with a word
  that reads, such as `SELECT` or `WITH`, and has no word that writes. Then it parses the statement with polyglot-sql, the suite's SQL parser,
  and refuses it when any part of it writes: a common table expression that deletes, `SELECT ... INTO`, a row lock such as `FOR UPDATE` or
  `FOR SHARE`, or a call that advances a sequence. Example: on SQL Server, `select next value for dbo.order_ids` passes the first check, and
  the parse refuses it. A statement polyglot-sql cannot parse is refused too. PostgreSQL's `table orders` is one: write
  `select * from orders` instead.
- Before a database connection opens, the host and port in its secret connection string must be the ones saved with the connection. Then the
  address must be on the Runner's outbound list. While the list limits the Runner, a connection string with no address the Runner can read is
  refused with `outbound-unknown`. An ODBC string that names a DSN (`DSN=warehouse`) is one, because its server is in the driver manager's
  settings: write `Driver={ODBC Driver 18 for SQL Server};Server=db.example,1433;...` instead. A file server and an HTTP API are checked against the list the same way, and every connection
  an HTTP client opens is checked too, so a redirect or a paging link to a host that is not listed is refused.
- An HTTP request names a path under the connection's address, or a full address on a host the connection lists
  ("Which hosts an HTTP connection may reach", below). A full address on any other host, such as `https://other.example/orders`, is refused.

A refused call fails in the task with a `ConnectionApiException` of kind `Permission` and a code: `binding-read-only`,
`address-outside-connection`, `path-outside-connection`, `host-denied`, `host-scheme`, `any-host-not-allowed`, `outbound-refused`, `outbound-mismatch` or `outbound-unknown`. Example: a job that runs `delete from orders` on a read-only
`warehouse` slot gets "The slot 'warehouse' is bound to the connection 'warehouse_db' for reading only, so a statement that changes the database
is refused before it reaches the system. [binding-read-only]".

#### Which hosts an HTTP connection may reach

An HTTP connection reaches the addresses under its `endpoint`. When the API sends the job to another address, such as a storage host that a
download, paging or redirect link points to, whoever edits the connection in the console lists that address in the connection's `hosts:`
section:

```yaml
schema: connection/2
kind: http
name: vendor
endpoint: https://api.vendor.com/v1
sign_in: { method: api_key, key_secret: 'secret:dbdatakit:server:connection:vendor:key' }
hosts:
  extra: ["https://files.vendor-cdn.net/exports/*", "https://*.blob.core.windows.net"]
  deny: ["https://backup.blob.core.windows.net"]
  sign_in: []
```

Every entry of the three lists is an address pattern, written the same way in each list: `scheme://host[:port][/path]`.

- The scheme is `https` or `http`. An entry covers its own scheme only, so `http` is reached only where an entry says `http`.
- The host is a name, or a wildcard such as `*.blob.core.windows.net`, which covers every name under `blob.core.windows.net` and not
  `blob.core.windows.net` itself.
- With no port, the entry covers the scheme's default port (443 or 80) only. `https://files.vendor-cdn.net:8443` covers port 8443.
- With no path, or the path `/` or `/*`, the entry covers every path. A path covers that path exactly, and a path ending in `*` covers every path
  that starts with what comes before the `*`. The query is not compared.

A bare host name such as `files.vendor-cdn.net` is refused when the file is loaded, naming the entry, for example `hosts.extra[0]`:
"`files.vendor-cdn.net` is not an address pattern: write a scheme, a host and an optional port and path, such as
`https://files.vendor-cdn.net/exports/*` or `https://*.blob.core.windows.net`."

- `extra` lists the addresses the connection reaches besides the endpoint's. An address on the endpoint's own host outside the endpoint's path
  is reached only when an entry lists it. With `endpoint: https://api.vendor.com/v1`, `https://api.vendor.com/v1/orders` is sent and
  `https://api.vendor.com/admin` is refused with `path-outside-connection`, unless `extra` holds `https://api.vendor.com/admin/*`.
- `deny` lists addresses the connection never reaches, even under an entry of `extra`. With the file above, the job reaches every storage account but
  `backup.blob.core.windows.net`.
- `sign_in` lists the addresses that also get the connection's sign-in. The endpoint's host always gets it. An address of `extra` that no entry
  here covers gets the request with no API key, password or token. A client certificate is offered per host, not per address, so it goes only
  to the endpoint's host and to the hosts of `sign_in` entries that have no path.
- The endpoint's host is reached with the endpoint's scheme or `https`, on any port; any other scheme is refused with `host-scheme`. The Runner's
  outbound list also checks every port.

Every redirect the API answers with is checked against the lists before it is followed, the same as a request the job sends, and its sign-in
follows the same rule. A redirect off the lists is refused with the code the request would get, so nothing is sent to that address. A `301`,
`302` or `303` turns a request with a body into a `GET`; a `307` or `308` sends the same method and body again. A request follows at most 10
redirects, and fails with `too-many-redirects` after that.

Example: Ana's integration calls `api.vendor.com`, which answers with download links on `files.vendor-cdn.net`. With the file above, the job sends
`HttpApiRequest.Get("https://files.vendor-cdn.net/exports/orders.csv")` and the Runner sends it without the key. A page whose `Link` header points
to `https://files.vendor-cdn.net/exports/page-2`, or a `302` to it, is followed the same way. A request, a link or a redirect to any other address,
such as `https://files.vendor-cdn.net/private/keys.txt`, is refused before anything is sent, with the code `address-outside-connection`, and a
denied address with `host-denied`. Each refusal is in the Runner's audit. The host must also be on the Runner's outbound list, when the Runner has
one.

`extra: ["*"]` makes an open connection, which reaches any `https` address but the denied ones. The console saves it with a warning, and its Connections
screen labels it "Reaches any host". A Runner opens it only when its administrator sets `allow_any_host: true` in the `connections:` section of
its `server.yaml`. Any other Runner refuses to open it with the code `any-host-not-allowed`: "The connection 'vendor' reaches any host
(`hosts.extra: ["*"]`), and open connections are not allowed here. An administrator allows them with `connections.allow_any_host: true in the
Runner's server.yaml`, or the connection lists the hosts it reaches instead." List the addresses where you can: an open connection lets a job send
data to any address.

A task that runs Unsandboxed (allowed) and opens the connection with `OutsideHttp.Open` follows the same list and the same sign-in rule. So does
every address it gives the client, a scheme-relative one (`//other.example/x`) included, and a `Host` header that names another host than the
address is refused. The refusal is a `ConnectionFailureException` of kind `Permission` that names the connection and the refused host, never a
path or a query: "Nothing was sent: the connection 'vendor' does not reach that address on the host 'other.example': name a path under the
connection's address, or list the address in `hosts.extra`. [http address-outside-connection]".
The Runner's `allow_any_host` applies only to the connections the Runner opens itself: such a task opens an open connection in its own process
whatever the setting, since it has the network anyway. So the Runner records each open connection it hands such a task: the first time a run
asks for the grant of a slot whose connection is open, the run's log gets a line and the Runner's audit a row `runner.run.open_connection`,
with the package, the version, the channel, the task, the slot, the connection and whether `allow_any_host` is on. A connection that lists its
addresses leaves neither. Example: Ben's allowed `scraper@3` opens its `web` slot (`extra: ["*"]`) with `OutsideHttp.Open` on a Runner without
`allow_any_host`. The run goes ahead and reaches any host, and its log says: "The task was given the open connection 'web' (slot 'web'), which
reaches any address (`hosts.extra: ["*"]`); this Runner's `connections.allow_any_host` is off, which stops only the connections the Runner opens
itself."

In a dry run (`tasks run <task> --dry-run`), a hosted connection refuses every call that changes a system: a file write, move or delete, a
statement, a table write, and an HTTP request other than `GET`, `HEAD` or `OPTIONS`. Reads go through as usual. The refused call fails in the
task with a `ConnectionApiException` of kind `Permission` and the code `dry-run`, for example "The run is a dry run, so a statement that changes the database on the slot
'warehouse' is refused before it reaches the system. [dry-run]". A job that writes therefore fails at its first write, unless it catches the
refusal. The Runner refuses the write because it has no true answer to give in its place: an answer it made up, such as an order id that was
never created, would let the job go on with data that does not exist, and the rest of the run would show nothing real. A job that should go on
in a dry run checks `Run.DryRun` before it writes and calls `Run.WouldDo(...)` to list the write in the run's log.

The Runner writes every call to its audit as `connection.<operation>` (`connection.open`, `connection.files.read`, `connection.database.query`,
`connection.http.send`, ...), with the run, the slot, the connection, the path, table or method and path, the outcome, the HTTP status, the
bytes and rows and the time taken. A query string, a statement's text, a value and a login are never recorded. Each call is also a span of the
telemetry source `DbDataKit.Connectors`. An administrator who needs a smaller audit sets `audit: refusals` in the `connections:`
section of the Runner's `server.yaml`: the audit then keeps the opening of each connection, every refusal and every failure, and a call that
succeeds is only in the trace and the log ([DbDataRunner/README.md](../DbDataRunner/README.md#hosted-connections)).

A run holds at most 16 connections and 64 open files or query results at once. One more is refused in the task with the code `handle-limit`,
naming the limit. The same section of `server.yaml` changes both numbers (`max_connections`, `max_data_handles`).

In a task that runs Unsandboxed (allowed), slots typed `ConnectionGrant`, `OutsideHttp` or `object` work as before: the task asks for the login
with `ResolveConnection` and opens the connection in its own process. A task written for hosted connections cannot open such a slot, because the
Runner refuses `ResolveConnection` for it ("How a package runs").

- Sign in to the API: the runner hands the task its copy of the `http` connection's definition and the secrets resolved on the runner (`ConnectionGrant.HttpDefinition`, `HttpSecrets`), and `OutsideHttp.Open(grant, run)` signs in as it says (API key, basic, OAuth 2 client credentials or authorization code, client certificate); the template uses it. A rotated OAuth refresh token is not written back from a task.
- Reach a share other than a folder the Runner's machine can read: SFTP, FTPS, SMB and object storage (IX04 to IX06) implement the template's three-call `IShare`.

### How a package runs

The Runner labels every run of a package on the run's page, and every version on the Packages screen:

- **Provided by the suite:** code the suite ships runs in a process of its own with its own connections. This covers a package run by a runtime
  package (a Sync replication set, a Build project, a data model), the built-in package `dbdatakit-metadata`, and an executable whose command is a
  program of the suite on the Runner, such as `dbdatakit-console`.
- **Sandboxed:** a task of author code that declares the capability `hosted-connections` runs in a container of the sandbox launcher
  ([sandbox.md](sandbox.md)). The container has no network, sees only its run folder and the package read only, and runs as the sandbox account.
  The task reaches its slots only as hosted connections. The Runner gives it no login: `ResolveConnection` is refused, and no slot's login is put
  in its environment. On Windows the Runner runs in the VM keeper's Linux VM, so its tasks run there exactly as on Linux.
- **Unsandboxed (allowed):** a version of author code that an administrator allowed runs in a process of its own, as tasks ran before the sandbox.
  It opens its own connections with the bound logins in its process. The label says who allowed it and when, and each run is written to the audit
  as `runner.run.unsandboxed`.

A task says it is written for hosted connections in its manifest:

```yaml
tasks:
  - name: pull-orders
    entry: { type: Orders.PullOrders }
    capabilities: [hosted-connections]
```

A .NET job marks its class with `[HostedConnections]`, and the manifest `DbDataKit.Jobs` generates gives the task the capability. In a csx
project the author writes it in `package.yaml`.

A task of author code that does not declare it runs only when an administrator allows its version in the channel it runs in. Each version is
allowed on its own in each channel, so a new version is refused until an administrator allows it, and a version allowed in `test` is still refused
in `prod` until it is allowed there. Example: Ben's
`supplier-orders` version 4 opens its own SFTP connection. Its runs fail with "Version 4 of 'supplier-orders' is not written for hosted connections
(its task 'pull' does not declare the capability `hosted-connections`), and no administrator has allowed it to run unsandboxed in the channel
'test'. An administrator allows this version in this channel on the Runner's Packages screen ...". The Packages screen lists version 4 as waiting.
Ana opens the package, reads what the allowance changes and presses **Allow unsandboxed in test** for version 4. The Runner writes the allowance
into `test`'s binding of the package in the group's `bindings.yaml` (`run_without_sandbox`, with her name and the time), writes
`runner.package.unsandboxed.allow` to the audit, and runs version 4 in `test` from then on, labelled "Unsandboxed (allowed), allowed by ana on
2026-12-03". When version 4 is promoted to `prod`, its runs there wait for an allowance in `prod`. The same allowance through the API is
`PUT /api/v1/run-without-sandbox` with `{"package": "supplier-orders", "channel": "test", "version": 4, "confirm": true}`, and `"revoke": true`
in place of `confirm` takes it back.

When the sandbox launcher or its container platform does not answer, the setting `sandbox.missing` in the `sandbox:` section of the Runner's
`server.yaml` decides what a task written for hosted connections does ([sandbox.md](sandbox.md#when-no-sandbox-answers)):

- `refuse`, or no line: the run fails with "This Runner has no container platform for its sandbox (neither Docker nor Podman answers). To run
  author code without a sandbox, set `sandbox.missing: allow`."
- `allow`: the task runs in a process of its own, labelled Unsandboxed (allowed) with the reason, and the run is written to the audit. It still
  reaches its slots only through hosted connections, and the Runner still gives it no login: `ResolveConnection` is refused, and no slot's login
  is put in its environment. Example: Ben's `supplier-orders` 6, written for hosted connections, runs on a laptop Runner with no Docker and
  reaches its slots as handles, as it would in the sandbox.

A sandboxed task runs with the limits of its manifest. Its memory, CPU and process limits are lowered to the launcher's ceilings (`limits:` in the
launcher's settings file) when they are over them, and the run's log says so. Its time limit is never lowered: a task whose `timeout` is over the
ceiling is refused before it starts, because a task cut short at a time it did not ask for fails later and less clearly. A task that names no
`timeout` has the Runner's default of one hour, which is also the launcher's default ceiling (`limits.timeout_seconds: 3600`).

The refusal names the task, the program that sets the ceiling, the machine it runs on, and what to change. Example: "Task
`orders/prod/nightly-load` was not started: it allows itself 2 hours (`timeout: 2h`), but the sandbox launcher (`dbdatakit-sandbox`) on
`runner-01` stops any run after 1 hour. Lower the task's `timeout`, or raise `limits.timeout_seconds` to at least 7200 in `sandbox.yaml` in the
launcher's settings folder." The settings file is named by its folder, not by an absolute path, since a Runner in a container sees the launcher's
folders under other paths. Under the host service the ceiling is fixed, so the message says only to lower the task's `timeout`.

A sandboxed run reads its package from a folder the Runner shares once per version under `runner/packages/<hash of its files>`. The Runner removes
that folder when no channel serves the version any more: every ten minutes it asks the launcher, or the host service, to remove the folder of each
version that is neither active, staged nor previous in any channel. While a run still reads the folder, the removal waits for the next look. Each
folder removed leaves an audit row `runner.package.unshare` with the package, the version and the folder. Example: `supplier-orders` 7 becomes
active in `prod`, so version 5 is no longer the previous one. Its last run ends at 14:02, and at the next look the Runner removes
`runner/packages/9b2e...` and writes the audit row. Retiring a package in its last channel frees the folders of all its versions the same way.

## 10. Where this differs from the designs

- Plan 27 section 4.1 names a `.csx` script kind next to a compiled project. Roslyn's script model (top-level statements, `Submission#0`) cannot name its own types from a test or the manifest, so a csx *project* is a set of C# files compiled as a library (section 2). Scripts remain what tests are written as.
- Plan 28 says "a `.csx` script published compiled": that is what this does, in a build step that is not the Runner's (the Runner still never compiles).
- A task opens an `http` slot with its sign-in (IX10, 2026-11-12): `Slot<object>` gives the `ConnectionGrant`, `OutsideHttp.Open(grant, run)` the client; `Slot<OutsideHttp>("api", kind: "http")` gives the client itself. The limits are in the IX10 row of plan 27a.
- `DbDataRunner/README.md` listed the outside-system connection kinds as not built; IX01 and IX02 built `http`, so that table is corrected with this page.
- A csx project builds without the .NET SDK, in the Workspace's own process (section 2); only the compiled kind needs the SDK.

## 11. Decisions open

- Who approves a trusted integration version (the administrator at activation today) and whether the approval is recorded as its own audit row: plan 27 section 4.7, not built.
- Whether the csx build should also run the `DbDataKit.Jobs` library's analyzer (needs an analyzer loader in the tool).
