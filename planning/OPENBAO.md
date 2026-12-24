# OPENBAO: secrets kept in OpenBao or the customer's own vault

## Goal

The secrets people set for the suite (database logins, a data source's password, an outside system's key, an ODBC proxy source's login) are kept in
a vault server, never in the services' own stores or in group state. Every install runs OpenBao: one cluster per DbDataKit security zone the administrator defines (a single node by default), on
machines the administrator chooses, so a secret is kept only on the machines of its zone. Each DbDataKit service keeps the last value it read, so it runs
through an outage of its vault. A customer that runs its own vault (HashiCorp
Vault, Azure Key Vault) can keep the values there instead. Each service signs in to OpenBao with its suite certificate (TRUST) and reads only what the
suite's policy lets it read. No code path of the console and no person reads a value back.

## What exists today

- Secret references are resolved through one chain (`ISecretProvider`, `ISecretResolver` in `Shared/src/DbDataKit.Secrets.Abstractions`;
  `SecretResolverChain` in `Shared/src/DbDataKit.Secrets`) with the schemes `secret:`, `env:`, `file:` and `dpapi:`; each service builds its chain
  (`SecretsRuntime` in the Gateway, `RunnerHostSettings` and `RunnerState`, `ConsoleConnections`, `StoreConnections`, `BuildState`, Sync's
  `SecretStore`).
- Each DbDataKit service has its own encrypted store (`EncryptedFileSecretStore`, `Shared/src/DbDataKit.Secrets.Store/README.md`).
- A Runner group's logins and a Gateway group's secrets are kept in the group's state under the group key (`RunnerGroupSecrets`,
  `GroupStateSecretStore`, `GroupSecretStore`; `docs/configuration.md`, "The group keys").
- The ODBC proxy keeps its sources' logins in its own store (`ProxySecretStore`, `docs/odbc-proxy.md`).
- A `vault:<connection>/<path>[@<version>][#<field>]` reference is read by the Gateway, the Runner and a Store model folder from a vault
  connection of kind `openbao`, `hashicorp-vault` or `azure-key-vault` (`DbDataKit.Secrets.Vault`, `docs/vaults.md`): signed in with the service's
  suite certificate (or in Azure its managed identity), an OpenBao node checked as a suite peer of the kind `vault` of the connection's zone, the
  last value kept through an outage, each read recorded as the link `vault`. The console keeps vault connections on its Connections page and reads
  no value. `DbDataKit.Testing.Vault` is the fake.
- The release carries the OpenBao image, and the host runs a zone's node from a `vault:` section of its settings (`HostVaultNode`,
  `docs/host-service.md`, "The vault node"), with the seal key and the node's certificate once they are given to it.

## The design

- **Providers.** A reference `vault:<connection>/<path>#<field>` names a secret in a vault connection. One provider speaks OpenBao's and HashiCorp
  Vault's API (their key-value engine and certificate sign-in are the same), one speaks Azure Key Vault. A value read is kept in the DbDataKit service's memory for
  the connection's cache time; the provider writes nothing to disk, and the last-read cache below is the service's own.
- **One cluster per zone.** The release carries an OpenBao image, pinned and attested like the services'. An administrator defines DbDataKit security zones (a
  small install has one) and chooses the machines that hold each zone's nodes: one, three or five voters (Raft accepts writes while a majority is up,
  so three survive one lost machine and five survive two), and other machines as non-voters if wanted. The clusters never sync with each other, so a
  zone's secrets are only on its machines. Example: a work zone of three nodes holds the Runners' logins and the ODBC proxy's sources' logins, and a
  Gateway in a DMZ holds none of them. The host runs a zone's node on its machine (in the keeper's VM on Windows).
- **A zone's provider.** Each DbDataKit security zone names its vault: an OpenBao cluster the suite runs, or a vault the customer runs
  (HashiCorp Vault, Azure Key Vault). Example: the internal zones are OpenBao and a cloud zone is Azure Key Vault. A service in Azure reads Azure
  Key Vault with its VM's managed identity, so no secret is stored for the sign-in. Azure Key Vault grants per vault, so a zone on it has one key
  vault per group, and copies have key vaults of their own.
