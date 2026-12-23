# SANDBOX: author code runs with only the access it needs

## Goal

Author code runs in a process sandbox by default. It has no network, no files outside its own working folder and no secrets. It reaches outside systems
only through **hosted connections**: our code, the connector runtime in a trusted process, opens each connection, checks every call against the binding
and the outbound list, traces it and records it in the audit. The same connections have connection fakes and HTTP recordings, so an author tests an integration on the
Workspace with no live system.

Three ways code can run:

- **Sandboxed**, the default for author code.
- **A runtime function** in the connector runtime, for work that has to sit next to the data: a version of a .NET assembly an administrator has approved, or a
  WebAssembly module.
- **Unsandboxed (allowed)**, which runs in its own process: the same connection APIs are backed by the connectors directly ("The job contract"),
  and the job may also use anything else, unsupported but not blocked. An administrator allows a specific version, and the console and the audit
  label it, so a deviation from the rule is visible without being blocked. This and the `secrets` allowance are the trusted path: intended
  features, never the default ("Allowances and the generic connection").

The suite moves to this one piece at a time: first files, databases and HTTP, sandboxed on the Runner and tested on the Workspace (the tasks), then
the rest ("Later"). Sync and Build run as provided by the suite until their author code (scripts, drivers) moves.

Example: Ben writes an integration that pulls orders from a supplier's API into a staging table. On the Workspace, its test runs in a sandbox against a
recorded API and a fake table, with no network. On the Runner, the same code runs in a sandbox. It asks its `supplier` connection for each page, and
the connector runtime makes the request to the address the binding names. It then asks its `warehouse` connection to write each batch, and the connector runtime
writes the rows. Ben's code never holds the API key or the database password, and a request to any other address is refused and recorded.

**Why.** A sandboxed run has no network and sees only the folders its policy names, and every connection it makes goes through the connector
runtime. The limited files belong with the missing network: a run that can read the machine's folders could read a login or a key there, even with
no network to send it on. Together they guard against a malicious supply chain: a compromised package inside an integration cannot send data to
an address of its own choosing, fetch code, or read the service's secrets. The audit of hosted connections records which systems each run is meant
to reach, and an administrator can check it against the network and security logs of the machines: a connection those logs show and the audit
does not is a sign that something ran outside the sandbox.

**Isolation the suite does not write itself.** The suite uses isolation that others build, maintain and patch, and keeps its own part small: the
suite's code checks each request and fills in the options, and an established container platform enforces them ("The sandbox"). The suite does
not write or maintain kernel-level security code of its own.

**Earlier research.** The first spike compared the ways to isolate a process on Linux and Windows (Bubblewrap, MXC, AppContainers and others),
with its findings and the reasons for each option. It is kept in git at commit `0e65d0cc4`, in `planning/SANDBOX.md` of that commit.

## Terms

These words have one meaning in this subject. Where a word is already used elsewhere in the suite for something else, the table says so.

**Where code comes from**

| Term | Meaning |
| --- | --- |
| **author code** | Code a person or agent writes in a project: an integration's jobs, a Sync script, driver or metadata script, an app, a Build model's macros. |
| **suite code** | Code the suite ships: the engines (Sync, Build, the Store, the metadata reader, delivery, quality), the services and the shipped connectors. |

**The sandbox**

| Term | Meaning |
| --- | --- |
| **process sandbox** | The container the sandbox launcher starts for one run of author code, under a sandbox policy. Not the **browser sandbox** of an app's document (`docs/apps.md`), which is out of scope here. |
| **sandbox policy** | What one sandboxed process may use, in five parts: files, network, environment, account, limits. |
| **sandbox launcher** | The program that starts every process sandbox: the host service where the suite runs as containers, `dbdatakit-sandbox` otherwise. The Runner and the Workspace ask it for each run; it alone talks to the container platform and fills in every option of the container. |
| **container platform** | What runs the containers and enforces the sandbox policy: Docker or rootful Podman on Linux, with gVisor's `runsc` as a runtime an administrator can set, and the keeper's VM on Windows. |
| **sandbox account** | The unprivileged account a sandboxed process runs as inside its container, set by the sandbox launcher: never the service's own and never the launcher's, with no capabilities and no logins. |

**Connections**

