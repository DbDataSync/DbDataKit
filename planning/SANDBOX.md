# SANDBOX: author code runs with only the access it needs

**Draft.** This subject is being worked out with the owner and is incomplete: the last section lists what is proposed and not yet approved. No task
starts until the plan is complete and approved.

## Goal

Code that a person writes runs in a sandbox. It has no network, no files outside its own working folder and no secrets. It reaches outside systems
only through **hosted connections**: our code, running in a trusted host process, opens each connection, checks every call against the binding and the
egress rules, traces it and records it in the audit. The same connections have fakes and recordings, so an author tests an integration on the
Workspace with no live system.

Three ways code can run:

- **Sandboxed**, the default for author code.
- **A trusted function in the host**, for work that has to sit next to the data: a version of a .NET assembly an administrator has approved, or a
  WebAssembly module.
- **Marked trusted**, which runs as code runs today, with its own connections. An administrator allows a specific version, and the console and the
  audit label it, so a deviation from the rule is visible without being blocked.

The suite moves to this one piece at a time. Development and testing on the Workspace come first, then integrations on the Runner. Sync and Build run
as provided by the suite until their author-supplied pieces (scripts, drivers) move.

Example: Ben writes an integration that pulls orders from a supplier's API into a staging table. On the Workspace, its test runs in a sandbox against a
recorded API and a fake table, with no network. On the Runner, the same code runs in a sandbox. It asks its `supplier` connection for each page, and
the host makes the request to the address the binding names. It then asks its `warehouse` connection to write each batch, and the host writes the
rows. Ben's code never holds the API key or the database password, and a request to any other address is refused and recorded.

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
| **process sandbox** | A boundary the operating system enforces around one process, set by a sandbox policy. Not the **browser sandbox** of an app's document (`docs/apps.md`), which is out of scope here. |
| **sandbox policy** | What one sandboxed process may use, in five parts: files, network, environment, account, limits. |
| **sandbox backend** | The platform mechanism that enforces a sandbox policy: Bubblewrap, AppContainer, Seatbelt or a container. |
| **sandbox account** | The operating-system account a sandboxed process runs as: never the service's own, with no logins. |

**Connections**

