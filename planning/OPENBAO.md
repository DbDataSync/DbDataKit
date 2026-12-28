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
  suite certificate and the issuing certificate beside it (or in Azure its managed identity; a Docker test reads a real node at a role that trusts
  only the suite's root, `VaultServiceSignInDockerTests`), an OpenBao node checked as a suite peer of the kind `vault` of the connection's zone, the
  last value kept through an outage, each read recorded as the link `vault`. The console keeps vault connections on its Connections page and reads
  no value. `DbDataKit.Testing.Vault` is the fake.
- Each zone names its vault in the trust policy, and an OpenBao zone runs one cluster on the machines the policy names (`docs/vaults.md`, "A zone's
  vault"): the host of each machine runs its node from the release's image (`HostVaultNode`, `HostVaultPlace`), gets the node's certificate and the
  zone's seal key through the console (`HostVaultCertificate`, `HostVaultSealKey`), and the host of the first node sets the cluster up with no person
  (`HostVaultSetUp`). A node's listener takes only a caller with a certificate under the suite's root, and a cluster found initialised while the
  signer records no set-up is refused, with no rules written into it (`docs/vaults.md`, "A cluster someone else initialised"); a Docker test
  shows both (`VaultServiceSignInDockerTests`). Each host looks at its cluster as its node, records its Raft health and its daily snapshots (`vault.backup_directory`) as the
  links `raft` and `snapshot` (`HostVaultWatch`, `HostVaultSnapshots`; "Snapshots of the cluster" and "The cluster's health in Monitoring"), shown
  by `dbdatakit status` and, for the host of the console's machine, by the console's Monitoring. Docker tests run a three-node cluster with its
  leader stopped, restore a snapshot, and keep two zones apart (`HostVaultClusterDockerTests`); the CI jobs `host-image` and `vm` run the zone
  `main`'s node from the release's OpenBao image and check that `dbdatakit status` says its cluster is healthy with a snapshot.
- Each zone's rules are written from the signed policy (`docs/vaults.md`, "The zone's rules"): the signer issues a certificate of the kind
  `reconciler` to the host of each machine that holds a node of the zone, which fetches the zone's part of the policy (`reconciler/<zone>`) with
  it and writes an ACL policy and a certificate role `dbdatakit-read-<kind>-<group>` for each group a `read_secrets` rule names
  (`HostVaultReconciler`, `HostVaultRules`), writes the part's revoked serials as the certificate sign-in's revocation list
  (`auth/cert/crls/dbdatakit`) before any rule, refuses a part older than the policy the host holds, and records each pass as the link
  `vault-rules`; the set-up mounts the key-value engine `secret`. A Docker test writes the rules from a policy, reads a secret as a Runner of the
  group the rule names, and has another group and the console refused, the read naming the secret; another has a revoked Runner and a revoked
  reconciler refused once a second machine's reconciler writes the list (`VaultServiceSignInDockerTests`).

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
  policy. It signs in under the role `dbdatakit-reconciler` with a certificate of its own kind, `reconciler`, which the signer issues to the host of
  each machine that holds a node of the zone and whose key stays in the host's key folder (`docs/vaults.md`, "What a node may do when it signs in"
  and "The zone's rules"). No trusted suite peer's sign-in, the console's included, may write under `sys/` or `auth/`; secret writes come from the signer, and on the high-value paths the policy names, from the people it names through OpenBao's sign-in for people.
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
  - The target zone's reconciler makes the copier's write role from the signed copy rules alone; the part of the policy the target zone's
    reconciler holds carries the rules that copy into it, and the source never writes the target's rules.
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
| OPENBAO-3 | **The suite's secrets in OpenBao** (owner, 2026-12-22): the console sets, rotates and expires values from its screens, each write signed by the signer after it checks the person's passkey approval over the write's digest (the signer has no network and never holds the value, so the console carries the ciphertext to OpenBao; owner, 2026-12-27), the value encrypted in the person's browser to the DbDataKit security zone's transit key so the console handles only ciphertext (an Azure Key Vault zone excepted, which its screen says), and cannot read them; connection logins, a Runner group's logins and the ODBC proxy's source logins move to OpenBao, and `RunnerGroupSecrets`, the logins in group state and the proxy's logins in `ProxySecretStore` go; the secrets behind outside protocols move too (webhook keys, object-store account keys, HTTP and email logins, a Gateway's client secrets in `GroupSecretStore`, the Flight JWT's shared secrets, the agents' provider keys, Kerberos keytabs, the Gateway's certificate values: their protocols stay); the Runner group key goes once nothing is left under it; an expiry date on each secret, warned of before it ends; the people the policy names write high-value secrets with OpenBao's own tools, under an OpenBao sign-in for people limited to those paths; the few start-up secrets a service still keeps in its own store (its state login, its certificate's password) get an optional expiration date too, shown where they are set and warned of before they expire; a task using an expired secret fails naming it | TRUST-1 | L | a Runner task and a proxy read use logins from OpenBao; the console's write sign-in reads no value; a person's OpenBao sign-in writes a high-value path the policy grants them and is refused another path and any read; an expiry is set, warned of before it ends, and a task using an expired secret fails naming it; a service's state login has an expiry that is warned of |
| OPENBAO-4 | **Copies between zones** (owner, 2026-12-22): the policy names a secret's authoritative DbDataKit security zone and the zones it is copied to, and a zone's reconciler part (`docs/suite-trust.md`, "Each peer's part of the policy") carries the copy rules into its zone; the zone's secret copier, a job beside the source zone's reconciler on the cluster's active node, pushes a changed value with the rules of "Copies between zones": its write role made by the target's reconciler from the signed rules, writes only to the rules' paths under the copy prefix, only version information read at the target, its own read role at the source, an OpenBao target signed in with the node's suite certificate under a role of its own at the target (the nodes' role `dbdatakit-nodes` grants no secret read or write, `docs/vaults.md`, "What a node may do when it signs in") and an Azure Key Vault target as a dedicated Entra app per pair of zones with a certificate whose key the source host keeps, each write audited in the target zone; where the target cannot enforce read-only copies the copier compares versions and fails loudly naming the secret and the zone instead of overwriting; the console shows every zone that holds each secret and whether each copy is current Why not now: it copies secrets that only OPENBAO-3 puts in the vaults; the same worker builds it next (owner, 2026-12-22) | OPENBAO-3 | M | a test copies a secret from an OpenBao DbDataKit security zone to an Azure Key Vault zone (its fake); a changed source reaches the copy; a copy changed at the target fails the sync naming it and is left as it is; the console's screen lists both zones for the secret |
| OPENBAO-7 | **The zone's reconciler applies the staleness ceiling to its part** (owner, 2026-12-28; SECURITYREVIEW-1 finding 13). It refuses only a part older than the one it holds, so a console that keeps answering with last month's part keeps a forgotten Runner off OpenBao's revocation list. Past the ceiling the reconciler removes every `dbdatakit-read-*` role and raises an alert. | none | S | a reconciler whose part is past the ceiling removes the read roles and raises an alert; a fresh part restores them |
| OPENBAO-8 | **A node that leaves the policy leaves the Raft cluster** (owner, 2026-12-28; SECURITYREVIEW-1 finding 12). A node the policy no longer places has its container removed but stays a voter. The reconciler removes it from the cluster (`remove-peer`) when it leaves the policy. | none | S | a node dropped from the policy is no longer a Raft peer after the next pass (test on a real three-node cluster) |
| OPENBAO-9 | **The kept copy of a secret follows the policy** (owner, 2026-12-28; SECURITYREVIEW-1 finding 16). `docs/vaults.md` says each secret's rule may name an age limit up to 72 hours or turn the kept copy off; the code gives every secret 24 hours, the policy has no such field, and `LastReadVaultCache.DropAsync` is never called, so a secret whose grant was removed is used during an outage for up to 24 hours. The service drops a kept copy when a newer policy no longer grants it, and the doc says what the code does; `PublishedPolicy.Verify`'s 90-day ceiling and the docs' 30 agree; the `docs/suite-trust.md` example with `caller: gateway` under `read_secrets` in a zoned policy is one the code accepts. | none | S | a kept copy is gone after a policy that no longer grants it arrives, and is not served during an outage; the ceiling's limit is one value used by the code and the doc |

## Proposed decisions

### OPENBAO-P5: A node's listener keeps asking for a suite certificate after the set-up

Awaiting the owner. Built as option A on `backup/openbao-6`, which waits for the answer before it merges.

**In short.** SECURITYREVIEW-1 finding 2 asked that, until a zone's cluster is set up, its nodes answer only their host, so that nobody else can
initialise a new cluster first and hold its root token. The branch does it by making every node accept only a caller that presents a suite
certificate (`tls_require_and_verify_client_cert = true`). The question is whether that rule stays after the set-up (A) or is lifted once the
set-up is finished (B). Nothing of the suite itself changes either way: the host, the other nodes and the services already present a certificate.
What changes is what a person or an outside tool can do with a node.

**What the rule stops, and what it does not.** It stops every program that holds no suite certificate. It does not stop a program that holds
one: every Runner, Gateway, Workspace and host of every zone has one, and any of them can still initialise an empty node first, or start or
cancel a `generate-root` attempt (the calls that make a root token from the recovery key). The hosts catch the first case: the first node's host
refuses a cluster it did not set up, before the set-up and, with this branch, after it too (a node that lost its volume and was initialised
again by someone else), and every other host of the zone refuses a cluster whose id is not the one the signer recorded at the set-up, even when
every node of the zone lost its volume. No service of the zone gets a role in such a cluster, and Monitoring shows an error. Nobody can finish a `generate-root` attempt without the recovery key.

**Example.** An administrator runs `curl https://runner-1.example.com:8200/v1/sys/health` from a laptop to look at the cluster, a backup job
takes its own snapshot from the node's address, or a load balancer checks the node's health.

- **A. Always a suite certificate (built, recommended).** Each of those calls fails at the TLS handshake. The administrator opens a shell in the
  node's container on the first node's machine, where `bao` presents the node's certificate (`docs/vaults.md`, "Setting up the cluster", has the
  commands). The node's configuration never changes, so no node restarts when the set-up finishes, and a restart cannot leave a node open by
  mistake. What it costs:
  - an outside tool (a backup job taking its own snapshot, a metrics scraper, a load balancer's health check) needs a suite certificate, and no
    way exists for a person to get one;
  - a snapshot is restored only from inside the container: copy the file in and run `bao operator raft snapshot restore` there
    (`docs/vaults.md`, "Snapshots of the cluster");
  - on a machine where the host runs in the keeper's VM, the administrator needs a shell inside the VM, which takes an SSH key given when the VM
    was made (`dbdatakit vm create --ignition`); a VM made without one is made again;
  - making a root token from the recovery key also happens only inside the container. No person can get the recovery key today, since no
    command hands it out, so this cost starts once the suite's key backup hands it out (BACKUPRESTORE-2).

  In practice: administrators work on a node only from inside its container.
- **B. Open again once the set-up is finished.** The calls from the laptop, the backup job and the load balancer work, as they did before this
  branch. Each host must learn that its zone is set up (the signer's answer to `seal-state`), keep that in its key folder so that a restart does
  not close the node again, and make the node's container again with the open configuration: every node of the zone restarts once after the
  set-up. Anyone who reaches port 8200 can again start or cancel a `generate-root` attempt, and can initialise a first node that lost its volume
  before a person restores it; the host still refuses that cluster, and the zone stays without its secrets until a person acts.

  In practice: anyone on the network can disrupt a set-up that resumes from the recovery key (by cancelling its attempt) and keep a lost node
  from coming back.

Recommendation: A. It leaves fewer programs able to disturb a node, needs no state and no restart, and what it takes away is work a person or a
tool does from another machine, which the container still offers.

## Needs from other subjects

- TRUST: the suite certificates (TRUST-1) and the policy, `trust-policy/1` with its `read_secrets` rules (`docs/suite-trust.md`).
- TRUST-1: the signer's approver list and its verification of a person's passkey assertion over a change's digest, which OPENBAO-3's secret
  writes need: the signer writes a secret only after it checks the person's approval over the write.
- CONFIG: vault connections and the secrets' names are configuration; their values never are.

## Shared areas touched

`Shared/src/DbDataKit.Secrets*`, `Shared/src/DbDataKit.Host`, `Shared/src/DbDataKit.OdbcProxy`, the Runner's and Gateway's group secret stores,
the console's connection and secret screens, `dist/images`, the release workflow, `docs/formats.json`, `docs/ui-editors.md`,
`docs/configuration.md`, `docs/host-service.md`, `docs/odbc-proxy.md`.
