# Architecture of the suite
<!-- reviewed: 2026-11-20 -->

How the suite's services fit together, what runs where, and the changes planned. Details are in each product's README, the READMEs under
`Shared/src/`, `docs/suite-listeners-and-auth.md` (what listens where) and `docs/install.md`.

## Terms

- **DbDataKit service** (a service, for short): a program from our codebase that runs on its own, in its own container or as a Windows service,
  with its own process and keys. The services are the control service (which serves the console), the Workspace service, the Runner service, the
  Gateway service, the host service, the signer, the sandbox launcher, the egress sidecar and the ODBC proxy ("What each service is for"). A sandboxed run is not a service: it runs author code.
- **Application services**: the control, Workspace, Runner and Gateway services, the ones people work with through screens, each with its own
  state database. The host service, the signer and the ODBC proxy are the services that install, secure and connect them.
- **Service group** (a group, where the kind is clear): one or more instances of one kind of service, named together in their suite
  certificates, such as `spiffe://suite.example.com/runner/eu/runner-4f2a` for an instance of the Runner group `eu`. A Runner group, a Gateway group, a Workspace
  group and an ODBC proxy group are service groups. A Runner or Gateway group shares its configuration and its state database; a Workspace has
  no group today, and each ODBC proxy keeps its own configuration and has no state database. A service group never mixes kinds: a Gateway group and a Runner group that
  work together are linked. Each running copy is an instance of its group. "Member" is kept for people in a group of people, such as the members
  of an Entra security group.
- **Trusted suite peer** (a peer, for short): anything that holds a DbDataKit suite certificate and is named in the trust policy: every DbDataKit
  service and each OpenBao node. People and their command lines are not peers: they sign in with their own token.
- **DbDataKit security zone** (a zone, for short): a named group of machines and services whose secrets and trust are kept apart from other
  zones. Each zone has its own vault, and the trust policy says which groups belong to it. Example: an internal zone and a DMZ zone.
- **Console**: the browser UI people work in. The control service serves it.
- **Control service**: the `dbdatakit-console` program. It serves the console, relays its calls and deploys packages.
- **Screens**: parts of the console, grouped by the work they are for: the Workspace screens, the Runner screens, the Gateway screens and the
  administration screens. A screen is not a service: a Workspace screen is served by the control service and reaches any service through the relay.
- **Relay**: the control service passing a call from the console to one named service, as the signed-in person. The browser never calls a service
  directly.
- **External system**: a database, file store or application that DbDataKit connects to but does not run: a source or target database (SQL Server,
  PostgreSQL, Oracle and others), a file store (SFTP, SMB, object storage), or an application reached by its API (a CRM, a ticketing system). Each one
  is reached through a connection, with a login that a Runner or Gateway holds.
- **Holds a secret**: a service stores the plain value to use it. **Handles a secret**: the plain value is in a service's memory, state, log or audit,
  even briefly.
- **"Kit" is not a name on its own.** DbDataKit is the whole suite, `dbdatakit-console` is the control service's program, and `dbdatakit` is the host service's. Name the one you mean:
  "the control service's tests", not "Kit's tests".

## What each service is for

Each DbDataKit service has one job. The names are the ones in use today; the table says what each one is in general technical terms, so a
reader who does not know our names can place it.