| Term | Meaning |
| --- | --- |
| **connection API** | A stable, versioned API for one sort of system: database, documents, search, key-value, files, HTTP, directory, messages. Author code is written against a connection API, never a product's client. Example: the files connection API, version 1. |
| **connector** | A package of trusted code that implements one or more connection APIs for one product (SFTP, SQL Server, Azure Storage). A **shipped connector** comes with the suite; an **added connector** is one an administrator adds; an **isolated connector** (later) is an added connector run in a process sandbox of its own. Not Sync's **driver**, which keeps its name. |
| **connector runtime** | The trusted part of the Runner that loads connectors, holds the logins and carries out every call sandboxed code makes on a hosted connection. The **test connector runtime** is the Workspace's, which answers from connection fakes. |
| **hosted connection** | A connection the connector runtime opens for a slot; the author code holds only a connection handle. |
| **direct connection** | A connection the author code opens itself, with the login in its own process: how every connection works today. |
| **connection handle**, **data handle** | References the connector runtime gives author code: to a connection, and to a query's result or a file. The data stays in the connector runtime unless the code reads it. |
| **runtime function** | An approved .NET assembly or WebAssembly module that runs inside the connector runtime, next to the data. |
| **outbound entry** | One `scheme://host[:port]`, used in three places: the **outbound list** (a service's own code, `DbDataKit.Outbound`), the **OS outbound rules** (programs a service starts) and the **sandbox host list** (a sandboxed process). |

**Testing**

| Term | Meaning |
| --- | --- |
| **connection fake** | A stand-in for one connection API in tests. An **HTTP recording** is one made from a real run; **generated HTTP responses** are one made from an API description. |
| **connection conformance suite** | The tests every connector of a connection API passes against real test servers. Not Transfer's conformance suite. |
| **trial run** | A successful run in a channel other than `prod`, which an administrator may require before promotion. Today's docs call it a "sandbox run" (`docs/integrations.md`); the rename is a task of this subject. |

**How code runs: the labels the console and the audit show**

| Label | Meaning |
| --- | --- |
| **Provided by the suite** | Suite code, with its own connections. |
| **Sandboxed** | Author code under a sandbox policy, reaching outside systems only through hosted connections. |
| **Unsandboxed (allowed)** | A version of author code an administrator allowed to run as code runs today, with direct connections. |
| **Added connector (trusted)** | A version of an added connector an administrator trusted to load in the connector runtime. |

**Three verbs**

- **approve:** a person with the Approver role vouches for a version's exact bytes (apps, PUBLISHING-3). Unchanged.
- **allow:** an administrator lets a version of author code run unsandboxed.
- **trust:** an administrator lets a version of an added connector load in the connector runtime.

**Scenarios** are named S1 to S8 in the order of the section "Scenarios": S1 build tools, S2 git, S3 draft tests, S4 Runner integrations, S5 suite
engines, S6 connectors, S7 service call-outs, S8 browser apps.

## Tasks

The spikes answer the open questions of the section "The sandbox" before any library code is written. Each one writes its findings into this file;
code it writes is kept only where it becomes a test worth keeping. GitHub's hosted Windows runners are Windows Server, which MXC does not support today,
so the Windows 11 checks are made by hand on a Windows 11 machine (or a self-hosted runner).

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| SANDBOX-1 | Linux spike: whether Bubblewrap through MXC runs from a systemd service as a non-root account and nested in the suite's containers; whether a program can get around a sandbox host list enforced through a proxy (raw sockets); the cost of starting one sandbox per test | none | S | a test in CI on Linux starts a process with no network and shows its connection attempt fails; the other answers are written in this file |
| SANDBOX-2 | Windows spike: whether MXC's ProcessContainer runs from a Windows service under a virtual service account (`NT SERVICE\…`) in session 0 without administrator rights; whether Windows Firewall rules for the container accept host names; whether MXC's diagnostic events can be turned off in our build | none | S | checked by hand on a Windows 11 machine, because no hosted CI runner has Windows 11; the findings are written in this file |
| SANDBOX-3 | Whether to build `DbDataKit.Sandbox` on MXC or call Bubblewrap and AppContainer directly: MXC's licence, release state, the platforms it covers, and what the library would lose without it | none | S | a recommendation in this file, written as a proposal for the owner |
| SANDBOX-4 | `DbDataKit.Sandbox` with the Linux sandbox backend: it starts a process under a sandbox policy (the files it may read and write, no network, an environment of only the named variables, the sandbox account, limits on memory, CPU, process count and wall time); on a platform with no sandbox backend, a start is refused naming the platform | SANDBOX-1, SANDBOX-3 | M | Linux tests in CI: a process cannot read outside its paths, cannot connect anywhere, sees only the named variables and is stopped at its time limit; a start on an unsupported platform is refused with the reason |
| SANDBOX-5 | The Windows 11 sandbox backend, with the same policy, tests and refusals | SANDBOX-2, SANDBOX-4 | M | the SANDBOX-4 tests pass on Windows 11, checked by hand or on a self-hosted runner, because no hosted CI runner has Windows 11 |
| SANDBOX-6 | The sandbox host list: a policy may allow named hosts and ports instead of no network, enforced the way SANDBOX-1 and SANDBOX-2 found works; each refused connection is reported to the caller | SANDBOX-4 | M | a Linux test in CI: a listed host answers, an unlisted one is refused, and the caller receives the refusal |
| SANDBOX-7 | What happens on a machine with no sandbox backend, set per service and per scenario: **refuse** (the work does not run; the error says the machine has no process sandbox and names the setting), **allow** (the work runs as today, labelled Unsandboxed (allowed), each run audited) or **container** (it runs in a Docker or Podman container where one is installed). A new install starts at refuse. Example: on a Runner on Windows Server 2022, Ben's runs fail with "This Runner has no process sandbox (Windows Server 2022). To run author code without one, set `sandbox.missing: allow`" until Ana sets it | SANDBOX-4 | S | tests: at refuse, a start is refused naming the setting; at allow, the run carries the label and its audit row; a new install's settings say refuse |
| SANDBOX-8 | S1: an app build (`bun install` from the vendored store, then `bun build`) runs in a process sandbox that may read the draft's copy and the store and write the stage folder, with no network, on every platform with a sandbox backend; Bun's own Linux network-namespace code is removed in the task's last step, once the tests pass | SANDBOX-4 | S | the app build tests pass in CI on Linux; a build that tries to read the server's state folder or to connect anywhere fails and says so |
| SANDBOX-9 | S1: if CLI-8 still runs `dotnet` for a compiled integration, it runs in a process sandbox whose sandbox host list is only the package sources | SANDBOX-6, CLI-8 | S | a restore from a listed feed succeeds; a package that reaches an unlisted host fails naming it |
| SANDBOX-10 | S3: an integration's tests run in a process sandbox on the Workspace: they may read the build folder and write a scratch folder, with no network, no secrets and a time limit; their slots are bound to the kit's test doubles (`RecordedHttp`, `FakeFileShare`). This is the project page's **Run tests**; the Runner run CLI-8 starts for it is removed. On a machine with no sandbox backend it follows SANDBOX-7 (a refusal at the starting setting), with no Runner to fall back on | SANDBOX-4, CLI-8 | M | a test that opens a socket or reads outside its folders fails; a test that replays a recording passes; the Workspace starts no Runner run for it |
| SANDBOX-11 | S3: a Sync script's Test runs in a process sandbox on the Workspace, on generated rows (the Scripts tab's **Test**), instead of on a Runner: the Sync set's task `script-test` is removed. On a machine with no sandbox backend it follows SANDBOX-7, with no Runner to fall back on | SANDBOX-4 | S | a script that tries to connect or write outside its scratch folder fails; a good script's Test passes with no Runner involved |
| SANDBOX-12 | "Sandbox run" becomes **trial run** in the docs and in `package require-sandbox-…`; the old flag keeps working with a warning naming the new one | none | S | the command line's test of the old flag shows the warning; no doc says "sandbox run" |
| SANDBOX-13 | The files connection API and the HTTP connection API, version 1, as a shared library; the shipped connectors implement them over today's `Connections.Files` (SFTP, FTPS, SMB, S3, Azure Blob) and `Connections.Http` code | none | M | the existing file and HTTP connection tests pass unchanged; new tests call each connector through its connection API |
| SANDBOX-14 | The connector runtime on the Runner: the runner protocol gains the files and HTTP operations; for a package written for hosted connections, a slot's `OpenAsync` returns a connection handle; every call is checked against the binding and the outbound list, traced and audited; files come back as data handles | SANDBOX-4, SANDBOX-13 | L | a Runner test: a sandboxed job lists and reads a file and sends a request through handles; a request to an address outside its binding is refused and audited; the job's process never receives the login, checked across its environment and every protocol message |
| SANDBOX-15 | The test connector runtime on the Workspace: it answers the same operations from `FakeFileShare` and `RecordedHttp`, so a job's code is the same in its test and on the Runner | SANDBOX-10, SANDBOX-14 | M | one job passes its test on the Workspace and its run on a Runner with no change to its code |
| SANDBOX-16 | HTTP recordings from a trial run: with recording on, in a channel other than `prod`, each request and response is saved with secrets and sign-in headers removed; the run's page offers it to add to the draft | SANDBOX-14 | M | a test: the recording replays in a Workspace test and holds no secret or sign-in header |
| SANDBOX-17 | Generated HTTP responses from a binding's OpenAPI description: each operation answers with its example or a value built from its schema; a test can pin particular answers | SANDBOX-15 | M | a test of a job against an OpenAPI document with no recording passes, and a pinned answer is used |
| SANDBOX-18 | The files and HTTP connection conformance suites, and a testenv profile with an HTTP test API that has a known OpenAPI description; they run weekly and on demand | SANDBOX-13 | M | in the weekly job, every shipped files connector passes against the `sftp`, `ftps`, `s3` and `azurite` profiles, and the HTTP connector against the new profile |
| SANDBOX-19 | Added connectors: a connector package's manifest; an administrator trusts a specific version on the Runner's Packages screen; a new version waits for its own trust; the label on every run that uses it, and the audit | SANDBOX-14, SANDBOX-18 | M | tests: an untrusted version does not load, naming the missing trust; a trusted one loads with the label on the run; a new version waits while bindings keep using the old one |
| SANDBOX-20 | A package's manifest says whether it is written for hosted connections; the Runner runs such a package's tasks in a process sandbox with the task host inside it, and its slots return connection handles | SANDBOX-14 | M | a Runner test: a hosted package's task has no network, no secrets and only its own folders, and its file and HTTP calls work through handles |
| SANDBOX-21 | Allowing a version of author code to run unsandboxed: the allow action on the Runner's Packages screen; the label on the package's page, the run's page and the Packages screen with who allowed it and when; an audit row for each allowance and each run that uses it. Nothing is allowed automatically, an upgrade included: a run of a version that is not written for hosted connections and not allowed is refused, saying which version to allow and where. Example: after Ana upgrades the Runner, Ben's `supplier-orders` 2.3, which opens its own SFTP connection, is refused until Ana allows 2.3; the release notes and the Packages screen say which versions are waiting | SANDBOX-20 | M | tests: an allowed version runs with direct connections and its label; the audit holds the allowance and the run; a version that is neither hosted nor allowed is refused naming the version and the screen, including one published before the upgrade |
| SANDBOX-22 | An executable task (not a .NET assembly) gets no logins in its environment when it runs sandboxed | SANDBOX-20 | S | a test: a sandboxed executable task's environment holds no login, and its connections go through the connector runtime |

