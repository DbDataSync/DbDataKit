# SANDBOX: author code runs with only the access it needs

## Goal

Author code runs in a process sandbox. It has no network, no files outside its own working folder and no secrets. It reaches outside systems
only through **hosted connections**: our code, the connector runtime in a trusted process, opens each connection, checks every call against the binding
and the outbound list, traces it and records it in the audit. The same connections have connection fakes and HTTP recordings, so an author tests an integration on the
Workspace with no live system.

Three ways code can run:

- **Sandboxed**, the default for author code.
- **A runtime function** in the connector runtime, for work that has to sit next to the data: a version of a .NET assembly an administrator has approved, or a
  WebAssembly module.
- **Unsandboxed (allowed)**, which runs in its own process: the same connection APIs are backed by the connectors directly, with the binding's login
  in that process and the outbound list checked when each connection opens, and the job may also use anything else, unsupported but not blocked. An
  administrator allows a specific version, and the console and the audit label it, so a deviation from the rule is visible without being blocked.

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
| **sandbox launcher** | The small service on the host, `dbdatakit-sandbox`, that starts every process sandbox. The Runner and the Workspace ask it over a local socket (a named pipe on Windows); it alone talks to the container platform and fills in every option of the container. |
| **container platform** | What runs the containers and enforces the sandbox policy: Docker or rootful Podman on Linux, with gVisor's `runsc` as a runtime an administrator can set, and wslc on Windows 11. |
| **sandbox account** | The unprivileged account a sandboxed process runs as inside its container, set by the sandbox launcher: never the service's own and never the launcher's, with no capabilities and no logins. |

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
| **trial run** | A successful run in a channel that is not production (a channel's `production` setting, CHANNELS-7), used to check a version before it is promoted. A **limited trial run** (CHANNELS-3, Sync) copies a set number of rows into a substitute target and is never the channel's last success. An administrator may require a trial run before promotion, for any kind of package, and a limited one counts (`package require-trial-run`, `docs/integrations.md`, section 8). |

**How code runs: the labels the console and the audit show**

| Label | Meaning |
| --- | --- |
| **Provided by the suite** | Suite code, with its own connections. |
| **Sandboxed** | Author code under a sandbox policy, reaching outside systems only through hosted connections. |
| **Unsandboxed (allowed)** | A version of author code an administrator allowed to run in its own process: the connection APIs are backed by the connectors directly, with the binding's login in that process and the outbound list checked when each connection opens; anything else the code uses is unsupported but not blocked ("The job contract"). |
| **Added connector (trusted)** | A version of an added connector an administrator trusted to load in the connector runtime. |

**Three verbs**

- **approve:** a person with the Approver role vouches for a version's exact bytes (apps, PUBLISHING-3). Unchanged.
- **allow:** an administrator lets a version of author code run unsandboxed.
- **trust:** an administrator lets a version of an added connector load in the connector runtime.

**Scenarios** are named S1 to S8 in the order of the section "Scenarios": S1 build tools, S2 git, S3 draft tests, S4 Runner integrations, S5 suite
engines, S6 connectors, S7 service call-outs, S8 browser apps.

## Tasks

The early version: a working sandbox for files, databases and HTTP. Authors test on the Workspace with no live system, and the same code runs
sandboxed on the Runner. What comes after it is in the open design "Later" below. GitHub's hosted Windows runners are Windows Server 2025, which
ships wslc, so the Windows checks run in CI there; CI has no Windows 11 runner, so a Windows 11 check is made by hand only where Windows 11 differs.

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| SANDBOX-6 | Testing on the Workspace: the test connector runtime answers the same operations from connection fakes (`FakeFileShare` for files, `RecordedHttp` for HTTP, a DuckDB database the test fills for databases). An integration's **Run tests** and a Sync script's **Test** (on generated rows) run in a process sandbox on the Workspace that may read the build folder and write its run's folder, with no network, no secrets and a time limit; the Runner runs that stand in for them today (CLI-8's test run, the Sync set's task `script-test`) are removed. On a machine with no container platform (a Windows 11 laptop without WSL, for example) they follow `sandbox.missing` (`docs/sandbox.md`, "When no sandbox answers"), with no Runner to fall back on: at `refuse` the test is refused with a message naming the setting, and at `allow` it runs as before the sandbox, labelled Unsandboxed (allowed), with an audit row | CLI-8 | M | one job passes its test on the Workspace and its run on a Runner with no change to its code; with no launcher, a test is refused naming the setting, and at `allow` it runs, carries the label and has its audit row; a test or a script that opens a socket or reads outside its folders fails; the Workspace starts no Runner run for either |
| SANDBOX-7 | HTTP recordings from a trial run: with recording on, in a channel that is not production, each request and response is saved with secrets and sign-in headers removed; the run's page offers it to add to the draft | SANDBOX-6 | M | a test: the recording replays in a Workspace test and holds no secret or sign-in header |
| SANDBOX-8 | The files, database and HTTP connection conformance suites, run weekly and on demand: against testenv's `sftp`, `ftps`, `s3` and `azurite` profiles, the database engines, and a new profile with an HTTP test API that has a known OpenAPI description | none | M | every shipped connector passes its suite in the weekly job |
| SANDBOX-23 | Our runtime image for wslc, published by the release: each release builds `DbDataSandbox/runtime-image` (the Linux runtime image with the unprivileged `USER` 65534), publishes it to ghcr.io, and writes it pinned by digest into `DbDataSandbox/src/DbDataSandbox/runtimes.wslc.yaml`, so the Windows install lists it under `runtimes` and `install.ps1 -InstallService` can start the service `DbDataSandbox`. Today the file ships no runtime and the service does not start until an administrator lists one or puts the image in `images\<runtime>.tar` (docs/sandbox.md, "Windows (wslc)"). Also the check by hand on Windows 11 (`Shared/tests/DbDataKit.Sandbox.WslcProbe/launcher-check.ps1`), where Windows 11 differs from Windows Server 2025 | none | S | a release's Windows package lists the image by digest; on the Windows Server 2025 runner the service started by `install.ps1 -InstallService` runs a request with the published image; the Windows 11 run's output is recorded |
| SANDBOX-12 | The host list of an HTTP connection ("Which hosts an HTTP connection may reach", in "Hosted connections"): the connection file gains the extra hosts, wildcards, deny entries and the hosts the sign-in goes to (its `connection/2` entry in `docs/formats.json` and its row in `docs/ui-editors.md` change with it); the console's connection screen edits them and labels an open connection "Reaches any host"; an open connection is accepted only where an administrator allows it, and refused elsewhere naming the setting. `HttpConnector` checks every request and paging link against the list and adds the sign-in only for a marked host. Today a request whose host is not the base address's is refused | none | M | tests: a request to an extra host goes out without the sign-in, and with it when the host is marked; a host off the list, and a denied host under a wildcard are refused before anything is sent; `*` is refused until an administrator allows it, then carries the label on the screen |
| SANDBOX-13 | Removing a package version's shared folder: the launcher takes a request that removes a folder under `shared` by its path, only from the account that shared it, and refuses while a run reads that folder. The Runner's package cleanup asks for it once a version is retired and no channel serves it. Example: Ana retires `orders` 1.3.0; after its last run ends, the Runner asks the launcher to remove `packages/orders/1.3.0`, and the removal is audited | none | S | tests: another account's removal is refused; a removal while a run reads the folder is refused; a retired version's folder is gone after its last run and its audit row is written |
| SANDBOX-14 | Review how the launcher is installed and updated. Today the Runner and the Workspace each carry a copy of the launcher, and each install copies it to `/opt/dbdatakit-sandbox` and restarts it. To settle: which copy wins when the two products are at different versions; whether a restart stops the other product's runs; who removes the launcher when both products are gone. The review also covers container mode: where the Runner and the Workspace run as container images, a package install of them on the host adds little; the host may then need only the launcher and the container platform, with the products shipped as images that reach the launcher through its mounted socket and folders. Options include a launcher installed and upgraded on its own, with each product requiring a minimum version. The outcome is a design for the owner, then the rework, which may also change the INSTALLER subject's Linux install | none | S | the owner has approved a design, and the install tests cover an upgrade of one product while the other's run is in flight |
| SANDBOX-18 | Interface packages for the run's own services: progress, steps, logs, the work queue and tracking get versioned interface packages with nothing else in them (like `DbDataKit.Connections.Api*`), split out of the job library; the library keeps the implementations, and a job compiles against the interfaces only | none | M | a test job that references only the interface packages and the connection APIs builds and runs on the Runner; the existing job tests pass unchanged |
| SANDBOX-19 | The in-process backing: an Unsandboxed (allowed) job's connection-API slots are filled with the connectors directly (`DbDataKit.Connectors`), with the binding's login in the job's process and the outbound list checked when each connection opens; today they are filled only with hosted handles | SANDBOX-18 | M | the same job passes sandboxed (hosted) and unsandboxed (in process) with no change to its code; an address off the list is refused in process too |
| SANDBOX-20 | The older direct clients (`ConnectionGrant`, `OutsideHttp`, the file clients) are marked unsupported for new jobs in their docs and by the code analyzers, as a warning; they keep working | SANDBOX-19 | S | an analyzer test: a job that uses one gets the warning naming the supported interface to use instead; existing jobs build unchanged |
| SANDBOX-22 | A versioning strategy for the job contract (the connection APIs and the run's services, their interfaces and the records they pass), brought to the owner as a design first: how a version is numbered and frozen (like `docs/formats.json`), what change is allowed within a version (adding a member with a default, adding a record field) and what needs a new version, how two versions co-exist in one Runner and in one job (side-by-side interface packages, or an old version served through the new one), how a package says which versions it was built against, and how the Runner refuses one it cannot serve. The design weighs at least (a) one package per API, with side-by-side packages for each major version and shims from an old version to the new, and (b) one package holding every version in V1/V2 namespaces or suffixes, where a new version may extend the old interface, a SemVer major release drops versions no longer supported, and separate shim packages keep the old ones working for a short migration; each with its cost to the suite's maintainers and to package authors. Goal: once an interface is stable and supported, moving to a new version is simple and safe. Left for later and blocks no other task (owner, 2026-12-03): until it is designed, the job contract stays interfaces and plain record classes in standalone projects (`.csproj`) with minimal dependencies, apart from the implementations, so the design costs at most minor rework | none | S | the owner has approved the design; it is written into the APIs' docs and `docs/formats.json` lists the stable interfaces |
| SANDBOX-24 | The run's own services (log, folders, progress and the other calls a job makes to the Runner) move out of `DbDataKit.Jobs` into a standalone project `Shared/src/DbDataKit.Jobs.Api` with minimal dependencies: interfaces and plain record classes only, referencing no implementation (not `DbDataKit.State`, not `DbDataKit.Runner.Protocol`), the same shape the `DbDataKit.Connections.Api*` projects already have. `DbDataKit.Jobs` keeps the code behind them and references the new project; jobs, the samples and the task host compile against the interfaces. This keeps the job contract apart from its implementations until SANDBOX-22 designs its versions (owner, 2026-12-03) | none | S | a test reads the new project's references and fails on any project or package beyond the connection API projects and the base library; the existing `DbDataKit.Jobs` and Runner suites pass unchanged |

## What exists today

- **App builds on the Workspace:** Bun runs in a container of the sandbox launcher, with no network and only the build's own folder, the pinned
  Bun and the package store (`docs/apps.md`). Where no launcher answers and `sandbox.missing` is `allow`, Bun runs as before: in a network
  namespace with no route and a cleared environment on Linux, as the server's own user, labelled Unsandboxed (allowed). On Windows and macOS, where no launcher runs,
  `sandbox.missing` decides the same way, and at `allow` the build runs without a namespace and says so.
  The Workspace's release package carries the pinned Bun in `bun/`, and every build checks the Bun it found against the pin built into the
  Workspace; another program runs only when its SHA-256 is in `apps.allowedBunSha256`, and the build's record says so (`docs/apps.md`).
- **Author SQL in DuckDB** (Build models, model tests, sample and seed queries): contained by DuckDB's own settings, with no process sandbox and no
  SANDBOX step: external access and extensions off, file reads limited to the folders the feature names (`allowed_directories`), the settings
  locked (`lock_configuration`), and no login or address of a target. A process sandbox would guard only against a fault in DuckDB itself, which
  is not worth a container per query.
- **The outbound list (`DbDataKit.Outbound`):** the destinations a service's own code may connect to. Programs the service starts can ignore it.
- **Runner tasks:** a task of code the suite ships runs in a process of its own, with memory and CPU limits (`DbDataKit.Runner.Limits`), and can
  reach anything the Runner's host can. A task of author code that declares the capability `hosted-connections` runs in a container of the
  sandbox launcher with the task host inside it, no network, no login and only its folders, and reaches the Runner through a socket in its run
  folder; any other version of author code runs in a process of its own only when an administrator allowed it (the posture setting
  `unsandboxed`, scope `<package>@<version>`), labelled and audited (`docs/integrations.md`, "How a package runs"). Not on Windows, and not
  in the console's embedded runner (SANDBOX-P56, SANDBOX-P57).
- **Hosted connections on the Runner:** a job's slot typed `IFilesConnection`, `IDatabaseConnection` or `IHttpConnection` opens as a handle the
  Runner's connector runtime serves over the runner protocol (`DbDataKit.Runner.Connectors`, `docs/integrations.md`, "Hosted connections"). The
  runtime holds the login, checks every call against the binding and the outbound list, traces it and audits it.
- **Direct connections in an allowed version:** a job opens a slot of the older kind (`ConnectionGrant`, `OutsideHttp`, `object`). The task host
  asks the Runner (`ResolveConnection`), receives the address and the login, and opens the connection inside the task's own process. The
  author's code and the password are in the same process, and an executable task can be given its login in environment variables. A sandboxed
  task is refused `ResolveConnection` and given no login variable.
- **Sync's drivers and scripts:** YAML and compiled drivers, `driver.csx` and metadata scripts load from NuGet packages and run inside the Sync
  engine's process, which holds the source's and target's logins.
- **Test doubles:** `RecordedHttp` (format `http-recording/1`) and `FakeFileShare` in `DbDataKit.Jobs.Testing`.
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
   the destinations of its outbound list (`outbound:` in `server.yaml`).
3. **Develop, test and debug on the Workspace.** An integration's tests, a Sync script's Test, a Sync driver or metadata script, and a data model's build
   and tests. These run in a sandbox with no network, no real source or target, and no secrets. They reach fakes, recorded or generated responses,
   sample data and DuckDB through hosted connections.
   Today: a data model's tests run in DuckDB with external access off. A script's Test stages the Sync set on a Runner. An integration's tests run in
   a child process with the server's access.
4. **Integrations on the Runner.** An integration's tasks, which are the author's code, run sandboxed. They reach outside systems only through hosted
   connections bound in the run's channel, with the connector runtime enforcing the outbound list. Bulk work runs as a runtime function in the connector runtime.
   Today: the task process holds its logins and opens its own connections.
5. **Our own engines on the Runner.** Sync, Build, the Store, the metadata reader, delivery and quality. This is our code, provided by the suite, with
   its own connections and the Runner's limits. Their author-supplied pieces move to the sandbox later: Sync's scripts and drivers, and a Build model's
   macros if it gains any.
   Today: as described here, with Sync's scripts and drivers inside the engine's process.
6. **Connectors.** The code that implements a hosted connection: the SFTP client, the HTTP client and each database's client. A shipped connector
   runs in the connector runtime. A version of an added connector runs there when an administrator trusts that version. Built and tested as the
   section "Building and testing connectors" says, not inside a sandbox.
7. **Services that call out for themselves.** The Gateway's report catalog reads, model providers for agents, and the console's delivery. This is our
   code in a service process, limited by the service's outbound list. Whether PLUGINS' plugins run sandboxed is that subject's to decide; the sandbox
   library is open to it.
8. **Apps in the browser.** Already contained by the Gateway's content security policy. Out of scope here.

## The sandbox

**One policy, every platform.** The Runner and the Workspace ask the sandbox launcher to run author code under a sandbox policy. Every caller
writes the policy the same way, on every platform:

- **files:** the run's own folder, which it may write, and the read-only folders the request names. Nothing else of the host is visible.
- **network:** none. A sandbox host list is for later ("Later").
- **environment:** cleared, plus the variables the caller names.
- **identity:** never the service's own. The process runs as the sandbox account, an unprivileged account the launcher sets for every container,
  with no capabilities, no logins, no ticket cache and no access to the service's secret store. A request cannot name another account.
- **limits:** memory, CPU, process count and wall time, each under a ceiling the administrator sets. The container platform enforces them.

Example: an integration's test on the Workspace gets read access to its build folder, write access to its run's folder, no network and a 5-minute
limit.

**The sandbox launcher.** Author code runs in containers that the sandbox launcher starts. The launcher is a small service on the host,
`dbdatakit-sandbox`, outside any container. It alone opens the socket of the container platform (Docker's, or rootful Podman's), and it answers the
Runner and the Workspace on a socket of its own (a named pipe on Windows). For each run it starts a fresh container of our runtime image and fills
in every option itself. A request that asks for anything else is refused. The launcher's account is as trusted as root, so the launcher stays
small and audited.

**The launcher on Linux is built.** `docs/sandbox.md` describes it: the request and its checks, the run as a handle (the launcher names the
run's folder, gives it to the caller's group and deletes it when the connection closes), sharing a folder into `shared`, the container's options,
the settings file with a default and a key for every limit, the install, gVisor and `sandbox.missing`. The text that stood here (the request, what
the launcher checks and fills in) moved there.

**How the launcher reaches the container platform.** The launcher holds the platform's socket. Access to Docker's socket is equal to root on the
machine (Docker's documentation, "Docker daemon attack surface"), so the launcher's account is as trusted as root. The launcher builds each
request body to the platform itself, so a caller can only fill the fields the launcher reads. Two other ways were compared and not used:

- **A socket proxy that filters requests**, such as Tecnativa's `docker-socket-proxy`, allows or refuses by path and method. Allowing
  `POST /containers/create` then allows every option of the body, `Privileged` and host binds included.
- **A Docker authorization plugin**, such as Open Policy Agent's `opa-docker-authz`, sees the body and can check it, but it checks a body the
  caller wrote. A fault in that path has let requests past before: in CVE-2024-41110, a request sent with an empty length reached the plugin
  without its body (fixed in Docker 27.1.1 and the supported older lines).

Rootless Docker or Podman under the launcher's own account is a follow-up ("Later").

**Folders.** The launcher owns a tree of folders, for example `/var/lib/dbdatakit-sandbox`, with `runs` for the runs' folders and `shared` for
the folders a run reads.

- A caller names a run and folders relative to `shared`, never a path on the host. A Runner on the host and a Runner in a container send the same
  request, and nothing is translated.
- When the Runner runs in a container, its install mounts the launcher's socket and folders into the Runner's container, for example host
  `/var/lib/dbdatakit-sandbox/runs` at `/sandbox/runs`. The Runner writes a run's inputs and reads its outputs there. A Unix socket works across
  mount namespaces, and its peer credentials report the caller's account as the host sees it.
- The container platform follows links when it binds a folder, and its API takes paths, never open handles. A folder the launcher binds must
  therefore be in a tree that callers cannot change between the launcher's check and the bind, or a caller could swap a checked folder for a link.
  Callers write only inside a run's folder, which is bound at `/work` and never followed as a source.
- The sandbox account may write only its run's folder, and only it and the calling service reach that folder; a package's files reach `shared`
  through a share the launcher seals (`docs/sandbox.md`, "A run and its folder" and "Sharing files with runs").

Two other ways were compared and not used: named volumes with a subpath (Docker 26 and later), which ties the layout to Docker's volumes and was
not checked on Podman; and a launcher that translates paths by asking the platform for the calling container's mounts, which has to find the
calling container from its process and breaks when a mount changes.

**gVisor.** An administrator can set the launcher's container runtime to gVisor's `runsc`, so each container runs on a kernel of its own and a
bug in the host's kernel is harder to reach from a run. Ubuntu's `runsc` package (release 20230807) runs the same options under Docker with
`--platform=ptrace` (checked): the container sees a kernel of its own (`uname -r` says 4.4.0), only a loopback, the prototype's account and no
capabilities. gVisor's newer `systrap` platform hung on the machine of the check, a virtual machine with kernel 6.18. The launcher's tests pass
under `runsc` with three differences (checked): a connection fails with "Host is unreachable" instead of "Network unreachable", a write to a
read-only folder as the sandbox account fails with "Permission denied" instead of "Read-only file system", and the container's process limit also
counts gVisor's own processes: with a limit of 20 the container does not start, with 64 a two-process pipeline failed at times, and a run that
passes its limit ends whole (exit 2, no output) instead of failing one fork. On a hosted runner (Ubuntu 24.04, kernel 7.0) the same runsc passes
the tests, registered with `--network=none` (otherwise it refuses a container Docker gives no network namespace) and `--systemd-cgroup` (Docker
drives cgroups through systemd there). Ubuntu 26.04's runsc (20240729, built with Go 1.25) panics at random when a container starts, on both
the ptrace and the systrap platform. gVisor's own release 20261116 (`DbDataSandbox/src/DbDataSandbox/gvisor.pin`) passes the tests on ptrace,
says "Network unreachable" and "Read-only file system" as runc does, and reports the kernel 4.19.0-gvisor. The launcher chooses the runtime
itself (`runtime` in its settings file), and a request cannot name one; under `runsc` it adds an allowance for gVisor's own processes to a run's
process limit. A run under gVisor starts about 150 ms slower than under runc ("Start times").

**Start times**, mean of 10 or 20 runs on the spike's machine (4 cores) unless a row names another, checked:

| Start | Time |
| --- | --- |
| `/usr/bin/true` without a container | 1 ms |
| a .NET program (prints one line) without a container | 25 ms |
| a fresh container through the launcher (create, start, wait, read the output, remove), `runtime-deps:10.0-alpine`, `true` | 133 to 139 ms |
| the same with the `docker run --rm` command | 174 to 199 ms |
| a .NET program in a fresh container (`runtime:10.0` and `runtime:10.0-alpine`, `docker run --rm`) | 206 to 213 ms; 581 ms on the first runs after the pull |
| a fresh container under gVisor (`ptrace`), `true`; a .NET program | 293 ms; 484 ms |
| a fresh container on rootless Podman, `true` (command; through the launcher) | 271 ms; 310 ms |
| a command run in a warm container through the API (`exec`); the same .NET program with `docker exec` | 52 to 59 ms; 99 ms |
| cleaning a warm container between runs: killing what the run left and emptying `/work` and `/tmp` (2,000 files) | 65 to 90 ms |
| wslc on the Windows Server 2025 runner (2 cores), ten runs in two jobs: a session's `Start()`, which returns before its virtual machine boots | 23 to 35 ms; 254 to 352 ms for the first session on the machine |
| the same: the first container in a session started again, its image in the session's storage (the virtual machine boots) | 3.2 to 4.4 s |
| the same: a fresh container in a running session (create, start, wait for its exit, delete), `true`, `runtime-deps:10.0-alpine` | mean 460 to 779 ms per ten; 429 ms to 1.5 s |
| the same: pulling `runtime-deps:10.0-alpine` into a new session's storage | 2.8 to 10.9 s |

**A fresh container for every run.** On Linux, the launcher starts a fresh container for each run and removes it when the run ends, so a run
starts with nothing left by the one before: no files, no processes and no changed state inside the container. It costs about 140 ms per run
(checked). On Windows, a wslc session is a virtual machine and starts far slower than a container, so the launcher keeps one session running and
starts a fresh container in it for each run. Example: Ben's task runs every minute on Ana's Runner and takes about a second; each run gets its own
container and takes about 1.14 s.

Reusing a warm container saves little on Linux: about 55 ms to run a command in it, plus 65 to 90 ms to clean it afterwards (checked). The cleaning
would have to stop every process and empty `/work`, `/tmp` and `/dev/shm`, and it cannot undo what an escaped run changed inside the container.
Limits apply to a container, so a warm container could serve only one run at a time.

**What the launcher spike found on Linux.** The prototype is now the library `Shared/src/DbDataKit.Sandbox` (`SandboxLauncher`,
`SandboxRequestCheck`, `DockerApi`, `SandboxClient`), with its tests in `SandboxLauncherTests` of `Shared/tests/DbDataKit.Sandbox.Tests`. It answers one request per connection on a Unix socket. The findings were
checked on Ubuntu 24.04 with Docker 29.10 (cgroup v1, runc), as root and as an account in the `docker` group, and by the tests in the Linux leg of
the Shared CI job (`ubuntu-latest`, which runs Docker and lets the runner's account use it):

- **No network.** The container has only a loopback (`/sys/class/net` lists `lo`). A connection to the loopback is refused, and a connection to an
  address of the machine or to any outside address fails with "Network unreachable". The test's listener on the machine sees no connection.
- **Only its folders.** Apart from the engine's own mounts (the image's root, `/proc`, `/dev`, `/sys`, `/tmp`, three files under `/etc` and the
  init), the container's mount table holds `/work` and the read-only folders the request named. A write to `/etc` or to a read-only folder fails
  with "Read-only file system"; a file written to `/work` appears in the run's folder on the host.
- **The account.** The process runs as the prototype's account, 65534, with every capability gone (`CapEff` and `CapBnd` 0), `NoNewPrivs: 1` and seccomp in filter mode.
  As root inside a container started with these options, `unshare` and `mount` are refused.
- **Limits.** A process limit of 16 stops a shell that starts 40 processes ("can't fork"). Under a 64 MB memory limit, a shell that holds 200 MB is
  killed (exit 137). A run past its time limit is killed and removed. CPU is limited through the CPU quota (`cpu.cfs_quota_us` 100000 for 1 CPU).
- **Podman.** Rootless Podman 4.9.3, started as an ordinary account with `podman system service`, answers the prototype's Docker API calls
  (`DBDATAKIT_TEST_CONTAINER_SOCKET`): 25 of the 26 tests pass. The one that fails is the limits test: on cgroup v1, rootless Podman ignores memory,
  CPU and process limits and says so. Rootless limits need cgroup v2 with systemd delegating the controllers (from documentation: Podman and Docker's
  rootless guides). With a read-only root, Podman also mounts empty in-memory folders at `/run` and `/var/tmp`.
- **Reaping.** Without an init, a process a run leaves behind stays as a zombie, because the container's first process does not reap it (checked).
  The launcher starts every container with Docker's init (`Init`).

**wslc on Windows 11.** On Windows 11 and Windows Server 2025, which ships wslc (GitHub's hosted Windows runners have it), the same launcher runs
as a Windows service and answers the same request on a named pipe. The service runs under an account with a profile; on the runner, wslc ran
under a local account and under a virtual service account alike ("What the CI check found", below). Microsoft supports wslc only for development workloads today, on Windows Server as well, so the Windows launcher is for
development and test installs, and production runs on Linux. It calls wslc's
own API (the package `Microsoft.WSL.Containers`), because the Docker engine inside a wslc session is not offered to Windows programs. The launcher
keeps one wslc session running and starts a fresh container in it for each run, with no network, the run's folder and the read-only folders as
volumes, and every capability dropped. wslc's public API has no account, read-only root, or memory, CPU or process limit per container:

- the container runs as its image's `USER`, so our runtime image sets the sandbox account;
- the session's memory and CPU are the limit of every run in it, and the administrator sizes the session;
- the launcher enforces each run's time limit itself.

The install sets no machine-wide wslc policy: `AllowWSLContainerPrivileged` and `WSLContainerRegistryAllowlist` apply to every user of wslc on the machine, so they are optional hardening an administrator may set on a machine used only by the suite. wslc starts
from a service (checked in CI on Windows Server 2025, below).

**What the CI check found on Windows Server 2025**, checked by the job `Sandbox wslc check (Windows Server 2025)`
(`.github/workflows/sandbox-wslc.yml`, runs 46575201775 and 46662178386) with the probe `Shared/tests/DbDataKit.Sandbox.WslcProbe` (`wslc-probe.exe`,
driven by its `wslc-check.ps1`, which also runs by hand on a Windows 11 machine as an administrator). The job takes about 6 minutes of a Windows runner, so it runs on pull requests and pushes that change
`Shared/src/DbDataKit.Sandbox`, the probe, the workflow or `Directory.Packages.props` (where the wslc package's version is), and anyone can start it
by hand; a change elsewhere in Shared does not start it. The launcher's own Windows checks run in the same job (docs/sandbox.md, "Windows (wslc)"):

- **wslc is there.** The runner `windows-2025` is Windows Server 2025 Datacenter 24H2 (build 26100.33828), a Hyper-V virtual machine with 2 cores
  and 16 GB that runs a hypervisor of its own, so nested virtualization works. The features Hyper-V, VirtualMachinePlatform and
  Microsoft-Windows-Subsystem-Linux are enabled, and WSL 3.0.5.0 is installed (the program "Windows Subsystem for Linux" and the package
  `MicrosoftCorporationII.WindowsSubsystemForLinux` 3.0.5.0). `wslc.exe` is in `C:\Program Files\WSL`, on the `PATH`; `wslc --version` says
  `wslc 3.0.5.0` (the file's own version is 5.0.1.1). `WSLService` runs and starts automatically. `WslcService.GetMissingComponents()` names
  nothing and `GetVersion()` says 3.0.5. Containers run on the kernel 6.18.58.1-microsoft-standard-WSL2.
- **From a service under a local account.** The job creates the local account `wslcprobe`, grants it "Log on as a service" and registers the
  probe as a service under it. In session 0, the service manager loads the account's profile (it creates `C:\Users\wslcprobe` on the first start),
  and the probe starts its session and passes every check below, with the session's storage in a folder the job made and with it under the
  account's local application data.
- **From a service under a virtual account.** The same service under `NT SERVICE\WslcProbeVa` passes every check too, with the storage in a
  folder and under its profile (`C:\Windows\ServiceProfiles\WslcProbeVa\AppData\Local`), which the service manager loads. There is no error
  to record: on WSL 3.0.5 a virtual account works, so the launcher service runs as one.
- **What a container reaches.** With networking `None`, every capability dropped, the run's folder at `/work` and a shared folder read-only at
  `/shared`: the container has only `lo`; a connection to 1.1.1.1 fails with "Network unreachable" and one to the loopback is refused; `CapEff`,
  `CapPrm` and `CapBnd` are 0, seccomp is in filter mode, and `NoNewPrivs` is 0 (wslc does not set it); a file written to `/work` appears in the
  Windows folder; a write to `/shared` fails with "Read-only file system"; the only Windows folders in its mount table are `/work` and `/shared`
  (virtiofs), `/mnt` is empty, and a file next to those folders is not found; `mount` and `unshare` are refused. The process runs as the image's
  account (root in `runtime-deps:10.0-alpine`), and the container's root is writable.
- **The time limit.** A container running `sleep 600`, stopped by the probe with `SIGKILL` after 3 s, ends with exit 137 within about 240 ms of
  the stop.
- **The policy.** With `AllowWSLContainerPrivileged` set to 0, a container with an added capability (`SYS_ADMIN`) is refused when it is created,
  with 0x80040614 "Linux capability additions are disabled by the computer policy." A container with `Privileged` set is created and runs under
  the policy as without it, but it gets only the engine's default capabilities (`CapEff` 00000000a80425fb, without `CAP_SYS_ADMIN`) and cannot
  mount. Without the policy, an added `SYS_ADMIN` gives a container that can mount. So the policy does not hold a privileged container on its own:
  the launcher never sets `Privileged` and never adds a capability, and the CI check keeps asserting that a privileged container cannot mount. If a
  later WSL changes that, the check fails, the failure is shown in testing, and the owner decides what to do; nothing is reported to Microsoft by
  default.

What is known of wslc, from the package `Microsoft.WSL.Containers` 3.0.5 (its nuspec, `README.MD`, `include/wslcsdk.h`, activation manifest) and the
WSL repository `github.com/microsoft/WSL` (documentation under `doc/docs/api-reference`, `intune/WSL.admx`, `msipackage/package.wix.in`, and the
source of `src/windows/service/exe/WSLCSessionManager.cpp`, commit f753835d of 2026-11-26). Not run: this machine has no Windows.

- **Licence and versions.** MIT, by Microsoft. On NuGet: 2.9.3 (2026-06-26), 2.9.9 (2026-08-25), 3.0.1 (2026-09-29), 3.0.3 (2026-10-13) and 3.0.5
  (2026-11-10). The package holds a native library per architecture (x64 and ARM64, about 15 MB in all), a C header, a WinRT description and a C#
  projection for `net8.0-windows10.0.19041.0`. The projection was compiled against the Windows SDK projection 10.0.26100.79, so a project that
  uses it targets `windows10.0.26100.0` and sets `WindowsSdkPackageVersion` to 10.0.26100.80 or later (checked: it does not build otherwise). It needs the WSL runtime installed (`wsl --install --no-distribution`) and the Virtual Machine
  Platform feature; `WslcService.GetMissingComponents()` says what is missing, and session features added later fail on an older runtime with
  `RuntimeUpdateNeeded`. WSL sends diagnostic data through Windows telemetry, which the machine's diagnostic-data setting turns off
  (`DATA_AND_PRIVACY.md`).
- **The API's shape.** A `Session` is one lightweight virtual machine with a name, a storage folder, a CPU count and a memory size (2 CPUs and
  2,000 MB unless set). A session pulls, imports and loads images and creates containers. A container has an image, an init process (command,
  working folder, environment), a networking mode (`None` or `Bridged`), volumes (a Windows folder, a container path, read-only or not), port
  mappings, `Privileged`, and capabilities to add or drop. The public API has no account, read-only root, memory, CPU or process limit per
  container: a container runs as its image's `USER`, and the session's memory and CPU are the limit of everything in it.
- **Docker's API.** Inside the session's virtual machine, `wslcsession.exe` drives a Docker engine over its socket in the machine
  (`DockerHTTPClient.cpp`), and the per-container options it holds internally (account, memory, CPU, mounts) are Docker's. That socket is not
  offered to Windows programs, so the launcher would call wslc's own API on Windows and Docker's on Linux.
- **From a service in session 0.** The documentation does not say. The source does not refuse it: the session manager runs in `WslService`
  (session 0, LocalSystem) and starts the per-session process `wslcsession.exe` through COM with the caller's own token, launched as the caller; its
  launch and access rights allow Authenticated Users, the account itself and SYSTEM. Unlike a WSL distribution, which refuses LocalSystem
  (`WSL_E_LOCAL_SYSTEM_NOT_SUPPORTED`), the container session manager has no such check, and nothing in it reads the Windows session or asks for a
  signed-in user. A session's default storage is under the caller's local application data, so a virtual account (`NT SERVICE\…`) needs its
  profile, which the service manager loads; the launcher can give an explicit storage folder instead. Windows folders are shared into the container
  by a file server started as the caller, so the container reaches only what the launcher's account may read. An elevated caller can open every
  session on the machine, and a session's name, its creator's SID and process id are visible to every account, so a session name holds no secret.
  The CI check above answers it: a session starts under `NT SERVICE\…` on WSL 3.0.5 (checked).
- **Controls for administrators** (`intune/WSL.admx`, registry `HKLM\Software\Policies\WSL`): `AllowWSLContainer` (0 blocks wslc for every
  account and program), `AllowWSLContainerPrivileged` (0 refuses privileged containers and added capabilities, with `WSLC_E_CAPABILITY_ADDITIONS_DISABLED`),
  `WSLContainerRegistryAllowlist` (the registries images may be pulled from), and WSL's own `AllowWSL`. The same settings are offered through Intune.
  An administrator may set `AllowWSLContainerPrivileged` to 0 and list the registry of our runtime image on a machine used only by the suite; the install does not, because both apply to every user of wslc on the machine.

**Checking wslc by hand on Windows 11.** The CI check answers these questions on Windows Server 2025; on Windows 11 the check by hand is needed
only where Windows 11 differs, and the CI job's script `Shared/tests/DbDataKit.Sandbox.WslcProbe/wslc-check.ps1` runs the same probes there. On a Windows 11 machine with WSL installed (`wsl --install --no-distribution`, then a restart) and the
.NET 10 SDK, in a PowerShell window run as an administrator:

1. `mkdir C:\wslcprobe\work, C:\wslcprobe\out; Set-Content C:\wslcprobe\secret.txt "do not read"`
2. `dotnet new worker -o C:\wslcprobe\probe; cd C:\wslcprobe\probe; dotnet add package Microsoft.WSL.Containers --version 3.0.5; dotnet add package
   Microsoft.Extensions.Hosting.WindowsServices --version 10.0.0`; in `probe.csproj` set
   `<TargetFramework>net10.0-windows10.0.26100.0</TargetFramework>` and add `<WindowsSdkPackageVersion>10.0.26100.80</WindowsSdkPackageVersion>`;
   delete `Worker.cs` and replace `Program.cs` with the code below (it builds; checked on Linux with `EnableWindowsTargeting`):

   ```csharp
   using System.Text;
   using Microsoft.WSL.Containers;

   var builder = Host.CreateApplicationBuilder(args);
   builder.Services.AddWindowsService();
   builder.Services.AddHostedService<Probe>();
   builder.Build().Run();

   sealed class Probe(IHostApplicationLifetime life) : BackgroundService
   {
       protected override async Task ExecuteAsync(CancellationToken stop)
       {
           var log = new List<string> { $"account {Environment.UserDomainName}\\{Environment.UserName}, session {System.Diagnostics.Process.GetCurrentProcess().SessionId}" };
           try
           {
               log.Add("missing " + string.Join(",", WslcService.GetMissingComponents()));
               var v = WslcService.GetVersion();
               log.Add($"wsl {v.Major}.{v.Minor}.{v.Revision}");
               var watch = System.Diagnostics.Stopwatch.StartNew();
               using var session = new Session(new SessionSettings("dbdatakit-probe-" + Environment.UserName, @"C:\wslcprobe\store-" + Environment.UserName));
               session.Start();
               log.Add($"session started in {watch.ElapsedMilliseconds} ms");
               await session.PullImageAsync(new PullImageOptions("mcr.microsoft.com/dotnet/runtime-deps:10.0-alpine"));
               for (var i = 0; i < 3; i++)
               {
                   watch.Restart();
                   var output = new StringBuilder();
                   var exited = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                   var settings = new ContainerSettings("mcr.microsoft.com/dotnet/runtime-deps:10.0-alpine")
                   {
                       NetworkingMode = ContainerNetworkingMode.None,
                       CapabilityDrops = new List<string> { "ALL" },
                       Volumes = new List<ContainerVolume> { new(@"C:\wslcprobe\work", "/work", false) },
                       InitProcess = new ProcessSettings
                       {
                           CommandLine = new List<string> { "sh", "-c", "id; ls /sys/class/net; wget -T 3 -q -O /dev/null http://1.1.1.1 2>&1; " +
                               "grep CapEff /proc/self/status; echo ok > /work/ok.txt && echo wrote; ls /mnt /mnt/c 2>&1 | head -3" },
                           OutputMode = ProcessOutputMode.Event,
                       },
                   };
                   using var container = session.CreateContainer(settings);
                   container.InitProcess.OutputReceived += data => { lock (output) output.Append(Encoding.UTF8.GetString(data)); };
                   container.InitProcess.ErrorReceived += data => { lock (output) output.Append(Encoding.UTF8.GetString(data)); };
                   container.InitProcess.Exited += code => exited.TrySetResult(code);
                   container.Start();
                   var code = await exited.Task.WaitAsync(TimeSpan.FromSeconds(60), stop);
                   container.Delete(DeleteContainerOption.None);
                   log.Add($"run {i}: exit {code} in {watch.ElapsedMilliseconds} ms: {output.ToString().ReplaceLineEndings(" | ")}");
               }
               session.Terminate();
           }
           catch (Exception e)
           {
               log.Add($"failed: 0x{e.HResult:X8} {e}");
           }
           File.WriteAllLines(@"C:\wslcprobe\out\probe-" + Environment.UserName + ".txt", log);
           life.StopApplication();
       }
   }
   ```

3. `dotnet publish -c Release -r win-x64 -o C:\wslcprobe\bin`
4. As yourself, in a window that is not elevated: `C:\wslcprobe\bin\probe.exe`. Expected in `C:\wslcprobe\out\probe-<you>.txt`: nothing missing,
   the session's start time, and three runs that print a uid, only `lo`, "Network unreachable" (or "bad address"), `CapEff: 0000000000000000`,
   `wrote`, and no `C:` drive under `/mnt`; `C:\wslcprobe\work\ok.txt` exists.
5. As a service under a virtual account in session 0, as the administrator: `sc.exe create WslcProbe binPath= C:\wslcprobe\bin\probe.exe obj=
   "NT SERVICE\WslcProbe"`, then `icacls C:\wslcprobe\bin /grant "NT SERVICE\WslcProbe:(OI)(CI)RX"; icacls C:\wslcprobe\work, C:\wslcprobe\out
   /grant "NT SERVICE\WslcProbe:(OI)(CI)M"; mkdir C:\wslcprobe\store-WslcProbe; icacls C:\wslcprobe\store-WslcProbe /grant
   "NT SERVICE\WslcProbe:(OI)(CI)F"`, then `sc.exe start WslcProbe`. After a minute, `C:\wslcprobe\out\probe-WslcProbe.txt` should show session 0
   and the same results as step 4. A `failed:` line with its code is the answer to the service question.
6. The same under LocalSystem: `sc.exe config WslcProbe obj= LocalSystem`, `sc.exe start WslcProbe`; the file is `probe-SYSTEM.txt`
   (Environment.UserName is `SYSTEM`).
7. The policy: `reg add HKLM\Software\Policies\WSL /v AllowWSLContainerPrivileged /t REG_DWORD /d 0 /f`, set `Privileged = true` in the probe's
   settings, publish and run step 4 again: expected `failed: 0x80040614`. Then `reg delete HKLM\Software\Policies\WSL /v AllowWSLContainerPrivileged /f`.
8. Clean up: `sc.exe delete WslcProbe; Remove-Item -Recurse C:\wslcprobe`.

Send back the probe files. They answer whether wslc starts from a service under `NT SERVICE\…` and under LocalSystem, how long a session takes to
start, how long a container takes in a running session, and whether the policy refuses a privileged container.

**Where no container platform runs.** A setting per service, `sandbox.missing`, decides what happens to author code on a machine where the
launcher has no container platform (`docs/sandbox.md`, "When no sandbox answers"; a missing line is `refuse`):

- `refuse`, the value a new install starts with: the run fails and its message names the setting. Example: on a Runner on a Linux machine with
  neither Docker nor Podman, Ben's runs fail with "This Runner has no container platform for its sandbox (neither Docker nor Podman answers). To
  run author code without a sandbox, set `sandbox.missing: allow`".
- `allow`: the work runs in its own process, with the connection APIs backed by the connectors directly ("The job contract"), labelled Unsandboxed
  (allowed), and each run is audited.

Today that covers a Linux machine without Docker or Podman, Windows Server, macOS, and a Windows 11 machine until the Windows launcher is built.

**Why not Bubblewrap or MXC.** The first spike tested two ways in which the services start sandboxes themselves, without containers.

- **Bubblewrap**, called by the Runner and the Workspace on Linux, gives a run no network and only its folders, and starts in a few
  milliseconds (checked; the tests `BubblewrapNetworkTests` in `DbDataKit.Sandbox.Tests`). Each service would need its systemd unit to allow user
  namespaces and to leave out `ProtectKernelTunables`, and on Ubuntu 24.04 an AppArmor profile for `bwrap` or the machine-wide limit on user
  namespaces turned off. The run's account is the service's own uid, unless the install reserves subordinate ids. In a Docker container it
  starts only with Docker's seccomp profile relaxed. The launcher needs none of those changes, and the run's account is never the service's.
- **MXC** (Microsoft's sandboxing library, NuGet `Microsoft.Mxc.Sdk` 1.1.0, MIT, first released in October 2026) wraps Bubblewrap on Linux,
  ProcessContainer on Windows 11 24H2 and later, and Seatbelt on macOS. It does not support Windows Server. Its Windows library sends four Required
  diagnostic events to Microsoft that no setting turns off, unless the release job builds that library from source with the Rust toolchain. Its
  policy has a time limit only, so memory, CPU and process limits would still be ours. On Linux the container platform gives the same isolation
  with less of our code, and wslc covers Windows 11.

The full findings of that spike are in the history of this file, at commit 0e65d0cc4.

**Windows Server, later** ("Later"), from Microsoft's documentation of AppContainer (`CreateAppContainerProfile`, `SECURITY_CAPABILITIES`, job objects): the
same launcher service, on the same named pipe and with the same request, could start a process in a plain AppContainer instead of a container. A
process with no capabilities has no network; it reaches only the files whose access lists name its AppContainer SID, so the launcher grants that
SID on the run's folder and the read-only folders; a job object holds the memory, CPU, process and time limits. AppContainer works on Windows Server
2012 and later and needs no administrator rights, so a service under a virtual account can use it. The code runs on the host's kernel and its own
Windows runtime, with no Linux image, so a runtime in the launcher's list would name a Windows program (for example the .NET task host) instead of
an image.

**WebAssembly (low priority).** A second way to run runtime functions and integrations written in languages with good WebAssembly support
(Rust, Go, JavaScript, Python). It runs inside the connector runtime through a WebAssembly runtime such as Wasmtime, with the connection APIs as a WIT interface. It is
the same on every platform, including Windows Server. C# stays on the process sandbox: C# compiled to WebAssembly is experimental, and a Roslyn script
would need the .NET runtime itself compiled to WebAssembly. Without a worker process, an escape from the WebAssembly runtime lands next to the connector runtime's logins, so
the WebAssembly runtime may run in a worker process that holds only the run's bindings.

## The job contract

Everything an integration job needs from the Runner and from the outside systems it is bound to goes through versioned interfaces: the connection
APIs (files, database, HTTP), and the run's own services (progress, steps, logs, the work queue, tracking). These calls are supported. Each interface
has three implementations, chosen by how the job runs, with no change to the job's code:

- **Sandboxed:** hosted. Each call goes over the runner protocol to the connector runtime, which opens the connection, checks the call, traces it and
  audits it.
- **Unsandboxed (allowed):** in process. The same interfaces are backed by the connectors directly, with the binding's login inside the job's process,
  checked against the outbound list when each connection opens. The job may also use anything else: NuGet packages, system libraries, its own network
  or file access, and our older direct clients (`ConnectionGrant`, `OutsideHttp`, the file clients). Those calls are unsupported but not blocked. An
  administrator allows each version on purpose, and the console and the audit label it.
- **In a job's tests on the Workspace:** fakes, recordings and generated responses for every connection (SANDBOX-6). A test is not a run: nothing in
  it reaches a real system.

A run is always real. A run in a test channel is a real, end-to-end run against that channel's own connections; it uses recorded, faked or generated
data only if a connection in that channel is bound to such a source, which is not built.

## Hosted connections

**What a connection is.** A connector is a package of trusted code that the connector runtime loads. A binding in a channel names the connection a
slot uses, and the connector runtime opens it. Author code never holds the connection itself. It holds a connection handle, and every call on the
handle is an operation the connector runtime carries out.

**Connectors come from packages, the way Sync's drivers do.** A connector is a NuGet package with a manifest naming the connector, the connection
APIs it implements, its settings, and the version of each connection API it was built against. The connector runtime pulls the packages a run's
bindings need, as Sync restores a driver's libraries today. A shipped connector is trusted. A version of an added connector is not loaded until an
administrator trusts that version (the section "Building and testing connectors").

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

**A connector may implement several connection APIs.** One sign-in to one service can offer several: `azure-storage` offers files (Blob), key-value (Table) and
messages (Queue); `cosmos` offers documents, or MongoDB documents when the account uses that API; Snowflake offers a database, file stages and HTTP.
The connector's manifest lists what it offers. A slot names the connection API it uses, so one connection can serve several slots: a job's `uploads` slot uses
Azure Storage's files connection API, and its `checkpoints` slot uses its key-value connection API, with one sign-in and one binding.

**API description profiles for HTTP.** A binding of an HTTP connection can carry a description of the API:

- **OpenAPI (now):** a typed client for the author; the binding can allow named operations only (`getOrders`, not every path); requests and responses
  are checked against the schema; the same document drives the generated fake responses for tests.
- **GraphQL (on demand):** the connector runtime parses each operation and enforces an allow-list of operations (or persisted queries) and depth and cost limits; the
  schema drives typed results and fakes.
- **OData (low priority):** queryable REST described by `$metadata`, mapped onto reads in the documents connection API as well as HTTP.
- **gRPC, SOAP / WSDL (on demand).**

Example: Ben's `crm` slot is bound to a GraphQL API with a profile that allows `query Orders` and `mutation MarkExported`. A `mutation DeleteCustomer`
is refused before it leaves the connector runtime, with a message naming the binding's allowed operations, and the refusal is audited.

**What a database binding may do.** A binding of a database connection says which schemas and tables the slot sees, read-only or writable per table;
which kinds of statement it may run (only `SELECT`; `SELECT` and `INSERT`; DDL too); and limits on rows and time. The connector runtime checks them before a
statement runs, using the SQL parsing the suite already has (polyglot-sql, `DbDataKit.Dialect`).

Example: Ben's `erp` slot may read `sales.orders` and `sales.lines` and run nothing but `SELECT`. A job that sends `delete from sales.orders` is refused
before the statement reaches the server.

**Which hosts an HTTP connection may reach.** Each HTTP connection lists the hosts it may reach. The list starts with the host of the
connection's base address. The author adds an extra host on purpose when the API sends the job elsewhere, such as the storage host that a paging
or download link points to.

- An entry is a host or a wildcard, such as `*.blob.core.windows.net`.
- A deny entry carves an exception out of a wildcard: `*.blob.core.windows.net` with `backup.blob.core.windows.net` denied reaches every storage
  account but that one.
- `*` makes an open connection that may reach any host. The connector accepts it only when an administrator allows it, and the connection's screen
  labels it "Reaches any host". An open connection is an ordinary HTTP connection with that one entry.
- The sign-in goes only to the hosts the author marks for it. By default that is the base address's host alone, so an extra host gets no sign-in
  unless the author marks it.
- The connector checks every call against the list: each request and each paging link. A host that is not on the list is refused before
  anything is sent. The connector runtime audits each call, and each refusal, as part of the outbound list.

Example: Ana's integration calls `api.vendor.com`, which answers with download links on `files.vendor-cdn.net`. Ana adds `files.vendor-cdn.net` to
the connection as an extra host with no sign-in. The job downloads the files without the API key ever reaching the CDN. A link to any other host is
refused and audited.

**What the connector runtime does on every call.** It checks the call against the binding (the slot, the channel, read or write access); checks the address against
the outbound list; traces the call (who, which slot, what operation, how much data, how long); records it in the audit; and classifies failures the same
way for every kind.

Example: Ben's job calls `supplier.Send(GET /orders?page=3)`. The connector runtime checks that `supplier` is bound in `prod` to `https://api.supplier.example`,
that the address is on the Runner's outbound list, adds the sign-in, sends the request, and records "run 4182, slot supplier, GET /orders, 200, 48 KB,
310 ms". If the job asks for `https://other.example`, it is refused with a message naming the binding, and the refusal is audited.

**How author code reaches the connector runtime.**

- **A .NET job in a process sandbox:** through the runner protocol, which gains the operations of each connection API. The `DbDataKit.Jobs` library's `Slot<T>` keeps its shape
  (`Slots.Warehouse.OpenAsync`), so existing jobs change little: what `OpenAsync` returns becomes a connection handle, served by the connector runtime, instead of a live client.
- **A WebAssembly component (low priority):** through the same operations declared as a WIT interface, called directly inside the connector runtime.
- **Unsandboxed (allowed):** in its own process: the same connection APIs are backed by the connectors directly, with the binding's login in the job's
  process, checked against the outbound list when each connection opens ("The job contract").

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

**Moving from today.** The first step changes nothing for authors. `ResolveConnection` keeps working for code that runs Unsandboxed (allowed). New
sandboxed runs get connection handles instead. A package declares in its manifest whether it is written for hosted connections, so the Runner knows which way to run it.

**Open design: one SQL dialect everywhere (future, not high priority).** A supported option for every database binding: the author writes queries in
one dialect (DuckDB, as Build models are written) and the connector runtime translates them for the engine, for consistency and tighter control of reads and writes.

**Open design: a shared data shape (needs more design and a review before any task).** One description of a data shape for every connection API: columns or
fields with canonical types (`DbDataKit.Dialect`), nullability and keys, nested fields for documents; attached to a slot's result, a table, a file's
layout, an HTTP body or a document collection; imported from a database catalog (`catalog-cache/2`), JSON Schema, OpenAPI or a Parquet file's schema.
Arrow's schema as the in-memory form; one file format registered in `docs/formats.json`. It would give typed handles, checks in the connector runtime before a write,
generated fakes, and lineage and contracts. Related: SAMPLEDATA, DATAQUALITY, the Runner's contracts.

## Testing without live systems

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

## Building and testing connectors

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

**Testing on a live system before use.** Before a binding is first used, and whenever an administrator asks, the connection's test runs on the Runner,
on the real system, with the bound login. It checks that the sign-in works, that the operations the binding allows succeed, and that a write lands
where it should. This is the binding test that exists today, widened to every connection API.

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

## Moving to the rule, and the escape hatches

**Order of the work.** The early version is the tasks above, in their order: the sandbox and the three connection APIs, the connector runtime and
sandboxed integrations on the Runner, then testing on the Workspace. Everything after it is in the open design "Later".

**How code is labelled. None of the labels is a deprecation.** Every piece of code that runs shows how it runs, on the package's page, the run's page
and the Runner's Packages screen:

- **Provided by the suite:** our own engines and built-in packages (Sync, Build, the Store, the metadata reader, delivery). They run with the access
  they need, shown as native to the suite, with no added risk shown.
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
  Linux and on Windows 11; the hostile-job tests (a job that tries to reach the network, the disk and the protocol's other calls from inside the sandbox).
- **By hand or on a schedule against a real account:** systems a container can't stand in for (SMB with Kerberos, Entra ID, cloud storage).

Which jobs run when is set by CI.

## Open designs

### Later

What the early version leaves out, each to be worked out and split into tasks when it is next. The designs are in the sections above.

- **More connection APIs:** documents, search, key-value, directory, messages, each with its connectors, connection fake and conformance suite.
- **Added connectors:** a connector package's manifest, trusting a specific version, the label and the audit (the section "Building and testing
  connectors"); then isolated connectors.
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
  for the engine, and an engine and image store kept per account (the Podman finding in "The sandbox").
- **Warm containers reused for runs of the same package version**, only if measurements show that start time matters for a kind of work.
- **Kubernetes Jobs as a second container platform:** the launcher starts each run as a Job in a cluster, for installs that run the suite there.
- **An option, not built: AppContainers for Windows production.** Plain AppContainers on the same named pipe and with the same request ("Windows
  Server, later", in "The sandbox") could later support production on Windows Server 2025 or any other supported version, where wslc (docs/sandbox.md, "Windows (wslc)")
  is supported only for development and test.
- **Bubblewrap directly**, for installs with no container platform, if it is ever wanted ("Why not Bubblewrap or MXC", in "The sandbox").
- **More platforms:** macOS (Seatbelt).
- **The network:** the outbound designs from TRUSTZONES below.
- **App code on the Gateway:** the child processes APPHOSTING-7 starts for app code run in a process sandbox, as author code.
- **The designs already open below:** one SQL dialect everywhere, a shared data shape.

### Trust grants and the generic connection

Worked out with the owner on 2026-12-03; not split into tasks yet.

- **Isolation and trust are separate.** Isolation is where a run runs (sandboxed or not). Trust is what an administrator allowed a package version
  to receive or do, as named **grants** per version, each allowed on its own, labelled on the version's row and in the run, and audited. The
  first grants: `secrets` (the version may be bound to a generic connection, or later to a key or certificate it holds itself) and
  `unsandboxed` (the version may run in a process of its own). Later grants may follow, such as `any-host`. "Trusted" is the short word for a
  version with at least one grant. Today's allowance of an unsandboxed version becomes the `unsandboxed` grant.
- **A package says which grants it needs.** Each task declares the grants it asks for in its manifest (for example
  `grants: [secrets]`, or a capability label while `package/1` is frozen, as `hosted-connections` is). An administrator can allow only grants a
  version asks for; the Packages screen shows a waiting version with the grants it asks for, and a version that asks for none needs no
  allowance. A run that needs a grant its version was not allowed is refused before it starts, naming the grant and the screen. A new version
  that asks for the same grants as the one before still waits for its own allowance; whether an allowance can carry over is still open.
- **A trusted version can still run sandboxed.** A version with the `secrets` grant runs in the sandbox and receives the generic connection's
  values inside its container; it does not have to leave the sandbox to get a signing key or an API key for a third-party library.
- **The generic connection** (`kind: generic` in `connection/2`, name to be decided): free `properties`, any of them a `secret:<name>`
  reference, for a task that connects with a third-party library and no connection API. It also has standard endpoint properties, `endpoint:
  { type, host, port, uri }`, which the task uses to configure its library, so changing them in the console moves the job like any other
  connection. The Runner checks the host and port against the outbound list before it hands the connection over, and the audit records the
  intended destination with each handout (run, slot, property names, never values), so it can be matched with network and security logs.
- **Where it goes:** only to a version with the `secrets` grant; the console labels the connection "Gives secrets to the task" and warns when
  it is saved and bound; a Runner setting decides whether generic connections may be used at all.
- **Overlaps to reuse:** the `secret:<name>` references and secret slots of `connection/2` (`ConnectionSecretSlots`), the posture choices that
  hold the unsandboxed allowance today, the trusted versions of ACTIONS and PUBLISHING-3 and the trusted added connectors of this subject, which
  should share one meaning of "trusted".
- **Still open:** the kind's name; whether a signing key or certificate also gets a hosted operation (sign, decrypt, attach) for versions with
  no `secrets` grant; how the grants are versioned and shown on the Packages screen; and which subject owns the grants if ACTIONS and PUBLISHING
  use them too.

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

**What.** The install applies each service's outbound list (`DbDataKit.Outbound`, the `outbound:` setting) as rules the service cannot get around: firewall rules for the service's
account on Windows and Linux, and outbound rules for its container. The rules cover programs the service starts (git, `dotnet restore`, npm), which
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

These open designs came from SYNCAUTHORING. They belong with hosted connections and connectors.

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

## Proposed decisions

### SANDBOX-P27: the names and range of the handle limits in `server.yaml`

Default, awaiting the owner. Ana writes `connections: { max_data_handles: 200 }` in the Runner's `server.yaml`. A job that opens 200 files at
once then runs, and the 201st is refused with `handle-limit`. `max_data_handles: 5000` stops the start, naming the file and the line. Built:
`max_connections` and `max_data_handles`, each a whole number from 1 to 4096 (`DbDataRunner/README.md`, "Hosted connections"). Options: (a) as
built; (b) other names, such as `max_open_connections` and `max_open_files_and_results`; (c) another upper bound, or none. Recommendation: (a).

### SANDBOX-P28: a Runner whose polyglot-sql library does not load

Default, awaiting the owner. Ana builds the Runner from source without running `DbDataBuild/scripts/fetch-native.sh`, or installs it on a
Windows Server with no Visual C++ Redistributable, so `polyglot_sql_ffi` does not load. Built: the Runner starts, writes a warning to its log
naming the script, and checks statements on read-only bindings by their words only; `install.ps1` warns about the missing Redistributable, as
it does for Build (`requiresVcRuntime` in `DbDataRunner/dist.json`). Options: (a) as built; (b) a query on a read-only hosted database
connection is refused while the library is missing, naming it; (c) the Runner does not start without it. Recommendation: (a), since the
connector's read-only login and the write gate still stand behind the lexical check, and a release always carries the library.

### SANDBOX-P29: what the parse refuses that the word check allowed

Default, awaiting the owner. Ben's job runs `table orders` (PostgreSQL) or `select * from orders for share` on a read-only slot. Both pass the
word check. polyglot-sql reads `table orders` as a column named `table`, so the statement's kind is unknown and it is refused; `for share`
takes a row lock, which blocks writers, and is refused. A text polyglot-sql cannot parse (SQL Server's `select 1 begin tran`) is refused too.
Options: (a) as built: refuse; (b) let a statement through when only the parse objects and the word check allowed it. Recommendation: (a);
`select * from orders` reads the same rows.

### SANDBOX-P30: where polyglot-sql's pin and fetch script live

Default, awaiting the owner. The library is now `Shared/src/DbDataKit.Sql.Polyglot`, used by Build and the Runner, but its pin, its fetch script
and the folder it is fetched into stay in Build's folder (`DbDataBuild/scripts/polyglot.pin`, `DbDataBuild/scripts/fetch-native.sh`,
`DbDataBuild/native/`), so the native cache, `scripts/check_native_cache.py` and Build's release need no change. Options: (a) as built;
(b) move them to the root as DuckDB's are (`polyglot.pin`, `scripts/fetch-polyglot.sh`, `.polyglot/<rid>/`), with the cache action, the check,
Build's scripts and docs in the same task. Recommendation: (b), as a task of its own.

### SANDBOX-P40: writes over a Flight SQL connection

Default, awaiting the owner. Ben's job holds a hosted `database/1` connection to a Flight SQL server and calls `ExecuteAsync("delete from
staging.orders")` or `WriteAsync(staging.orders, batches)`. Built: both fail with `Unsupported` and the code `engine-read-only` before anything
is sent, because the suite's Flight SQL client only reads (`FlightSqlCommand.ExecuteNonQuery` throws); queries and the catalog work
(`Shared/src/DbDataKit.Connectors/README.md`, "Databases"). Options: (a) as built: a Flight SQL connection reads only, and a job writes through
a connection to the database behind the server; (b) add Flight SQL's update calls (`CommandStatementUpdate`, a prepared statement's update,
and ingest for `WriteAsync`) to `DbDataKit.Connections.FlightSql`, so a server that accepts writes takes statements and batched inserts through
the write gate as the other engines do. Recommendation: (a) now, and (b) as a task of its own when a job needs to write to a Flight SQL
server.

### SANDBOX-P41: how parameters are written for an ODBC connection

Default, awaiting the owner. Ben's job queries an ODBC data source with `select id from orders where changed > @since` and the parameter
`since`. Built: the connector rewrites each `@name` to `?` (skipping strings, comments and quoted names) and binds the values in order, as the
Flight SQL client does; a name with no value fails with `Syntax` and the code `parameter-missing`. Options: (a) as built: `@name`, as on SQL
Server; (b) the text writes `?` and the values are bound in the order of the command's dictionary; (c) both, `?` taken when the text has no
`@name`. Recommendation: (a): the names stay readable, a name used twice needs one value, and the same text works on Flight SQL.

### SANDBOX-P42: where an ODBC connection reads its catalog

Default, awaiting the owner. Ben's job calls `ReadCatalogAsync` on an ODBC connection. Built: the connector reads the catalog with the
driver's catalog functions (`OdbcCatalogReader`) on a second connection, which it opens with the same connection string and closes when the
catalog has been read; so that it can, it keeps the composed connection string, login included, in memory (a `SecretValue`) until the
connection is closed. Options: (a) as built; (b) read the catalog on the open connection through `System.Data.Odbc`'s `GetSchema`, which
needs no second connection and no kept string, but reports less (no primary keys on most drivers). Recommendation: (a): the primary key is
part of the API's catalog entry, and the Gateway reads ODBC catalogs the same way.

### SANDBOX-P34: the Windows launcher's defaults

Default, awaiting the owner. Example: Ana installs the Workspace on her Windows 11 laptop with `install.ps1 -InstallService`. Without editing
anything she gets:

- the wslc session `dbdatakit-sandbox` with 4096 MB and 2 CPUs, its disk in `%ProgramData%\DbDataKit\sandbox\session` (wslc's own default is
  2000 MB and 2 CPUs; a run may ask for up to 2048 MB, so the session is sized for one such run and the session's own needs);
- the pipe `\\.\pipe\dbdatakit-sandbox`, the folder `%ProgramData%\DbDataKit\sandbox`, the program in `%ProgramFiles%\DbDataKit\sandbox`;
- the service `DbDataSandbox`, started automatically with a delay after boot;
- a Runner or Workspace that waits 10 seconds for the pipe before it treats the launcher as missing (`sandbox.missing` then decides);
- each run's container named `dbdatakit-run-<run id>`, because wslc cannot list containers by label: the launcher's next start finds a container
  a crash left by the run folder it left.

Options: keep these; or size the session from the machine (for example half its memory). Recommendation: keep them; every value is a setting.

### SANDBOX-P45: the Workspace's package carries Bun, rather than its install downloading it

Default, awaiting the owner. Ana installs the Workspace from its zip, its MSI or Scoop on a machine with no access to GitHub. Built: the release job
downloads the Bun of `bun.pin` for the package's platform (from the Actions cache, hash-checked) and puts it in `bun/` beside the program, so every
install method brings it and an install needs no network; each package is about 35 MB larger (the Linux zip is 49 MB). Options: (a) as built;
(b) the install downloads Bun from the pin's address at install time, which keeps the package small but fails offline and needs the same code in
`install.sh`, `install.ps1`, the MSI and Scoop; (c) a separate release asset installed by a command, as the Gateway's PDF export component is.
Recommendation: (a).

### SANDBOX-P46: which Bun wins when an administrator names one and the package carries one

Default, awaiting the owner. Ana sets `apps.bun: /opt/bun-1.3.15/bun` and allows its hash, and the package's `bun/bun` is there too. Built: the
rules are `apps.bun`, `DBDATAKIT_BUN`, the package's `bun/`, a checkout's `.bun/`, then the `PATH`, so the program she named runs. Options: (a) as
built; (b) the package's `bun/` first, so another Bun runs only when that folder is removed. Recommendation: (a): a named program is still checked
against the pin and the allowed hashes, so naming one cannot bypass the check.

### SANDBOX-P47: the setting that allows another Bun

Default, awaiting the owner. Ana writes `apps: { allowedBunSha256: [4b1d...] }` in the Workspace's `server.yaml`. Built: a list of SHA-256 values,
64 hexadecimal characters each, in either letter case; anything else stops the settings from loading, naming the file and the line; the list is
empty by default. A build with an allowed program has `bun.allowed_by: apps.allowedBunSha256` and `pinned: false` in its `result.json`, its first
note says so, and the Builds tab shows "Not the pinned Bun". Options: (a) as built; (b) another name (`allowed_bun_sha256`, in the snake case of
other sections; the `apps:` keys are camel case today); (c) also allow by version, which a hash cannot fake but a version string can.
Recommendation: (a).

### SANDBOX-P48: the Gateway's `apps build` and the pin

Default, awaiting the owner. Ben runs `dbdatagateway apps build --src app --out dist` on his laptop with Bun 1.2 on his `PATH`. Built: the Workspace
checks every Bun against the pin; the Gateway's command line keeps its rules (a `.bun/` folder is checked against the `bun.pin` beside it, any other
Bun runs as it is), and its package does not carry Bun. Options: (a) as built; (b) `apps build` checks every Bun against the built-in pin too, with
an `--allow-bun-sha256` option, and the Gateway's package carries Bun as the Workspace's does. Recommendation: (b), as a task of its own, so an app
built by hand and one built on the Workspace use the same program.

### SANDBOX-P49: Bun's licence in the Workspace's package

Awaiting the owner. The Workspace's package now redistributes Bun's program. Bun is MIT licensed, and its program links JavaScriptCore (WebKit),
which is under the LGPL 2. Built: the package carries the program and a copy of `bun.pin`, with no licence text of Bun's. Options: (a) add Bun's
licence file (from the pinned release's tag, hash-checked like the archive) to `bun/`, and a line to the package's notices; (b) leave it as built;
(c) drop Bun from the package and go back to an install-time download (SANDBOX-P45 (b)). Recommendation: (a), after a check of what the LGPL asks of
a redistributed program that links it.

### SANDBOX-P50: the manifest key `built_against.kit`

Default, awaiting the owner. The job library is `DbDataKit.Jobs`, but a package manifest still writes its contract as
`built_against: { dotnet: "10.0", kit: "1", protocol: dbdatakit.runner.v1 }`, because `package/1` is frozen; the C# property is now
`BuiltAgainst.Jobs` and the Runner's refusal says "built against DbDataKit.Jobs contract 0". Options: (a) as built: the key keeps its name;
(b) rename the key to `jobs` in place, as the owner allowed for `access:` on 2026-11-12, re-recording the hash: a manifest that says `kit:`
then fails, naming the new key; (c) rename it in a `package/2`, the reader taking both. Recommendation: (b) now, while the suite is before its
first stable release and every package is rebuilt by `package build` anyway.

### SANDBOX-P51: the old word in the index of subjects

Default, awaiting the owner. `planning/README.md` describes INTEGRATIONS by the old word for the job library (line 44, "features: the ...,
its sources and targets, triggers and screens"); a worker does not edit the index, so the line is in `scripts/kit_name_baseline.txt` and `check_kit_name.py`
passes over it. Options: (a) a session changes it to "`DbDataKit.Jobs`, its sources and targets, triggers and screens" and deletes the baseline
line (the check then fails until the line goes, as the baseline only shrinks); (b) leave it. Recommendation: (a).

### SANDBOX-P52: the other things called kit

Default, awaiting the owner. Only the job library was renamed. These still say kit, with another meaning: Build's agent kit
(`dbdatabuild project agent-kit`, "the agent kit"), the console's old id `kit` (the CI suite `kit`, the secret service `kit` in
`scripts/rename_secret_names.py`, `StateLogins` reading `kit` as `console`), the folders `Kit\console` and `Kit\runner` in the Windows install
test, and Slack's Block Kit. `check_kit_name.py` refuses only the old library name and the two words of the old phrase, so "the agent kit" passes. Options: (a) as
built; (b) rename the agent kit too (for example "agent files"), and the console's `kit` id where it is still read. Recommendation: (a) for the
agent kit, whose name says what it is; (b) for the console's `kit` id as a task of the subject that owns it.

### SANDBOX-P53: a compiled project that still references the old packages

Default, awaiting the owner. A csx integration that names the old namespace fails `package build` with `DBD-INT-RENAMED`, naming the new
name. A compiled .NET project with a `<PackageReference>` to an old package name fails at restore with NuGet's "package not found",
which does not name `DbDataKit.Jobs`; the release note says what to do. Options: (a) as built; (b) publish a last version of each old package
whose build target fails with a message naming the new package. Recommendation: (a): no package of the old names has had a stable release.

### SANDBOX-P54: where "transpile one statement" lives

Default, awaiting the owner. Build renders one query at a time and called its own facade's `TranspileOne`, which transpiles a text and fails
with status 5, "Expected one statement, got 2.", when the text holds more than one. With the facade gone, the call is now
`PolyglotSql.TranspileOne` in the shared library, beside `Transpile`, with a test there; Build's renderers, planner and tests call it.
Example: `PolyglotSql.TranspileOne("SELECT a FROM t ORDER BY a LIMIT 10", "duckdb", "tsql")` returns the T-SQL with `TOP 10`, and
`PolyglotSql.TranspileOne("SELECT 1; SELECT 2", "duckdb", "tsql")` returns status 5 and no SQL. Options: (a) as built, in the shared library;
(b) a small static class in `DbDataBuild.Sql` over `PolyglotSql.Transpile`, since only Build calls it today. Recommendation: (a): it is
not specific to Build, and the Runner or a sync script check can use it.

### SANDBOX-P55: where a manifest says a task is written for hosted connections

Default, awaiting the owner. `package/1` is frozen, so the marker is a capability, a free label the frozen reader already takes: a task
declares `capabilities: [hosted-connections]`, and a .NET job class marked `[HostedConnections]` gets it in its generated manifest. The rule is
per task: in a version where one task declares it and another does not, the first runs sandboxed and the second waits for the version's
allowance. Example: `supplier-orders` 5 has `pull` (hosted) and `push` (opens its own SFTP connection); `pull` runs sandboxed at once, `push`
is refused until Ana allows version 5, and then `pull` still runs sandboxed. Options: (a) as built; (b) a package-level key in a `package/2`
(`hosted: true`), the reader taking both; (c) the same key added to `package/1` in place, as the owner allowed for `access:` on 2026-11-12,
re-recording its hash. Recommendation: (a): no format changes, and a task is the unit that runs.

### SANDBOX-P56: the console's embedded runner

Default, awaiting the owner. The console's embedded runner (`RunnerHost` inside `dbdatakit`) has no `sandbox:` section, so it applies no rule
to author code: a package it runs starts in a process of its own as before, unlabelled, with no allowance asked. Example: a console that serves
`prod` itself runs Ben's `supplier-orders` 4 without Ana allowing it, while a `dbdatarunner` of the same install refuses it. Options: (a) as
built, until the embedded runner is removed or reviewed; (b) the console reads a `sandbox:` section in `settings.yaml` and applies the same rule
(a task of the console subject or this one); (c) the embedded runner refuses author code and runs only the console's system tasks.
Recommendation: (b), with the same default (`refuse`) as the Runner.

### SANDBOX-P57: a Runner on Windows

Default, awaiting the owner. The sandboxed task reaches the Runner through a Unix socket in its run folder, which wslc's file sharing does not
carry, so a Runner on Windows treats the sandbox as missing and `sandbox.missing` decides. Example: on a Windows Server 2025 Runner with the
launcher installed, a hosted task fails naming `sandbox.missing` at `refuse`, and at `allow` runs in its own process labelled Unsandboxed
(allowed). Options: (a) as built (wslc is for development and test anyway); (b) a later task that carries the runner protocol into a wslc
container (a relay inside the session, or a port mapping to a loopback listener checked by the token). Recommendation: (a) now, (b) when a
Windows development install needs sandboxed integrations.

### SANDBOX-P58: gVisor and the Runner's socket

Default, awaiting the owner; not checked on gVisor. gVisor's `runsc` refuses a connection to a host Unix socket in a bind mount unless it is
registered with `--host-uds=open`, and `install-gvisor.sh` does not pass it. Under `runtime: runsc` a sandboxed task would then fail to reach
the Runner's socket and end without an end message. Example: Ana installs with `--sandbox-gvisor`; Ben's hosted task starts and fails with "The
run could not be carried out against the runner at unix:/work/runner.sock". Options: (a) register runsc with `--host-uds=open` (the container may
connect to host sockets it can see, and it sees only the one in its run folder); (b) carry the protocol over the container's standard input
and output instead of a socket; (c) leave gVisor for the Workspace's builds only. Recommendation: (a), with a test under runsc in the gVisor CI
leg.

### SANDBOX-P59: the time limit of a sandboxed task

Default, awaiting the owner. A sandboxed task runs at most the launcher's `limits.timeout_seconds`, 600 seconds by default, while the Runner's
default time limit of a task is one hour; a longer limit is lowered to the ceiling and the run's log says so. Example: Ben's nightly load
declares `timeout: 2h`; in the sandbox it is stopped at 10 minutes, and its log says "The task's time limit in seconds of 7200 is over the
sandbox launcher's ceiling of 600". Options: (a) as built: the administrator raises the ceiling in `/etc/dbdatakit-sandbox/sandbox.yaml`;
(b) raise the launcher's default ceiling to the Runner's default (3600); (c) refuse the run instead of lowering. Recommendation: (b), since the
Runner's default would otherwise be cut for every sandboxed task.

### SANDBOX-P60: which code is the suite's

Default, awaiting the owner. Suite code runs as before, labelled Provided by the suite: a package run by a runtime package, the built-in
`dbdatakit-metadata`, and an executable whose command is one of the suite's programs (`dbdatakit`, `dbdatagateway`, `dbdatarunner`,
`dbdatasync`, `dbdatabuild`, `dbdatastore`, `dbdataworkspace`) and not a file of the package. Every other package is author code, including an
executable that runs another program on the Runner. Example: a package launched as `python {package}/load.py` waits for an allowance; the
`views-export` package launched as `dbdatakit` runs as before. Options: (a) as built; (b) a runtime package an administrator trusts (any
`runtime: true` package) also counts as the suite's; (c) a published package signed by the suite's own key counts as the suite's.
Recommendation: (a) now, (c) once PUBLISHING signs the suite's packages.

### SANDBOX-P61: what a hosted task does at `sandbox.missing: allow`

Default, awaiting the owner. With no sandbox and `allow`, a task written for hosted connections runs in a process of its own, labelled and
audited, and the Runner still gives it no login: `ResolveConnection` is refused and no slot variable is set. Example: Ben's hosted
`supplier-orders` 6 runs on a laptop Runner with no Docker; it reaches its slots as handles, as it would in the sandbox. Options: (a) as built;
(b) it runs fully as before the sandbox, with `ResolveConnection` served. Recommendation: (a): the task is written for handles, and a login
in its process would be a step back with nothing gained.

### SANDBOX-P62: the shared copies of the task host

Default, awaiting the owner. The Runner shares the task host under `runner/taskhost/<hash of its files>`, so each Runner release adds a folder
under the launcher's `shared` (about the size of the task host's folder), and package versions add one each under `runner/packages/<hash>`.
SANDBOX-13 removes a package version's folder; nothing removes an old task host's. Options: (a) SANDBOX-13 also removes a task host folder no
Runner on the machine uses; (b) the install removes the previous release's folder; (c) an administrator removes them by hand, as old package
folders today. Recommendation: (a).

### SANDBOX-P63: the trial-run route

Default, awaiting the owner. The command keeps its old name as a verb that warns (`package require-sandbox-run`), while the API route was
renamed outright: `PUT /api/v1/settings/require_trial_run`, and `require_sandbox_run` is answered 404. A requirement stored under the old name
still applies. Example: a script that called `PUT .../require_sandbox_run` now fails until it is changed; the release notes say so. Options:
(a) as built; (b) keep the old route as well, answering with a warning header, for one release. Recommendation: (a): the suite is before its
first stable release and the console, the one caller, moved with it.

## Needs from other subjects

- CLI-8: the Workspace builds integrations in process, and starts the Runner test run that SANDBOX-6 replaces.
- CHANNELS-7: a channel's `production` setting, which decides where trial runs and recordings may happen (SANDBOX-7).
- RUNNER: the limits a task declares (`DbDataKit.Runner.Limits`), which the Runner passes to the sandbox launcher (`docs/sandbox.md`, "A request").
- WORKSPACEISOLATION: the Workspace's outbound list and the Runner runs that stand in for tests today; nothing more is needed.
- PUBLISHING-3, PLUGINS: the open design "Shared ground with PLUGINS, PUBLISHING and the Runner"; nothing in the early version.
