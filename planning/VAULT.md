# VAULT: one way to keep, share and rotate secrets

## Goal

Every secret the suite's services use (a database login, a source's password, a client's secret, an outside system's key) is kept in a vault: a
named, versioned set of secrets encrypted under the vault's own key. The console defines each vault and its members, sets its values, rotates its key
and sees which version every member holds. Each machine keeps one copy of each vault its services need, in the machine's vault service, which holds
only the encrypted vaults and never their keys. Each service holds the keys of the vaults it uses, and nothing else, and decrypts them in its own
process. The ODBC proxy holds no logins: a caller brings the login from a vault it belongs to.

## What exists today

Secrets are kept four ways, and each part has its own answer to who may use a secret:

- **Each server's own store** (`Shared/src/DbDataKit.Secrets.Store`): `secrets/secrets.yaml`, AES-256-GCM with the secret's name as associated
  data, its key protected by the host's key (a container), DPAPI (Windows) or a restricted file; `secret rotate-key`, `secret export`/`import`. Every
  service, command line and the ODBC proxy has one.
- **Group keys** (`docs/configuration.md`, "The group keys"): the console makes one key per group and gives it to members at join. A Runner group's
  logins, a Gateway group's mask key and its identity module's signing keys are kept in the group's state, encrypted with it.
- **The ODBC proxy's logins** (`docs/odbc-proxy.md`): in the proxy's own store, never sent anywhere. A caller reads with a credential the console
  signs for one group's certificate, one source and one proxy (`x-odbc-proxy-grant`), so the proxy can tell that the console allowed the read.
- **The host's key per container** (`HostKeyProtector`, `docs/host-service.md`): the host gives each container an endpoint and a key of its own,
  which wraps that service's store key.

CONFIG sets the rules this subject builds on: secrets are managed centrally and kept locally, never in the configuration's version control, and
keys and certificates are secrets. Its open design "Where a secret's value comes from" is answered here for the suite's own store; an outside
provider stays open there.

## The design

- **A vault** is a file of a versioned format (`vault/1`, registered in `docs/formats.json`): its name, its version (a counter the console raises at
  every change), the id of the key it is encrypted with, and its entries, each `name -> AES-256-GCM(value)` with the vault's name, the entry's name
  and the version as associated data, so an entry copied to another vault, another name or an older version fails to decrypt. A hash of the whole
  file identifies the version a member holds.
- **Its definition** (name, members, the names of its entries, their dates) is configuration, in the console's repository with its history. Its
  values never are.
- **Members are groups** (a Runner group, a Gateway group, the Workspace, a proxy). A group is given a vault's key when it becomes a member and
  each time the key rotates. A service keeps its vault keys in its own store, under the key the host gives its container.
- **The machine's vault service** is part of the host service (on Windows, the `dbdatakit` service serves the ODBC proxy the same way). It keeps
  each vault a service on the machine is a member of, once, receives new versions from the console, answers a service's request for a vault it is
  a member of over the container's endpoint, and reports the version and hash of each vault it holds. It holds no vault key and cannot read a value.
- **A service** fetches its vaults from the machine's vault service, decrypts them in its own process, keeps what it opened in memory so a restart
  or handover of the host does not interrupt it, and reports the versions it has opened.
- **Rotation**: the console makes a new key, encrypts the vault again under it as a new version, gives the new key to every member, then sends the
  new version to every machine that holds the vault. A member keeps the old key until it has opened a version under the new one. Rotating a vault's
  key does not change its values: revoking a group's access to a secret means changing the secret at its source and setting the new value.
- **Validation**: the console compares each machine's and each member's reported version and hash with the current one and shows who is behind.
- **The ODBC proxy holds no logins.** A source that needs a login names a vault entry; the caller reads the entry from a vault its group belongs
  to and sends the login with the read, over the mutual TLS the proxy already requires; the proxy uses it for that read only and never logs or keeps
  it. The signed credential (`x-odbc-proxy-grant`) is removed. A source that uses the proxy's own Windows account has no login to carry; who may read
  it is VAULT-P1.