## What exists today

- **App builds on the Workspace (Linux):** Bun runs in a network namespace with no route and a cleared environment (`docs/apps.md`). It runs as the
  server's own user, so it can read what that user can. On Windows and macOS the build runs without the namespace and says so.
- **Draft SQL on the Workspace:** samples and model tests run in DuckDB with file and network access off.
- **The outbound list (`DbDataKit.Outbound`):** the destinations a service's own code may connect to. Programs the service starts can ignore it.
- **Runner tasks:** each task runs in a process of its own, with memory and CPU limits (`DbDataKit.Runner.Limits`). It can reach anything the Runner's
  host can.
- **Connections in a task:** a job opens a slot (`Slots.Warehouse.OpenAsync`). The task host asks the Runner (`ResolveConnection`), receives the
  address and the login, and opens the connection inside the task's own process. The author's code and the password are in the same process. An
  executable task can be given its login in environment variables.
- **Sync's drivers and scripts:** YAML and compiled drivers, `driver.csx` and metadata scripts load from NuGet packages and run inside the Sync
  engine's process, which holds the source's and target's logins.
- **Test doubles:** `RecordedHttp` (format `http-recording/1`) and `FakeFileShare` in `DbDataKit.Runner.Kit.Testing`.
- **A script's Test:** builds and stages the whole Sync set on a Runner, in the channel the Scripts tab presets.

## Scenarios

Each scenario says what code runs, where it runs, and what it may reach. "Today" says how it runs now; the designs below say where it goes.

1. **Build tools on the Workspace.** `dotnet restore` and `dotnet build` for integrations and compiled drivers, and `bun install` and `bun build` for
   apps. They read the draft's copy and write its build folder. They reach only the package sources (the NuGet feeds, npm or the vendored app store),
   with those sources' own credentials and no others.
   Today: Bun runs in a network namespace on Linux. `dotnet` runs with the server's own access.
2. **Git on the Workspace.** Clone, fetch and push a project's workspace. Git reaches the project's remotes only, with the remote's own credential and
   no others.
   Today: git runs with the server's own access. The Workspace's own code, such as its push of a draft (libgit2, in its process), connects only to
   the destinations of its outbound list (`outbound:` in `server.yaml`).
