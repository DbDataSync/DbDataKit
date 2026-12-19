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
| CONFIG-4 | The rest of system configuration moves out of state into the central repository (the rule "System configuration and state"). Done: the Runner group's settings (`runner.yaml`, with their fields on the Runner's settings screen), the Workspace's copy and `workspace.yaml`, the Gateway's `gateway/host-names.yaml` and `gateway/signatures.yaml`, and the host's egress lists, which the console gives the host with the host API call `outbound` (`docs/host-service.md`, "What each service may reach"). The Runner's and the Gateway's bindings, as `bindings.yaml` of the server's part (`docs/channel-bindings.md`, "The file `bindings.yaml` of a server's part"): the confirmation of a production connection is a field of the channel's binding, a package's permission to run without the sandbox is a field of the binding per channel and version, and `definition_binding` is gone. Left: the console's delivery-channel confirmations, kept in `bindings.posture_choice` (with the code that moves `bindings-posture.json` into it, which goes), become a field of the channel's entry in the console's `bindings.yml`, and the combined list reads them there; the Runner's other posture settings in `runner.posture_choice` go (owner, 2026-12-19, each reviewed: `run_in_process` is replaced by the per-channel, per-version permission to run without the sandbox; `privileged_account` by the sandbox's fixed account and the connection's account chosen in the binding; `recompile_on_instance` by running only the checked build; `per_package_account` by a container per run and a Kerberos ticket per task), with the table, the Runner's posture card, `posture-choices` and the agent tools for them; `longer_limits` goes and the Runner group's default and ceiling limits (time, memory, CPU, with a `packages:` entry for one package's exception) move into `runner.yaml`, where an administrator raises them, under the sandbox launcher's own ceiling as the machine's hard limit; rewrites TRUSTZONES-17 part 1 and AGENTTOOLS-9's posture operations. Each server still enforces from its local copy. |  | L | test: no setting the rule calls configuration is read from a state table |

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