- **The console never sees a value.** On an OpenBao DbDataKit security zone the person's browser encrypts a value to the zone's transit key (OpenBao's transit
  engine; its public key is exported to the console's screen) before sending it; the console may only encrypt and store that ciphertext, and only
  DbDataKit services the policy lets read the secret may decrypt it. An Azure Key Vault zone has no such engine, so its values pass through the console in the clear on their way in, and its secret screen
  says so.
- **Who writes a vault's rules.** A reconciler beside each DbDataKit security zone's nodes applies OpenBao's rules and certificate roles only from the signed
  policy. No trusted suite peer's sign-in, the console's included, may write under `sys/` or `auth/`; secret writes come from the signer, and on the high-value paths the policy names, from the people it names through OpenBao's sign-in for people.
- **A transit key per reading group**, named in the signed policy, so decrypting a value needs the reading group's key and a DbDataKit service of the DbDataKit security zone
  cannot decrypt another group's ciphertext; the secret copier holds only the keys of secrets with copy rules; rotating a transit key rewraps values,
  a right the signer holds. The browser
  path does not hold against a taken-over console, which serves the page's script; `docs/security.md` is to say so (OPENBAO-3). A secret that must hold against a
  taken-over console is written with OpenBao's own tools (its command line or its screen), under an OpenBao sign-in for people that the signed policy
  grants for those secrets' paths, never through the console; services read it by its `vault:` reference like any other.
- **The console reads no value.** The console resolves no `vault:` reference and keeps no last-read value; where the console itself needs a
  secret (its state login, its sign-in to the identity home) it stays in its own store. Trusted suite peers sign in to vaults only with their certificates or
  managed identities: no static token, AppRole secret or client secret is stored for a vault sign-in.
- **Upgrades keep a zone's majority.** The host upgrades one voter of a DbDataKit security zone at a time and waits for Raft health before the next; the signer and
  a node stay running through a handover, like the state container. The host refuses a release older than the one running when the console asks
  for it, so a taken-over console cannot downgrade the signer or a node.
- **Small installs.** On one machine with one administrator, root on that machine holds everything, and the docs say so. Setup needs a snapshot
  place before it finishes. A signer or node on `master_key: file` warns on Monitoring.
- **Copies between zones.** A secret has one authoritative DbDataKit security zone, which owns its writes and its backups. The policy may name
  zones it is copied to, only where the source zone allows that target, and a copy is never itself a source (no chains, no loops). Example: an
  on-premises database login is set in the internal OpenBao zone and copied to the Azure Key Vault zone for a Gateway in Azure, which then needs no
  OpenBao node. Copies are pushed from the source zone, so a target never needs a route into the source's network. The zone's secret copier does
  it: a job beside the source zone's reconciler, on the cluster's active node, never a Runner task. It never caches a value, and the console never
  reads one.
  - The target zone's reconciler makes the copier's write role from the signed copy rules alone; the target zone's part of the policy carries the
    rules that copy into it, and the source never writes the target's rules.
  - The copier writes only the paths the copy rules name, under a prefix kept for copies. At the target it reads only a copy's version
    information, never its value. No one else writes a copy path, the copier writes nothing else, and a target zone gets no rights in the source
    zone.
  - At the source, the copier reads only secrets that have copy rules, under its own role, apart from the reconciler's sign-in.
  - Into an OpenBao zone it signs in with its node's suite certificate. Into an Azure Key Vault zone it signs in as a dedicated Entra app for that
    pair of zones, with a certificate whose key the source node's host keeps under its master key. An administrator uploads the public
    certificate to the app once; the app's role can set, delete and read the version information of secrets, but not read their values;
    Monitoring warns before the certificate expires.
  - Each copy write is audited in the target zone, and a node that leaves the cluster loses the right at once.
  - Removing a copy rule deletes and purges the copy. Where the target cannot stop others writing a copy (Azure Key Vault), the copier compares the
    copy's version with the one it wrote, and fails naming the secret and the zone when someone changed it there, never overwriting it. A copy is
    opt-in per secret, the console shows every zone that holds each secret, and the copy screen says that a copy to Azure Key Vault exposes the
    value to that tenant's Entra and Key Vault administrators.
- **Seal and recovery.** A cluster's nodes share one seal key (OpenBao's static seal): the signer makes it once per cluster and gives it to the
  cluster's first host wrapped under that host's master key (later hosts get it from a host already in the cluster), so a node unseals with no person. The seal key and the cluster's recovery key go into the
  suite's key backup, encrypted to its recovery key (BACKUPRESTORE-2), never onto the console's volume; until that exists, the first node's host
  keeps the recovery key wrapped under its master key. Losing every copy of the seal key loses the cluster's store.