3. **Develop, test and debug on the Workspace.** An integration's tests, a Sync script's Test, a Sync driver or metadata script, and a data model's build
   and tests. These run in a sandbox with no network, no real source or target, and no secrets. They reach fakes, recorded or generated responses,
   sample data and DuckDB through hosted connections.
   Today: a data model's tests run in DuckDB with external access off. A script's Test stages the Sync set on a Runner. An integration's tests run in
   a child process with the server's access.
4. **Integrations on the Runner.** An integration's tasks, which are the author's code, run sandboxed. They reach outside systems only through hosted
   connections bound in the run's channel, with the host enforcing the egress rules. Bulk work runs as a trusted function in the host.
   Today: the task process holds its logins and opens its own connections.
5. **Our own engines on the Runner.** Sync, Build, the Store, the metadata reader, delivery and quality. This is our code, provided by the suite, with
   its own connections and the Runner's limits. Their author-supplied pieces move to the sandbox later: Sync's scripts and drivers, and a Build model's
   macros if it gains any.
   Today: as described here, with Sync's scripts and drivers inside the engine's process.
6. **Connection kinds.** The code that implements a hosted connection: the SFTP client, the HTTP client and each database's client. A kind the suite
   ships runs in the host. A version of an added kind runs in the host when an administrator trusts that version. Built and tested as the section
   "Building and testing connection kinds" says, not inside a sandbox.
7. **Services that call out for themselves.** The Gateway's report catalog reads, model providers for agents, and the console's delivery. This is our
   code in a service process, limited by the service's outbound list. Whether PLUGINS' plugins run sandboxed is that subject's to decide; the sandbox
   library is open to it.
8. **Apps in the browser.** Already contained by the Gateway's content security policy. Out of scope here.

## The sandbox

**One policy, many platforms.** A shared library, `DbDataKit.Sandbox`, starts a process under a policy that every caller writes the same way, on every
platform:

- **files:** paths it may read, paths it may write, and nothing else visible. Its own scratch folder is always writable.
- **network:** none, or a list of hosts and ports.
- **environment:** cleared, plus the variables the caller names.
- **identity:** never the service's own. The process runs as a sandbox identity with no logins, no ticket cache and no access to the service's secret
  store.
- **limits:** memory, CPU, process count and wall time. These come from `DbDataKit.Runner.Limits` where the backend has none.

Example: an integration's test on the Workspace gets read access to its build folder, write access to its scratch folder, no network and a 5-minute
limit.

**Backends.** The library maps the policy onto the platform's own sandbox through MXC (Microsoft's sandboxing library, NuGet `Microsoft.Mxc.Sdk`):

| Platform | Backend | No network | Host list | Files |
| --- | --- | --- | --- | --- |
| Linux (systemd service) | Bubblewrap | a new network namespace, enforced by the kernel | through a proxy in the host; whether a program can get around it is checked by the first spike | bind mounts, read-only where asked |
| Windows 11 (service) | ProcessContainer (AppContainer) | no network capability | firewall rules for the container; whether they take host names is checked by the first spike | Brokered File System or access-list entries |
| Windows Server 2022, 2025 | not supported by MXC today | — | — | — |
| Linux in a container (Docker) | Bubblewrap, nested | depends on user namespaces in the container; checked by the spike | | |
| macOS | Seatbelt | yes | no host names | yes |

**Where a backend is missing.** An administrator setting decides what happens, per service and per scenario: refuse to run; run marked trusted,
labelled and audited; or run in a container where Docker or Podman is present. On Windows Server today, a sandboxed run is refused or runs marked
trusted.

**Telemetry.** On eligible Windows builds, MXC sends four diagnostic events that administrative policy does not block. Settled before MXC ships in the
product: turned off in our build, or documented.

**Open questions for the first spike.**

- Whether MXC runs from a Windows service under a virtual service account (`NT SERVICE\…`) in session 0 without administrator rights.
- Whether a host list on Linux can be bypassed by a program that opens raw sockets.
- Whether Windows firewall rules accept host names.
- Whether Bubblewrap runs nested inside the suite's containers.
- The cost of starting one sandbox per test or run.

**WebAssembly (low priority).** A second execution kind for host functions and for integrations written in languages with good WebAssembly support
(Rust, Go, JavaScript, Python). It runs inside the host through a runtime such as Wasmtime, with the hosted-connection API as a WIT interface. It is
the same on every platform, including Windows Server. C# stays on the process sandbox: C# compiled to WebAssembly is experimental, and a Roslyn script
would need the .NET runtime itself compiled to WebAssembly. Without a worker process, a runtime escape lands next to the host's logins, so the
WebAssembly host may run in a worker process that holds only the run's bindings.

## Hosted connections

**What a connection is.** A connection kind is a package of trusted code that the host loads. A binding in a channel names the connection a slot uses,
and the host opens it. Author code never holds the connection itself. It holds a handle, and every call on the handle is an operation the host carries
out.

**Kinds come from packages, the way Sync's drivers do.** A connection kind is a NuGet package with a manifest naming the kind, the families it
implements, its settings, and the version of each family's API it was built against. The host pulls the packages a run's bindings need, as Sync
restores a driver's libraries today. A kind we ship is trusted. A version of a kind an administrator adds is not loaded until an administrator trusts
that version (the section "Building and testing connection kinds").

