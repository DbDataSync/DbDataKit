# CONFIG: one source of configuration, one way to manage secrets

## Goal

The suite is one application, split into parts for security, scale, resilience and network location. Its configuration has one source: every
part's configuration is authored, versioned, backed up and distributed from the console's configuration repository, and each part keeps a local
copy so it runs while the console is down. Its secrets have one way to be managed: an administrator sets, rotates and expires every secret from the
console, and the value lives only in the stores of the groups that use it.

## The rules

- **One source.** A setting a person chooses is in the configuration repository, with its history, and reaches the part that uses it from there. A
  part never has settings of its own that exist nowhere else.
- **What a state database may hold.** A setting is kept in a state database only when it is derived from the configuration, derived from the
  environment (the machine, the network, the platform), ephemeral, or an encrypted secret. Secrets never enter the configuration's version control.
- **Secrets are managed centrally and kept locally.** The console keeps each secret's name, where it is bound, and its dates. It passes the value
  straight to the store of the group that uses it and keeps no copy.
- **System configuration and state.** The central repository holds which outside systems exist and how they are reached: connections, outbound
  lists and other network reach, and which connection each slot or channel is bound to, with its posture confirmation (a binding of a production
  connection to a channel that is not production, a package run without the sandbox) as a field of that binding. A server keeps in its state what it
  derives and runs from them: its copies of connections, the versions it has staged and serves, its runs and their history. The server that holds a
  binding still enforces it, and refuses one whose confirmation is missing.
- **Keys and certificates are secrets.** Keys, key rings and each instance's certificates are made and kept by secret management, not by the
  configuration, even when a part needs them before it can read its configuration.
