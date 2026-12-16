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
| CONFIG-2 | The console's screens of what restoring the suite depends on, one per area: **Bootstrap** (each machine's host settings, state section, sandbox settings, ports, the folders and volumes it uses), **Keys and certificates** (each key and certificate on each server: what it protects, expiry, last rotation (the host's master key's is `master_key.rotated` in the host API's `health` answer to the console's container, `docs/host-service.md`, "The host API"), whether a backup covers it, and what losing it costs, from one definition in a shared library that the page and `docs/configuration.md` use), **Configuration** (each kind of setting rolled up, marked when it is centrally managed, with a page per server that shows the actual files and paths) and **State** (each server's state database, its modules and its backup). Each service reports its own through one shared call the console reads through the relay; the host service reports the machine's. | | L | vitest and server tests: each page lists a Runner's, a Gateway's and the host's items from their reports; a key's loss text comes from the shared definition; a server that does not answer is shown as unreachable with its last report |
| CONFIG-3 | The central configuration repository and its local copies: the console's configuration repository becomes the one source; each server receives the part of it that it uses over the relay, keeps it as a local copy in its data folder, runs from the copy while the console is down, and reports which commit it holds; a change committed in the console reaches each server, and the console shows a server that is behind. The Gateway's own configuration repository becomes its local copy (its history kept in the central repository) and `AGENTTOOLS-23` is voided. One console is the source; the open design "Which console is the source" settles more than one. | | L | integration test: a change committed in the console reaches a Runner and a Gateway, each reports the new commit; with the console stopped each starts from its copy; a server that missed a change is shown behind and catches up |
| CONFIG-4 | System configuration moves out of state into the central repository (the rule "System configuration and state"): each service's outbound list becomes one list in the repository, the host's egress rules and the service's own check both derived from it (the `outbound:` lists in `host.yaml` and the `outbound-list` group setting go); Runner slot bindings with their posture confirmation as a field of the binding; a package's permission to run without the sandbox is a field of each binding too, per channel, so a person can trust it in a development or test channel before production (today a grant per package version, the Runner's `unsandboxed` posture setting) (`definition_binding`, `runner.posture_choice` and `bindings.posture_choice` go, and the Runner and console operations write the repository); the Gateway's host-name list and signature setting; the Runner's and Workspace's `require_signatures` and `require_trial_run`; the Runner's channels and group, which today only the variables `DBDATAKIT_RUNNER_CHANNELS` and `DBDATAKIT_RUNNER_GROUP` set, so a Runner under the host service, which sets no such variable, cannot be given them. Each server still enforces from its local copy. Rewrites TRUSTZONES-17 part 1, AGENTTOOLS-9's binding and posture operations, and `docs/channel-bindings.md`. | CONFIG-3 | L | tests: a binding of a production connection to a non-production channel without its confirmation is refused by the Runner from its copy; an outbound list changed in the console reaches the egress sidecar and the service; no setting the rule calls configuration is read from a state table |
| CONFIG-6 | Every service writes its management audit to its state database through one shared writer: the Gateway's `StateAuditLog` moves to a shared library, and the Runner, the Workspace and the identity home (today `FileAuditLog` to `management-audit.log` in their volume or folder, `RunnerServer.cs:196`, `WorkspaceServer.cs:69,170`, `WorkspaceCli.cs:110`, `IdentityHost.cs:194`) use it, as the console and the Gateway already keep theirs in state; an entry made before the state is reachable is kept until it can be written. The file writers go; a file left from before is not read (no migration code before the first stable release; the release note says so). | | M | tests: an operation on the Runner, the Workspace and the identity home writes an audit row to its state on SQL Server and PostgreSQL; no service writes `management-audit.log` |

## Proposed decisions

### CONFIG-P3: the console keeps the group key a joining instance sends, in place of its own copy

Awaiting the owner. A Runner instance now sends the group key it holds when it joins the console, as a Gateway instance already did, and the console
keeps the key an instance sends even when it holds another one for that group. Example: the console's store lost
`dbdatakit:server:group-key:runner-a1`, or holds a wrong key after a restore of an older console volume. Ana joins one Runner instance of the group
again with a command from the Add a server screen; the instance sends the key it checked against the group's state at its start, and the console
keeps that key. Another instance joined afterwards is handed the right key.

- Keep the key the instance sends (recommended, built): a console that lost or holds a wrong copy is repaired by one join, with no command on the
  console's machine. The instance sends only a key that opened its group's state at its start, so an honest instance never sends a wrong one. A
  person who holds a valid join token for the group and runs a modified instance could make the console keep a wrong key; the next instance the
  console joins would then be refused at its start (it cannot read the group's state), which stops joins but exposes nothing.
- Keep the console's copy and refuse a join that sends another key: the console's copy can never be replaced by a join, so a console that holds a
  wrong key stays wrong until someone deletes its copy by hand on the console's machine (`dbdatakit-console secret delete
  dbdatakit:server:group-key:<id>`) and joins an instance again.

### CONFIG-P4: a standalone identity home protects its signing keys with a key in its own secret store

Awaiting the owner. The identity home that runs on its own (`dbdatakit-console identity run`) protected its signing keys in the state with the
framework's key ring in `dataprotection/`, which no backup covered: a restored state without that folder could not start, with no way back. It now
protects them with `dbdatakit:server:identity:home-signing-protection` in the home's own secret store, and the home has the shared secret verbs as
`identity secret-<verb> --repo <dir>`. Example: Ana runs `dbdatakit-console identity secret-export /backup/identity-secrets.yaml --repo
/var/lib/dbdatakit/identity` once; after the machine is lost she installs the home, runs `identity secret-import` with the same file and passphrase,
restores the state with `identity state-restore`, and the home starts with the same signing keys, so every console's session keeps working.
`dataprotection/` is no longer read: a home set up by an earlier release stops at its start with a message naming the secret, and is set up again on
an empty state database (no conversion code before the first stable release).

- The key in the home's secret store (recommended, built): the home's store is backed up the way every service's store is (an export under a
  passphrase, the key ring's backup or the host's master key), and the key is encrypted at rest, where `dataprotection/` held its keys as plain files.
- Keep `dataprotection/` and name it in the backup set: no change for an existing home, but the home's keys stay in a folder of plain files that only a
  copy of the directory backs up.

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