**One stable API per family, versioned.** An integration is written against the API of a family, never against a particular product's client:

| Family | Operations | Kinds |
| --- | --- | --- |
| database | run a query, stream rows, write a batch, run a statement, read the catalog | SQL Server, PostgreSQL, MySQL, Oracle, DuckDB, Flight SQL |
| documents | get, put, query by filter, stream | Cosmos DB, MongoDB, Elasticsearch and OpenSearch indexes |
| search | query with relevance | Elasticsearch, OpenSearch, Azure AI Search |
| key-value | get, put, delete, list by prefix | Redis, Azure Table, DynamoDB, a table used as a store |
| files | list, read, write without leaving a partial file, move, delete | SFTP, FTPS, SMB, S3, Azure Blob, local folder |
| HTTP | send a request; page through results; respect rate limits and `Retry-After` | any API, with its sign-in |
| directory | look up a person or group, list members, find by attribute, read a manager chain; create a user, set an attribute, add to a group | LDAP and Active Directory, Entra ID through Microsoft Graph, SCIM |
| messages (later) | send, receive, acknowledge | queues, Kafka, Service Bus, SQS, email |

A family's API changes only by a new version. A package built against version 1 keeps working while version 2 exists.

**A kind may implement several families.** One sign-in to one service can offer several: `azure-storage` offers files (Blob), key-value (Table) and
messages (Queue); `cosmos` offers documents, or MongoDB documents when the account uses that API; Snowflake offers a database, file stages and HTTP.
The kind's manifest lists what it offers. A slot names the family it uses, so one connection can serve several slots: a job's `uploads` slot uses
Azure Storage's files family, and its `checkpoints` slot uses its key-value family, with one sign-in and one binding.

**API description profiles for HTTP.** A binding of an HTTP connection can carry a description of the API:

- **OpenAPI (now):** a typed client for the author; the binding can allow named operations only (`getOrders`, not every path); requests and responses
  are checked against the schema; the same document drives the generated fake responses for tests.
- **GraphQL (on demand):** the host parses each operation and enforces an allow-list of operations (or persisted queries) and depth and cost limits; the
  schema drives typed results and fakes.
- **OData (low priority):** queryable REST described by `$metadata`, mapped onto reads in the documents family as well as HTTP.
- **gRPC, SOAP / WSDL (on demand).**

Example: Ben's `crm` slot is bound to a GraphQL API with a profile that allows `query Orders` and `mutation MarkExported`. A `mutation DeleteCustomer`
is refused before it leaves the host, with a message naming the binding's allowed operations, and the refusal is audited.

**What a database binding may do.** A binding of a database connection says which schemas and tables the slot sees, read-only or writable per table;
which kinds of statement it may run (only `SELECT`; `SELECT` and `INSERT`; DDL too); and limits on rows and time. The host checks them before a
statement runs, using the SQL parsing the suite already has (polyglot-sql, `DbDataKit.Dialect`).

Example: Ben's `erp` slot may read `sales.orders` and `sales.lines` and run nothing but `SELECT`. A job that sends `delete from sales.orders` is refused
before the statement reaches the server.

**What the host does on every call.** It checks the call against the binding (the slot, the channel, read or write access); checks the address against
the egress rules; traces the call (who, which slot, what operation, how much data, how long); records it in the audit; and classifies failures the same
way for every kind.

Example: Ben's job calls `supplier.Send(GET /orders?page=3)`. The host checks that `supplier` is bound in `prod` to `https://api.supplier.example`,
that the address is on the Runner's outbound list, adds the sign-in, sends the request, and records "run 4182, slot supplier, GET /orders, 200, 48 KB,
310 ms". If the job asks for `https://other.example`, it is refused with a message naming the binding, and the refusal is audited.

**How author code reaches the host.**

- **A .NET job in a process sandbox:** through the runner protocol, which gains the operations of each family. The kit's `Slot<T>` keeps its shape
  (`Slots.Warehouse.OpenAsync`), so existing jobs change little: what `OpenAsync` returns becomes a proxy to the host instead of a live client.
- **A WebAssembly component (low priority):** through the same operations declared as a WIT interface, called directly inside the host.
- **Marked trusted:** as today, with the connection opened in its own process.

**Results are handles.** A query's result and a file are handles held by the host. They are not data sent to the job. The job reads rows or bytes
through a handle only when its own code needs to look at them. Otherwise it passes the handle on, and the data stays in the host.

**Bulk data.**

- **Copy in the host:** a job that moves data from one slot to another passes a handle and lets the host do the work, so the data never enters the
  sandbox.
  - Rows: `warehouse.WriteFrom(erp.Query("select * from orders where changed > @since"))`. Transfer's writers do the copy.
  - Files: `archive.Write("2026/11/orders.csv", inbox.Open("orders.csv"))` copies a file from an SFTP folder to Azure Blob, streamed by the host.
  - Rows to a file, or a file to rows: `archive.Write("orders.parquet", erp.Query(...).As(Parquet))` and
    `warehouse.WriteFrom(inbox.Open("orders.csv").As(Csv))`. These use the kit's formats in the host.
- **Streams:** when the job's code has to read the data, rows cross into the sandbox as Arrow record batches and bytes as chunks, over the protocol's
  socket, in both directions.