| Service | Program | What it is, in general terms | Its job | Never does |
| --- | --- | --- | --- | --- |
| Control service | `dbdatakit-console` | the management server and web front end | Serves the console's screens, relays each screen's call to the service it is for as the signed-in person, joins services to the suite, deploys packages to Runner and Gateway groups, and keeps the configuration repository. | hold a login to an external system; run author code |
| Workspace service | `dbdatakit-workspace` | the authoring server: git workspaces and a build server | Keeps the projects people and agents author, in git, and builds and checks them. | run a project's code, hold a secret, publish, deploy or call another of our services |
| Runner service | `dbdatakit-runner` | the job server | Runs every scheduled or queued task of a deployed package, and all code a person wrote, each in its own process or sandbox. | answer end users directly |
| Gateway service | `dbdatakit-gateway` | the data server end users and their tools connect to | Answers queries (Flight SQL, semantic models), serves apps and the Store's reads and writes, and keeps its group's directory of people (its identity home). | run scheduled work |
| Host service | `dbdatakit` | the machine agent and container supervisor | On each machine, starts the services' containers from their images with fixed options, restarts them, upgrades and rolls them back, joins them to the suite, holds the machine's keys, and on Windows runs the keeper's Linux VM and the front. | run a service's work itself |
| Signer | `dbdatakit signer serve`, in the container `dbdatakit-signer` | the suite's certificate authority | Issues and revokes the suite certificates of services and machines, signs the trust policy, keeps the record of join tokens and certificates, and makes each zone's OpenBao seal key once. Has no network; only the control service's container reaches it, through its host. | pass secrets for other services, or sign anything its own rules refuse |
| Sandbox launcher | `dbdatakit-sandbox` | the container launcher for untrusted code | Starts a fresh container for each run of author code that a Runner or the Workspace asks for, with no network, no secrets and only the run's folders, and removes it afterwards. The only holder of the container platform's socket for those runs. | run a container whose options the caller wrote |
| Egress sidecar | `dbdatakit-egress` | the outbound proxy | On a host whose services use the gateway network, is their only route out, and lets through only the hosts on each service's egress list. | accept connections from outside |
| ODBC proxy | `dbdatakit-proxy-x64`, `dbdatakit-proxy-x32` | a read-only data proxy on Windows | Serves sources only Windows can reach (Windows-only and 32-bit ODBC drivers, Analysis Services) to the suite over Arrow Flight, keeping their logins in its own store. | write to a source |

Not services, though the suite runs them: a zone's OpenBao nodes (the secrets vault, a trusted suite peer), the state database (PostgreSQL),
and the VM keeper, which is a command of the host service's program (`dbdatakit vm`).

## The application services

| Service | Program | What it does | Secrets it holds |
| --- | --- | --- | --- |
| Control | `dbdatakit-console` | Serves the console, signs people in, manages the other services, relays the console's calls, pulls built packages from the Workspace service and deploys them to Runners and Gateways. The root of trust: it joins every service, makes every group key and renews every service's management certificate. | its own keys and the group keys, and the logins it hands to the services that use them (state logins, connection logins) while it passes them on |
| Workspace | `dbdatakit-workspace` | Keeps the projects people and agents author, in git workspaces. Pulls dependencies, builds and checks projects. Never executes code from a project: a project's scripts and tests run on a Runner. Never publishes, binds, approves or starts a run: the control service does those. | none, ever |
| Runner | `dbdatakit-runner` | Runs the tasks of deployed packages, each in its own process: Build refreshes, Sync replications, Store deploys, integrations, tests, DDL. Runs in groups. | the bulk-write, DDL and integration logins its tasks use |
| Gateway | `dbdatakit-gateway` | Serves end users: Flight SQL, semantic models, apps, store reads and writes, MCP for end users. Its identity module is a directory of people (on in every Gateway that serves https): the console signs people in through the home its `identity.home` setting names (the first Gateway group that joined, until an administrator changes it), and an app gets its tokens from the home in its own Gateway group. Runs in groups. | read logins and the Store's row-write login |

- **Each service keeps running when the control service is down**: schedules, replications and queries go on. Only the console is unavailable.
- **One control service manages several services of each kind**, and one service can be paired with several control services.
- **Management and data use separate listeners.** The control service calls a service's management listener; end users and external tools call the
  Gateway's data listeners.
- **Management certificates are self-signed, and the control service renews them.** Each side keeps a list of the other's certificates. The control
  service adds a server's next certificate to its list before the server serves it, and adds its own next certificate to each server's list before it
  serves it, so a renewal never breaks a link (`docs/install.md`, "Renewing the management certificates").