- **Content and history are not configuration.** Projects, published packages and definitions, runs, audit records and the people directory keep
  their own versioned stores (a project's git repository, a state database) and their own backups.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CONFIG-2 | The console's screens of what restoring the suite depends on, one per area: **Bootstrap** (each machine's host settings, state section, sandbox settings, ports, the folders and volumes it uses), **Keys and certificates** (each key and certificate on each server: what it protects, expiry, last rotation, whether a backup covers it, and what losing it costs, from one definition in a shared library that the page and `docs/configuration.md` use), **Configuration** (each kind of setting rolled up, marked when it is centrally managed, with a page per server that shows the actual files and paths) and **State** (each server's state database, its modules and its backup). Each service reports its own through one shared call the console reads through the relay; the host service reports the machine's. | | L | vitest and server tests: each page lists a Runner's, a Gateway's and the host's items from their reports; a key's loss text comes from the shared definition; a server that does not answer is shown as unreachable with its last report |
| CONFIG-4 | System configuration moves out of state into the central repository (the rule "System configuration and state"): each service's outbound list becomes one list in the repository, the host's egress rules and the service's own check both derived from it (the `outbound:` lists in `host.yaml` and the `outbound-list` group setting go); Runner slot bindings with their posture confirmation as a field of the binding; a package's permission to run without the sandbox is a field of each binding too, per channel, so a person can trust it in a development or test channel before production (today a grant per package version, the Runner's `unsandboxed` posture setting) (`definition_binding`, `runner.posture_choice` and `bindings.posture_choice` go, and the Runner and console operations write the repository); the Gateway's host-name list and signature setting; the Runner's and Workspace's `require_signatures` and `require_trial_run`; the Runner's channels and group, which today only the variables `DBDATAKIT_RUNNER_CHANNELS` and `DBDATAKIT_RUNNER_GROUP` set, so a Runner under the host service, which sets no such variable, cannot be given them. Each server still enforces from its local copy. Rewrites TRUSTZONES-17 part 1, AGENTTOOLS-9's binding and posture operations, and `docs/channel-bindings.md`. Each setting moves into the console's repository and reaches its server as part of the server's local copy (`servers/<instance id>/`, `DbDataKit/README.md`, "The servers' configuration"). |  | L | tests: a binding of a production connection to a non-production channel without its confirmation is refused by the Runner from its copy; an outbound list changed in the console reaches the egress sidecar and the service; no setting the rule calls configuration is read from a state table |
| CONFIG-5 | Rotating the host master key: `dbdatakit key rotate` makes a new master key, re-wraps every service's key ring under keys derived from it, keeps the old one until every ring opens with the new one, and the Keys and certificates page shows its last rotation; `dbdatakit key export` is named in the backup set. | | M | test: after a rotation every service starts and reads its secrets; a rotation stopped halfway leaves every ring readable; the old key is gone after it completes |
| CONFIG-6 | Every service writes its management audit to its state database through one shared writer: the Gateway's `StateAuditLog` moves to a shared library, and the Runner, the Workspace and the identity home (today `FileAuditLog` to `management-audit.log` in their volume or folder, `RunnerServer.cs:196`, `WorkspaceServer.cs:69,170`, `WorkspaceCli.cs:110`, `IdentityHost.cs:194`) use it, as the console and the Gateway already keep theirs in state; an entry made before the state is reachable is kept until it can be written. The file writers go; a file left from before is read once into the state or named in a message (pre-release clean break). | | M | tests: an operation on the Runner, the Workspace and the identity home writes an audit row to its state on SQL Server and PostgreSQL; no service writes `management-audit.log` |

## Open designs

### Where a secret's value comes from

The first step is the group stores the suite already has. Other sources to weigh, each pulled and cached for a set time:

- **A vault sidecar:** a container beside the services, such as Vaultwarden, that holds the values.
- **An outside secret provider as a connection kind:** Azure Key Vault, HashiCorp Vault, or PowerShell SecretManagement vaults.
- **A secret service of the suite's own.**

To settle before it becomes a task: who may read from each source, how long a cached value lives and where the cache is kept, what happens when
the source is unreachable, and how rotation at the source reaches the services.

### Which console is the source

The configuration has one source, so a suite with more than one console needs one console marked as the source of the configuration: the others
read from it, and a person can move the mark when that console is lost. To settle: how the mark is recorded and moved, what the other consoles do while
the source is unreachable, and how a part that holds a local copy knows which console it follows.

### Bootstrap and per-machine values

A part needs a few values before it can reach the console or its state database: `host.yaml` (platform, folders, network mode, master-key mode,
published ports, the state section), the state connection of each service, `sandbox.yaml`, the ODBC proxy's `server.yaml`, the state variables of a
service installed without the host, and the join request that carries the console's address and certificate thumbprint. Others are chosen by a person
but differ on each machine: ports, paths, sandbox limits. Today nothing outside the machine records any of them. To settle, for each: whether it stays
only on the machine, is also recorded centrally (so a lost machine can be rebuilt and the console can show it), or moves into the central repository
in a section for that machine.

### The address a configuration commit names its author by

A commit of the console's configuration names its author by the display name and `<person id>@dbdatakit.console` (`DbDataKit/README.md`,
"Configuration history"). The owner, 2026-12-03, kept this as built "with an open follow up for p78 to discuss using UPN/email as an option". The
central repository's commits name their authors the same way.
Open: whether a person's UPN or email address can be used instead, when they have one, and what that means for a repository copied elsewhere.

### How administrators are recognised when the directory changes

An administrator is recognised from the console's own users, from Windows groups checked on each request, or from an identity home's assignments with
a 10-minute grace when the home is unreachable. The one way back when nobody can sign in is `dbdatakit-console user invite --role admin` run on the
console's machine, and passkeys are bound to the console's host name, so renaming it locks every passkey user out. To settle: which administrator
accounts keep working through a directory outage or a change of group mapping, where they are stored, and how a renamed console keeps its passkeys.

## Proposed decisions

### CONFIG-P1: a change made on a server is taken into the central repository, and the server's change wins

Awaiting the owner. A Gateway's and a Runner's own screens and API keep writing their files, and a person can still edit a file on the server's
machine. The console takes each such change into the server's folder of its repository at its next pass, in the name of whoever made it, then sends
the part back. Example: Ana adds the data source `local` on the Gateway's Data sources screen; within a minute the console's history has
`Edge gateway: Add data source local` by Ana, and the Gateway holds that commit. A file changed on both sides is committed from the server last, so the
server's version is the one kept; the console sends a part only over the files it read, and a change made between the read and the send is refused
by the server and taken at the next pass.

- Take the server's changes back, the server's change winning (recommended, built): every screen of the Gateway and the Runner keeps working, each
  change is in the one history with its author, and a hand edit on a machine shows up in the history instead of being lost.
- Refuse changes on a joined server: its screens and API answer that the configuration is changed in the console. Nothing reaches the
  repository from a server, but every Gateway and Runner screen that writes a file needs to move to the console first.
- The console's version wins: a change made on the server is overwritten at the next pass and reported on the Servers card. Nothing written on a
  server survives, which loses a hand fix made while the console was down.

### CONFIG-P2: a server whose files hold a secret's value is neither taken nor sent

Awaiting the owner. The Gateway still starts with a literal `certificatePassword` or `signingKey` (with a warning), and a connection file can be
written by hand with a `password:` in it. The console does not take such a file into its repository: it takes nothing from that server and sends it
nothing, and the Servers card says `runners-eu holds a secret's value in connections/billing.yaml at line 5 (password)`. Once the value is a
reference (`secret:`, `env:`, `file:`, `dpapi:`), the next pass takes the file. The mistake it stops is a password copied from one machine into the
console's repository, its history and any backup of it, where every console administrator can read it.

- Hold the whole server until the value is a reference (recommended, built): no secret enters the repository, and the server's own change is not
  overwritten while it waits.
- Take the file with the value masked (`********`): the server keeps running from its file, but the repository holds a file the server cannot run
  from, and sending it back would break the server.
- Take the file as it is and mask the value only on the History screen, as the Gateway's own history did: the secret is in the repository and
  in every clone and backup of it.