- **Functions in the host:** for work that has to see every row or byte but shouldn't pull it into the sandbox (a transform, a hash, a validation), the
  job names a function that runs inside the host next to the data. The function is a version of a .NET assembly an administrator has approved and
  signed, or a WebAssembly module.

Example: Ben's job lists the files in the supplier's SFTP folder. For each new file, it copies the file to the archive and loads it into the staging
table, passing handles both times. It reads only the first line itself, to check the header. The file's contents never enter the sandbox.

**Moving from today.** The first step changes nothing for authors. `ResolveConnection` keeps working for marked-trusted code. New sandboxed runs get
proxies instead. A package declares in its manifest whether it is written for hosted connections, so the Runner knows which way to run it.

**Open design: one SQL dialect everywhere (future, not high priority).** A supported option for every database binding: the author writes queries in
one dialect (DuckDB, as Build models are written) and the host translates them for the engine, for consistency and tighter control of reads and writes.

**Open design: a shared data shape (needs more design and a review before any task).** One description of a data shape for every family: columns or
fields with canonical types (`DbDataKit.Dialect`), nullability and keys, nested fields for documents; attached to a slot's result, a table, a file's
layout, an HTTP body or a document collection; imported from a database catalog (`catalog-cache/2`), JSON Schema, OpenAPI or a Parquet file's schema.
Arrow's schema as the in-memory form; one file format registered in `docs/formats.json`. It would give typed handles, checks in the host before a write,
generated fakes, and lineage and contracts. Related: SAMPLEDATA, DATAQUALITY, the Runner's contracts.

## Testing without live systems

**The same API, a fake host.** On the Workspace, an integration's test runs in the sandbox exactly as it runs on the Runner, and its slots are bound to
fakes in a test host. The job's code is the same: `Slots.Supplier`, `Slots.Warehouse` and the handles they return behave as on the Runner. Only the
host behind them answers differently. No network, no real source or target, no secrets.

**A fake for each family.**

| Family | Fake |
| --- | --- |
| database | a DuckDB database the test fills: sample rows, or rows built from the table's data shape. A query written for SQL Server runs against it through the host's dialect translation, or the test supplies the rows a named query returns. |
| documents, key-value, search | an in-memory store the test fills. |
| files | `FakeFileShare` (built): a folder the test fills, with the same list, read and write behaviour as SFTP or S3, including a file that appears while the job runs. |
| HTTP | recorded responses (`RecordedHttp`, format `http-recording/1`, built), or responses generated from the binding's OpenAPI document: each operation answers with an example or a value built from its schema, and a test can pin particular answers. |
| directory | a set of people and groups the test lists. |

**Where recordings come from.** The Workspace cannot reach a live system, so a recording is made on a Runner. A run in a non-production channel with
recording on writes each request and response, with secrets and sign-in headers removed. The author pulls the recording into the draft as a test file.

Example: Ben runs his supplier integration once in `dev` with recording on. The run's page offers the recording, and Ben adds it to his project as
`tests/orders-page-1.http-recording`. His test then replays it on the Workspace, with no network.

**What a test checks.** Besides the job's own assertions, the test host records every operation, as the real host does. A test can assert which rows
the job wrote, which files it copied, which requests it sent; that it touched nothing outside its slots; and that it read no data it didn't need to (a
handle passed on instead of read).

**Debugging.** An author steps through a job's test on the Workspace screens or in their own editor. The sandbox allows a debugger to attach to the
test's process; the policy for a debug run is the same as for a test, plus the debugger's port on the loopback.

**Sample data.** Rows, documents and files built from a data shape are SAMPLEDATA's. This subject uses them as one source of fake data.

**Limits of a fake.** A fake shows that the job's logic is right, not that the real system behaves as recorded. The connection kinds' own tests cover
the real systems. A run in a non-production channel on a Runner covers the job against them.

## Building and testing connection kinds

A connection kind is trusted code that runs in the host with real logins. It is never sandboxed, so it is held to a higher bar than an integration: it
is tested against real systems before it ships or is trusted.

**One conformance suite per family.** Each family has a suite every kind of that family must pass. The suites live in `Shared/tests`, as Transfer's
conformance suite does today.

- **Every operation does what the API says:** list, read, write without leaving a partial file, page, retry, stream, and resume after a dropped
  connection.
- **Failures are classified the same way:** a wrong password, an unreachable host, a timeout, a missing file, a refused statement.
- **Security checks:** a call outside the binding is refused; an address off the egress list is refused; no secret appears in a log, a trace, an error
  message or the data sent to the sandbox; a host key or certificate that doesn't match its pin is refused.

Example: the files suite runs against the SFTP kind and the S3 kind alike. It writes a 2 GB file and kills the connection halfway, then checks that no
partial file is left, that the retry finishes, and that the trace shows both attempts.

**Test servers in containers.** The suites run against real servers started from container setups in `testenv`, one profile per system, as the
database engines are today: an SFTP server, an S3-compatible store, an HTTP API with a known OpenAPI description, an LDAP directory, a document store, a
key-value store. They run weekly and on demand (the section on CI). As a later goal, an author developing a new kind starts the same containers on
their own machine with one command.

**Systems a container cannot stand in for.** Windows SMB with Kerberos, Entra ID, and a cloud provider's own storage are tested on a real host or
account, by hand or in a scheduled job, and the kind says which of its claims are proven that way.