- **Installing**: all the application services can be installed together on a single server, or on separate servers for greater control of security and
  load. On Linux, `install.sh` installs the host service, which starts all four as containers. To join a service on another server, you run a command that the control service generates
  for it, and the command works only once (`docs/install.md`).

## Who calls whom

- **Browser**: calls the control service only.
- **Control service**: calls the Workspace, Runner and Gateway services (relay, deploy, bind, start runs, approve).
- **Workspace service**: called only by the control service. Calls only package sources (NuGet, npm) and git remotes. It never calls another of our
  services and never handles a secret.
- **Gateway group and Runner group**: a Gateway group asks its linked Runner group to run a task through an outbox in its state database, so a
  request waits while the Runner group is away, for an hour at most, and runs once when it is back (`docs/suite-trust.md`, "A Gateway group asks
  its Runner group to run a task"). A Runner group tells its Gateway group that data changed and publishes definitions to it. The control service
  makes that link.
- **Runner to external systems**: a Runner connects to source and target databases and other external systems directly, with the logins it holds. A
  replication or a build reads and writes this way. It goes through a Gateway only when the Gateway has something the Runner lacks:
  - a driver only the Gateway has, such as a 32-bit ODBC driver;
  - a database the Runner cannot reach on the network;
  - a slow link, where the Gateway's compression helps.
- **Gateway to external systems**: with the read logins and the Store's row-write login it holds.
- **Any service to the control service**: once, to join it.

Example: an author edits a build project on a Workspace screen and presses Publish. The control service asks the Workspace service for the built
package, then deploys it to the Runner group as that person. The Workspace service never talks to the Runner.

Example: an author sets up a login for a connection. The screen sends the login to the control service, which stores it in the Runner service's
secret store as that person. The Workspace service never sees the login.

## What runs where

- **The Gateway answers requests**: queries, semantic models, apps, views, end users' agents, and the Store's row writes, which are small and recorded
  under the person who made them. Scheduled work never runs on the Gateway.
- **The Runner runs everything scheduled or queued, and all code a person wrote** (integrations, actions, a project's scripts and tests), each task in
  its own process.
- **The control service and the Workspace service do not hold a login to an external system.**
- **Each service holds a login to its own state database only.**
- **A request to the Gateway that needs a Runner task waits up to 10 seconds** for the task to finish; after that it answers with the run's id, and
  the popup's **Check again** reads where the run is.
  Example: a "Re-send invoice" button on an app screen shows the result if the task ends within 10 seconds, otherwise the run's id and **Check again**.
- **Reads made for a person run on a Runner and go through the Gateway as that person**: subscriptions, report catalogs, evaluations. The Gateway
  applies that person's access rules to what they read.
- **Webhooks arrive at the Gateway.** It checks the signature, keeps the body and passes it to a Runner, so no Runner needs an address reachable from
  outside.
- **A missing partner only warns.** When a Gateway group has no linked Runner group, or the reverse, both still start, Monitoring shows a warning, and
  a Gateway's run requests wait in its outbox until the partner is there, for an hour at most; a request still waiting then expires and never runs.

## Where the suite runs

The suite runs its services as Linux containers in each of these places:

- On a physical machine:
  1. Linux, with the services as containers on the machine.
  2. Linux, with the services as containers in a Linux VM the VM keeper runs on the machine.
- On a virtual machine, under VMware ESXi, Hyper-V or another hypervisor:
  3. Windows Server 2025, with the services as containers in the VM keeper's Linux VM, which needs nested virtualization.
  4. Linux, with the services as containers, as on a physical machine.
  5. Linux, with the services as containers in the VM keeper's Linux VM, which needs nested virtualization.

3 and 4 come first. CI tests 3 on Windows Server 2025 runners and 4 on Linux runners; 1, 2 and 5 are tested on lab machines.
The suite is built for x64; arm64 is planned.

## Linux containers and Windows programs

- **Linux, in containers.** Almost all of the suite's code runs on Linux in containers, on a Linux machine or in the VM keeper's VM on Windows:
  - the suite's services, each in its own container: the console (`dbdatakit-console`), the Workspace, the Runner, the Gateway, the host
    service (`dbdatakit`, from its own image), which starts, joins and upgrades the others, and the signer, in a container of its own the host service starts;
  - the state database (PostgreSQL), unless the state is on an external server;
  - the egress sidecar (`dbdatakit-egress`), on a host whose services reach outside through our network gateway;
  - each sandboxed run of author code, in a fresh container;
  - planned: a zone's OpenBao node.
- **Windows, as Windows services.** Only what needs Windows itself:
  - the host service on Windows (the Windows service `DbDataKit`), which makes, starts and upgrades the keeper's Linux VM under Hyper-V, because
    Windows cannot run the suite's Linux containers itself;
  - the front, a web server inside that service on HTTP.sys, which answers on the machine's addresses with certificates from the Windows
    certificate store and signs people in with Windows (Kerberos), which the containers in the VM cannot do, and passes each request to the
    service in the VM;
  - the ODBC proxy (`dbdatakit-proxy-x64` and `dbdatakit-proxy-x32`). It lets the services in the containers reach sources that only Windows
    can reach: Analysis Services (SSAS), and ODBC drivers that exist only for Windows, 64-bit or 32-bit. It can run on its own on older Windows
    versions with no VM, such as Windows Server 2016.

## Sign-in

- **The identity home** keeps people, groups and role assignments, and signs people in (OpenID Connect). It is the identity module of every Gateway
  that serves https, so end users sign in without reaching the control service.
- **Apps and the Gateway's agents sign people in through the home of their own Gateway group; the console signs people in through the home its `identity.home` setting names,**
  and keeps only a few break-glass administrators of its own, who sign in when the home cannot be reached. A person's roles on the console, a server
  or an app are the home's assignments and group mappings; agents use tokens of the home made for a registered MCP client.
- **The Runner and the Workspace keep no user accounts.** They accept a token from the console that names the person and their roles.

## State, backups and shared formats

- **Each service keeps its own state database**, on SQL Server or PostgreSQL. One database
  server can hold a database or schema, and a login, for each service and group.
- **One backup set holds every service's snapshot**, and the control service backs up the keys once.
- **Every service reads the same formats** for connections (`connection/2`), secret references and identity, with the same code, so the console shows
  and edits them the same way everywhere. Today the console and the Gateway each keep a git-tracked configuration of their own, and the Runner and the
  Workspace keep some settings in their state; each service runs without the control service and without the other services.
- **Where each DbDataKit service keeps its settings, keys and certificates**, what backs each up and what losing it costs: `docs/configuration.md`.

## Screens

- **A screen is organised around what the person is doing**: authoring a model, deploying it, looking at its runs, approving a change.
- **An action starts where the person is working.** Deploying a Store model, applying a Build plan's DDL, testing a connection, a refresh and "run now"
  are buttons on the screen that shows the project or model.
- **The work runs on the service it belongs to**, usually as a Runner task under the person's name. The person does not go to another service's
  screens to start it.
- **The result comes back to the same screen**: status, log and outcome, with a link to the full run on the Runner screens.
- **The administration screens are the exception**: pairing, versions, health, certificates, state and upgrades of each service.

Example: an author opens a Store model and presses Deploy. The control service starts the deploy task on the Runner. The model's screen shows its
progress and result, with a link to the run.

## Risky actions

- **A person can do anything their access allows.** When an action carries a risk (reading production, running against production, overwriting
  someone else's work), the screen says so at the moment of the action, and the person can go on.
- **The warning names the risk and what is at risk**: the channel, the database, the object.
- **Every action is recorded under the person's name.**
- **An action is refused only when the person's access does not allow it, or when it cannot work** (a file format the service does not read, a binding
  without a login). The refusal names the rule.

Example: Ana authors a sync project whose source has no development copy. On the project's screen she picks the channel `prod` and presses Refresh.
The screen shows "This reads the production database `erp` with the login bound for `prod`; only its structure is read, no rows", and she goes on.
The Runner reads the structure as Ana, with production's read login, and the catalog records that it was read from `prod`.

## Agents

- **Where**: in the console (administrators and authors) and in the Gateway (end users).
- **How they connect**: an outside agent over MCP, or the agent built into the product, which uses a model provider's API.
- **As whom**: always the person who connected it, with that person's roles.
- **Operations**: an operation is one thing a person or an agent can do in a service, such as adding a note. A developer writes it once with the
  library `DbDataKit.Operations`, which offers it as a web endpoint, an MCP tool, a tool of the built-in agent and a command-line verb. All four run
  the same code, check the person's role in the same place and give the same answer when the role is missing.

## Command lines

Each service's program only runs and configures its service. Everything else is done in the console or by an agent.

## How our code calls our code

- **The suite's services, command lines and engines call shared code in the same process, as libraries.** A service's own project wires settings, routes and services together;
  code that more than one service, command line or engine uses is a library under `Shared/src`.
- **A separate process exists only where the work needs a boundary a library can't give:**
  - **a program we don't own:** git, a database's own tool, a browser;
  - **a failure kept apart:** each Runner task runs in its own process, so a crash or a hang doesn't take the Runner down;
  - **a security boundary:** author code runs in a sandbox, where it can't reach the service's memory, files, secrets or network; the suite's signing keys are held by the signer, a program in its own container that the console reaches only through its host, so a taken-over console cannot sign;
  - **a place our process can't load or reach:** a Windows-only or 32-bit ODBC driver, which the ODBC proxy serves on Windows, or a service's container. The host service runs a
    service's own command inside that service's container, or in a short-lived container of its image.
- **When one of our programs runs another of ours,** it uses a command made for programs: arguments or stdin in, versioned JSON and documented exit
  codes out. It never reads text written for people.

## Planned architecture changes

- **In progress.** The suite runs as containers, one per service, started by a host service (`dbdatakit`) on each machine. On Linux it is built: it
  starts the services' images on Docker or Podman with fixed options (every capability dropped, a read-only root, only the service's own folder and
  volume, a network for each pair of services that call each other), joins them to the console, on the same machine or, with `dbdatakit join` and a single-use token for the machine, on another, gives each container an endpoint to the host and a
  key of its own, derived from the host's master key, and gives each service a login to its state database, in a PostgreSQL the host starts or on an
  external server, with the password kept only in the service's own secret store, and it can keep its master key sealed to the machine's TPM. It also starts the sandboxed runs the Runner and the Workspace ask
  for through their endpoints. `install.sh` installs it from its image, with the release's images pinned by digest, and starts the suite on a PostgreSQL
  the host runs unless told to use another database. Every release carries a Sigstore attestation signed by the suite's release workflow run on `main`
  or on a version tag (`dist/release-trust.json`); `install.sh`, every upgrade and every image the host pulls are checked against it, and the commit in the
  signing certificate must be the commit the release's `images.json` records. A test machine may also trust the workflow at commits it lists in `host.yaml`.
  An image already on the machine starts as it is, and the host's status and the console show it as an unreleased build, with the commit each release
  was built from. An upgrade moves the state container to the release's PostgreSQL image of the same major version. `dbdatakit upgrade` moves the services to a new release's images and keeps a way back to the old
  images and state until the administrator drops it. An administrator can also start an upgrade, a rollback or its finish from the console, except where the state is on an external server. On Windows the host service runs the suite in the VM keeper's VM, the one supported way (see "Where the suite runs"), and
  `dbdatakit` for Windows x64 installs with Scoop. The host on wslc is paused until Microsoft releases a stable wslc. The ODBC proxy is the one program
  that runs on Windows itself, as a Windows service, also on versions with no VM such as Windows Server 2016.
- **In progress.** A host can run its services on a gateway network (`network: gateway` in host.yaml) instead of the relay. Each service sits on internal-only networks whose only route out is an egress sidecar the host starts (`dbdatakit-egress`, the one container with NET_ADMIN). Its DNS server answers only the names on that service's list, and its firewall forwards only to the addresses those names resolved to and to the listed ports, including ports of the machine itself. Sandboxed runs keep no network, and the host API stays on the relay. It is built on Linux with Docker 28 or later and with rootful Podman 5 or later; Windows (wslc) is planned.
- **Built.** The host runs only from its image, kept running by the container platform's restart policy, with no systemd unit, and a small
  `dbdatakit` command on the machine runs the host's commands in its container. Every upgrade, from the console, the machine or Windows, is a
  handover to a host of the new image, with a way back.
- **In progress.** The host service can run in a VM of its own that the VM keeper (`dbdatakit vm`, the library `DbDataKit.VmKeeper`) runs, on Linux
  with KVM and QEMU and on Windows with Hyper-V. The VM boots Fedora CoreOS from the vendor's published image, pinned by version and sha256 and used
  read-only under an overlay, with Secure Boot on under Hyper-V and the master key sealed to the VM's virtual TPM. The Linux host runs inside unchanged,
  as the release builds it, and the keeper reaches it over vsock under KVM, and over TCP on the keeper's internal network under Hyper-V. An upgrade or a rollback swaps the system disk and keeps
  the data disk. It is the default platform on Windows; wslc stays a later option once it is stable.
- **In progress.** Windows-only and 32-bit ODBC drivers, and SSAS, are read through the ODBC proxy: a Windows service (`dbdatakit-proxy-x64`
  and `dbdatakit-proxy-x32`) joined to a console on any machine, which serves Arrow Flight with mutual TLS only to callers the console vouches for.
  Its protocol, the Windows service and its sources are built: an administrator publishes the sources from the proxy's screen in the console, their
  logins are kept in the proxy's own store, and the proxy audits each read with the group its credential proves and the run or person the caller names. Its sources, without logins, are the folder `sources/`
  of its configuration folder, and its `logs:` section is the file `proxy.yaml` beside it (`servers/<instance id>/sources/` and
  `servers/<instance id>/proxy.yaml` in the console's configuration repository); it serves from its local copy while the console is down. The Runner and the Gateway reading through it, and SSAS through it, are
  planned.
- **In progress.** The Workspace service runs with an outbound allow-list of package sources and git remotes, kept in its state; a list that is closed
  until an administrator opens it is planned.
- **Planned.** DDL (creating, altering or dropping tables) runs as a Runner task that a person starts from the console. The control service starts it
  on the Runner after the person approves the exact statements. Today the Runner accepts these tasks only when the Workspace service starts them; that
  goes away.
- **In progress.** Agents in the console over MCP and built in, as the person. The console's screens and tools are moving to operations (see Agents,
  above). The Gateway and the console have MCP endpoints: the console's (`/mcp`) serves the console's operations as the person, signed in with a
  registered MCP client's token. Each server (Workspace, Runner, Gateway) defines its own operations; the console learns them through the relay
  and offers them on `/mcp`, applying the agent data rules, the approval in its inbox and the audit before relaying each call as the person. The
  console's built-in agent uses the same operations, as the person who asked.
- **In progress.** `dbdatabuild`, `dbdatasync` and `dbdatastore` are removed as programs; the Workspace and Runner services call Build, Sync
  and the Store as libraries. The Workspace already runs Build and Sync in its own process for a project's checks, packages, samples, libraries
  and lineage, and a Sync script's test and a library's validation run on a Runner as tasks. The three programs still ship as command lines until
  their remaining commands move.
- **Planned.** Screens that are still organised by service move to this layout.
- **In progress.** Author code runs in a process sandbox by default. On each host, a launcher service (`dbdatakit-sandbox`) is the only holder of the
  Docker or Podman socket on Linux, which on Windows is the Linux host in the keeper's VM. It starts a fresh container for each run, with no network, no secrets and only the run's folders. The code reaches files,
  databases and HTTP through hosted connections, which the connector runtime in the Runner opens, checks against the binding and the outbound list,
  and records in the audit. An administrator with the right to do so can allow a specific version of a package to run unsandboxed, in its own
  process with direct connections. The console and the audit label each such run Unsandboxed (allowed). Work that has to sit next to the data can
  run as a runtime function in the connector runtime. An upgrade never allows a task to run unsandboxed on its own. On a Runner, on Linux and
  on Windows, a task written for hosted connections runs in the sandbox, and any other version of author code runs only when an administrator allowed it; where the services run as containers, the host service starts these runs in place of the launcher; the
  Workspace's tests and Sync's scripts still run in the services' own processes.
- **Planned.** Administrators can turn on settings that block chosen risky actions, such as reading production while authoring. Today every
  risky action a person has access to is allowed with a warning.
- **In progress.** The Gateway's public listener is one front door with a fixed layout. Every module is under `/-/<module>` (identity, store, views,
  feeds, MCP, apps, and the health checks), so nothing an app or an administrator names can hide one; everything outside `/-/` belongs to apps, and
  an app instance is at `/-/apps/<instance>/`. This layout is built. Still planned: one list of host names for the group, with wildcard entries and a certificate per name, replaces the separate host settings; one name is marked as the
  sign-in host and one as the default app host. A host binding puts an app instance, portals included, at the root of a name on the list. The
  management listener keeps its own certificate, outside the list.