- **Reads through an outage.** A DbDataKit service keeps the last value it read of each secret in its own encrypted store, with an age limit, and uses it when
  the vault does not answer; a value past its limit fails naming the secret. A service on a machine with no node (a Gateway in a DMZ, the ODBC proxy on a
  Windows machine with no VM, such as Windows Server 2016) reads over mutual TLS and runs on these values through an outage.
- **Hardening.**
  - The seal key is made once per cluster and never kept by the console: a new node's host receives it wrapped for that host's key by a host already
    in the cluster. The seal and recovery keys leave the machine only in the suite's key backup (BACKUPRESTORE-2). The initial root token is
    revoked after setup.
  - Every cluster takes scheduled Raft snapshots to a place the administrator names, and CI restores one; a one-node cluster's lost disk is
    otherwise every secret of its DbDataKit security zone. A node's host should keep its master key in the TPM; a node on `master_key: file` warns on Monitoring.
  - Every cluster's audit log, which records reads by instance, is sent off the console's machine.
  - OpenBao sign-ins last an hour or less, and the revocation list reaches every cluster.
  - A DbDataKit service keeps a cached value 24 hours by default, under a ceiling of 72 hours, and never past its policy staleness.
  - A DbDataKit service drops a cached value as soon as a newer policy no longer grants it. The policy sets each secret's cache limit, under a ceiling, and can
    turn the cache off. Forgetting an instance lists the secrets it could read, to be changed at their source.
  - A service reads an exact version: a copy is read at the version the sync wrote, so a copy changed at its target is never used.
  - A client of a vault requires the node's certificate kind `vault` and the zone it expects; roles match a certificate's name exactly.
