# OPENBAO: secrets kept in OpenBao or the customer's own vault

## Goal

The secrets people set for the suite (database logins, a data source's password, an outside system's key, an ODBC proxy source's login) are kept in
a vault server, never in the services' own stores or in group state. Every install runs OpenBao: one cluster per zone the administrator defines (a single node by default), on
machines the administrator chooses, so a secret is kept only on the machines of its zone. Each part keeps the last value it read, so it runs
through an outage of its vault. A customer that runs its own vault (HashiCorp
Vault, Azure Key Vault) can keep the values there instead. Each part signs in to OpenBao with its suite certificate (TRUST) and reads only what the
suite's policy lets it read. No code path of the console and no person reads a value back.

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
- **One cluster per zone.** The release carries an OpenBao image, pinned and attested like the services'. An administrator defines zones (a
  small install has one) and chooses the machines that hold each zone's nodes: one, three or five voters (Raft accepts writes while a majority is up,
  so three survive one lost machine and five survive two), and other machines as non-voters if wanted. The clusters never sync with each other, so a
  zone's secrets are only on its machines. Example: a work zone of three nodes holds the Runners' logins and the ODBC proxy's sources' logins, and a
  Gateway in a DMZ holds none of them. The host runs a zone's node on its machine (in the keeper's VM on Windows).
- **Seal and recovery.** A cluster's nodes share one seal key (OpenBao's static seal): the console makes it per cluster and gives it to each host
  of that cluster wrapped under the host's master key, so a node unseals with no person. The seal key and the cluster's recovery keys are kept only in
  the passphrase-sealed key export (`dbdatakit key export`), never on the console's volume: losing the seal key loses the cluster's store.
- **Reads through an outage.** A part keeps the last value it read of each secret in its own encrypted store, with an age limit, and uses it when
  the vault does not answer; a value past its limit fails naming the secret. A part on a machine with no node (a Gateway in a DMZ, the ODBC proxy on a
  Windows machine with no VM, such as Windows Server 2016) reads over mutual TLS and runs on these values through an outage.
- **Starting order.** The console starts from its own store, issues the hosts' and nodes' certificates (a kind `vault` of TRUST's certificates),
  then the nodes start, then the other parts sign in. The nodes' Raft traffic between themselves uses OpenBao's own certificates.
- **Sign-in and rules.** A part signs in with its suite certificate (OpenBao's certificate sign-in); the OpenBao rules are made from the suite's
  policy (TRUST): a group reads the secrets the policy gives it, the ODBC proxy reads its sources' logins, and the console may write a value but not
  read it, and each write names the person who made it in the console's audit. Forgetting an instance or a host ends its sign-ins and removes
  its node from its cluster.
- **What stays local.** A part's own store keeps only what it needs before it can reach anything: its state login, its certificate's key and
  password, the host's master key, the authority key on the console, and the group keys that encrypt group state.
- **The ODBC proxy keeps its logins**, now in OpenBao under rules only the proxy may read; who may read a source through it is TRUST's policy.
- **Author code never sees a value**: a part's own code opens the connection (`planning/SANDBOX.md`); the suite's Sync and Build engines get only
  the logins of the slots they are bound to.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| OPENBAO-1 | **The vault providers** (owner, 2026-12-22): the `vault:` reference and its providers for OpenBao and HashiCorp Vault (one API) and for Azure Key Vault, as connection kinds with their editor in the console's connection screen; values cached in memory for the connection's time; each provider tested against a fake or a recording, so no live vault is needed | none | M | every service resolves a `vault:` reference through its chain in a test against the fake; an unreachable vault fails naming the connection and the path |
| OPENBAO-2 | **OpenBao clusters per zone** (owner, 2026-12-22): the OpenBao image in the release (pinned, attested, its native parts and licence listed); zones defined in the console's configuration with the machines of each, one node by default; the host runs a zone's node on its machine; the console makes each cluster's seal key, gives it to that cluster's hosts wrapped under their master keys, joins the nodes, and puts the seal and recovery keys only in the sealed key export; a part's last-read values kept in its own store with an age limit; the nodes' TLS uses their suite certificates (kind `vault`); `dbdatakit status` shows the node; the nodes' ports in the outbound lists | OPENBAO-1, TRUST-1 | L | the `host-image` and `vm` CI jobs run a node from the release; a three-node cluster keeps accepting writes with one node stopped; two zones' clusters hold no copy of each other's secrets; a part reads a cached value while its vault is stopped and fails naming the secret once the value is past its limit; a restarted node unseals with no person |
| OPENBAO-3 | **The suite's secrets in OpenBao** (owner, 2026-12-22): parts sign in by certificate with rules made from TRUST's policy; the console sets, rotates and expires values from its screens and `secret set` (typed at a prompt, never an argument) and cannot read them; connection logins, a Runner group's logins and the ODBC proxy's source logins move to OpenBao, and `RunnerGroupSecrets`, the logins in group state and the proxy's logins in `ProxySecretStore` go; the secrets behind outside protocols move too (webhook keys, object-store account keys, HTTP and email logins, a Gateway's client secrets in `GroupSecretStore`, the Flight JWT's shared secrets, the agents' provider keys: their protocols stay); the Runner group key goes once nothing is left under it; an expiry date on each secret, warned of before it ends | OPENBAO-2, TRUST-2 | L | a Runner task and a proxy read use logins from OpenBao; the console's sign-in is refused reading a value; a group the policy does not list is refused a secret naming it |

## Proposed decisions

## Needs from other subjects

- TRUST: the suite certificates (TRUST-1) and the policy (TRUST-2).
- CONFIG: vault connections and the secrets' names are configuration; their values never are.
- TRUSTZONES: TRUSTZONES-12's expiry dates are OPENBAO-3's for the secrets it moves.

## Shared areas touched

`Shared/src/DbDataKit.Secrets*`, `Shared/src/DbDataKit.Host`, `Shared/src/DbDataKit.OdbcProxy`, the Runner's and Gateway's group secret stores,
the console's connection and secret screens, `dist/images`, the release workflow, `docs/formats.json`, `docs/ui-editors.md`,
`docs/configuration.md`, `docs/host-service.md`, `docs/odbc-proxy.md`.