**Testing on a live system before use.** Before a binding is first used, and whenever an administrator asks, the connection's test runs on the Runner,
on the real system, with the bound login. It checks that the sign-in works, that the operations the binding allows succeed, and that a write lands
where it should. This is the binding test that exists today, widened to every family.

**Trusting an added kind.** A kind an administrator adds is not loaded until an administrator trusts a specific version of it.

- **What the administrator sees:** the package, its publisher, its signature, the families it implements, and whether that version passed the family's
  conformance suite (the suite runs on the Workspace against the test-server containers).
- **Where it runs:** an administrator chooses to trust a specific version of an added kind to run in the host, as a kind the suite ships does. A new
  version is not loaded until an administrator trusts that version too; until then, bindings keep using the version already trusted. The kind is
  flagged wherever it is used. This is the first version of the feature.
- **Later:** an added kind can run in a connection host of its own: a separate process under the sandbox, holding only the logins of the connections
  bound to that kind and reaching only the addresses those bindings name. Trusting a version to run in the host stays available as the administrator's
  choice.
- **Unproven:** a version that hasn't passed the suite can still be trusted; the console labels it as unproven.
- The trust is recorded in the audit.

## Moving to the rule, and the escape hatches

**Order of the work.**

1. **The sandbox library and its first backend.** `DbDataKit.Sandbox` over MXC, on Linux and Windows 11. Nothing uses it yet. Windows Server is
   documented as unsupported.
2. **Development and testing on the Workspace.** An integration's tests, a Sync script's Test and a driver's test run sandboxed against fakes. This
   replaces staging the Sync set on a Runner for a script's Test. Build tools (`dotnet`, `bun`) and git run under a policy
   too, with only the package sources and remotes they need, and their own credentials.
3. **Hosted connections for the files and HTTP families**, with their fakes and conformance suites. These are the two families integrations use most.
   Versions of added connection kinds run in the host when an administrator trusts them, flagged; the connection host of their own comes after step 6.
4. **Integrations on the Runner, sandboxed.** A package that declares hosted connections runs in the sandbox, and its slots return proxies. A package
   that doesn't runs marked trusted, as today.
5. **The database, documents, search, key-value and directory families.**
6. **Host-side copies and functions** (trusted assemblies), then WebAssembly (low priority).
7. **Sync's and Build's author-supplied pieces** (scripts, drivers, metadata scripts) move to the sandbox. The engines stay provided by the suite.

**How code is labelled. None of the labels is a deprecation.** Every piece of code that runs shows how it runs, on the package's page, the run's page
and the Runner's Packages screen:

- **Provided by the suite:** our own engines and built-in packages (Sync, Build, the Store, the metadata reader, delivery). They run with the access
  they need, shown as native to the suite, with no added risk shown.
- **Sandboxed:** author code that follows the rule.
- **Marked trusted:** a version of author code an administrator allowed to run outside the rule. Fully supported and not on a path to removal. Shown as
  carrying more risk, with who allowed it, when, and what it can reach (direct connections, the network, the disk). A new version published to the
  Runner starts sandboxed unless the administrator allows that version too.
- **Added connection kind:** a version of a connection kind from outside the suite that an administrator trusted to run in the host. Flagged as
  carrying more risk on the kind's page and on every run that used it, with who trusted it, when, its publisher and signature, and whether it passed
  its family's conformance suite.

The audit records each allowance or trust and each run that used it.

Example: after the upgrade, Ben's existing SFTP integration shows "Marked trusted: opens its own connections; allowed by Ana on 2026-12-03". It keeps
running that way for as long as Ana leaves that version allowed. A run that used an added kind shows "Uses 1 added connection kind: `supplier-files`
1.4.0, trusted to run in the host by Ana on 2026-12-05, conformance passed". When 1.5.0 is added, the kind's page shows it waiting for an
administrator's trust, and runs keep using 1.4.0. A Sync replication shows "Provided by the suite".

**How it fits CI.** SANDBOX adds no workflow that runs on every pull request.