| Term | Meaning |
| --- | --- |
| **connection API** | A stable, versioned API for one sort of system: database, documents, search, key-value, files, HTTP, directory, messages. Author code is written against a connection API, never a product's client. Example: the files connection API, version 1. |
| **connector** | A package of trusted code that implements one or more connection APIs for one product (SFTP, SQL Server, Azure Storage). A **shipped connector** comes with the suite; an **added connector** is one an administrator adds; an **isolated connector** (later) is an added connector run in a process sandbox of its own. Not Sync's **driver**, which keeps its name. |
| **connector runtime** | The trusted part of the Runner that loads connectors, holds the logins and carries out every call sandboxed code makes on a hosted connection. The **test connector runtime** is the Workspace's, which answers from connection fakes. |
| **hosted connection** | A connection the connector runtime opens for a slot; the author code holds only a connection handle. |
| **direct connection** | A connection the author code opens itself, with the login in its own process: how an allowed version's older slots work. |
| **connection handle**, **data handle** | References the connector runtime gives author code: to a connection, and to a query's result or a file. The data stays in the connector runtime unless the code reads it. |
| **runtime function** | An approved .NET assembly or WebAssembly module that runs inside the connector runtime, next to the data. |
| **outbound entry** | One `scheme://host[:port]`, used in three places: the **outbound list** (a service's own code, `DbDataKit.Outbound`), the **OS outbound rules** (programs a service starts) and the **sandbox host list** (a sandboxed process). |

**Testing**

| Term | Meaning |
| --- | --- |
| **connection fake** | A stand-in for one connection API in tests. An **HTTP recording** is one made from a real run; **generated HTTP responses** are one made from an API description. |
| **connection conformance suite** | The tests every connector of a connection API passes against real test servers. Not Transfer's conformance suite. |
| **trial run** | A successful run in a channel that is not production, used to check a version before it is promoted (CHANNELS, with the limited trial run of CHANNELS-3). |

**How code runs: the labels the console and the audit show**

| Label | Meaning |
| --- | --- |
| **Provided by the suite** | Suite code. In a Runner task it asks the Runner for the connection bound to its slot and gets it open (CONNECTIONS, "Direction"). |
| **Sandboxed** | Author code under a sandbox policy, reaching outside systems only through hosted connections. |
| **Unsandboxed (allowed)** | A version of author code an administrator allowed to run in its own process: the connection APIs are backed by the connectors directly, and anything else the code uses is unsupported but not blocked ("The job contract"). |
| **Added connector (trusted)** | A version of an added connector an administrator trusted to load in the connector runtime. |

**Three verbs**

- **approve:** a person with the Approver role vouches for a version's exact bytes (apps, PUBLISHING-3). Unchanged.
- **allow:** an administrator lets a version of author code run unsandboxed.
- **trust:** an administrator lets a version of an added connector load in the connector runtime.

## Tasks

The early version: a working sandbox for files, databases and HTTP. Authors test on the Workspace with no live system, and the same code runs
sandboxed on the Runner. What comes after it is in the open design "Later" below.

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| SANDBOX-6 | Testing on the Workspace: the test connector runtime answers the same operations from connection fakes (`FakeFileShare` for files, `RecordedHttp` for HTTP, a DuckDB database the test fills for databases). An integration's **Run tests** and a Sync script's **Test** (on generated rows) run in a process sandbox on the Workspace that may read the build folder and write its run's folder, with no network, no secrets and a time limit; the Runner runs that stand in for them today (CLI-8's test run, the Sync set's task `script-test`) are removed. On a machine with no container platform they follow `sandbox.missing` (`docs/sandbox.md`, "When no sandbox answers"), with no Runner to fall back on: at `refuse` the test is refused with a message naming the setting, and at `allow` it runs as before the sandbox, labelled Unsandboxed (allowed), with an audit row | CLI-8 | M | one job passes its test on the Workspace and its run on a Runner with no change to its code; with no launcher, a test is refused naming the setting, and at `allow` it runs, carries the label and has its audit row; a test or a script that opens a socket or reads outside its folders fails; the Workspace starts no Runner run for either |
| SANDBOX-7 | HTTP recordings from a trial run: with recording on, in a channel that is not production, each request and response is saved with secrets and sign-in headers removed; the run's page offers it to add to the draft | SANDBOX-6 | M | a test: the recording replays in a Workspace test and holds no secret or sign-in header |
| SANDBOX-8 | The files, database and HTTP connection conformance suites, run weekly and on demand: against testenv's `sftp`, `ftps`, `s3` and `azurite` profiles, the database engines, and a new profile with an HTTP test API that has a known OpenAPI description | none | M | every shipped connector passes its suite in the weekly job |
| SANDBOX-13 | Removing a package version's shared folder: the launcher takes a request that removes a folder under `shared` by its path, only from the account that shared it, and refuses while a run reads that folder. The Runner's package cleanup asks for it once a version is retired and no channel serves it. Under the plan CONTAINERS the launcher's requests are the host service's (`docs/host-service.md`, "Sandboxed runs"), so this request is one of its calls. Example: Ana retires `orders` 1.3.0; after its last run ends, the Runner asks the launcher to remove `packages/orders/1.3.0`, and the removal is audited | none | S | tests: another account's removal is refused; a removal while a run reads the folder is refused; a retired version's folder is gone after its last run and its audit row is written |
| SANDBOX-18 | Versions for the run's own services: the contract package `DbDataKit.Jobs.Api` (every service a job calls on the Runner, as interfaces, plain records, enums and plain exception classes in the namespace `DbDataKit.Jobs.Api`; `Shared/src/DbDataKit.Jobs.Api/README.md`) gets versions as SANDBOX-22 designs them. The services are already out of the job library; this task adds only the versions (owner, 2026-12-04) | SANDBOX-22 | M | a test job that references only the versioned contract packages and the connection APIs builds and runs on the Runner; the existing job tests pass unchanged |
| SANDBOX-19 | The in-process backing ("The job contract"): an Unsandboxed (allowed) job's connection-API slots are filled with the connectors directly (`DbDataKit.Connectors`), with the outbound list checked when each connection opens; today they are filled only with hosted handles | SANDBOX-18 | M | the same job passes sandboxed (hosted) and unsandboxed (in process) with no change to its code; an address off the list is refused in process too |
| SANDBOX-20 | The older direct clients (`ConnectionGrant`, `OutsideHttp`, the file clients) are marked unsupported for new jobs in their docs and by the code analyzers, as a warning; they keep working | SANDBOX-19 | S | an analyzer test: a job that uses one gets the warning naming the supported interface to use instead; existing jobs build unchanged |
| SANDBOX-22 | A versioning strategy for the job contract (the connection APIs and the run's services, their interfaces and the records they pass), brought to the owner as a design first: the open design "Versioning the job contract". Left for later and blocks no other task (owner, 2026-12-03) | none | S | the owner has approved the design; it is written into the APIs' docs and `docs/formats.json` lists the stable interfaces |
| SANDBOX-25 | polyglot-sql's pin, fetch script and folder move to the root of the repository, as DuckDB's are: `polyglot.pin`, `scripts/fetch-polyglot.sh` (and `.ps1`), and the folder `.polyglot/<rid>/`, in place of `DbDataBuild/scripts/polyglot.pin`, `DbDataBuild/scripts/fetch-native.sh` and `DbDataBuild/native/`, since `Shared/src/DbDataKit.Sql.Polyglot` serves Build and the Runner. The native cache action (`.github/actions/native-cache`), `scripts/check_native_cache.py`, Build's scripts, the Dockerfiles, the release jobs, `CLAUDE.md`'s build notes and the docs that name the old paths change in the same task | none | S | the Build, Runner and `DbDataKit.Sql.Polyglot` suites pass in CI with the library fetched from the new folder; `scripts/check_native_cache.py` names the new script; no file names the old paths |
| SANDBOX-26 | The manifest key `built_against.kit` is renamed `jobs` in place in `package/1` (`built_against: { dotnet: "10.0", jobs: "1", protocol: dbdatakit.runner.v1 }`), with its hash re-recorded in `docs/formats.json`. A manifest that still says `kit:` fails to load with a message naming the file and the new key, for example "manifest.yaml: `built_against.kit` is now `built_against.jobs`; build the package again with `package build`". The docs that show the key (`docs/integrations.md`, `DbDataBuild/docs/operations.md`, `Shared/src/DbDataKit.Runner.Abstractions/README.md`) and a new release note change with it | none | S | tests: a manifest with `jobs:` loads; one with `kit:` fails naming the file and `built_against.jobs`; `scripts/check_formats.py` passes with the new hash |
| SANDBOX-29 | gVisor and the Runner's socket: `install-gvisor.sh` registers `runsc` with `--host-uds=open`, so a sandboxed task under `runtime: runsc` can connect to the Runner's socket in its run folder (the only host socket it can see). gVisor stays optional. `docs/sandbox.md` says what the flag allows | none | S | a test in the gVisor CI leg (`gvisor` in `.github/workflows/_shared.yml`) runs a hosted task under `runsc`, and it reaches its slots and ends with its end message |
| SANDBOX-30 | The time limit of a sandboxed task: the launcher's default ceiling `limits.timeout_seconds` becomes 3600 seconds, the Runner's default time limit of a task. A task whose limit is over the ceiling is refused before it starts, in place of being lowered. The message names the service, the server it runs on and the setting with a path relative to that service's folders, never an absolute path, since a container's mounts make an absolute path misleading. Example: "Task `orders/prod/nightly-load` was not started: it allows itself 2 hours (`timeout: 2h`), but the sandbox launcher (`dbdatakit-sandbox`) on `runner-01` stops any run after 1 hour. Lower the task's `timeout`, or raise `limits.timeout_seconds` to at least 7200 in `sandbox.yaml` in the launcher's settings folder." Under the plan CONTAINERS the ceiling is the host service's setting and the message names it. `docs/sandbox.md` and `docs/integrations.md` ("How a package runs") change with it | none | S | tests: with the defaults, a task with `timeout: 2h` is refused with that message and never starts; a task with `timeout: 45m` runs; the launcher's default ceiling is 3600 |
| SANDBOX-31 | An HTTP connection's host lists become address patterns, and redirects are checked (owner, 2026-12-04; not urgent, for a clear and consistent rule). Every entry of `hosts.extra` is a full address pattern with a scheme, a host that may hold a wildcard, an optional port and an optional path, for example `https://files.vendor-cdn.net/exports/*` or `https://*.blob.core.windows.net/*`; `deny` and `sign_in` take the same form, so one entry reads the same in each list. A bare host name is refused when the file is loaded, naming the entry and the form to write. The rule that another host must use `https` unless the endpoint is plain `http` goes, as each entry says its own scheme. Every redirect an API answers with is checked against the lists before it is followed, the same as a request the job sends; a redirect off the lists is refused with the code the request would get, and the sign-in is never carried to a host that does not get it. Whoever edits the connection in the console writes its lists. It builds on the host lists that are built (`docs/integrations.md`, "Which hosts an HTTP connection may reach") | none | S | tests: an entry with a scheme, a wildcard host, a port and a path allows only matching addresses; a bare host name fails to load naming the entry; a redirect from the endpoint to an unlisted host is refused before it is followed and one to a listed host is followed with the sign-in only where the lists give it; the console's connection screen shows the patterns |
| SANDBOX-32 | Bun's licence in every package that carries Bun (the Workspace's today): the release job takes Bun's licence file from the pinned release's tag, checks it against a hash recorded beside `bun.pin` as it checks the archive, and puts it in `bun/` beside the program; the package's third-party notices gain a line naming Bun (MIT) and the JavaScriptCore it includes (LGPL 2), with where its source is published. What the LGPL asks of a redistributed program that includes it is checked when the task is built, and anything more it asks is added (owner, 2026-12-04) | none | S | a test of the release job's output finds Bun's licence file in `bun/` with the recorded hash and the notices line in the Workspace's package |
| SANDBOX-33 | The Runner records each open HTTP connection it gives a task that runs Unsandboxed (allowed): when it hands out the grant of a slot whose connection is open (`hosts.extra: ["*"]`), it writes an entry in its audit and a line on the run naming the task, the version, the slot and the connection, whether `connections.allow_any_host` is on or off (owner, 2026-12-04). It stays until the `any-host` allowance of the open design "Allowances and the generic connection" replaces the setting. Example: Ben's allowed `scraper@3` opens its `web` slot on a Runner without `allow_any_host`; the run goes ahead, and its page and the Runner's audit show that it was given the open connection `web` | none | S | tests: an unsandboxed task given an open connection leaves one audit entry and one line on its run, with the setting on and with it off; a task given a connection that lists its hosts leaves neither |

## What exists today

- **App builds on the Workspace:** Bun runs in a container of the sandbox launcher, with no network and only the build's own folder, the pinned
  Bun and the package store (`docs/apps.md`). Where no launcher answers and `sandbox.missing` is `allow`, Bun runs as before: in a network
  namespace with no route and a cleared environment on Linux, as the server's own user, labelled Unsandboxed (allowed).
  The Workspace's app builds run the pinned Bun from its image (`docs/apps.md`).
- **Author SQL in DuckDB** (Build models, model tests, sample and seed queries): contained by DuckDB's own settings, with no process sandbox and no
  SANDBOX step: external access and extensions off, file reads limited to the folders the feature names (`allowed_directories`), the settings
  locked (`lock_configuration`), and no login or address of a target. A process sandbox would guard only against a fault in DuckDB itself, which
  is not worth a container per query.
- **The outbound list (`DbDataKit.Outbound`):** the destinations a service's own code may connect to. Programs the service starts can ignore it.
- **Runner tasks:** a task of code the suite ships runs in a process of its own, with memory and CPU limits (`DbDataKit.Runner.Limits`), and can
  reach anything the Runner's host can. A task of author code that declares the capability `hosted-connections` runs in a container of the
  sandbox launcher with the task host inside it, no network, no login and only its folders, and reaches the Runner through a socket in its run
  folder; any other version of author code runs in a process of its own only when an administrator allowed it (`run_without_sandbox` of the
  channel's binding of the package, by version), labelled and audited (`docs/integrations.md`, "How a package runs"). On Windows the task
  runs in the keeper's VM as on Linux.
- **Hosted connections on the Runner:** a job's slot typed `IFilesConnection`, `IDatabaseConnection` or `IHttpConnection` opens as a handle the
  Runner's connector runtime serves over the runner protocol (`DbDataKit.Runner.Connectors`, `docs/integrations.md`, "Hosted connections"). The
  runtime holds the login, checks every call against the binding and the outbound list, traces it and audits it. An HTTP connection reaches the
  hosts its `hosts:` section lists and signs in only to the marked ones (`docs/integrations.md`, "Which hosts an HTTP connection may reach").
- **Direct connections in an allowed version:** a job opens a slot of the older kind (`ConnectionGrant`, `OutsideHttp`, `object`). The task host
  asks the Runner (`ResolveConnection`), receives the address and the login, and opens the connection inside the task's own process. The
  author's code and the password are in the same process, and an executable task can be given its login in environment variables. A sandboxed
  task is refused `ResolveConnection` and given no login variable.
- **Sync's drivers and scripts:** YAML and compiled drivers, `driver.csx` and metadata scripts load from NuGet packages and run inside the Sync
  engine's process, which holds the source's and target's logins. This moves with CONNECTIONS ("Direction"), where the Runner opens the engine's
  connections.
- **Test doubles:** `RecordedHttp` (format `http-recording/1`) and `FakeFileShare` in `DbDataKit.Jobs.Testing`.
- **The run's services as a contract package:** `DbDataKit.Jobs.Api` (namespace `DbDataKit.Jobs.Api`) holds every service a job calls on the
  Runner: `IRun` with steps, units, counts, status, the answer, refused records and saving progress, the step calls and `IPayload`, the file
  ledger, the inbox, the work queue, the tracking copy and the quality results, with their records and the exceptions a job sees. It references
  only the framework, `Microsoft.Extensions.Logging.Abstractions` and the connection APIs, and has no versions yet; `DbDataKit.Jobs` implements it.
- **Connection APIs, version 1:** `files/1`, `database/1` and `http/1` are contract packages (`DbDataKit.Connections.Api` and its `.Files`,
  `.Database` and `.Http` packages) that reference nothing else of the suite. The shipped connectors in `DbDataKit.Connectors` implement them over
  the clients above: the file stores of `Connections.Files`, the database providers with Transfer's write gate and bulk writers, and the `DbDataKit.Jobs` library's HTTP
  client with `Connections.Http`'s sign-ins. The Runner's connector runtime calls them for a job's hosted connections.
- **A script's Test:** builds and stages the whole Sync set on a Runner, in the channel the Scripts tab presets.

## Scenarios

Each scenario says what code runs, where it runs, and what it may reach. "Today" says how it runs now; the designs below say where it goes.

1. **Build tools on the Workspace.** `dotnet restore` and `dotnet build` for integrations and compiled drivers, and `bun install` and `bun build` for
   apps. They read the draft's copy and write its build folder. They reach only the package sources (the NuGet feeds, npm or the vendored app store),
   with those sources' own credentials and no others.
   Today: Bun runs in a container of the sandbox launcher (a network namespace on Linux at `sandbox.missing: allow` when no launcher answers).
   `dotnet` runs with the server's own access.
2. **Git on the Workspace.** Clone, fetch and push a project's workspace. Git reaches the project's remotes only, with the remote's own credential and
   no others.
   Today: git runs with the server's own access. The Workspace's own code, such as its push of a draft (libgit2, in its process), connects only to
   the destinations of its outbound list. The list is `outbound:` of the Workspace's `workspace.yaml` in the console's central configuration repository
   (`OutboundSettings.RefuseInFile` stops a start whose `server.yaml` still has an `outbound:` line).
3. **Develop, test and debug on the Workspace.** An integration's tests, a Sync script's Test, a Sync driver or metadata script, and a data model's build
   and tests. These run in a sandbox with no network, no real source or target, and no secrets. They reach fakes, recorded or generated responses,
   sample data and DuckDB through hosted connections.
   Today: a data model's tests run in DuckDB with external access off. A script's Test stages the Sync set on a Runner. An integration's tests run in
   a child process with the server's access.
4. **Integrations on the Runner.** An integration's tasks, which are the author's code, run sandboxed. They reach outside systems only through hosted
   connections bound in the run's channel, with the connector runtime enforcing the outbound list. Bulk work runs as a runtime function in the connector runtime.
   Today: built for tasks that declare `hosted-connections`; other versions run only when allowed.
5. **Our own engines on the Runner.** Sync, Build, the Store, the metadata reader, delivery and quality. This is suite code, under the Runner's
   limits. In a Runner task it asks the Runner for the connection bound to its slot and gets it open (CONNECTIONS, "Direction"). Their
   author-supplied pieces move to the sandbox later: Sync's scripts and drivers, and a Build model's macros if it gains any.
   Today: the engines open their own connections, with Sync's scripts and drivers inside the engine's process; this moves with CONNECTIONS.
6. **Connectors.** The code that implements a hosted connection: the SFTP client, the HTTP client and each database's client. A shipped connector
   runs in the connector runtime. A version of an added connector runs there when an administrator trusts that version. Built and tested as the
   open design "Building and testing connectors" says, not inside a sandbox.
7. **Services that call out for themselves.** The Gateway's report catalog reads, model providers for agents, and the console's delivery. This is our
   code in a service process, limited by the service's outbound list. Whether PLUGINS' plugins run sandboxed is that subject's to decide; the sandbox
   library is open to it.
8. **Apps in the browser.** Already contained by the Gateway's content security policy. Out of scope here.

## The sandbox

The sandbox launcher and its policy are built (`docs/sandbox.md`). Every caller writes the same sandbox policy:

- **files:** the run's own folder, which it may write, and the read-only folders the request names. Nothing else of the host is visible.
- **network:** none. A sandbox host list is for later ("Later").
- **environment:** cleared, plus the variables the caller names.
- **identity:** the sandbox account, never the service's own, with no capabilities, no logins and no access to the service's secret store.
- **limits:** memory, CPU, process count and wall time, each under a ceiling the administrator sets, enforced by the container platform.

Each run gets a fresh container, removed when the run ends (`docs/sandbox.md`, "The container"). Where the services run as containers, the host
service starts the runs (`docs/host-service.md`, "Sandboxed runs"). Where no container platform answers, `sandbox.missing` decides
(`docs/sandbox.md`, "When no sandbox answers"). Today that covers a Linux machine without Docker or Podman. On Windows the suite runs in the
keeper's VM, and wslc is parked (`planning/PARKED.md`, "wslc, paused until Microsoft releases a stable version"). The comparisons behind these
choices (socket proxies, folders and volumes, gVisor's releases, start times, warm containers, Bubblewrap and MXC) are in the history of this file,
at commit 8078932be.

## The job contract

Everything an integration job needs from the Runner and from the outside systems it is bound to goes through versioned interfaces: the connection
APIs (files, database, HTTP), and the run's own services (progress, steps, logs, the work queue, tracking). These calls are supported. Each interface
has three implementations, chosen by how the job runs, with no change to the job's code:

- **Sandboxed:** hosted. Each call goes over the runner protocol to the connector runtime, which opens the connection, checks the call, traces it and
  audits it.
- **Unsandboxed (allowed):** in process. The same interfaces are backed by the connectors directly, checked against the outbound list when each
  connection opens. The job may also use anything else: NuGet packages, system libraries, its own network or file access, and our older direct
  clients (`ConnectionGrant`, `OutsideHttp`, the file clients). Those calls are unsupported but not blocked. An administrator allows each version on
  purpose, and the console and the audit label it.
- **In a job's tests on the Workspace:** fakes, recordings and generated responses for every connection (SANDBOX-6). A test is not a run: nothing in
  it reaches a real system.

**Who holds a login.** The Runner resolves every login. A sandboxed task never holds one. The process of an allowed (unsandboxed) task may hold the
logins of the slots it is bound to, and a version with the `secrets` allowance may receive the values its generic connections name, in its own memory
or through the Runner's API from its task ("Allowances and the generic connection"). That is the trusted path: intended, never the default, and the
audit labels each such run.

A run is always real. A run in a test channel is a real, end-to-end run against that channel's own connections; it uses recorded, faked or generated
data only if a connection in that channel is bound to such a source, which is not built.

## Hosted connections

Hosted connections are built for files, databases and HTTP, version 1 (`docs/integrations.md`, "Hosted connections", and "What exists today"
above). A project holds slots, a channel's binding names the connection that fills each slot, and the Runner opens it (CONNECTIONS, "Direction").
Author code holds a connection handle, and the connector runtime carries out each call: it checks the call against the binding and the outbound
list, traces it and records it in the audit. A .NET job reaches it through the runner protocol, which carries the operations of each connection API;
`Slots.Warehouse.OpenAsync` returns a connection handle. An unsandboxed job reaches the same connection APIs in its own process ("The job
contract").

**What a slot may do.** The access a slot needs, such as which tables and kinds of statement or which HTTP operations, belongs to the slot
(CONNECTIONS, "Direction"), and the connector runtime checks each call against it before the call reaches the system.

What comes after files, databases and HTTP is in the open designs "Hosted connections, later", "Testing without live systems" and "Building and
testing connectors".

## Moving to the rule, and the escape hatches

**Order of the work.** The early version is the sandbox, the three connection APIs, the connector runtime and sandboxed integrations on the Runner,
which are built, and testing on the Workspace, which the tasks above add. Everything after it is in the open design "Later".

**How code is labelled. None of the labels is a deprecation.** Every piece of code that runs shows how it runs, on the package's page, the run's page
and the Runner's Packages screen:

- **Provided by the suite:** our own engines and built-in packages (Sync, Build, the Store, the metadata reader, delivery). In a Runner task they
  ask the Runner for the connections bound to their slots (CONNECTIONS, "Direction"). They are shown as native to the suite, with no added risk shown.
- **Sandboxed:** author code that follows the rule.
- **Unsandboxed (allowed):** a version of author code an administrator allowed to run outside the rule. Fully supported and not on a path to removal. Shown as
  carrying more risk, with who allowed it, when, and what it can reach (direct connections, the network, the disk). A new version published to the
  Runner starts sandboxed unless the administrator allows that version too.
- **Added connector (trusted):** a version of an added connector that an administrator trusted to run in the connector runtime. Flagged as
  carrying more risk on the kind's page and on every run that used it, with who trusted it, when, its publisher and signature, and whether it passed
  its connection API's conformance suite.

The audit records each allowance or trust and each run that used it.

Example: after the upgrade, Ben's existing SFTP integration shows "Unsandboxed (allowed): opens its own connections; allowed by Ana on 2026-12-03". It keeps
running that way for as long as Ana leaves that version allowed. A run that used an added connector shows "Uses 1 added connector: `supplier-files`
1.4.0, trusted to run in the connector runtime by Ana on 2026-12-05, conformance passed". When 1.5.0 is added, the connector's page shows it waiting for an
administrator's trust, and runs keep using 1.4.0. A Sync replication shows "Provided by the suite".

**How it fits CI.** SANDBOX adds no workflow that runs on every pull request.

- **On a pull request:** only the tests of the projects the change touches: a connection API's unit tests, the sandbox library's tests on Linux.
- **Weekly, and on demand before a stable release:** each connection conformance suite against its test-server containers; the sandbox launcher on
  Linux; the hostile-job tests (a job that tries to reach the network, the disk and the protocol's other calls from inside the sandbox).
- **By hand or on a schedule against a real account:** systems a container can't stand in for (SMB with Kerberos, Entra ID, cloud storage).

Which jobs run when is set by CI.

## Open designs

### Later

What the early version leaves out, each to be worked out and split into tasks when it is next. The designs are in the sections above and the
open designs below.

- **More connection APIs:** documents, search, key-value, directory, messages, each with its connectors, connection fake and conformance suite.
- **Writes over a Flight SQL connection:** a hosted `database/1` connection to a Flight SQL server reads only today (`ExecuteAsync` and
  `WriteAsync` fail with `engine-read-only`, `Shared/src/DbDataKit.Connectors/README.md`, "Databases"). When a job needs to write to a Flight SQL
  server, Flight SQL's update calls (`CommandStatementUpdate`, a prepared statement's update, and ingest for `WriteAsync`) are added
  to `DbDataKit.Connections.FlightSql`, so a server that accepts writes takes statements and batched inserts through the write gate as the other
  engines do.
- **Added connectors:** a connector package's manifest, trusting a specific version, the label and the audit (the open design "Building and
  testing connectors"); then isolated connectors.
- **Finer control:** a sandbox host list (needed only if CLI-8 keeps running `dotnet` for a compiled integration, whose restore would reach only the
  package sources); per-table and per-schema database limits and row and time limits; OpenAPI's named operations and schema checks, generated HTTP
  responses, GraphQL, OData, gRPC and SOAP profiles.
- **Saying what a request really does, whatever its verb.** An administrator can set rules on each HTTP connection, by verb and path, that say
  whether a request reads or writes. Examples: `POST /search` reads, and `GET /orders/*/cancel` writes. The rules live with the connection, so a
  developer's job needs no approval of its own. Read-only bindings, dry runs, the audit and the console all use the declared effect rather than the
  verb, and the audit shows both.
- **Bulk data in the connector runtime:** copies from one slot to another (rows, files, rows to a file and back) without entering the sandbox;
  runtime functions as approved, signed .NET assemblies (after PUBLISHING-3) and then WebAssembly modules.
- **Sync's author code** in a replication's run: its C# scripts, YAML and compiled drivers and metadata scripts in a process sandbox, and whether its
  drivers become connectors.
- **Rootless Docker or Podman:** the launcher drives an engine that runs under the launcher's own account, so no daemon runs as root and an escape
  from the engine lands in that account. It needs cgroup v2 with delegated controllers for the limits, subordinate ids, user namespaces allowed
  for the engine, and an engine and image store kept per account (`docs/sandbox.md`, "Install it": rootless Podman on cgroup v1 ignores a run's limits).
- **Warm containers reused for runs of the same package version**, only if measurements show that start time matters for a kind of work.
- **Kubernetes Jobs as a second container platform:** the launcher starts each run as a Job in a cluster, for installs that run the suite there.
- **Bubblewrap directly**, for installs with no container platform, if it is ever wanted (the comparison is in this file's history, at commit
  8078932be).
- **WebAssembly** for runtime functions and integrations in languages other than C# (the open design "Hosted connections, later").
- **The network:** the outbound designs from TRUSTZONES below.
- **App code on the Gateway:** the child processes APPHOSTING-7 starts for app code run in a process sandbox, as author code.
- **The designs already open below:** one SQL dialect everywhere, a shared data shape (in "Hosted connections, later").

### Versioning the job contract

SANDBOX-22 brings this to the owner as a design first. It says how a version of the job contract (the connection APIs and the run's services, their
interfaces and the records they pass) is numbered and frozen, as `docs/formats.json` does for formats; what change is allowed within a version
(adding a member with a default, adding a record field) and what needs a new version; how two versions co-exist in one Runner and in one job
(side-by-side interface packages, or an old version served through the new one); how a package says which versions it was built against; and how
the Runner refuses one it cannot serve. The goal: once an interface is stable and supported, moving to a new version is simple and safe.

The design weighs at least these options, each with its cost to the suite's maintainers and to package authors:

- **One package per API**, with side-by-side packages for each major version and shims from an old version to the new.
- **One package holding every version** in V1/V2 namespaces or suffixes, where a new version may extend the old interface, a SemVer major release
  drops versions no longer supported, and separate shim packages keep the old ones working for a short migration.

Until it is designed, the job contract stays interfaces and plain record classes in standalone projects (`.csproj`) with minimal dependencies,
apart from the implementations, so the design costs at most minor rework (owner, 2026-12-03).

### Hosted connections, later

Files, databases and HTTP are built ("Hosted connections"). This design keeps what comes after them.

**Connectors come from packages, the way Sync's drivers do.** A connector is a NuGet package with a manifest naming the connector, the connection
APIs it implements, its settings, and the version of each connection API it was built against. The connector runtime pulls the packages a run's
bindings need, as Sync restores a driver's libraries today. A shipped connector is trusted. A version of an added connector is not loaded until an
administrator trusts that version (the open design "Building and testing connectors").

**One stable connection API for each sort of system, versioned.** An integration is written against a connection API, never against a particular
product's client:

| Connection API | Operations | Connectors |
| --- | --- | --- |
| database | run a query, stream rows, write a batch, run a statement, read the catalog | SQL Server, PostgreSQL, MySQL, Oracle, DuckDB, Flight SQL, ODBC |
| documents | get, put, query by filter, stream | Cosmos DB, MongoDB, Elasticsearch and OpenSearch indexes |
| search | query with relevance | Elasticsearch, OpenSearch, Azure AI Search |
| key-value | get, put, delete, list by prefix | Redis, Azure Table, DynamoDB, a table used as a store |
| files | list, read, write without leaving a partial file, move, delete | SFTP, FTPS, SMB, S3, Azure Blob, local folder |
| HTTP | send a request; page through results; respect rate limits and `Retry-After` | any API, with its sign-in |
| directory | look up a person or group, list members, find by attribute, read a manager chain; create a user, set an attribute, add to a group | LDAP and Active Directory, Entra ID through Microsoft Graph, SCIM |
| messages (later) | send, receive, acknowledge | queues, Kafka, Service Bus, SQS, email |

A connection API changes only by a new version. A package built against version 1 keeps working while version 2 exists.

An `odbc` connection with an `odbc_proxy` section is routed by the Runner; the connector does not know the proxy is there (CONNECTIONS, "Direction").

**A connector may implement several connection APIs.** One sign-in to one service can offer several: `azure-storage` offers files (Blob), key-value (Table) and
messages (Queue); `cosmos` offers documents, or MongoDB documents when the account uses that API; Snowflake offers a database, file stages and HTTP.
The connector's manifest lists what it offers. A slot names the connection API it uses, so one connection can serve several slots: a job's `uploads` slot uses
Azure Storage's files connection API, and its `checkpoints` slot uses its key-value connection API, with one sign-in and one binding.

**API description profiles and finer access.** An HTTP slot may later carry a description of its API (OpenAPI, then GraphQL, OData, gRPC and
SOAP) that limits it to named operations, and a database slot per-table access and row and time limits ("Later", "Finer control"). Example: a
`crm` slot that allows only `query Orders` and `mutation MarkExported` has `mutation DeleteCustomer` refused before it leaves the connector runtime.

**Results are data handles.** A query's result and a file are data handles held by the connector runtime. They are not data sent to the job. The job reads rows or bytes
through a handle only when its own code needs to look at them. Otherwise it passes the handle on, and the data stays in the connector runtime.

**Bulk data.**

- **Copy in the connector runtime:** a job that moves data from one slot to another passes a data handle and lets the connector runtime do the work, so the data never enters the
  sandbox.
  - Rows: `warehouse.WriteFrom(erp.Query("select * from orders where changed > @since"))`. Transfer's writers do the copy.
  - Files: `archive.Write("2026/11/orders.csv", inbox.Open("orders.csv"))` copies a file from an SFTP folder to Azure Blob, streamed by the connector runtime.
  - Rows to a file, or a file to rows: `archive.Write("orders.parquet", erp.Query(...).As(Parquet))` and
    `warehouse.WriteFrom(inbox.Open("orders.csv").As(Csv))`. These use the `DbDataKit.Jobs` library's formats in the connector runtime.
- **Streams:** when the job's code has to read the data, rows cross into the sandbox as Arrow record batches and bytes as chunks, over the protocol's
  socket, in both directions.
- **Runtime functions:** for work that has to see every row or byte but shouldn't pull it into the sandbox (a transform, a hash, a validation), the
  job names a function that runs inside the connector runtime next to the data. The function is a version of a .NET assembly an administrator has approved and
  signed, or a WebAssembly module.

Example: Ben's job lists the files in the supplier's SFTP folder. For each new file, it copies the file to the archive and loads it into the staging
table, passing handles both times. It reads only the first line itself, to check the header. The file's contents never enter the sandbox.

**WebAssembly (low priority).** A second way to run runtime functions and integrations written in languages with good WebAssembly support
(Rust, Go, JavaScript, Python). It runs inside the connector runtime through a WebAssembly runtime such as Wasmtime, with the connection APIs
declared as a WIT interface and called directly. C# stays on the process sandbox: C# compiled to WebAssembly is experimental, and a Roslyn script
would need the .NET runtime itself compiled to WebAssembly. Without a worker process, an escape from the WebAssembly runtime lands next to the
connector runtime's logins, so the WebAssembly runtime may run in a worker process that holds only the run's bindings.

**Open design: one SQL dialect everywhere (future, not high priority).** A supported option for every database binding: the author writes queries in
one dialect (DuckDB, as Build models are written) and the connector runtime translates them for the engine, for consistency and tighter control of reads and writes.

**Open design: a shared data shape (needs more design and a review before any task).** One description of a data shape for every connection API: columns or
fields with canonical types (`DbDataKit.Dialect`), nullability and keys, nested fields for documents; attached to a slot's result, a table, a file's
layout, an HTTP body or a document collection; imported from a database catalog (`catalog-cache/2`), JSON Schema, OpenAPI or a Parquet file's schema.
Arrow's schema as the in-memory form; one file format registered in `docs/formats.json`. It would give typed handles, checks in the connector runtime before a write,
generated fakes, and lineage and contracts. Related: SAMPLEDATA, DATAQUALITY, the Runner's contracts.

### Testing without live systems

The design of SANDBOX-6 and SANDBOX-7. `FakeFileShare` and `RecordedHttp` are built (`DbDataKit.Jobs.Testing`); the rest is not.

**The same API, a test connector runtime.** On the Workspace, an integration's test runs in the sandbox exactly as it runs on the Runner, and its slots are bound to
connection fakes in the test connector runtime. The job's code is the same: `Slots.Supplier`, `Slots.Warehouse` and the handles they return behave as on the Runner. Only the
connector runtime behind them answers differently. No network, no real source or target, no secrets.

**A connection fake for each connection API.**

| Connection API | Connection fake |
| --- | --- |
| database | a DuckDB database the test fills: sample rows, or rows built from the table's data shape. A query written for SQL Server runs against it through the connector runtime's dialect translation, or the test supplies the rows a named query returns. |
| documents, key-value, search | an in-memory store the test fills. |
| files | `FakeFileShare` (built): a folder the test fills, with the same list, read and write behaviour as SFTP or S3, including a file that appears while the job runs. |
| HTTP | recorded responses (`RecordedHttp`, format `http-recording/1`, built), or responses generated from the binding's OpenAPI document: each operation answers with an example or a value built from its schema, and a test can pin particular answers. |
| directory | a set of people and groups the test lists. |

**Where recordings come from.** The Workspace cannot reach a live system, so a recording is made on a Runner. A run in a non-production channel with
recording on writes each request and response, with secrets and sign-in headers removed. The author pulls the recording into the draft as a test file.

Example: Ben runs his supplier integration once in `dev` with recording on. The run's page offers the recording, and Ben adds it to his project as
`tests/orders-page-1.http-recording`. His test then replays it on the Workspace, with no network.

**What a test checks.** Besides the job's own assertions, the test connector runtime records every operation, as the real one does. A test can assert which rows
the job wrote, which files it copied, which requests it sent; that it touched nothing outside its slots; and that it read no data it didn't need to (a
handle passed on instead of read).

**Debugging.** An author steps through a job's test on the Workspace screens or in their own editor. The sandbox allows a debugger to attach to the
test's process; the policy for a debug run is the same as for a test, plus the debugger's port on the loopback.

**Sample data.** Rows, documents and files built from a data shape are SAMPLEDATA's. This subject uses them as one source of fake data.

**Limits of a fake.** A fake shows that the job's logic is right, not that the real system behaves as recorded. The connectors' own tests cover
the real systems. A run in a non-production channel on a Runner covers the job against them.

### Building and testing connectors

The design of SANDBOX-8, and of added connectors ("Later").

A connector is trusted code that runs in the connector runtime with real logins. It is never sandboxed, so it is held to a higher bar than an integration: it
is tested against real systems before it ships or is trusted.

**One connection conformance suite per connection API.** Each connection API has a suite every connector of it must pass. The suites live in `Shared/tests`, as Transfer's
conformance suite does today.

- **Every operation does what the API says:** list, read, write without leaving a partial file, page, retry, stream, and resume after a dropped
  connection.
- **Failures are classified the same way:** a wrong password, an unreachable host, a timeout, a missing file, a refused statement.
- **Security checks:** a call outside the binding is refused; an address off the outbound list is refused; no secret appears in a log, a trace, an error
  message or the data sent to the sandbox; a host key or certificate that doesn't match its pin is refused.

Example: the files suite runs against the SFTP kind and the S3 kind alike. It writes a 2 GB file and kills the connection halfway, then checks that no
partial file is left, that the retry finishes, and that the trace shows both attempts.

**Test servers in containers.** The suites run against real servers started from container setups in `testenv`, one profile per system, as the
database engines are today: an SFTP server, an S3-compatible store, an HTTP API with a known OpenAPI description, an LDAP directory, a document store, a
key-value store. They run weekly and on demand (the section on CI). As a later goal, an author developing a new kind starts the same containers on
their own machine with one command.

**Systems a container cannot stand in for.** Windows SMB with Kerberos, Entra ID, and a cloud provider's own storage are tested on a real host or
account, by hand or in a scheduled job, and the kind says which of its claims are proven that way.

A connection's Test runs on the Runner through the slot it is bound to, with the bound login (CONNECTIONS).

**Trusting an added connector.** An added connector is not loaded until an administrator trusts a specific version of it.

- **What the administrator sees:** the package, its publisher, its signature, the connection APIs it implements, and whether that version passed the connection API's
  conformance suite (the suite runs on the Workspace against the test-server containers).
- **Where it runs:** an administrator chooses to trust a specific version of an added connector to run in the connector runtime, as a shipped connector does. A new
  version is not loaded until an administrator trusts that version too; until then, bindings keep using the version already trusted. The kind is
  flagged wherever it is used. This is the first version of the feature.
- **Later:** an added connector can run as an isolated connector: a separate process under the sandbox, holding only the logins of the connections
  bound to that connector and reaching only the addresses those bindings name. Trusting a version to run in the connector runtime stays available as the administrator's
  choice.
- **Unproven:** a version that hasn't passed the suite can still be trusted; the console labels it as unproven.
- The trust is recorded in the audit.

### Allowances and the generic connection

This is the trusted path: intended features, never the default. A version an administrator allowed may receive the secrets and connections its
bindings and allowances name, in its own memory when it runs unsandboxed, or through the Runner's API from its task. The audit labels each such run.
Worked out with the owner on 2026-12-03; not split into tasks yet. It depends on OPENBAO, which keeps the values a generic connection hands over.
"Allowance" is this design's word, so it does not collide with TRUST's policy, which says which trusted suite peers may call what.

- **Isolation and allowances are separate.** Isolation is where a run runs, sandboxed or not. An allowance is what an administrator allowed a
  package version to receive or do, given per version, labelled on the version's row and in the run, and audited. The first allowances are
  `secrets` (the version may be bound to a generic connection, or later to a key or certificate it holds itself) and `unsandboxed`, given per
  binding in each channel, which is the field `run_without_sandbox` of the binding in the server's `bindings.yaml` today. `any-host` may follow.
- **A package names the allowances it needs** in its manifest (`allowances: [secrets]`, or a capability label while `package/1` is frozen, as
  `hosted-connections` is). An administrator can allow only what a version asks for, and the Packages screen shows a waiting version with what it
  asks for. A run that needs an allowance its version was not given is refused before it starts, naming the allowance and the screen. Whether an
  allowance carries over to a new version is open.
- **`any-host`** (owner, 2026-12-03): a task asks for it to use an open HTTP connection (`hosts.extra: ["*"]`). The Runner's setting then takes
  `always`, `never` or `granted` (only for a task whose version was given `any-host`). Until then SANDBOX-33 records each open connection given to
  an unsandboxed task.
- **A version with `secrets` can still run sandboxed.** It receives the generic connection's values inside its container, so it need not leave
  the sandbox to get a signing key or an API key for a third-party library.
- **The generic connection** (`kind: generic` in `connection/2`, name to be decided) is for a task that connects with a third-party library and no
  connection API. It has free `properties`, any of them a `vault:` reference the Runner resolves (OPENBAO), and endpoint properties
  `endpoint: { type, host, port, uri }` that the task gives its library, so changing them in the console moves the job. The Runner checks the host
  and port against the outbound list before it hands the connection over, and audits the destination with each handout (run, slot, property
  names, never values). It goes only to a version with `secrets`. The console labels it "Gives secrets to the task" and warns when it is saved and
  bound, and a Runner setting decides whether generic connections may be used at all.
- **Overlaps to reuse:** the `vault:` references (OPENBAO) and the secret slots of `connection/2` (`ConnectionSecretSlots`), the field
  `run_without_sandbox`, the trusted versions of ACTIONS and PUBLISHING-3 and the trusted added connectors of this subject, which should share one
  meaning of an administrator's allowance.
- **Still open:** the kind's name; whether a signing key or certificate also gets a hosted operation (sign, decrypt, attach) for versions with
  no `secrets` allowance; how the allowances are versioned and shown on the Packages screen; and which subject owns them if ACTIONS and PUBLISHING
  use them too.

### An administrator's override for a statement the parse refuses

On a read-only binding, a statement passes only when both the word check and polyglot-sql's parse say it reads
(`Shared/src/DbDataKit.Sql.Polyglot/README.md`). The parse refuses some statements the word check allowed: one it cannot classify
(PostgreSQL's `table orders`, read as a column named `table`), one that takes a row lock (`select * from orders for share`), and one it cannot
parse (SQL Server's `select 1 begin tran`). The job's author can usually write the same read another way (`select * from orders`).

**Open questions.** Whether an administrator may let such a statement through on a read-only binding: for one statement text, for one task or
package version, or for one binding; who may allow it and how it is labelled and audited; and whether a row lock (which blocks writers) may ever be
allowed on a read-only binding, or only a statement the parse could not classify.

### Shared ground with PLUGINS, PUBLISHING and the Runner

PLUGINS plans an SDK of contract packages, a plugin manifest and loading plugins at run time. Four parts of this subject meet it.

- **Connection APIs are SDK contracts.** PLUGINS' SDK already names a connections contract (`connection/1`, `DbDataKit.Connections.Abstractions`).
  The connection APIs (`DbDataKit.Connections.Api` and its `.Files`, `.Database` and `.Http` packages) are contract packages that depend on nothing
  else of the suite, so they become part of the SDK unchanged and are versioned by its rules.
- **An added connector is a plugin.** A connector package and a plugin are both a NuGet package with a manifest, so an added connector is a plugin
  whose one part is a connector, with PLUGINS' manifest format. Shipped connectors in the early version are compiled in and have no manifest.
- **A load context is not a sandbox.** PLUGINS isolates a plugin in a .NET load context, as the task host does for each package. A load context
  keeps versions apart; it does not contain code. Code that must be contained runs in a process sandbox or as an isolated connector.
- **One set of verbs for approval.** **Approve**, **allow** and **trust** mean what the section "Terms" says, in PLUGINS (its open question of who
  signs a third-party plugin) and PUBLISHING (PUBLISHING-3's approver) as here: an administrator trusts a version of a plugin to load, as of an added
  connector.

### From TRUSTZONES: outbound rules

These open designs came from TRUSTZONES. They belong with the sandbox's outbound entries: one description of an outbound entry serves the outbound list of
a service's own code, the operating system's rules for the programs a service starts, and a sandbox host list.

#### Outbound rules applied by the operating system

**What.** Each service's outbound list (`DbDataKit.Outbound`) is applied as rules the service cannot get around. The rules cover programs the
service starts (git, `dotnet restore`, npm), which the library cannot see. On Docker this is built as the gateway network (`docs/host-service.md`,
"The gateway network").

**Why.** The outbound list stops our own code. Only the operating system or the container platform stops a program that ignores it. The rules are also a
partial mitigation of supply chain attacks: a compromised package or build tool running in a service cannot send data to, or fetch code from, an
address that is not on the list.

**Open questions.**

- Podman: its bridge networks cannot carry the gateway network (`docs/host-service.md`, "The gateway network"), so a host on Podman has no such
  rules. One option is a forward proxy that the firewall makes the only way out.
- How a list item that is a package source with mirrors and CDNs (NuGet, npm) is written.

#### Outbound list: what the first form leaves out

**What.** The outbound list (`DbDataKit.Outbound`) ships with the simplest form: an entry is `scheme://host[:port]`, and a group with no list
connects anywhere. This design keeps what that form defers, so it is reviewed later.

**Why.** The first form fits the lists people can write today (package sources, git remotes, a database host). Two choices were taken for now and may not
hold once installs use the lists in earnest.

**Open questions.**

- Paths: whether an entry may name a path prefix (`https://github.com/org/`), so a list can allow one organisation of a host rather than all of it.
- Address ranges: whether an entry may be a range such as `10.0.0.0/8`, for internal servers that have no name worth listing, and how names and ranges
  meet in the operating-system rules of the design above.
- Closed by default, so that a group with no list connects nowhere: WORKSPACEISOLATION, where the Workspace reaches only its package sources and
  git remotes.

#### The outbound list behind an HTTP proxy

**What.** How the outbound list (`DbDataKit.Outbound`) behaves when a service sends its traffic through an HTTP proxy. Nothing about proxies is built: the
gate's HTTP handler checks the address each connection is opened to and does not read the proxy settings, so behind a proxy it sees only the proxy.

**Why.** A service that reaches `https://api.nuget.org` through `proxy.corp:3128` can list the proxy (`tcp://proxy.corp:3128`), but then the list no longer
limits which sites the proxy fetches. The alternative is for the handler to read the proxy settings and check the request's own address first and the
proxy second, so the list holds `https://api.nuget.org` and the proxy.

**Open questions.** Whether the handler should read the proxy settings at all, and from where (the service's settings, the environment, the system);
whether a proxy changes what an entry means; and how this meets the operating-system rules of the design above, one of which is a forward proxy that is the
only way out.

### From SYNCAUTHORING: drivers, dialects, databases and connection pages

These open designs came from SYNCAUTHORING. They belong with hosted connections and connectors.

The database is part of a connection, never of a project's slot: two databases on one server are two connections (AUTHORING-25; CONNECTIONS,
"Direction").

#### A YAML driver names the dialect that reads its filters

The offline check reads a YAML driver's source filter with the ANSI lexer and the driver's identifier quoting, so a filter in a grammar ANSI does not have (a `#` comment, a `$$` string) can be misread. When a driver's filters are misread, `driver.yaml` gains a `lexer:` key naming the shared dialect that reads them (`sqlserver`, `mysql`, ...), ANSI when absent.

#### Drivers and libraries

The old rail had **Drivers** (driver YAML files) and **Libraries** (NuGet packages). A sync project's package carries the drivers its connections need
(`package publish` adds them) and the platform comes from the Runner. Open: whether a project may carry its own driver YAML (`config/drivers/`) and so
needs a Designer page, or drivers are added only by the Workspace's Libraries tab.

#### The connection pages of a Sync project

Replaced by the one slot form of CONNECTIONS ("Direction"): a project's connections are slots, edited with the same form for every project kind.

## Proposed decisions

## Needs from other subjects

- CLI-8: the Workspace builds integrations in process, and starts the Runner test run that SANDBOX-6 replaces.
- CHANNELS-7: a channel's `production` setting, which decides where trial runs and recordings may happen (SANDBOX-7).
- RUNNER: the limits a task declares (`DbDataKit.Runner.Limits`), which the Runner passes to the sandbox launcher (`docs/sandbox.md`, "A request").
- PUBLISHING-3, PLUGINS: the open design "Shared ground with PLUGINS, PUBLISHING and the Runner"; nothing in the early version.