- **Author code never sees a value.** A login is used by the service's own code to open the connection (`planning/SANDBOX.md`), never handed to a
  task's process or a sandbox.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| VAULT-1 | **The vault format and library** (owner, 2026-12-22): `Shared/src/DbDataKit.Vaults` reads, writes, encrypts and verifies a `vault/1` file as "The design" says; a key ring of vault keys kept in a service's own store; registered in `docs/formats.json` (open) with its `docs/ui-editors.md` row naming VAULT-3's screen | none | M | the library's tests show an entry copied to another vault, name or version fails to decrypt, a tampered file is refused naming it, and an old key opens the version it encrypted while a new version needs the new key |
| VAULT-2 | **The machine's vault service** (owner, 2026-12-22): the host service keeps each vault its services are members of, once per machine, under its folders; receives a vault's new version from the console; answers a container's request over its endpoint only for a vault that container's group is a member of; reports each vault's version and hash; the Windows `dbdatakit` service does the same for the ODBC proxy; the development instance has a stand-in | VAULT-1 | M | a test of the host shows two services on one machine share one copy of a vault, a service is refused a vault its group is not a member of, and the report names each vault's version and hash |
| VAULT-3 | **The console manages vaults** (owner, 2026-12-22): vault definitions in the configuration repository; an administrator sets a value, adds and removes members and rotates a key from a screen and the command line (a value is typed at a prompt, never an argument); the console encrypts, gives members their keys and sends versions to the machines; a screen shows each machine's and member's version and who is behind | VAULT-1, VAULT-2 | L | a CI test sets a value, rotates the key and removes a member, and the screen and `vault status` show every member current; a member removed stops receiving versions |
| VAULT-4 | **Services read their secrets from vaults** (owner, 2026-12-22): the Runner, the Gateway and the Workspace resolve a connection's or setting's secret reference from their vaults; the Runner group's logins move from the group's state into a vault; values stay in memory and are never handed to a task's process | VAULT-3 | M | a Runner task reads from a connection whose login is in a vault, and a test shows the login never reaches the task's process |
| VAULT-5 | **The ODBC proxy holds no logins** (owner, 2026-12-22): the caller sends the source's login from its vault with each read; the proxy's store keeps only its own certificate's password; the signed credential, its format and its checks are removed; the proxy's audit records the caller's group and the login's name; sources with no login follow VAULT-P1 | VAULT-4 | M | a Runner reads a proxy source with a login from its vault; the proxy's store holds no source login; a read without a login, or with a wrong one, fails as the database refuses it |

## Proposed decisions

### VAULT-P1: who may read a proxy source that uses the proxy's own Windows account (awaiting the owner)

A source such as an Access file, an Excel workbook or a DSN with Windows authentication has no login: the proxy's own account reads it, so there is
nothing for the caller to carry.

- **A. The source's definition lists the groups that may read it** (recommended). The console publishes the source's definition to the proxy from its
  configuration, as it does today; the proxy checks the caller's group certificate against the list. Example: `sales.accdb` lists `runner-group-1`;
  a Runner of `runner-group-2` is refused naming the source and its group.
- **B. Any joined group may read it.** Simpler, but every group in the suite reads every such source.
- **C. Such sources are not served.** Every source needs a login.

## Needs from other subjects

- CONFIG: vault definitions are part of the configuration repository; "Where a secret's value comes from" keeps only the outside providers open.
- ODBCPROXY: ODBCPROXY-4 and ODBCPROXY-5 (in the lab) read through the proxy; their credential steps follow VAULT-5.

## Shared areas touched

`Shared/src/DbDataKit.Secrets*`, `Shared/src/DbDataKit.Host`, the console's configuration repository and servers screens, `DbDataOdbcProxy`,
`docs/formats.json`, `docs/ui-editors.md`, `docs/configuration.md`, `docs/odbc-proxy.md`.
