# OPENBAO: secrets kept in OpenBao or the customer's own vault

## Goal

The secrets people set for the suite (database logins, a data source's password, an outside system's key, an ODBC proxy source's login) are kept in
a vault server, never in the services' own stores or in group state. Every install runs OpenBao: a node on every machine, one cluster per suite, so
a part reads its secrets from its own machine's node even when the cluster's leader is unreachable. A customer that runs its own vault (HashiCorp
Vault, Azure Key Vault) can keep the values there instead. Each part signs in to OpenBao with its suite certificate (TRUST) and reads only what the
suite's policy lets it read. The console sets values but cannot read them back.

## What exists today

- Secret references are resolved through one chain (`ISecretProvider`, `ISecretResolver` in `Shared/src/DbDataKit.Secrets.Abstractions`;
  `SecretResolverChain` in `Shared/src/DbDataKit.Secrets`) with the schemes `secret:`, `env:`, `file:` and `dpapi:`; each service builds its chain
  (`SecretsRuntime` in the Gateway, `RunnerHostSettings` and `RunnerState`, `ConsoleConnections`, `StoreConnections`, `BuildState`, Sync's
  `SecretStore`).
- Each part has its own encrypted store (`EncryptedFileSecretStore`, `Shared/src/DbDataKit.Secrets.Store/README.md`).
- A Runner group's logins and a Gateway group's secrets are kept in the group's state under the group key (`RunnerGroupSecrets`,
  `GroupStateSecretStore`, `GroupSecretStore`; `docs/configuration.md`, "The group keys").
- The ODBC proxy keeps its sources' logins in its own store (`ProxySecretStore`, `docs/odbc-proxy.md`).

## The design

- **Providers.** A reference `vault:<connection>/<path>#<field>` names a secret in a vault connection. One provider speaks OpenBao's and HashiCorp
  Vault's API (their key-value engine and certificate sign-in are the same), one speaks Azure Key Vault. A value read is kept in the part's memory for
  the connection's cache time and is never written to disk by the provider.
- **OpenBao on every install.** The release carries an OpenBao image, pinned and attested like the services'. The host runs a node on every
  machine; the nodes form one Raft cluster per suite (up to five voters, then non-voters), joined by the console as machines join. Each node unseals
  itself with a key the host derives from its master key (OpenBao's static seal), so a restart needs no person. The cluster's recovery keys go into
  the console's backup. A node answers reads itself, so a part reads its secrets while the leader is unreachable; writes need the cluster's quorum.
- **Sign-in and rules.** A part signs in with its suite certificate (OpenBao's certificate sign-in); the OpenBao rules are made from the suite's
  policy (TRUST): a group reads the secrets the policy gives it, the ODBC proxy reads its sources' logins, and the console may write a value but not
  read it.
- **What stays local.** A part's own store keeps only what it needs before it can reach anything: its state login, its certificate's key and
  password, the host's master key, the authority key on the console, and the group keys that encrypt group state.
- **The ODBC proxy keeps its logins**, now in OpenBao under rules only the proxy may read; who may read a source through it is TRUST's policy.
- **Author code never sees a value**: a part's own code opens the connection (`planning/SANDBOX.md`); the suite's Sync and Build engines get only
  the logins of the slots they are bound to.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| OPENBAO-1 | **The vault providers** (owner, 2026-12-22): the `vault:` reference and its providers for OpenBao and HashiCorp Vault (one API) and for Azure Key Vault, as connection kinds with their editor in the console's connection screen; values cached in memory for the connection's time; each provider tested against a fake or a recording, so no live vault is needed | none | M | every service resolves a `vault:` reference through its chain in a test against the fake; an unreachable vault fails naming the connection and the path |
| OPENBAO-2 | **OpenBao on every install** (owner, 2026-12-22): the OpenBao image in the release (pinned, attested, its native parts and licence listed); the host runs a node per machine, the console joins the nodes into one cluster, each node unseals with the host's key, and the recovery keys go to the console's backup; the node's TLS uses its suite certificate; `dbdatakit status` shows the node | OPENBAO-1, TRUST-1 | L | the `host-image` and `vm` CI jobs run a node from the release; a three-machine test reads a secret from a node whose leader is stopped; a restarted node unseals with no person |
| OPENBAO-3 | **The suite's secrets in OpenBao** (owner, 2026-12-22): parts sign in by certificate with rules made from TRUST's policy; the console sets, rotates and expires values from its screens and `secret set` (typed at a prompt, never an argument) and cannot read them; connection logins, a Runner group's logins and the ODBC proxy's source logins move to OpenBao, and `RunnerGroupSecrets`, the logins in group state and the proxy's logins in `ProxySecretStore` go; an expiry date on each secret, warned of before it ends | OPENBAO-2, TRUST-2 | L | a Runner task and a proxy read use logins from OpenBao; the console's sign-in is refused reading a value; a group the policy does not list is refused a secret naming it |

## Proposed decisions

## Needs from other subjects

- TRUST: the suite certificates (TRUST-1) and the policy (TRUST-2).
- CONFIG: vault connections and the secrets' names are configuration; their values never are.
- TRUSTZONES: TRUSTZONES-12's expiry dates are OPENBAO-3's for the secrets it moves.

## Shared areas touched

`Shared/src/DbDataKit.Secrets*`, `Shared/src/DbDataKit.Host`, `Shared/src/DbDataKit.OdbcProxy`, the Runner's and Gateway's group secret stores,
the console's connection and secret screens, `dist/images`, the release workflow, `docs/formats.json`, `docs/ui-editors.md`,
`docs/configuration.md`, `docs/host-service.md`, `docs/odbc-proxy.md`.
