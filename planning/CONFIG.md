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
| CONFIG-4 | The rest of system configuration moves out of state into the central repository (the rule "System configuration and state"). The Runner group's channels, outbound list, `require_signatures` and `require_trial_run` are done: they are `runner.yaml` of the Runner's part (`GroupConfigFile`, `RunnerGroupConfig`, `DbDataRunner/README.md`, "The group's settings"). Left: (1) Runner slot bindings with their posture confirmation as a field of the binding, and a package's permission to run without the sandbox as a field of each binding too, per channel, so a person can trust it in a development or test channel before production (today a grant per package version, the Runner's `unsandboxed` posture setting); `definition_binding`, `runner.posture_choice` and `bindings.posture_choice` go, and the Runner and console operations write `runner.yaml` or a file beside it; rewrites TRUSTZONES-17 part 1, AGENTTOOLS-9's binding and posture operations, and `docs/channel-bindings.md`. (2) The host's egress rules derived from each service's list (the `outbound:` lists in `host.yaml` go; see the open design "How the host's egress sidecar receives each service's list"). (3) The Workspace keeps a copy of its part, and its outbound list, `require_signatures` and `require_trial_run` move into it with `GroupConfigFile`, as the Runner's did. (4) The Gateway's host-name list and signature setting. (5) Fields for the Runner's channels and `require_trial_run` on the Runner's settings screen (`PublishingSettings.tsx`), which today only `runner.yaml` sets. Each server still enforces from its local copy. |  | L | tests: a binding of a production connection to a non-production channel without its confirmation is refused by the Runner from its copy; an outbound list changed in the console reaches the egress sidecar and the service; no setting the rule calls configuration is read from a state table |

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
console's machine, and passkeys are bound to the console's host name, so renaming it locks every passkey user out. The first part is answered: the console signs people in through the identity home of the
Gateway that joins it and keeps only break-glass administrators of its own, who sign in when the home cannot be reached
(`Shared/src/DbDataKit.Identity/README.md`, "How a console signs people in"). To settle: how a renamed console keeps its passkeys.

### How the host's egress sidecar receives each service's list

The host's egress sidecar reads the `outbound:` list of each service from `host.yaml`, so a list changed in the console reaches the service but
not the sidecar. The list a service checks is in its part of the central configuration (the Runner's `runner.yaml`). Two ways for the sidecar to
get it: the console calls the host API (a call `outbound`, which only the console's container may make, as with `upgrade`) after each change of a
service's list; or each service relays its own list to the host. The second lets a service widen its own egress, which the sidecar exists to stop,
so the first is the one to build. Open: what a machine with no console container does (a host joined to a console on another machine reaches it
through the console's API, not its own container).

## Proposed decisions

### CONFIG-P5: a Runner's group name stays a setting of each instance (as built, awaiting the owner)

**Scenario.** Ana installs a second Runner and wants it in the group `eu`. She starts it with `--group eu` (or `DBDATAKIT_RUNNER_GROUP=eu`). The
group decides which rows of the state database are the instance's and which instance id it gets, and the console sends the group's `runner.yaml`
only once it knows the instance. So the group is read before the copy exists, and it cannot be one of `runner.yaml`'s settings, which the CONFIG-4
row asked for.

**Options.**

1. As built: the group stays `--group` or `DBDATAKIT_RUNNER_GROUP`, beside the state settings. A Runner under the host service is in `main`
   until the host can give it another group.
2. A `group:` line in the Runner's `server.yaml`, which the host writes from its own settings the way it writes `state:`; it belongs with the open
   design "Bootstrap and per-machine values".
3. The console assigns the group at join, and the Runner learns it from the join answer before it opens its state.

**Recommendation.** Option 1 now, and option 2 decided with "Bootstrap and per-machine values", because the group is a value a machine needs before
it can reach the console.

