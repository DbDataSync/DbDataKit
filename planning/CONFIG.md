# CONFIG: one source of configuration, one way to manage secrets

## Goal

The suite is one application, split into services for security, scale, resilience and network location. Its configuration has one source: every
DbDataKit service's configuration is authored, versioned, backed up and distributed from the console's configuration repository, and each service keeps a local
copy so it runs while the console is down. Its secrets have one way to be managed: an administrator sets, rotates and expires every secret from the
console, and the value is kept in the DbDataKit security zone's vault (OPENBAO).

## The rules

- **One source.** A setting a person chooses is in the configuration repository, with its history, and reaches the DbDataKit service that uses it from there. A
  service never has settings of its own that exist nowhere else.
- **What a state database may hold.** A setting is kept in a state database only when it is derived from the configuration, derived from the
  environment (the machine, the network, the platform), or ephemeral. Secrets are `vault:` references and never enter the configuration's version control.
- **Secrets are managed centrally and kept in the vault.** The console keeps each secret's name, where it is bound, and its dates; the value is kept
  in OpenBao or the customer's vault, which the console may write but not read (OPENBAO).
- **System configuration and state.** The central repository holds which outside systems exist and how they are reached: connections, outbound
  lists and other network reach, and which connection each slot or channel is bound to, with its posture confirmation (a binding of a production
  connection to a channel that is not production, a package run without the sandbox) as a field of that binding. A server keeps in its state what it
  derives and runs from them: its copies of connections, the versions it has staged and serves, its runs and their history. The server that holds a
  binding still enforces it, and refuses one whose confirmation is missing.
- **Keys and certificates are not configuration.** Certificates are issued by the signer (TRUST); keys stay with the trusted suite peer that made them, even
  when a peer needs them before it can read its configuration.
- **Content and history are not configuration.** Projects, published packages and definitions, runs, audit records and the people directory keep
  their own versioned stores (a project's git repository, a state database) and their own backups.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |

## Proposed decisions

## Open designs

### Which console is the source

The configuration has one source, so a suite with more than one console needs one console marked as the source of the configuration: the others
read from it, and a person can move the mark when that console is lost. To settle: how the mark is recorded and moved, what the other consoles do while
the source is unreachable, and how a DbDataKit service that holds a local copy knows which console it follows.

### Bootstrap and per-machine values

A DbDataKit service needs a few values before it can reach the console or its state database: `host.yaml` (platform, folders, network mode, master-key mode,
published ports, the state section), the state connection of each service, `sandbox.yaml`, the ODBC proxy's `server.yaml` and its state variables,
and the join request that carries the console's address and the root's fingerprint. Others are chosen by a person
but differ on each machine: ports, paths, sandbox limits. Today nothing outside the machine records any of them. To settle, for each: whether it stays
only on the machine, is also recorded centrally (so a lost machine can be rebuilt and the console can show it), or moves into the central repository
in a section for that machine.

One is settled: the `logs:` section (a service's log level and the days it keeps) is kept in the central repository, in each service's file
(`logs.yml`, `runner.yaml`, `workspace.yaml`, the Gateway's `server.yaml`, `proxy.yaml`), and set on the console's Logs page
(`docs/error-handling.md`, "The log a service keeps").

### The address a configuration commit names its author by

A commit of the console's configuration names its author by the display name and `<person id>@dbdatakit.console` (`DbDataKit/README.md`,
"Configuration history"). The owner, 2026-12-03, kept this as built "with an open follow up for p78 to discuss using UPN/email as an option". The
central repository's commits name their authors the same way.
Open: whether a person's UPN or email address can be used instead, when they have one, and what that means for a repository copied elsewhere.

### How administrators are recognised when the directory changes

An administrator is recognised from the console's own users, from Windows groups checked on each request, or from an identity home's assignments with
a 10-minute grace when the home is unreachable. The one way back when nobody can sign in is `dbdatakit-console user invite --role admin` run on the
console's machine, and passkeys are bound to the console's host name, so renaming it locks every passkey user out. The first member is answered: the console signs people in through the identity home of the
Gateway that joins it and keeps only break-glass administrators of its own, who sign in when the home cannot be reached
(`Shared/src/DbDataKit.Identity/README.md`, "How a console signs people in"). To settle: how a renamed console keeps its passkeys.