- **On a pull request:** only the tests of the projects the change touches: a family's unit tests, the sandbox library's tests on Linux.
- **Weekly, and on demand before a stable release:** each family's conformance suite against its test-server containers; the sandbox backends on
  Windows 11 and Linux; the hostile-job tests (a job that tries to reach the network, the disk and the protocol's other calls from inside the sandbox).
- **By hand or on a schedule against a real account:** systems a container can't stand in for (SMB with Kerberos, Entra ID, cloud storage).

Which jobs run when is set by CI.

## Open designs

### From TRUSTZONES: outbound rules

These open designs came from TRUSTZONES. They belong with the sandbox's egress rules: one description of an egress rule serves the outbound list of
a service's own code, the operating system's rules for the programs a service starts, and a sandbox's host list.

#### Outbound rules applied by the operating system

**What.** The install applies each service's outbound list (`DbDataKit.Outbound`, the `outbound:` setting) as rules the service cannot get around: firewall rules for the service's
account on Windows and Linux, and egress rules for its container. The rules cover programs the service starts (git, `dotnet restore`, npm), which
the library cannot see. The install applies them automatically, and `service check` reports when they are missing or out of date.

**Why.** The outbound list stops our own code. Only the operating system or the container platform stops a program that ignores it. The rules are also a
partial mitigation of supply chain attacks: a compromised package or build tool running in a service cannot send data to, or fetch code from, an
address that is not on the list.

**Open questions.**

- Firewall rules match addresses, and the lists name hosts. A host such as a cloud provider's endpoint changes addresses often, so a list of addresses
  kept by hand is not workable. Options: rules that the platform keeps in step with DNS (Windows Firewall's FQDN-based dynamic keywords, an nftables
  set filled from DNS, a container network policy that matches DNS names), or one forward proxy that the firewall makes the only way out.
- Which platforms come first: Windows services, Linux systemd units, containers.
- How a list item that is a package source with mirrors and CDNs (NuGet, npm) is written.

#### Outbound list: what the first form leaves out

**What.** The outbound list (`DbDataKit.Outbound`) ships with the simplest form: an entry is `scheme://host[:port]`, and a service with no `outbound:` line
connects anywhere. This design keeps what that form defers, so it is reviewed later.

**Why.** The first form fits the lists people can write today (package sources, git remotes, a database host). Two choices were taken for now and may not
hold once installs use the lists in earnest.

**Open questions.**

- Paths: whether an entry may name a path prefix (`https://github.com/org/`), so a list can allow one organisation of a host rather than all of it.
- Address ranges: whether an entry may be a range such as `10.0.0.0/8`, for internal servers that have no name worth listing, and how names and ranges
  meet in the operating-system rules of the design above.
- Closed by default: whether a service with no `outbound:` line should connect nowhere, so a new install is closed until an administrator lists what it
  needs (the installer could write the list), and what an upgrade of an install without the line does then.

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

These open designs came from SYNCAUTHORING. They belong with hosted connections and connection kinds.

#### One connection, several databases

A connection names one database (`address.database`), and the set's reads, the Designer's pickers and the run all use it. Some sources hold the same tables in several databases on one server (one per plant, one per company), and the old Sync server let the person pick a database per mapping on one connection. Whether the suite needs a way for one connection to serve several databases (a database per mapping, a list on the connection, or a connection per database as today), and how its tracking state and change positions are kept per database, is not decided. AUTHORING-25 lists every database a SQL Server login can open for the pickers; it does not change what a mapping reads. Example: `erp` on `sql01` holds `plant_a` and `plant_b`; today Ben makes two connections, `erp-a` and `erp-b`.


#### A YAML driver names the dialect that reads its filters

The offline check reads a YAML driver's source filter with the ANSI lexer and the driver's identifier quoting, so a filter in a grammar ANSI does not have (a `#` comment, a `$$` string) can be misread. When a driver's filters are misread, `driver.yaml` gains a `lexer:` key naming the shared dialect that reads them (`sqlserver`, `mysql`, ...), ANSI when absent.


#### Drivers and libraries

The old rail had **Drivers** (driver YAML files) and **Libraries** (NuGet packages). A sync project's package carries the drivers its connections need
(`package publish` adds them) and the platform comes from the Runner. Open: whether a project may carry its own driver YAML (`config/drivers/`) and so
needs a Designer page, or drivers stay a command on the repository with a `none (reason)` row in `docs/ui-editors.md`.


#### The connection pages of a Sync project

From SYNCAUTHORING's "Outside a replication, later": the Connections list and a connection's page, which become the pages of hosted connections.

- **The Connections list** (`ConnectionsPage.tsx`): driver, host, database and authentication per connection, **New connection**, and (monitoring) the
  reachable column and **Test all**. Needs: the draft's connection files; the engine list of **New connection** from the engine registry (`useSyncEngines`);
  the reachable column and Test all wait on the monitoring pass; the connection test they would run is the shared `BindingTest`, which the
  endpoint cards of a replication's Overview use.
- **A connection's page** (`ConnectionEditPage.tsx`, `connection-edit/RunLoginCard.tsx`, `connection-edit/ConnectionTestCard.tsx`): engine, address,
  database, timeouts, the driver's own parameters with their check, the login by secret reference and the run login, custom transforms and hooks, the
  test. Needs: the driver's connection parameters and the parameter check (`connection-parameters`, `Services/ParameterCheck.cs`), a driver's
  capabilities by type (`/api/drivers/{type}/capabilities`), a connection's credential source (`credential-source`), ported as the services above are
  (on the shared libraries in `Shared/src/DbDataKit.Sync.*`); the secret findings of the draft's check; a link to the project's secrets overview (the AUTHORING subject's); the test as the binding test
  in a channel (`docs/authoring-metadata.md`, "Testing a connection"), without the old test's sample rows.

### Proposed, not yet approved by the owner

- An open design **"Shared ground with PLUGINS, PUBLISHING and the Runner"**: PLUGINS' SDK connection contract as the hosted-connection API; connection
  kinds and the plugin manifest; load contexts and the connection host; one vocabulary of approval.
- **Other plans touched** (reviewed in conversation): WORKSPACEISOLATION (its outbound list, -10, -14, -15; a script's Test), CLI-8, TRUSTZONES (OS outbound rules,
  -14), RUNNER (limits, accounts), PLUGINS, PUBLISHING-3, KNOWLEDGE (-18, -20), APPHOSTING-7, MASTERDATA (extraction), SAMPLEDATA, DATAQUALITY,
  CHANNELS (-3, -7), SYNCAUTHORING, ERRORDETAILS, INSTALLER (labels, Bubblewrap, Windows Server note, testenv), CI.