- **In progress.** The Runner and the Gateway sign in to a Windows domain from their Linux containers as a service account. An administrator enters the
  account and its password once. The service keeps a keytab of the account's AES keys in its own secret store, never in the console's or the
  Workspace's, and writes it to a file only in memory for a sign-in (`docs/kerberos.md`). Connections and a service's state login sign in with an account. On Linux, people sign in with Windows at the identity home: the Gateway takes their tickets with one of its accounts and reads their groups from the domain over LDAP (`docs/kerberos.md`, "Windows sign-in on Linux").
- **Built; open designs remain** (where a secret's value comes from, which console is the source, bootstrap and per-machine values). One source of configuration (`planning/CONFIG.md`). The suite is one application, split into services for security, scale, resilience
  and network location. Every setting a person chooses is authored, versioned and backed up in the console's configuration repository, and each service
  keeps a local copy so it runs while the console is down. Each Gateway, Runner and ODBC proxy keeps a local copy of its configuration folder, `servers/<instance id>/` of the console's
  configuration repository (for a group, the folder of the instance the console reaches) and reports the commit it holds; the console reaches one instance of a group, which hands the folder to the others through the group's
  state database. A file changed on both sides, or a secret's value written in a file, stops that server's updates until a person keeps one side. A Runner's group is the `group:` line of its server.yaml, which the host service writes from the Runner's entry in host.yaml. A Runner group's settings (channels, outbound list, require_signatures, require_trial_run, task limits, and the labels an administrator gives its machines) are the file runner.yaml in the Runner group's configuration folder; the Runner reads them from its local copy. The Workspace keeps a copy of its configuration folder (`workspace.yaml`). The Gateway group's host-name list and signature settings are files of its configuration folder (`gateway/host-names.yaml`, `gateway/signatures.yaml`). The console gives the host each service's outbound list with the host API call `outbound`; the egress sidecar applies only those. A server's bindings are `bindings.yaml` of its configuration folder; the confirmation of a production connection and the permission to run without the sandbox are fields of a channel's binding. The console's own delivery channels carry the same production confirmation in `bindings.yml`. Alert rules and agents' evaluation minimums are files of the console's configuration repository (`alerts.yml`, `agent-policy.yml`). No state table holds configuration: `scripts/check_state_tables.py` names every table's kind. System configuration (connections, outbound lists and other network reach, and which
  connection each slot or channel is bound to, with its posture confirmation) lives there; a server keeps in its state only what it derives and runs
  from it, and still enforces its bindings. Secrets are managed from the console, which keeps each one's name, where it is bound and its dates, and
  passes the value straight to the stores of the groups that use it, keeping no copy. Content and history (projects, published packages, runs, audit,
  the people directory) keep their own stores.
- **Planned.** Programs of the suite trust each other one way (`planning/TRUST.md`). The signer, a program with no web listener reached only
  from the console's container, holds the issuing and policy keys under an offline root; every call between them is mutual TLS checked by
  `DbDataKit.Trust`, and one signed policy, split by zone, says which kind and group may call which service, read which source and which secret.
  The signer gains no certificate-authority features beyond that plan. Peers will be named as SPIFFE IDs
  (`spiffe://<trust domain>/runner/eu/runner-1`), so the move to SPIRE for issuing and joining, expected when the suite runs on Kubernetes or
  more than one console, changes who issues certificates and not how services and OpenBao read them.
- **Planned.** Secrets live in a vault, never in a service's store, group state or configuration (`planning/OPENBAO.md`): an OpenBao cluster per
  zone, or the customer's HashiCorp Vault or Azure Key Vault. A service reads only what the policy grants and keeps its last value through an
  outage; the console never reads a value.
- **Planned.** Every link between the suite's programs reports its last success, its last failure with its reason class, and its deadline
  through one model in `DbDataKit.Monitoring`, shown together on the console's Monitoring.
- **Planned.** One connection system for the whole suite (`planning/CONNECTIONS.md`). Build and Sync currently turn the shared connection file
  into models of their own and get their logins their own way; they move onto the shared connection code, and in a Runner task open the
  connection and login the channel binding gives. Until then, Build's and Sync's connection code is not the pattern for new work.

## Where the conventions live

| Convention | Documented in |
| --- | --- |
| Command grammar, effect classes, JSON output, exit codes, MCP | `Shared/src/DbDataKit.Cli/README.md` |
| Pairing, tokens, ceilings, roles, audit, version rules | `Shared/src/DbDataKit.Web/README.md`, `Shared/src/DbDataKit.Hosting.Local/README.md` |
| Browser relay, instances, connections across services | `DbDataKit/README.md` |
| Publishing, channels, bindings and signatures | `docs/publishing.md` |
| Identity home, OpenID Connect, tokens | `Shared/src/DbDataKit.Identity/README.md` |
| Where each DbDataKit service keeps its settings, keys and certificates, what backs them up, and what losing each costs | `docs/configuration.md` |
| Schedules and the work queue; run model and health rules | `Shared/src/DbDataKit.Scheduling/README.md`, `Shared/src/DbDataKit.Monitoring/README.md` |
| Secret store | `Shared/src/DbDataKit.Secrets.Store/README.md`, `Shared/src/DbDataKit.Secrets.Cli/README.md` |
| Config layout, connection format | `Shared/src/DbDataKit.Config.Git/README.md`, `Shared/src/DbDataKit.Connections.Abstractions/README.md` |
| Scripting, libraries, drivers | `Shared/src/DbDataKit.Scripting/README.md` |
| Integrations: what they are, package kinds, authoring, build (csx with no SDK), test, publish; what is built and what is not | `docs/integrations.md` |
| Releases and distribution | `docs/releases.md`, `dist/README.md` |
| File formats, versions, upgrades | `docs/formats.md` |
| Security: the risks the design answers | `docs/security.md` |