- **Starting order.** The console starts from its own store, the signer issues the hosts' and nodes' certificates (a kind `vault` of TRUST's certificates)
  and the console passes them on, then the nodes start, then the other trusted suite peers sign in. The nodes' Raft traffic between themselves uses OpenBao's own certificates.
- **Sign-in and rules.** A trusted suite peer signs in with its suite certificate (OpenBao's certificate sign-in); the OpenBao rules are made from the suite's
  policy (TRUST): a group reads the secrets the policy gives it, the ODBC proxy reads its sources' logins, secret writes come from the signer (and on the high-value paths the policy names, from the people it names through OpenBao's sign-in for people), and the
  console only carries the ciphertext to it and cannot read a value; each write names the person who made it in the console's audit. Forgetting an instance or a host ends its sign-ins and removes
  its node from its cluster.
- **What stays local.** A DbDataKit service's own store keeps only what it needs before it can reach anything: its state login, its certificate's key and
  password, the host's master key, the signer's keys on the signer (the root is offline), and the group keys that encrypt group state.
- **The ODBC proxy keeps its logins**, now in OpenBao under rules only the proxy may read; who may read a source through it is TRUST's policy.
- **Author code sees no value by default**: in the sandbox, a DbDataKit service's own code opens the connection (`planning/SANDBOX.md`). Trusted paths
  are intended features, never the default: a version an administrator allowed may receive the secrets and connections its bindings and allowances
  name, in its own memory when it runs unsandboxed, or through the Runner's API from its task. The audit labels each such run. The suite's Sync and
  Build engines get only the logins of the slots they are bound to.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| OPENBAO-2 | **OpenBao clusters per zone** (owner, 2026-12-22). Built and described in `docs/vaults.md` and `docs/host-service.md`: the OpenBao image in the release (`dist/images/openbao.pin`, `dbdatakit-vault`), the host's `vault:` section and its node container with the static seal, its keys kept wrapped under the host's master key (`HostVaultSecrets`), a service's last-read values in its own store with an age limit (24 hours, at most 72, never while its policy is past the staleness ceiling), the vault link in link health, each DbDataKit security zone naming its vault in `trust-policy.yaml` (`vault:`: the provider, an OpenBao cluster the suite runs, HashiCorp Vault or Azure Key Vault, and for OpenBao the machines of its nodes, one node on the console's machine by default), shown in the Zones section of the Trust policy screen and by the console's operation `zone list`, a new node or provider counted as widening by the signer, and the Runner's outbound list given to the host naming port 8200 of its zones' nodes, the host running the node the policy places on its machine (`HostVaultPlace`; `host.yaml`'s `vault:` names only the image), and the host of the console's machine joined to its own console for its suite certificate and policy (`ConsoleMachineJoin`), each node's suite certificate of the kind `vault` issued by the signer at the host's request for a node the policy places on the machine, renewed by the host and revoked with the node or the host (`HostVaultCertificate`), each cluster's seal key made by the signer for the host of the cluster's first node and sealed for it, the other hosts getting it from a host of the cluster through the console (`HostVaultSealKey`). each cluster set up by the host of its first node (`HostVaultSetUp`: `sys/init` over the node's API, the recovery key kept wrapped in the host's key folder until the suite's key backup exists, certificate sign-in for the zone's nodes, the root token revoked, the signer told). What is left: Raft health and the age of the last snapshot as links of the node | TRUST-1 | L | the `host-image` and `vm` CI jobs run a node from the release; a three-node cluster keeps accepting writes with one node stopped; two DbDataKit security zones' clusters hold no copy of each other's secrets; a restarted node unseals with no person |
| OPENBAO-3 | **The suite's secrets in OpenBao** (owner, 2026-12-22): trusted suite peers sign in by certificate with rules made from TRUST's policy; the console sets, rotates and expires values from its screens, the value encrypted in the person's browser to the DbDataKit security zone's transit key so the console handles only ciphertext (an Azure Key Vault zone excepted, which its screen says), and cannot read them; connection logins, a Runner group's logins and the ODBC proxy's source logins move to OpenBao, and `RunnerGroupSecrets`, the logins in group state and the proxy's logins in `ProxySecretStore` go; the secrets behind outside protocols move too (webhook keys, object-store account keys, HTTP and email logins, a Gateway's client secrets in `GroupSecretStore`, the Flight JWT's shared secrets, the agents' provider keys, Kerberos keytabs, the Gateway's certificate values: their protocols stay); the Runner group key goes once nothing is left under it; an expiry date on each secret, warned of before it ends; the people the policy names write high-value secrets with OpenBao's own tools, under an OpenBao sign-in for people limited to those paths; the few start-up secrets a service still keeps in its own store (its state login, its certificate's password) get an optional expiration date too, shown where they are set and warned of before they expire; a task using an expired secret fails naming it | OPENBAO-2 | L | a Runner task and a proxy read use logins from OpenBao; the console's sign-in is refused reading a value; a group the policy does not list is refused a secret naming it; a person's OpenBao sign-in writes a high-value path the policy grants them and is refused another path and any read; an expiry is set, warned of before it ends, and a task using an expired secret fails naming it; a service's state login has an expiry that is warned of |
| OPENBAO-4 | **Copies between zones** (owner, 2026-12-22): the policy names a secret's authoritative DbDataKit security zone and the zones it is copied to; the zone's secret copier, a job beside the source zone's reconciler on the cluster's active node, pushes a changed value with the rules of "Copies between zones": its write role made by the target's reconciler from the signed rules, writes only to the rules' paths under the copy prefix, only version information read at the target, its own read role at the source, an OpenBao target signed in with the node's suite certificate under a role of its own at the target (the nodes' role `dbdatakit-nodes` grants no secret read or write, `docs/vaults.md`, "What a node may do when it signs in") and an Azure Key Vault target as a dedicated Entra app per pair of zones with a certificate whose key the source host keeps, each write audited in the target zone; where the target cannot enforce read-only copies the copier compares versions and fails loudly naming the secret and the zone instead of overwriting; the console shows every zone that holds each secret and whether each copy is current Why not now: it copies secrets that only OPENBAO-3 puts in the vaults; the same worker builds it next (owner, 2026-12-22) | OPENBAO-3 | M | a test copies a secret from an OpenBao DbDataKit security zone to an Azure Key Vault zone (its fake); a changed source reaches the copy; a copy changed at the target fails the sync naming it and is left as it is; the console's screen lists both zones for the secret |

