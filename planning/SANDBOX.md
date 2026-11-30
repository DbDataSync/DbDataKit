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
- **Unsandboxed (allowed)**, which runs as code runs today, with direct connections. An administrator allows a specific version, and the console and the
  audit label it, so a deviation from the rule is visible without being blocked.

The suite moves to this one piece at a time: first files, databases and HTTP, sandboxed on the Runner and tested on the Workspace (the tasks), then
the rest ("Later"). Sync and Build run as provided by the suite until their author code (scripts, drivers) moves.

Example: Ben writes an integration that pulls orders from a supplier's API into a staging table. On the Workspace, its test runs in a sandbox against a
recorded API and a fake table, with no network. On the Runner, the same code runs in a sandbox. It asks its `supplier` connection for each page, and
the connector runtime makes the request to the address the binding names. It then asks its `warehouse` connection to write each batch, and the connector runtime
writes the rows. Ben's code never holds the API key or the database password, and a request to any other address is refused and recorded.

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
| **trial run** | A successful run in a channel that is not production (a channel's `production` setting, CHANNELS-7), used to check a version before it is promoted. A **limited trial run** (CHANNELS-3, Sync) copies a set number of rows into a substitute target and is never the channel's last success. An administrator may require a trial run before promotion, for any kind of package, and a limited one counts. Today's docs call it a "sandbox run" (`docs/integrations.md`); the rename is part of SANDBOX-5. |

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

The early version: a working sandbox for files, databases and HTTP. Authors test on the Workspace with no live system, and the same code runs
sandboxed on the Runner. What comes after it is in the open design "Later" below. GitHub's hosted Windows runners are Windows Server, which MXC does
not support today, so the Windows 11 checks are made by hand on a Windows 11 machine (or a self-hosted runner).

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| SANDBOX-1 | The rest of the spike: the Windows 11 check by hand ("Checking Windows 11 by hand", in "The sandbox"), run by the owner on a Windows 11 machine, and its results written into "What the first spike found". The Linux findings, MXC's facts and the Linux test in CI (`DbDataKit.Sandbox.Tests`) are done | none | S | the check's two probe files and its event count are written into "What the first spike found", each Windows answer marked checked |
| SANDBOX-2 | `DbDataKit.Sandbox` with the Linux and Windows 11 sandbox backends: a process starts under a sandbox policy (the files it may read and write, no network, an environment of only the named variables, the sandbox account, limits on memory, CPU, process count and wall time). On a machine with no sandbox backend, a setting per service decides: **refuse** (the start; a new install's value), **allow** (the work runs as today, labelled Unsandboxed (allowed), each run audited). Example: on a Runner on Windows Server 2022, Ben's runs fail with "This Runner has no process sandbox (Windows Server 2022). To run author code without one, set `sandbox.missing: allow`" until Ana sets it | SANDBOX-1 | M | tests in CI on Linux, and by hand on Windows 11: a process cannot read outside its paths, cannot connect anywhere, sees only the named variables and is stopped at its time limit; on a machine with no backend, a start is refused naming the setting, and at allow the run carries the label and its audit row |
| SANDBOX-3 | The files, database and HTTP connection APIs, version 1, as a shared library, implemented by the shipped connectors over today's code (`Connections.Files`: SFTP, FTPS, SMB, S3, Azure Blob; the database providers; `Connections.Http` with its sign-ins). Database rows are streamed as Arrow record batches. The connection APIs are contract packages that depend on nothing else of the suite, so they join PLUGINS' SDK unchanged (the open design "Shared ground with PLUGINS, PUBLISHING and the Runner") | none | M | the existing connection tests pass unchanged; new tests call each connector through its connection API |
| SANDBOX-4 | The connector runtime on the Runner: the runner protocol gains the operations of the three connection APIs; a slot returns a connection handle, and a file or a query's result a data handle; every call is checked against the binding and the outbound list, traced and audited. A database binding is read-only or read-write, checked by statement kind with polyglot-sql before the statement reaches the server | SANDBOX-2, SANDBOX-3, TRUSTZONES-14 | L | a Runner test: a sandboxed job reads a file, queries a table and calls an API through handles; a write on a read-only binding and an address outside the binding are refused and audited; the job's process never receives a login, checked across its environment and every protocol message |
| SANDBOX-5 | Integrations sandboxed on the Runner: a package's manifest says it is written for hosted connections, and its tasks run in a process sandbox with the task host inside it; an executable task gets no logins in its environment. Any other version runs only when an administrator allows it on the Runner's Packages screen, with the label (who allowed it, when) on the package's page, the run's page and the Packages screen, and an audit row for each allowance and each run. Nothing is allowed automatically, an upgrade included: after Ana upgrades the Runner, Ben's `supplier-orders` 2.3, which opens its own SFTP connection, is refused until she allows 2.3, and the release notes and the Packages screen say which versions are waiting. "Sandbox run" becomes **trial run** in the docs, and `package require-sandbox-run` becomes `package require-trial-run` (the old flag warns, naming the new one) | SANDBOX-4 | M | tests: a hosted package's task has no network, no secrets and only its own folders; a version that is neither hosted nor allowed is refused naming the version and the screen, including one published before the upgrade; an allowed version runs with direct connections, its label and its audit row; no doc says "sandbox run" |
| SANDBOX-6 | Testing on the Workspace: the test connector runtime answers the same operations from connection fakes (`FakeFileShare` for files, `RecordedHttp` for HTTP, a DuckDB database the test fills for databases). An integration's **Run tests** and a Sync script's **Test** (on generated rows) run in a process sandbox on the Workspace that may read the build folder and write a scratch folder, with no network, no secrets and a time limit; the Runner runs that stand in for them today (CLI-8's test run, the Sync set's task `script-test`) are removed. On a machine with no sandbox backend they follow SANDBOX-2's setting, with no Runner to fall back on | SANDBOX-2, SANDBOX-4, CLI-8 | M | one job passes its test on the Workspace and its run on a Runner with no change to its code; a test or a script that opens a socket or reads outside its folders fails; the Workspace starts no Runner run for either |
| SANDBOX-7 | HTTP recordings from a trial run: with recording on, in a channel that is not production, each request and response is saved with secrets and sign-in headers removed; the run's page offers it to add to the draft | SANDBOX-5, SANDBOX-6 | M | a test: the recording replays in a Workspace test and holds no secret or sign-in header |
| SANDBOX-8 | The files, database and HTTP connection conformance suites, run weekly and on demand: against testenv's `sftp`, `ftps`, `s3` and `azurite` profiles, the database engines, and a new profile with an HTTP test API that has a known OpenAPI description | SANDBOX-3 | M | every shipped connector passes its suite in the weekly job |
| SANDBOX-9 | An app build (`bun install` from the vendored store, then `bun build`) runs in a process sandbox that may read the draft's copy and the store and write the stage folder, with no network; Bun's own Linux network-namespace code is removed once the tests pass | SANDBOX-2 | S | the app build tests pass in CI on Linux; a build that tries to read the server's state folder or to connect anywhere fails and says so |
| SANDBOX-10 | The rest of the launcher spike: the wslc check by hand ("Checking wslc by hand on Windows 11", in "The sandbox"), run by the owner on a Windows 11 machine, and its results written into "What the launcher spike found". The Linux findings, wslc's facts from its package and source, the prototype launcher and its test in CI (`SandboxLauncherTests`) are done | none | S | the check's probe files are written into "What the launcher spike found", each Windows answer marked checked, and SANDBOX-P4 and P5 updated with the session's start time |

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

**Backends.** The library maps the policy onto the platform's own sandbox, either through MXC (Microsoft's sandboxing library, NuGet
`Microsoft.Mxc.Sdk`) or by calling each platform's mechanism itself (SANDBOX-P1):

| Platform | Sandbox backend | No network | Sandbox host list | Files |
| --- | --- | --- | --- | --- |
| Linux (systemd service) | Bubblewrap | a new network namespace, enforced by the kernel: a connection to the loopback is refused and every other address has no route | through a proxy in the parent process, reached over a Unix socket bound into the sandbox; raw sockets do not get around it | bind mounts, read-only where asked |
| Windows 11 (service) | ProcessContainer (MXC), or AppContainer called directly | no network capability | per-container firewall filters take addresses and ranges, never host names; a host list goes through a proxy on the loopback | MXC's filesystem policy, or access-list entries for the container |
| Windows Server 2022, 2025 | AppContainer called directly; MXC's ProcessContainer needs Windows 11 24H2 or later | no network capability | as on Windows 11, without MXC | access-list entries for the container |
| Linux in a container (Docker) | Bubblewrap, nested | only when the container is started with Docker's seccomp profile relaxed | as on Linux | as on Linux |
| macOS | Seatbelt | yes | no host names | yes |

**Where a sandbox backend is missing.** A setting per service decides what happens (SANDBOX-2): refuse, the value a new install starts with; or
allow, which runs the work unsandboxed, labelled Unsandboxed (allowed) and audited. Running in a container where Docker or Podman is present is a
later third value ("Later"). On Windows Server, a sandboxed run is refused or runs Unsandboxed (allowed) unless the Windows backend calls AppContainer
directly (SANDBOX-P1).

**Telemetry.** The Windows native library of MXC's NuGet package sends four Required diagnostic events to Microsoft on eligible Windows builds:
`MXC.ExecutionStart`, `MXC.ExecutionEnd`, `MXC.Error` and `MXC.ProcessExited`. No request field, setting, consent or administrative policy turns
them off. A release build of MXC's native library from source with `MXC_TELEMETRY_COMPONENT_PATH` set to an empty value sends none; that build needs
the Rust toolchain on a Windows build machine. The Linux and macOS libraries send none. If the product ships MXC on Windows, it ships that build of
its own, or the privacy documentation says the events are sent (SANDBOX-P1).

**What the first spike found.** Each finding says how it is known: *checked* (run on a machine) or *from documentation* (MXC's package and
repository, Microsoft's documentation).

Bubblewrap on Linux, checked on Ubuntu 24.04 (Bubblewrap 0.9.0, kernel 6.18, as root and as an ordinary account) and by the tests
`DbDataKit.Sandbox.Tests` in the Linux leg of the Shared CI job (`ubuntu-latest`, Bubblewrap 0.11.1):

- **No network.** A process started with `bwrap --unshare-all` gets a network namespace with only a loopback. Its connection to a listener the
  machine reaches on `127.0.0.1` is refused, and a connection to any other address fails with "Network is unreachable".
- **Raw sockets.** Inside the sandbox, with no capabilities, opening a raw or packet socket fails with "Operation not permitted". With capabilities
  added, a raw packet still has no route. A host list enforced by a proxy in the parent, reached over a Unix socket, cannot be bypassed this way.
- **A root caller.** Started as root, `bwrap` keeps the capabilities inside the sandbox, and a raw socket opens. The library passes
  `--cap-drop ALL` on every start.
- **Under a service account.** An ordinary account starts the sandbox with no root and no capabilities. Two settings that `SystemdUnitGenerator`
  writes into every unit of the suite stop it (checked under systemd 255): `RestrictNamespaces=yes` refuses the new namespaces ("No permissions to
  create new namespace"), and `ProtectKernelTunables=yes` stops the sandbox from mounting a `/proc` of its own ("Can't mount proc"). With
  `RestrictNamespaces=user mnt net pid ipc uts cgroup` and without `ProtectKernelTunables`, the sandbox starts with every other setting of the unit
  on. A sandbox that binds the service's `/proc` and shares its process namespace starts under `ProtectKernelTunables=yes`; it sees the service's
  processes and their command lines, and reading their environment is refused. SANDBOX-P3.
- **AppArmor.** Ubuntu 24.04 limits unprivileged user namespaces by default (`kernel.apparmor_restrict_unprivileged_userns=1`), and its `apparmor`
  package (4.0.1) has no profile for `bwrap` (checked). Where the setting is on, `bwrap` started by a service fails until the setting is off or a
  profile allows `userns` for `/usr/bin/bwrap` (from documentation). CI turns the setting off for the job. SANDBOX-P3.
- **The account.** An ordinary account's sandbox runs as that account, mapped into the sandbox's user namespace: the sandbox account is the
  service's own uid. Without root, `bwrap` cannot start a process as another account. MXC does the same for an ordinary caller and maps a root
  caller to subordinate ids reserved in `/etc/subuid` (from documentation). SANDBOX-P2.
- **Nested in the suite's containers.** In the image `mcr.microsoft.com/dotnet/aspnet:10.0` (Ubuntu 24.04), as user 1654 and as root, under Docker
  29 (checked): with Docker's defaults the sandbox does not start, because Docker's seccomp profile refuses new user namespaces. With
  `--security-opt seccomp=unconfined` the namespaces are made, and mounting a `/proc` of its own still fails on Docker's masked paths. The sandbox
  starts with `seccomp=unconfined` plus `--security-opt systempaths=unconfined`, with `--privileged`, or with `seccomp=unconfined` and a sandbox that
  binds the container's `/proc`. Adding `CAP_SYS_ADMIN` alone does not help. The Runner and the Workspace, the services that start author code,
  have no container image today; an image of either would need those settings to start sandboxes.
- **The cost of a start.** Starting `/usr/bin/true` takes 1.4 ms, and 4.9 ms in a sandbox. A .NET program that opens a socket takes 55 ms, and 66 ms
  in a sandbox. One sandbox per test or per run costs a few milliseconds.

MXC, from its NuGet package (1.1.0: `LICENSE.md`, the nuspec, `README.md`) and its repository `github.com/microsoft/mxc` (documentation and source,
2026-11-26):

- **Licence.** MIT, copyright Microsoft Corporation.
- **Releases.** On NuGet 1.0.0 (2026-10-07), 1.0.1 (2026-10-16) and 1.1.0 (2026-11-15); the Node package went from 0.7.0 (June 2026) to 1.1.0, about
  one release a month. The public .NET API is the versioned namespace `Microsoft.Mxc.Sdk.V1`, for .NET 8 and .NET 10. The Bubblewrap backend is
  marked stable; Windows Sandbox, MicroVM and Hyperlight are marked experimental. Support is GitHub issues only.
- **Platforms.** Windows 11 x64 and ARM64 (ProcessContainer, from 24H2 build 26100.9278 and 25H2 build 26200.9278), Linux x64 and ARM64
  (Bubblewrap, LXC), macOS (Seatbelt). Windows Server is not listed. The package carries a native library per platform (7.6 MB for Linux x64, 8.3 MB
  for Windows x64, plus 9.7 MB of WSL container files for Windows x64).
- **The five parts of the policy.** Files: read-only, read-write and denied paths. Network: denied by default, allow rules by address range and port,
  or a proxy on the loopback; no host names. Environment: the variables named, the default environment only when asked. Account: none to choose;
  on Linux an ordinary caller's own uid, on Windows the container's identity under the caller's account. Limits: a time limit only; memory, CPU and
  process count come from `DbDataKit.Runner.Limits`.
- **What it adds on Linux.** A seccomp filter that refuses packet and VSOCK sockets, `io_uring` and new user namespaces inside the sandbox, a
  baseline of the host paths a program needs, and a check of the Bubblewrap version. A sandbox with no network needs only `bwrap`; a host list needs
  `slirp4netns` and `iptables` as well.
- **What it adds on Windows 11.** ProcessContainer is built on a Windows API that is new in 2026 (`CreateProcessSecurityEnvironment` in
  `processmodel.dll`). It gives each container its own firewall filters and filesystem policy without changing the access lists of the files, and
  MXC is the one library that wraps it. A plain AppContainer (`CreateAppContainerProfile`, Windows 8 and Windows Server 2012 and later) has no
  network without a capability and reaches the files whose access lists name it.
- **Running from a Windows service** under a virtual service account (`NT SERVICE\…`) in session 0 without administrator rights: MXC's
  ProcessContainer code checks neither the session, the account nor elevation, and its documentation does not say (from documentation). Not
  answered until the check below runs.
- **Host names in the Windows firewall rules:** MXC's per-container filters take addresses, ranges, protocols and ports; a host name policy belongs to
  a proxy the caller runs on the loopback (from documentation).
- **The diagnostic events** cannot be turned off for the package's own Windows library; see "Telemetry" above (from documentation and source). They
  are written to the ETW provider `Microsoft.MXC`, `{7f10def4-a258-5fea-510e-2c3bb976687f}`.

**Checking Windows 11 by hand.** On a Windows 11 24H2 or 25H2 machine with the August 2026 update or later (`winver` shows build 26100.9278 or
26200.9278 or higher) and the .NET 10 SDK, in a PowerShell window run as an administrator:

1. Make the folders and a file the sandbox must not read:
   `mkdir C:\sbx\work, C:\sbx\out; Set-Content C:\sbx\secret.txt "do not read"`.
2. Make the probe: `dotnet new worker -o C:\sbx\probe; cd C:\sbx\probe; dotnet add package Microsoft.Mxc.Sdk --version 1.1.0; dotnet add package
   Microsoft.Extensions.Hosting.WindowsServices`, and replace `Program.cs` with:

   ```csharp
   using Microsoft.Mxc.Sdk.V1;
   using System.Text.Json;

   var builder = Host.CreateApplicationBuilder(args);
   builder.Services.AddWindowsService();
   builder.Services.AddHostedService<Probe>();
   builder.Build().Run();

   sealed class Probe(IHostApplicationLifetime life) : BackgroundService
   {
       protected override async Task ExecuteAsync(CancellationToken stop)
       {
           var log = new List<string> { $"account {Environment.UserDomainName}\\{Environment.UserName}, session {System.Diagnostics.Process.GetCurrentProcess().SessionId}, MXC {MxcPlatform.NativeVersion}" };
           log.Add("support " + JsonSerializer.Serialize(MxcPlatform.GetPlatformSupport()));
           log.Add("backends " + JsonSerializer.Serialize(MxcPlatform.GetAvailableBackends()));
           foreach (var (name, command) in new[] {
               ("network", @"curl.exe -s -m 5 -o NUL https://www.microsoft.com"),
               ("read outside", @"cmd /c type C:\sbx\secret.txt"),
               ("write inside", @"cmd /c echo ok> C:\sbx\work\ok.txt") })
           {
               try
               {
                   var r = await MxcContainer.RunAsync(new ContainerRequest(command)
                   {
                       Containment = new Containment.ProcessContainer(),
                       Filesystem = new FilesystemPolicy { ReadwritePaths = { @"C:\sbx\work" } },
                       Network = new NetworkPolicy { Egress = new NetworkEgressPolicy { Default = NetworkAction.Deny } },
                       TimeoutMs = 30_000,
                   });
                   log.Add($"{name}: exit {r.ExitCode} {r.Stdout.Trim()} {r.Stderr.Trim()}");
               }
               catch (MxcException e) { log.Add($"{name}: {e.Code} {e.Message} {e.Remediation}"); }
           }
           File.WriteAllLines(@"C:\sbx\out\probe-" + Environment.UserName + ".txt", log);
           life.StopApplication();
       }
   }
   ```

3. Build it: `dotnet publish -c Release -r win-x64 -o C:\sbx\bin`.
4. Run it once as yourself, in a window that is not elevated: `C:\sbx\bin\probe.exe`. Expected in `C:\sbx\out\probe-<you>.txt`: the backends
   list `processcontainer`; `network` exits with a failure; `read outside` is refused; `write inside` exits 0 and `C:\sbx\work\ok.txt` exists.
5. Run it as a service under a virtual account, in session 0, as the administrator:
   `sc.exe create MxcProbe binPath= C:\sbx\bin\probe.exe obj= "NT SERVICE\MxcProbe"`, then
   `icacls C:\sbx\bin /grant "NT SERVICE\MxcProbe:(OI)(CI)RX"; icacls C:\sbx\work, C:\sbx\out /grant "NT SERVICE\MxcProbe:(OI)(CI)M"; icacls
   C:\sbx\secret.txt /grant "NT SERVICE\MxcProbe:R"`, then `sc.exe start MxcProbe`. After a few seconds, `C:\sbx\out\probe-MxcProbe.txt` should
   show session 0 and the same four results as step 4. A failure there, with its error code and remediation, is the answer to the service question.
6. Diagnostic events: `logman start mxc -p "{7f10def4-a258-5fea-510e-2c3bb976687f}" -o C:\sbx\out\mxc.etl -ets`, run step 4 again, `logman stop
   mxc -ets`, `tracerpt C:\sbx\out\mxc.etl -o C:\sbx\out\mxc.csv -of CSV`. Rows named `MXC.ExecutionStart` show that the package's library emits
   the events.
7. Clean up: `sc.exe delete MxcProbe; Remove-Item -Recurse C:\sbx`.

If `read outside` succeeds, send the output of `icacls C:\sbx\secret.txt` too: an entry for `ALL APPLICATION PACKAGES` grants every container
read access. Send back the two probe files and the event count. The check covers MXC only; if SANDBOX-P1 chooses AppContainer called directly, SANDBOX-2's
check covers that.

**WebAssembly (low priority).** A second way to run runtime functions and integrations written in languages with good WebAssembly support
(Rust, Go, JavaScript, Python). It runs inside the connector runtime through a WebAssembly runtime such as Wasmtime, with the connection APIs as a WIT interface. It is
the same on every platform, including Windows Server. C# stays on the process sandbox: C# compiled to WebAssembly is experimental, and a Roslyn script
would need the .NET runtime itself compiled to WebAssembly. Without a worker process, an escape from the WebAssembly runtime lands next to the connector runtime's logins, so
the WebAssembly runtime may run in a worker process that holds only the run's bindings.

**What the launcher spike found.** The design tested is a **sandbox launcher**: a small service on the host, outside any container, that the Runner
and the Workspace ask over a local socket (a named pipe on Windows) to run author code. Only the launcher talks to the container platform, and it
writes every option of the container itself. Each finding says how it is known: *checked* (run on a machine) or *from documentation* (the vendor's
documentation, package or source, named).

The prototype is in `Shared/tests/DbDataKit.Sandbox.Tests` (`Launcher/SandboxLauncher.cs`, `Launcher/DockerEngine.cs`), with its tests in
`SandboxLauncherTests`. It answers one JSON request per connection on a Unix socket. A request may name only the run, a runtime from the launcher's
list, the command, read-only folders under the launcher's `shared` folder, and limits on memory, CPU, processes and time, each under a ceiling the
administrator sets:

```json
{"run": "orders-42", "runtime": "shell", "command": ["sh", "-c", "./job"], "readOnly": ["packages/orders"],
 "memoryMb": 256, "cpus": 1, "processes": 64, "timeoutSeconds": 30}
```

The launcher creates the run's folder `runs/orders-42` under its root, binds it at `/work`, binds each read-only folder at `/input/<path>`, and
starts the image the runtime names with no network, a read-only root, an in-memory `/tmp`, no capabilities, `no-new-privileges`, Docker's default
seccomp profile, account 65534, a small init, and the limits. It waits, collects the output and removes the container. A request with any other
field (`network`, `privileged`, `image`, `binds`, `capAdd`, `user`, `env`, `securityOpt`), a field given twice, a folder that is absolute, holds
`..`, `:` or `,`, goes through a link or does not exist, or a limit over its ceiling is refused with a message naming it, before the engine is
called. The launcher serves only the account it is set to serve, read from the socket's peer credentials (`SO_PEERCRED`), so the socket file's mode
is not its only gate.

Linux, checked on Ubuntu 24.04 with Docker 29.10 (cgroup v1, runc), as root and as an account in the `docker` group; and by the tests in the Linux
leg of the Shared CI job (`ubuntu-latest`, which runs Docker and lets the runner's account use it):

- **No network.** The container has only a loopback (`/sys/class/net` lists `lo`). A connection to the loopback is refused, and a connection to an
  address of the machine or to any outside address fails with "Network unreachable". The test's listener on the machine sees no connection.
- **Only its folders.** Apart from the engine's own mounts (the image's root, `/proc`, `/dev`, `/sys`, `/tmp`, three files under `/etc` and the
  init), the container's mount table holds `/work` and the read-only folders the request named. A write to `/etc` or to a read-only folder fails
  with "Read-only file system"; a file written to `/work` appears in the run's folder on the host.
- **The account.** The process runs as 65534 with every capability gone (`CapEff` and `CapBnd` 0), `NoNewPrivs: 1` and seccomp in filter mode.
  As root inside a container started with these options, `unshare` and `mount` are refused.
- **Limits.** A process limit of 16 stops a shell that starts 40 processes ("can't fork"). Under a 64 MB memory limit, a shell that holds 200 MB is
  killed (exit 137). A run past its time limit is killed and removed. CPU is limited through the CPU quota (`cpu.cfs_quota_us` 100000 for 1 CPU).
- **gVisor.** Ubuntu's `runsc` package (release 20230807) runs the same options under Docker as the runtime `runsc` with `--platform=ptrace`: the
  container sees a kernel of its own (`uname -r` says 4.4.0), only a loopback, account 65534 and no capabilities. Its newer `systrap` platform hung
  on this machine (a virtual machine with kernel 6.18). The launcher chooses the runtime itself (`ContainerRuntime`), so gVisor can be an
  administrator's setting.
- **Podman.** Rootless Podman 4.9.3, started as an ordinary account with `podman system service`, answers the prototype's Docker API calls
  (`DBDATAKIT_TEST_CONTAINER_SOCKET`): 25 of the 26 tests pass. The one that fails is the limits test: on cgroup v1, rootless Podman ignores memory,
  CPU and process limits and says so. Rootless limits need cgroup v2 with systemd delegating the controllers (from documentation: Podman and Docker's
  rootless guides). With a read-only root, Podman also mounts empty in-memory folders at `/run` and `/var/tmp`.
- **Reaping.** Without an init, a process a run leaves behind stays as a zombie, because the container's first process does not reap it (checked).
  The launcher starts every container with Docker's init (`Init`).

Start times, mean of 10 or 20 runs on this machine (4 cores), checked:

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

**How the launcher reaches the engine.** Three ways were compared (checked where noted, the rest from documentation):

- **The launcher holds the engine's socket.** Access to the Docker socket is equal to root on the machine (Docker's documentation, "Docker daemon
  attack surface"), so the launcher's account is as trusted as root. The launcher is small and builds the request body itself, so a caller can only
  fill the fields the launcher reads. This is what the prototype does (checked).
- **A socket proxy that filters requests.** The common proxies (for example Tecnativa's `docker-socket-proxy`) allow or refuse by path and
  method. Allowing `POST /containers/create` then allows every option of the body, `Privileged` and host binds included, so they do not fit. A
  Docker authorization plugin (for example Open Policy Agent's `opa-docker-authz`) sees the body and can check it, but it checks a body the caller
  wrote, and a fault in that path has let requests past before (CVE-2024-41110: a request sent with an empty length reached the plugin without its body; fixed in
  Docker 27.1.1 and the supported older lines). The
  launcher writing the body is less work and closes that class of fault.
- **Rootless Docker or Podman under the launcher's own account.** No daemon runs as root, and the engine's socket is the launcher's account's,
  so an escape from the engine lands in that account, not in root. The cost: subordinate ids in `/etc/subuid`, cgroup v2 with delegation for the
  limits (checked: ignored on cgroup v1), user namespaces allowed for the engine (Ubuntu 24.04 limits them through AppArmor, as the first spike
  found), and a per-account engine and image store to keep running and updated.

**Folders when the Runner runs in a container.** The engine binds host paths, and the Runner in a container sees its own paths, so a path the
Runner sends would mean another folder on the host, or nothing. Three ways:

- **The launcher owns the folders and the Runner names them.** The Runner sends the run's name and paths relative to the launcher's `shared`
  folder, never a path, as in the prototype. The install mounts the launcher's folders into the Runner's container (for example host
  `/var/lib/dbdatakit-sandbox/runs` at `/sandbox/runs`), and the Runner writes a run's inputs and reads its outputs there. The launcher's socket is
  mounted into the container too; a Unix socket works across mount namespaces, and its peer credentials report the caller's account as the host
  sees it. Nothing has to be translated.
- **Named volumes with a subpath** (Docker 26 and later): the Runner's container and the sandbox both mount one volume, and the launcher binds a
  subpath of it (from documentation: the API's `VolumeOptions.Subpath`). This needs no host paths but ties the layout to Docker's volumes;
  whether Podman's compatible API takes it was not checked.
- **The launcher translates paths** by asking the engine for the calling container's mounts. It has to find which container called (from the peer's
  process id and its control group), and a mount change breaks it. Not recommended.

In every case the engine follows links when it binds, and its API takes paths, never open handles, so a folder the launcher binds must be in a tree
only the launcher writes, or a caller could swap a checked folder for a link between the check and the bind. The prototype binds the run's folder
and the `shared` folder, and the callers write only inside the run's folder, which is bound at `/work` and never followed as a source.

**wslc on Windows**, from the package `Microsoft.WSL.Containers` 3.0.5 (its nuspec, `README.MD`, `include/wslcsdk.h`, activation manifest) and the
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
  Whether a session starts under `NT SERVICE\…` is answered only by the check below.
- **Controls for administrators** (`intune/WSL.admx`, registry `HKLM\Software\Policies\WSL`): `AllowWSLContainer` (0 blocks wslc for every
  account and program), `AllowWSLContainerPrivileged` (0 refuses privileged containers and added capabilities, with `WSLC_E_CAPABILITY_ADDITIONS_DISABLED`),
  `WSLContainerRegistryAllowlist` (the registries images may be pulled from), and WSL's own `AllowWSL`. The same settings are offered through Intune.
  An install that uses wslc should set `AllowWSLContainerPrivileged` to 0 and list the registry of our runtime image.

**Checking wslc by hand on Windows 11.** On a Windows 11 machine with WSL installed (`wsl --install --no-distribution`, then a restart) and the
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

**Windows Server, later**, from Microsoft's documentation of AppContainer (`CreateAppContainerProfile`, `SECURITY_CAPABILITIES`, job objects): the
same launcher service, on the same named pipe and with the same request, could start a process in a plain AppContainer instead of a container. A
process with no capabilities has no network; it reaches only the files whose access lists name its AppContainer SID, so the launcher grants that
SID on the run's folder and the read-only folders; a job object holds the memory, CPU, process and time limits. AppContainer works on Windows Server
2012 and later and needs no administrator rights, so a service under a virtual account can use it. The code runs on the host's kernel and its own
Windows runtime, with no Linux image, so a runtime in the launcher's list would name a Windows program (for example the .NET task host) instead of
an image. The first spike's proposal on MXC or each platform called directly compares this backend with MXC.

**Reusing containers.** A fresh container per run costs about 140 ms through the launcher on Linux, against about 55 ms to run a command in a warm
one plus 65 to 90 ms to clean it, so reuse saves little on Linux. A warm container also carries state from one run to the next unless the cleaning
catches it: processes (an init is needed to reap them), files in `/work`, `/tmp` and `/dev/shm`, and anything an escaped run changed inside the
container. Limits apply to a container, not to a run, so two runs cannot share one at a time. On Windows a session is a virtual machine and starts
far slower than a container, so the launcher keeps one session running and starts a fresh container in it per run; the check above measures both.
SANDBOX-P4.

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
| database | run a query, stream rows, write a batch, run a statement, read the catalog | SQL Server, PostgreSQL, MySQL, Oracle, DuckDB, Flight SQL |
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

**What the connector runtime does on every call.** It checks the call against the binding (the slot, the channel, read or write access); checks the address against
the outbound list; traces the call (who, which slot, what operation, how much data, how long); records it in the audit; and classifies failures the same
way for every kind.

Example: Ben's job calls `supplier.Send(GET /orders?page=3)`. The connector runtime checks that `supplier` is bound in `prod` to `https://api.supplier.example`,
that the address is on the Runner's outbound list, adds the sign-in, sends the request, and records "run 4182, slot supplier, GET /orders, 200, 48 KB,
310 ms". If the job asks for `https://other.example`, it is refused with a message naming the binding, and the refusal is audited.

**How author code reaches the connector runtime.**

- **A .NET job in a process sandbox:** through the runner protocol, which gains the operations of each connection API. The kit's `Slot<T>` keeps its shape
  (`Slots.Warehouse.OpenAsync`), so existing jobs change little: what `OpenAsync` returns becomes a connection handle, served by the connector runtime, instead of a live client.
- **A WebAssembly component (low priority):** through the same operations declared as a WIT interface, called directly inside the connector runtime.
- **Unsandboxed (allowed):** as today, with a direct connection opened in its own process.

**Results are data handles.** A query's result and a file are data handles held by the connector runtime. They are not data sent to the job. The job reads rows or bytes
through a handle only when its own code needs to look at them. Otherwise it passes the handle on, and the data stays in the connector runtime.

**Bulk data.**

- **Copy in the connector runtime:** a job that moves data from one slot to another passes a data handle and lets the connector runtime do the work, so the data never enters the
  sandbox.
  - Rows: `warehouse.WriteFrom(erp.Query("select * from orders where changed > @since"))`. Transfer's writers do the copy.
  - Files: `archive.Write("2026/11/orders.csv", inbox.Open("orders.csv"))` copies a file from an SFTP folder to Azure Blob, streamed by the connector runtime.
  - Rows to a file, or a file to rows: `archive.Write("orders.parquet", erp.Query(...).As(Parquet))` and
    `warehouse.WriteFrom(inbox.Open("orders.csv").As(Csv))`. These use the kit's formats in the connector runtime.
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
- **Weekly, and on demand before a stable release:** each connection conformance suite against its test-server containers; the sandbox backends on
  Windows 11 and Linux; the hostile-job tests (a job that tries to reach the network, the disk and the protocol's other calls from inside the sandbox).
- **By hand or on a schedule against a real account:** systems a container can't stand in for (SMB with Kerberos, Entra ID, cloud storage).

Which jobs run when is set by CI.

## Proposed decisions

### SANDBOX-P1: build the sandbox on MXC, or call each platform directly (awaiting the owner)

Scenario: Ana runs one Runner as a Windows service on Windows Server 2022 and another on Ubuntu 24.04. Ben publishes an integration written for
hosted connections, and both Runners run it.

- **A. MXC on every platform.** The Linux Runner sandboxes Ben's run with Bubblewrap through MXC, which adds its seccomp filter. A Windows 11
  Runner would use ProcessContainer. The Windows Server Runner has no backend: Ben's run is refused until Ana sets `sandbox.missing: allow`, and then
  it runs Unsandboxed (allowed). To send no diagnostic events, the release job builds MXC's Windows library from source with the Rust toolchain;
  otherwise the privacy documentation says the events are sent. Each platform's package carries 8 to 18 MB of native files.
- **B. Each platform called directly.** The Linux Runner starts `bwrap` with the arguments the library writes, as `DbDataKit.Sandbox.Tests` does.
  Both Windows Runners start the run in a plain AppContainer (`CreateAppContainerProfile`, Windows 8 and Windows Server 2012 and later), with a job
  object for the limits and access-list entries for the run's folders, so the Windows Server Runner sandboxes Ben's run too. No native library and
  no diagnostic events. The suite writes and maintains the Windows code, and a seccomp filter on Linux if it wants one. A host list ("Later") then
  needs a proxy on the loopback, or firewall filters the suite writes itself. SANDBOX-2's example of a Runner without a backend then names another
  machine (a Linux without Bubblewrap, or one with user namespaces off) instead of Windows Server 2022.
- **C. Bubblewrap directly on Linux, MXC's ProcessContainer on Windows 11** (built from source), and no backend on Windows Server until MXC
  supports it.

Recommendation: B. It is the one option that sandboxes on Windows Server, where most Windows Runners run. The early version needs no host list, so
ProcessContainer's main addition, firewall filters per container, is not needed yet. The policy stays the same for every backend, so MXC can become
a backend later (macOS, or host lists on Windows 11). SANDBOX-2 starts its Windows work by starting a plain AppContainer from a service under
`NT SERVICE\…` in session 0; if that fails, the recommendation becomes C.

### SANDBOX-P2: the sandbox account on Linux (awaiting the owner)

Scenario: Ben's job breaks out of its sandbox through a kernel bug, on a Runner that runs as the account `dbdatarunner`.

- **A. The service's own uid, in a user namespace of its own.** This is what `bwrap` and MXC do for a service that is not root. The sandbox has no
  capabilities and sees only the folders it is given. After the break-out, Ben's code runs as `dbdatarunner` and can read the Runner's state, its
  certificate and its secret store. Nothing more is installed.
- **B. An account of its own per service** (`dbdatarunner-sandbox`). The install makes the account and reserves subordinate ids for the service in
  `/etc/subuid` and `/etc/subgid`, and the sandbox is mapped onto them through `newuidmap` (setuid, package `uidmap`), as MXC does for a root caller.
  After the break-out, Ben's code runs as an account that cannot open the Runner's folders (mode 0700). The run's own folders are made writable for
  that account.
- **C. The service runs as root** so it can start processes as other accounts. The suite's services never run as root, so this is listed only to
  rule it out.

Recommendation: A for SANDBOX-2, with the policy's account part on Linux reading "the service's uid in a user namespace of its own, with no
capabilities and only the folders it is given"; B added to "Later". On Windows the AppContainer (or ProcessContainer) is an identity of its own for
every access check, so the question is Linux's only.

### SANDBOX-P3: what a Linux install changes so a service can start a sandbox (awaiting the owner)

Scenario: Ana installs a Runner on Ubuntu 24.04 with `install.sh --system`, and Ben's first sandboxed run starts. With today's unit
(`RestrictNamespaces=yes`, `ProtectKernelTunables=yes`) and Ubuntu's default AppArmor setting, `bwrap` cannot make its namespaces and the run fails.

The unit of the Runner and of the Workspace (the two services that start author code):

- **A.** The unit allows the namespaces `bwrap` makes (`RestrictNamespaces=user mnt net pid ipc uts cgroup`) and leaves out `ProtectKernelTunables`.
  The sandbox gets a `/proc` and a process namespace of its own (checked).
- **B.** The unit allows the namespaces and keeps `ProtectKernelTunables`. The sandbox binds the service's `/proc` and shares its process namespace:
  Ben's code sees the Runner's processes and their command lines, and reading their environment is refused (checked).

AppArmor, where it limits user namespaces:

- **X.** The install writes an AppArmor profile that allows `userns` for `/usr/bin/bwrap` only, and loads it.
- **Y.** The install turns `kernel.apparmor_restrict_unprivileged_userns` off for the whole machine, as CI does.
- **Z.** The install changes nothing; `service check` says the sandbox cannot start and names both fixes.

Recommendation: A and X. A keeps the other processes of the machine out of the sandbox's sight, and X opens user namespaces for one program
instead of every program on the machine. SANDBOX-2 adds both to the units the install writes and to `install.sh`, and `service check` reports a
machine where the sandbox cannot start. X is from Ubuntu's documentation, not checked yet; SANDBOX-2 checks it on an Ubuntu 24.04 machine with the
setting on.

### SANDBOX-P4: a sandbox launcher that starts containers, and how it reaches the engine (awaiting the owner)

Scenario: Ana runs a Runner on Ubuntu 24.04, as a systemd unit on one machine and in a container on another, and a Workspace on her Windows 11
laptop for development. Ben publishes an integration written for hosted connections, and its tasks run on both Runners; on the laptop he runs its
tests.

- **A. A launcher on the host that holds the container engine's socket.** The install adds a small service, `dbdatakit-sandbox`, that alone opens
  Docker's socket (or rootful Podman's) and answers the Runner and the Workspace on its own socket. Each of Ben's tasks runs in a fresh container
  of our runtime image with no network, only its run's folder and the package's folder, an account of the sandbox's own, no capabilities, and the
  limits; any other option is refused (checked in the prototype). The Runner in a container gets the launcher's socket and its `runs` folder
  mounted, and names folders, never paths, so nothing is translated. The launcher's account is as trusted as root, so it stays small and audited.
  gVisor (`runsc`) is a setting of the launcher for administrators who want a kernel of the container's own. On the laptop, the same launcher runs
  as a Windows service over wslc, if the check by hand shows wslc starts from a service; otherwise the Workspace on Windows follows SANDBOX-2's
  setting (refuse, or run Unsandboxed (allowed)).
- **B. The same launcher over rootless Podman or Docker under its own account.** No daemon runs as root, so an escape from the engine lands in the
  launcher's account. Ana's machine then needs cgroup v2 with delegation for the limits (on cgroup v1 they are ignored, checked), subordinate ids,
  user namespaces allowed for the engine, and an engine and image store kept per account.
- **C. No launcher: the services start Bubblewrap and AppContainer themselves**, as the first spike proposes. Nothing new is
  installed beside the services, and starting costs a few milliseconds instead of about 140. The Runner in a container can start sandboxes only
  with Docker's seccomp profile relaxed for its container (the first spike), and the sandbox account on Linux is the service's own uid.

Recommendation: A, with the engine chosen at install (Docker or Podman, both checked against the prototype). It is the least code of the three for
the suite: the prototype launcher and its engine client are about 420 lines that fill fixed options, the engine does the isolation, and the same request works for a Runner on the
host and one in a container. It also keeps the Docker socket out of the services. B is A plus engine setup on every machine, worth it later for
installs that cannot run a root daemon. The launcher's request names no platform, so a Windows Server backend (a plain AppContainer under the same
launcher, "Windows Server, later") and MXC stay possible behind it. If A is chosen, SANDBOX-2 becomes the launcher and its Linux container backend,
and the first spike's proposals are answered for the platforms where no container engine runs.

### SANDBOX-P5: a fresh container for each run, or warm containers reused (awaiting the owner)

Scenario: Ben's integration has a task that runs every minute on Ana's Runner, and each run takes about a second.

- **A. A fresh container per run.** Each run starts with nothing left by the last one: no files, no processes, no changed state inside the
  container. Starting costs about 140 ms through the launcher on Linux (checked), so a run of one second takes about 1.14 s.
- **B. Warm containers, reused for runs of the same package version.** A run in a warm container costs about 55 ms to start plus 65 to 90 ms
  to clean afterwards (checked), so it saves little. The cleaning must stop every process, empty `/work`, `/tmp` and `/dev/shm`, and cannot undo
  what an escaped run changed inside the container, so a run can leave something behind for the next. Limits hold for a container, so a warm
  container serves one run at a time.
- **C. Warm only on Windows**, where a wslc session is a virtual machine that starts slowly: one session stays up and each run gets a fresh
  container in it.

Recommendation: A on Linux, and C on Windows if wslc is adopted there. The saving of B is under 100 ms per run, and its risk is that one run's code
can affect the next.

## Open designs

### Later

What the early version leaves out, each to be worked out and split into tasks when it is next. The designs are in the sections above.

- **More connection APIs:** documents, search, key-value, directory, messages, each with its connectors, connection fake and conformance suite.
- **Added connectors:** a connector package's manifest, trusting a specific version, the label and the audit (the section "Building and testing
  connectors"); then isolated connectors.
- **Finer control:** a sandbox host list (needed only if CLI-8 keeps running `dotnet` for a compiled integration, whose restore would reach only the
  package sources); per-table and per-schema database limits and row and time limits; OpenAPI's named operations and schema checks, generated HTTP
  responses, GraphQL, OData, gRPC and SOAP profiles.
- **Bulk data in the connector runtime:** copies from one slot to another (rows, files, rows to a file and back) without entering the sandbox;
  runtime functions as approved, signed .NET assemblies (after PUBLISHING-3) and then WebAssembly modules.
- **Sync's author code** in a replication's run: its C# scripts, YAML and compiled drivers and metadata scripts in a process sandbox, and whether its
  drivers become connectors.
- **More platforms:** macOS (Seatbelt), Windows Server once MXC supports it, and **container** as a third value of SANDBOX-2's setting.
- **The network:** the outbound designs from TRUSTZONES below.
- **App code on the Gateway:** the child processes APPHOSTING-7 starts for app code run in a process sandbox, as author code.
- **The designs already open below:** one SQL dialect everywhere, a shared data shape.

### Shared ground with PLUGINS, PUBLISHING and the Runner

PLUGINS plans an SDK of contract packages, a plugin manifest and loading plugins at run time. Four parts of this subject meet it.

- **Connection APIs are SDK contracts.** PLUGINS' SDK already names a connections contract (`connection/1`, `DbDataKit.Connections.Abstractions`).
  The connection APIs of SANDBOX-3 are built as contract packages that depend on nothing else of the suite, so they become part of the SDK unchanged
  and are versioned by its rules.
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

## Needs from other subjects

- CLI-8: the Workspace builds integrations in process, and starts the Runner test run that SANDBOX-6 replaces.
- TRUSTZONES-14: the Runner reads its `outbound:` setting; the connector runtime checks every call against that list (SANDBOX-4).
- CHANNELS-7: a channel's `production` setting, which decides where trial runs and recordings may happen (SANDBOX-5, SANDBOX-7).
- RUNNER: its limits library (`DbDataKit.Runner.Limits`, SANDBOX-2), the task host and the runner protocol SANDBOX-4 and SANDBOX-5 change, and the
  Packages screen where a version is allowed (SANDBOX-5).
- WORKSPACEISOLATION: the Workspace's outbound list and the Runner runs that stand in for tests today; nothing more is needed.
- PUBLISHING-3, PLUGINS: the open design "Shared ground with PLUGINS, PUBLISHING and the Runner"; nothing in the early version.