## Proposed decisions

### OPENBAO-P4: which certificate writes a cluster's rules (awaiting the owner)

The host that sets a zone's cluster up makes two roles of the certificate sign-in. `dbdatakit-nodes` takes the zone's node certificates and
grants only the cluster's health, its snapshot and the end of the sign-in. `dbdatakit-reconciler` grants the cluster's ACL policies and
certificate roles, and nothing else (`docs/vaults.md`, "What a node may do when it signs in"). The reconciler ("Who writes a vault's rules" in "The
design") is not built yet; it will sign in with that role to write each reading group's policy from the signed trust policy. Writing policies and
certificate roles is as strong as the root token, so the certificate that gets this role decides who can take the cluster over.

Example: the work zone has nodes on `runner-1`, `runner-2` and `runner-3`. Someone breaks into the OpenBao container on `runner-2` and reads the
node's key from its in-memory folder.

- **A. A certificate of its own kind, `reconciler`, issued by the signer to the host of each machine that holds a node of the zone**
  (`dbdatakit:reconciler:work:runner-2.example.com`), its key kept in the host's key folder under the master key and never given to the node's
  container. This is what is built: the role takes `dbdatakit:reconciler:<zone>:*`. With the node's key the intruder reads the cluster's health and
  takes a snapshot, which opens only with the seal key; the rules stay out of reach. To take the cluster over they must also take the host (root
  on the machine). Cost: a new kind in `SuiteKinds.All` and in the signer's issuing, with its renewal and revocation, like the kind `vault`
  (`HostVaultCertificate`), built with the reconciler.
- **B. The node's certificate, under the role `dbdatakit-reconciler`.** One certificate fewer to issue and renew. The intruder signs in with the
  node's key under that role and writes a policy that grants them every secret: a node container taken over is the zone taken over.
- **C. The host's own suite certificate (`dbdatakit:host::<id>`)**, the role listing the hosts of the zone's machines by their ids. No new kind,
  and the key is already in the host's key folder. The role's list must be written again each time the policy adds or removes a node's machine,
  and the same key also signs the host's calls to the console, so a key taken for one purpose serves both.

Recommendation: A. It is the only option where taking the node's container does not give the rules, and it names the right by a certificate's
kind and group, as the suite names every other right.

## Needs from other subjects

- TRUST: the suite certificates (TRUST-1) and the policy, `trust-policy/1` with its `read_secrets` rules (`docs/suite-trust.md`).
- CONFIG: vault connections and the secrets' names are configuration; their values never are.

## Shared areas touched

`Shared/src/DbDataKit.Secrets*`, `Shared/src/DbDataKit.Host`, `Shared/src/DbDataKit.OdbcProxy`, the Runner's and Gateway's group secret stores,
the console's connection and secret screens, `dist/images`, the release workflow, `docs/formats.json`, `docs/ui-editors.md`,
`docs/configuration.md`, `docs/host-service.md`, `docs/odbc-proxy.md`.
