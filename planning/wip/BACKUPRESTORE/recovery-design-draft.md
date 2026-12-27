# Draft: the suite's recovery key and its backups

Draft text for `planning/BACKUPRESTORE.md`, written with the `writing` skill. The section "Open designs" and the section "Proposed decisions" below
replace the subject's sections "What a service keeps, and how each kind is backed up", "The suite's recovery key (planned)" and "Open questions".
It adds no task rows. A fact marked **Built** is cited in the appendix; everything else is planned.

Three parts at the end are for the owner and the session, and do not go into the subject file: the changes the existing task rows would need,
corrections to the model discussed so far, and faults found in the code.

---

## Open designs

### What a service keeps, and how each kind is backed up

Everything the suite writes on a machine is one of six kinds. Five are backed up, each one way. The sixth is what is not backed up, each with its
reason. A file that is the only copy of something and fits none of the five is a fault to fix (BACKUPRESTORE-7 makes a test find it).

Where the files are:

- **A Linux machine.** The host service keeps its files in `/etc/dbdatakit`, which its own container mounts at the same path (**Built**). Each
  service's host folder is `/etc/dbdatakit/<service>/`, mounted at `/data` in that service's container. Each service's volume is the container
  volume `dbdatakit-<service>` (with Docker, `/var/lib/docker/volumes/dbdatakit-<service>/_data`), mounted at `/volume` (**Built**).
- **A Windows machine.** The suite runs in the VM keeper's VM. The VM's disks are in `C:\ProgramData\DbDataKit\vm\` (the default VM folder). The
  data disk, `data.vhdx`, is mounted in the VM at `/var/lib/dbdatakit`. Its folder `etc` is mounted at `/etc/dbdatakit` and its folder `docker` at
  `/var/lib/docker`, so every path of a Linux machine above is on the data disk (**Built**). Windows itself keeps `C:\ProgramData\DbDataKit\host.yaml`
  (the VM's platform settings and the names the front answers on), the VM folder, the front's certificates in the Windows certificate store, and
  the Hyper-V guardian keys that open the VM's virtual TPM (**Built**).

#### Keys

Keys open everything else. Planned: each machine's keys are encrypted to the suite's recovery key and signed by that machine's suite certificate
(see "What every backup file is"). Built today: `dbdatakit key export` for the master key alone, and `dbdatakit signer export-root` for the suite's
root.

On every machine the host service runs, the key backup holds the folder `/etc/dbdatakit/host-keys/`, opened:

- the master key ring (`*.key` files and `rotation.json`). With `master_key: file` the key is a file only root can read. With `master_key: tpm`
  `systemd-creds` seals it to the machine's TPM, `/dev/tpmrm0`, which the host's container is given; in the keeper's VM that TPM is the VM's virtual
  TPM (**Built**). A sealed key opens on no other machine, so the backup holds the key itself, opened by the host in its memory;
- the machine key (`machine/`): the Ed25519 key a control service on another machine knows this machine by, under the same protection
  (**Built**);
- the host's suite certificate and its key (`suite/key.pem`, a PEM file only root can read, with the root, the issuing key's certificate and the
  policy beside it) (**Built**);
- on a machine that runs an OpenBao node: `vault-seal.json` (the zone's seal key), `vault-node.json` (the node's certificate and key), and on the
  zone's first node `vault-recovery.json` (OpenBao's recovery key for the cluster). Each is wrapped under a key derived from the master key
  (**Built**); the backup holds them opened.

On the control service's machine the key backup also holds the signer's folder:

- When the host service runs the signer: `/etc/dbdatakit/signer/`, mounted at `/data` in the container `dbdatakit-signer`. It holds the signer's
  secret store (the root until it is exported, the issuing key, the policy key and the suite's publisher key) and its records, `records/signer-records.json` (**Built**).
- When the signer runs in the control service's process (a control service with no host, or under a host started by hand): the keys are in the
  control service's own secret store and the records in `signer/signer-records.json` of its volume (**Built**). The volume backup covers both.

Each service's key ring (`secrets/keys/` in its volume) is not in the key backup. Under the host it is wrapped with a key derived from the master
key (**Built**), so it travels with the volume and opens once the master key is back. A service run without the host keeps its ring under DPAPI or
in a file only its account reads; `secret key-backup` covers it, under a passphrase, and the suite's recovery key does not.

#### Secrets

Values already encrypted where they are kept, backed up as they are:

- Each service's secret store, `secrets/secrets.yaml` in its volume (**Built**): the control service's copy of
  each group key and its client secret at the identity home; each service's state login password and certificate password; each Gateway or Runner
  instance's copy of its group key. The control service's management key is held in memory only, signed by the signer for an hour, and is never backed up. The volume backup covers it. `state backup` does not, since it does not hold the volume (**Built**).
- Each zone's OpenBao cluster: its Raft data is in the node's volume `dbdatakit-vault` (**Built**). Planned: scheduled Raft snapshots
  (`planning/OPENBAO.md`, "Hardening"). A snapshot opens only with the zone's seal key, which is in the key backup.

#### Configuration (git)

What a person chose, kept in a git repository and pushed to its remote. Planned: the control service pushes its configuration repository to
`git.remote` (BACKUPRESTORE-4). Built today: the library `GitRemotePusher`, which no product calls with a remote.

- The control service's configuration repository, in its volume: connections (its vault connections among them, `connections/<name>.yml`),
  `trust-policy.yaml`, agents, skills, bindings, alert rules, and each Gateway's and Runner's folder, `servers/<instance id>/` (**Built**).
- The Gateway's `config/` (in its host folder) and the Runner's `connections/`, `runner.yaml` and `bindings.yaml` (in its volume) are copies of
  their folder of that repository, which the control service sends again (**Built**). A hand edit the control service has not taken back is lost with the machine.
- The files a service needs before it reaches the control service (`host.yaml`, each service's settings file, the control service's
  `instances.yaml` and `state-connections.json`) follow CONFIG's open design "Bootstrap and per-machine values". Until that is settled they are in
  the volume and host-folder backups.

The `vaults/` folders hold connections to outside vaults (an address, a sign-in method, a role) and never a secret's value (**Built**). None of
them is in a repository:

- **The control service**: its vault connections are files of its configuration repository, pushed with it.
- **A Runner**: it reads `/volume/vaults/` in its volume `dbdatakit-runner`, then the copies the control service sent, which are in its state
  database (`connection_copy`). A hand file in `vaults/` wins over a copy of the same name (**Built**). The copies come back with `state restore` or
  when the control service sends them again. The hand files come back only from the volume backup.
- **A Gateway**: it reads only `/volume/vaults/` in its volume `dbdatakit-gateway` (**Built**). They come back only from the volume backup.

#### Content (git)

What people author, each repository pushed to its own remote:

- Workspace projects: `projects/`, with each person's draft in `workspaces/`, in the Workspace's volume (**Built**). The remote is AUTHORING-38's.
  A project with no remote is in the volume backup.
- The control service's knowledge projects, in its volume today (**Built**). KNOWLEDGE-25 moves them into a Workspace project.
- Saved and uncommitted work in a workspace is in the volume backup and in no remote (BACKUPRESTORE-P8).

#### State (database)

Each application service's state database, backed up with `state backup`: a snapshot of every module, written into a `.partial` folder and renamed
only once it matched its own manifest (**Built**). It holds the console's people, passkeys and audit; the Gateway's apps, semantic models, views,
identity home, mask key and its clients' secrets (the last two encrypted with the group key); the Runner's packages, runs and the logins sent to
its group (encrypted with the group key); the Workspace's list of projects and its outbound list. A database on the customer's own server is also
covered by that server's backups.

#### Not backed up

- A service's own TLS certificate (`tls.pfx`, the Gateway's `dbdatagateway-*.pfx`) and its `trust/` folder: the service makes a new certificate,
  and joins again for its suite certificate.
- The control service's `dataprotection/`: people signed in through the identity home sign in again.
- `/etc/dbdatakit/releases/` (fetched again), `/etc/dbdatakit/rollback/` (an upgrade's way back, dropped when the upgrade is kept),
  `/etc/dbdatakit/host-container/` and `relay/` (written by the host at its start), `egress-lists.json` (the control service sends each list
  again).
- The state container's volume `dbdatakit-state` as files: each service's `state backup` covers what is in it.
- Caches (the Runner's `cache/`, fetched again from its state), scratch folders, logs (`logs.db`, kept for their retention) and recovery reports
  (`recovery/<instance id>.json`, made at the next report).
- The ODBC proxy's folder on Windows: its store is under DPAPI for the machine, and a lost proxy is installed and joined again (**Built**).
- The sandbox launcher: it keeps nothing beyond `sandbox.yaml`.
- On Windows, `C:\ProgramData\DbDataKit\host.yaml`: it is written again when the VM is made again (`dbdatakit service install`). Keep a copy of
  it with the machine's own backups.
- On Windows, the Hyper-V guardian keys in the machine's certificate store. A new VM gets a new virtual TPM and new keys, and the master key from
  the key backup is sealed to it.

### The backup set

The control service sets one backup location; each machine writes to it; Monitoring shows the age of each backup (BACKUPRESTORE-1).

**Where each backup runs:**

- **The state**: each application service, in its own process, as `StateHousekeeping` does today (**Built**). It writes each snapshot into
  `backups/` of its host folder (`/data/backups` in its container, `/etc/dbdatakit/<service>/backups` on the machine). A relative
  `backup_directory` already writes into the host folder today (**Built**). The host then moves each finished snapshot into the backup location,
  wrapped and signed. A service never sees the backup location.
- **A service's volume**: the host, which reads the parts of `/volume` a restore needs from the running container through the container
  platform (`secrets/`, the control service's configuration repository and `instances.yaml`, the Workspace's `projects/` and `workspaces/`,
  `vaults/`) and writes them as one archive (BACKUPRESTORE-P4).
- **The keys**: the host of each machine, for `/etc/dbdatakit/host-keys/`, and on the control service's machine for the signer's folder. The
  host already opens the master key in its memory and seals the signer's records once a day (**Built**: `HostSignerCopies`). This is a change
  to `docs/architecture.md` (BACKUPRESTORE-P12).
- **OpenBao**: the host of the machine whose node is the cluster's active node takes the Raft snapshot, so a standby takes over when that machine
  is down.
- **Git**: the control service pushes its configuration repository after each commit, and the Workspace each project with a remote
  (BACKUPRESTORE-4, AUTHORING-38). A push goes at once, outside the backup set.

**How often, and what is kept:**

| Backup | How often | Kept |
| --- | --- | --- |
| State | every 24 hours (today's default, `backup_every_hours`) | the newest 7 (today's default, `backup_keep`) |
| Volume parts | with each state backup | as the state |
| A machine's keys | once a day when anything in `host-keys/` changed, at least once a week, and at once after the suite's recovery key changes | the newest 14, and the newest of each master key a kept volume backup needs |
| The signer's folder | once a day, as the copies today | the newest 14 (today's number) |
| Raft snapshots | once a day | the newest 7 |
| Git | after each commit | the remote's history |

Each number is defined once: the state's two in `StateHousekeepingSettings` (**Built**); the 14 key backups and signer copies by the
definition the signer's copies use today, `HostSignerCopies.Kept` (**Built**), moved into `Shared/src/DbDataKit.Recovery` with the other backup
limits; the 7 snapshots there too.

A volume backup made before a master-key rotation opens only with that time's master key. So for each master key id a kept volume backup names,
the location keeps the newest key backup that holds it.

**Where it lands.** The location is a file of the control service's configuration repository (`backup.yml`), set on the console's Restore
page and given to every host, so it is versioned and backed up like every other setting. It names a folder of each machine. Each machine writes under
`<location>/<machine name>/`, with a subfolder for each service (`console/`, `runner/` …) and `keys/`, `signer/` and `vault/`. The administrator
mounts a share or a second disk there. Every host can write to that share, so a taken-over machine could overwrite other machines' backups
(BACKUPRESTORE-P13). On Windows the folder is inside the VM (BACKUPRESTORE-P5).

**What Monitoring shows.** Each backup will report as a link of `DbDataKit.Monitoring`'s model (**Built**: `LinkHealth`, `LinkBook`; no backup
reports through it today): its last success, its last failure with the reason, and a deadline twice its interval after the last success.
Monitoring warns once a link has failed for an hour, and raises an error a day before the deadline (**Built**: `LinkHealth.Evaluate`). The
console's Restore page already names a state backup that is missing, failed or more than twice its interval old (**Built**). It gains the same
line for the keys, the volume parts, the signer's folder and each zone's snapshot, and the date of the last check of the suite's recovery key.

### What every backup file is

Every file of the backup set is one format, `suite-backup/1`, with one header and one body:

- The header names the format and its version, the kind (keys, volume, state, signer, vault), the machine and service, the time it was made,
  the id of the master key it needs, the fingerprint of the suite's recovery key, the body's length, the chunk size, how many wrapped copies of
  the data key it carries, and those copies.
- The body is encrypted with AES-256-GCM under a data key made for that file, in chunks of 1 MiB. Each chunk has its own nonce, and its
  associated data is the whole header, the chunk's number and whether it is the last. A header changed after encryption, a chunk moved or a
  file cut short makes the restore fail at that chunk. One AES-GCM message cannot pass about 64 GiB and is checked only once it was read whole;
  chunks lift both limits.
- The data key is wrapped twice: with HPKE to the suite's recovery key, and under a key the host derives from its master key for backups, as it
  derives one for the signer's copies today. The machine's own host then restores its own backups with no person, and any machine restores them
  with the suite's recovery key. A key backup carries one copy, wrapped to the suite's recovery key, since it holds the master key.
- The host signs the header and the SHA-256 of the whole ciphertext with the key of its suite certificate, and adds its certificate and the
  issuing key's certificate.

A file of another format version fails with a message that names the file and both versions.

A restore checks the signature first. The certificate must chain to the suite's root named in the recovery kit (whose own signature the
restore checks first, below), and must name the machine the
header names; a backup of machine A signed by machine B is refused. Anyone who holds the public key could make a backup that decrypts; the
signature limits that to a machine of the suite, speaking for itself.

Git pushes are outside this format: the remote's own access rules protect a repository. A Raft snapshot is already encrypted by OpenBao under keys
the seal key opens; the host still puts it in this format, so it is signed.

### The suite's recovery key (planned)

#### The key pair

The suite's recovery key is one random secret of 32 bytes. Two key pairs are derived from it. For each pair, the input key material is
HKDF-SHA256 of the secret, `HKDF-Expand(HKDF-Extract(salt, secret), label, 32)`, with one fixed salt and the pair's own label:

- the encryption key pair: HPKE's (RFC 9180) `DeriveKeyPair` for DHKEM(P-256, HKDF-SHA256) over the input key material of the label
  `dbdatakit suite recovery key: encryption`. Every backup's data key is wrapped to its public half (HPKE base mode, HKDF-SHA256,
  AES-256-GCM);
- the signing key pair: ECDSA on P-256. Its private scalar comes from the input key material of the label `dbdatakit suite recovery key:
  signing`, through the same loop `DeriveKeyPair` uses to reject a value that is not a valid P-256 scalar. It signs the recovery kit and the
  statement that names the next key at a rotation.

P-256 is the curve the suite's certificates use (**Built**). .NET has P-256, HKDF and can make a key from a scalar alone. The browser's
WebCrypto has P-256 and HKDF, but its import of a private key in JWK needs the public point (`x` and `y`) as well, and not every browser takes a
PKCS#8 key without it; WebCrypto has no HPKE at all. A page that makes or opens the key therefore uses `@noble/curves` (P-256 arithmetic: the
public point from the scalar) and an HPKE library such as `@hpke/core`. The salt, the labels, the chunk size and the fields of the recovery kit
are defined once, in `Shared/src/DbDataKit.Recovery`, with a file of test vectors that the C# tests and the TypeScript tests both read, so the two
implementations cannot drift apart.

The public halves and the fingerprint are in the trust policy the signer signs, so each host takes them from the policy it already fetches every
10 minutes (**Built**: the fetch). A host refuses to back up to a key the policy does not carry.

The suite's root is the key at the top of the suite's trust: it vouches for the keys that issue every certificate. A root ceremony is any step
that makes, uses or moves it. `planning/TRUST.md` ("The design") plans the root to be kept in the suite's key backup, so the suite's recovery key
opens the root, and making or replacing the suite's recovery key is a root ceremony. TRUST runs root ceremonies only as a command on the signer's
machine, never through the control service ("Against a taken-over console").

One rule for a new suite recovery key, the first one and every replacement:

- It reaches the signer only from a command on the signer's machine.
- A replacement also carries the statement signed by the current key's signing pair.
- Approval on (TRUST's setting, on by default with two or more administrators): the command also carries an approver's fresh passkey
  assertion over the new key's fingerprint, which the signer verifies itself.
- Approval off (an install with one administrator, which TRUST allows): the command on the signer's machine is enough. The signer writes the
  change to its host's journal, and Monitoring raises an alert that the suite's recovery key changed, as for every widening change.

The signer keeps the accepted key in its own records and puts it in every policy it signs, so a policy text that drops it never reads as "no key
set". Today the signer signs any valid policy (`planning/SECURITYREVIEW.md`), so this rule comes with the key.

#### Who holds the private half

The 32-byte secret is never kept in the clear on a machine of the suite. It is held three ways:

- **Passkeys**, the default. A passkey with WebAuthn's PRF extension returns a 32-byte secret for a salt the page gives. The page derives a key
  from it with HKDF and wraps one copy of the suite's recovery key (AES-256-GCM). Each passkey wraps its own copy, and either one opens the key
  alone. The passkey adds a symmetric layer; it makes no key pair of its own.
- **24 paper words**, printed at set-up. They are the 32 bytes themselves, written with the BIP39 word list as BIP39 writes entropy (24 words
  are 256 bits and an 8-bit checksum). The step in which BIP39 makes a wallet seed from the words (PBKDF2) is not used. The person types the words
  back before set-up finishes. They are the one copy that needs no passkey and no browser. The fingerprints of the suite's root and of the
  suite's recovery key are printed beside the words.
- **The recovery kit**, a file of the format `recovery-kit/1`: the suite root's fingerprint, the public halves and fingerprint of the suite's
  recovery key, and one record for each passkey (the credential id, the name the passkey is bound to, a label, the wrapping salt, the wrapped copy,
  the check salt and the check value), signed with the suite recovery key's signing pair. Nothing in it opens without a passkey, so it may be kept
  anywhere: in the control service's configuration repository (`recovery/recovery-kit.json`), in the top folder of the backup location, and as a
  download at set-up. A file of another version fails with a message that names the file and both versions.

A restore opens the suite's recovery key first (words or a passkey), derives the signing pair's public half, and checks the recovery kit's
signature with it before it trusts the root the recovery kit names. The administrator also compares that root's fingerprint with the one printed
beside the words. Someone who changed the recovery kit cannot sign it again without the secret, so a recovery kit naming another root is refused.

Recovery passkeys are their own credentials, registered for this purpose only. A person's passkey for signing in to the console is never one of
them: every sign-in is a passkey ceremony on a page the control service serves, and that page could ask a recovery passkey for its secret.

Register two passkeys, such as a hardware key kept in a safe and a passkey in a password manager the organisation backs up. Since either opens the
key alone, the weaker one sets the strength: a passkey that a password manager syncs makes that password manager account a way to the suite's
recovery key, and its sign-in needs the same care.

A passkey is bound to the name it was registered at, its relying party id, and the browser uses it only on a page at that name or a name under
it (**Built** for the console's sign-in passkeys: `Auth:Passkeys:RelyingPartyId`). Two consequences:

- A page that uses a recovery passkey runs at that name, with a certificate the browser trusts. A name that changes means registering the
  passkeys again, as the console's sign-in passkeys need today.
- A hardware key also answers a program on the computer it is plugged into, through CTAP's `hmac-secret`, which is what PRF uses underneath. The
  program asks it for the same relying party id with no browser, and turns the salt the way the browser does (SHA-256 of `WebAuthn PRF`, a zero
  byte and the salt). A passkey kept in a password manager answers only a browser.

The page's script receives every PRF result, and a page can ask for any salt. So whichever program serves the page can learn the suite's recovery
key while a person uses a passkey on it. Where that page comes from is BACKUPRESTORE-P1.

#### Two of three shares

For a stronger setup the secret is split into three shares, any two of which open it: Shamir's scheme, written as SLIP-39 words (33 words a share
for a 256-bit secret) with an empty passphrase. Each share has its own holder, its own words and its own passkeys, whose records in the recovery
kit carry the share's number. A restore then needs two holders. The person who runs the set-up sees every share as it is made; for shares to mean
two people, that person writes down only their own share and hands each other share's words to its holder at once, and the set-up screen or
command says so. One key is the default.

#### Setting it up

An administrator sets up the suite's recovery key once, in one place: the program the administrator is looking at makes the secret, shows the
words, asks for them back and wraps the copies, and only the public halves and the recovery kit leave it. Since it is a root ceremony, it is a
command on the signer's machine, `dbdatakit recovery-key set-up`. Whether that command also serves a page for passkeys of every kind is
BACKUPRESTORE-P1.

On Linux the machine's `dbdatakit` command reaches the host's container with a terminal (`docker exec --interactive --tty`, **Built**), so a
command there can show the words and ask for them in one run. On Windows a command passed to the VM gets all its input before it starts
(**Built**), so the Windows program makes the secret and asks for the words itself, and passes only the public halves to the host in the VM.

The setup checklist on the console gets a step for the suite's recovery key, finished when the signer holds a key, the recovery kit has a record,
and the words were confirmed.

#### Checking it

An administrator's check is separate from the CI drill that restores the services:

- **The passkeys**: a passkey ceremony asks for the PRF result at the record's check salt, and the page compares its SHA-256 with the record's
  check value. The check salt differs from the wrapping salt, so an honest page never sees the wrapping secret. It proves the passkey is one in
  the recovery kit and still answers; the recovery kit's own SHA-256 proves the wrapped copies are whole.
- **The words**: `dbdatakit recovery-key check-words` derives the public key from the words and compares its fingerprint with the policy's. It
  sends the words nowhere.
- **A dry run**: `dbdatakit restore check <file>` reads a backup's header, checks its signature, its certificate and the suite recovery key it
  was made for, and restores nothing.
- **Monitoring** shows the date of each passkey's and the words' last check, and warns when none was checked for 90 days (BACKUPRESTORE-P9),
  a limit defined once in `Shared/src/DbDataKit.Recovery`.

#### Rotating it

`dbdatakit recovery-key rotate` makes a new secret:

1. The current key is opened, with a passkey or the words, and signs the statement that names the new public halves.
2. Each passkey of the recovery kit is presented to wrap the new secret. A passkey not presented is dropped from the new recovery kit.
3. New words are printed and typed back.
4. The command gives the signer the new key with the signed statement, and an approver's fresh passkey assertion when approval is on (the
   rule under "The key pair"). The signer puts the new key in its records and in the next policy.
5. Every host writes a new key backup at once, to the new key, and deletes its key backups made to the old one. Its volume, state and snapshot
   backups keep their copy wrapped under the master key, and age out as usual.

Backups made before the rotation still open with the old key until they age out. The recovery kit keeps the old key's fingerprint, so a restore
can say which key a backup needs.

### Starting a machine in recovery mode

There is no recovery mode today. A host that starts with no master key makes one (**Built**: `HostMasterKey.Ensure`), a signer with an empty
secret store makes a new root (**Built**: `SuiteSigner.EnsureAsync`), and a host whose OpenBao node has an empty volume initialises a new cluster,
replacing OpenBao's recovery key it kept (**Built**: `HostVaultSetUp`). Starting a machine from the backup set needs a mode in which the host does
none of these.

When a machine needs it:

- **A Runner or Gateway instance whose group has another instance, or whose state database is on another machine**: install it fresh and join it
  again. The control service hands it the group key, and the group's state is still there. The suite's recovery key is not needed.
- **The control service's machine, a zone's first OpenBao node, a Workspace with projects that have no remote, or a machine whose state
  container is local**: recovery mode, from the backup set.
- **Every machine is lost**: recovery mode on the control service's machine first, then on each other machine.

How it runs:

1. **Install** the same release: `install.sh --recover <backup location>` on Linux, or `dbdatakit service install --recover <folder>` on
   Windows, which makes a new VM. The install writes the marker `/etc/dbdatakit/host-keys/recovering` (BACKUPRESTORE-P7). While it is there the
   host makes no master key and no machine key, joins nothing, and starts no service, no signer and no OpenBao node. `dbdatakit status` says
   `waiting for the restore: dbdatakit restore keys <backup>`.
2. **The keys**: `dbdatakit restore keys <backup>` checks the signature, shows the machine, the time, and whether the certificate has ended or was
   revoked (BACKUPRESTORE-P6), asks for the words, opens the key backup, and writes `host-keys/`, and on the control service's machine the
   signer's folder. With `master_key: tpm` it seals the master key to this machine's TPM, as `key import` does today (**Built**). The words are one
   line, asked without echo at a terminal, or read as the first line of standard input. With a passkey, the page of BACKUPRESTORE-P1 opens the key.
3. **The files**: `dbdatakit restore files` puts back each service's host folder and volume parts. From here on the host opens the backups with
   its restored master key, so nobody types the suite's recovery key again.
4. **The state**: the host starts the state container and runs each service's `state restore` into an empty database (**Built**: the command),
   then gives each service's login a password with `dbdatakit state reset <service>` (**Built**).
5. **OpenBao**: the host starts the node with the restored seal key, initialises it, restores the newest Raft snapshot over it with OpenBao's
   forced snapshot restore, and the node unseals with the restored seal key. OpenBao's recovery key from the key backup is the cluster's again.
   Only then does the host's usual set-up run, and it finds the cluster set up. The zone's other nodes start with empty volumes and join.
6. **Finish**: `dbdatakit restore finish` removes the marker. The host starts the signer, the control service and the services. The signer finds
   its records restored when a peer holds a newer policy, and renews nothing until `dbdatakit signer confirm-restore` (**Built**).

`dbdatakit restore` with no step runs every step in order, stops at the first that fails, and goes on from there when run again. A machine
restored under the same name keeps its suite certificate until it ends (30 days, **Built**), so the peers that survived accept it at once. A
machine restored under another name joins again.

Each of these is a command because it has to work while the control service is gone: the control service is one of the things being restored.

### Commands through Windows, the VM and a container

What a recovery command can rely on, checked in the code (**Built**):

- **Words pass unchanged, with no shell.** The Windows program passes them to the host in the VM through the keeper's channel, and the host
  there runs its own program with them as separate arguments. The machine's `dbdatakit` script on Linux passes `"$@"` to `docker exec`. The host
  runs a service's program in its container with an argument list. No leg parses them.
- **Standard input passes as data given at the start.** On Windows the input is the answer to a hidden prompt the Windows program asks, or what
  is piped in; the host in the VM reads it as a pipe. The host passes at most 1 MiB to a service's program and collects its output before
  printing it.
- **A hidden prompt is asked only by the program at the person's terminal, and only for commands it knows.** The Windows program asks for the
  password of `--admin <login>`, `key export|import`, `signer export-root|replace-keys`, `state password`, a join token given as `-`, and the
  `secret` commands. The Linux host asks for a service's `secret` commands. Any other command run at a terminal gets no input at all.
- **On Linux the host's own commands are interactive**: the script runs them with `--interactive`, and with `--tty` when the person has a
  terminal. A command the host passes on to a service is not interactive.

So each new command that asks for a secret is added to the Windows program's list of prompts (`SecretPrompt`), and reads its secret from the
first line of standard input when it has no terminal. A command that shows something and then asks (set-up, rotation) runs that exchange in the
Windows program on Windows. Two shares typed by two holders need two prompts, which the list does not support today. A hardware key answers only
a program on the computer it is plugged into, never the host's container (which is given only `/dev/tpmrm0`) or the VM.

### New commands and programs, and the architecture

`docs/architecture.md` ("Command lines") says each service's program only runs and configures its service, and that everything else is done in
the console or by an agent, through operations. These verbs are the exceptions, each for its own reason:

- `dbdatakit recovery-key set-up`, `rotate` and `check-words`: root ceremonies (`set-up`, `rotate`) and the one place the words are typed
  (`check-words`). TRUST runs root ceremonies only as a command on the signer's machine, and the words must never pass through a page the control
  service serves (BACKUPRESTORE-P1).
- `dbdatakit restore keys|files|state|vault|finish|check`: they run while the control service is gone, or before it exists, since it is one of the
  things being restored.
- `dbdatakit recovery-key serve`, if BACKUPRESTORE-P1 chooses it: a listener of the host service on the signer's machine, up only while the
  administrator runs it, so that the page using recovery passkeys never comes from the control service. Its name needs a certificate the browser
  trusts; that is CERTIFICATES' subject (certificates on the endpoints outside clients use). After the loss of every machine the organisation's
  certificate authority issues it again: the page is what opens the backups, so its certificate cannot come from them.
- `dbdatakit-recovery`, if BACKUPRESTORE-P3 chooses it: a program on the administrator's own computer, from the same signed release, for a
  hardware key when no page can run.

None of them is an operation. An operation is offered as a web endpoint and an MCP tool through the control service (`docs/architecture.md`,
"Agents"), and these must not be reachable through the control service or by an agent: a root ceremony or the suite's recovery key reached that
way is what this design keeps away from a taken-over control service.

All of them go into one new entry of "Planned architecture changes" in `docs/architecture.md`, which only the owner changes.

### What this reuses, extends or does differently

- **`secret-key/1` and `dbdatakit key export`**: different on purpose. They seal under a passphrase, one machine's master key at a time, by
  hand. The key backup is written by the host on a schedule, to a public key, with no person present. `key export` stays for moving one machine.
- **`signer-records-copy/1` (`HostSignerCopies`)**: extended. Its daily copy becomes the signer's file in the backup set, written into the
  backup location in `suite-backup/1`, still sealed under the master key, and now also to the suite's recovery key.
- **TRUST's approvers and their passkeys**: reused. The signer verifies an approver's assertion over the new key's fingerprint as it does for
  any widening change. Recovery passkeys are other credentials: they need PRF, and the signer never sees them.
- **OPENBAO-3's encryption in the browser**: the same risk. A value typed into a page the control service serves passes through that page's
  script before it is encrypted, so a taken-over control service could read it there. BACKUPRESTORE-P1 is the same question for the suite's
  recovery key, and its answer can serve both.
- **`Shared/src/DbDataKit.Recovery`**: extended. It holds the list of key kinds the Restore page shows (`RecoveryKeys`); it gains the backup
  kinds, the recovery kit's fields and labels, and the test vectors.

New formats: `suite-backup/1` and `recovery-kit/1`, each with an entry in `docs/formats.json` and a row in `docs/ui-editors.md`. A backup file
is written by the hosts and never by a person: `none (written by each host on a schedule; the Restore page shows each backup's age)`. The
recovery kit is written by `recovery-key set-up` and `rotate`:
- BACKUPRESTORE-P1 answered A: `none (written only by the set-up and rotation commands on the signer's machine, a root ceremony)`.
- Answered B: the page `recovery-key serve` serves, a page of the release outside the console, which the row names.

### The console's `instances.yaml`

Still open: why it is kept out of the configuration repository today, to be known before it moves.

## Proposed decisions

### BACKUPRESTORE-P1: where an administrator uses a recovery passkey (awaiting the owner)

Ana, the administrator, sets up the suite's recovery key, checks her passkeys every three months, and one day uses one to bring back a lost
suite. Each time, the program on her screen holds the secret for a moment. If an attacker has taken over that program, the attacker gets the key,
and with it every backup and the suite's root. The signer was moved out of the control service so that a taken-over control service cannot get at
the suite's keys; this choice decides whether that holds for the suite's recovery key.

Setting up and replacing the key are root ceremonies, so under TRUST's rule they are a command on the signer's machine whatever the answer. The
question is whether that command can also use passkeys kept in a password manager, which answer only a web page.

- **A: the command alone, with the words and hardware keys.** `dbdatakit recovery-key set-up` makes the key in the program at Ana's terminal and
  prints the words. No web page is involved, so a taken-over control service never sees the key. A hardware key works where the program can reach
  it: on Windows, plugged into the machine; on Linux, through BACKUPRESTORE-P3's program on Ana's own computer. Passkeys in a password manager
  cannot be used, so the words become the main holder.
- **B: the command serves its own page.** `dbdatakit recovery-key serve`, run on the signer's machine, serves the set-up, check and recovery page
  from the release's own files, only while it runs, at a name of its own (`recovery.example.com`, never a parent name such as `example.com`), with
  a certificate Ana provides. The recovery passkeys are registered at that name, so no page of the console can use them, and passkeys of every
  kind work. It needs a second name and certificate, and Ana starts the command for each set-up and check. It protects against a taken-over
  control service container; an attacker who is root on the signer's machine could change any program there. It may be the kind of answer the
  owner ruled out for the key export (owner, 2026-12-24, in conversation: "we either need an admin to run a setup command, or they need to be
  able to do it from the console's web UI. Some weird middle ground is how things get done the wrong way."); here the page is the command's own
  screen, started by the command and gone when it ends.
- **C: the console's screens.** A Recovery key screen on the console does set-up, checks and rotation, with passkeys of every kind. It is the
  simplest for Ana. But the control service serves the screen's code: an attacker who controls it can change that code, and the next time Ana sets
  up the key or checks a passkey, the page quietly asks the passkey for its secret and sends it away, and Ana sees nothing different. It also
  makes set-up a root ceremony through the control service, which contradicts TRUST ("Against a taken-over console"); choosing it means changing
  that rule.
- **Recommendation: B**, since it keeps the protection the signer's move was for and keeps the passkeys the owner chose as the default holder.
  If B is the middle ground the owner ruled out, then A.

### BACKUPRESTORE-P2: the suite's root goes into the key backup (confirmation, awaiting the owner)

The suite's root is the key at the top of the suite's trust; it is used only to make new issuing and policy keys if those are stolen. Today Ben,
the administrator, exports it with `dbdatakit signer export-root`, sealed under a passphrase he keeps apart from everything else. A full recovery
then needs two secrets. `planning/TRUST.md` ("The design") already plans the root to move into the suite's key backup.

- **Confirm**: `signer export-root` encrypts the root to the suite's recovery key, and the export joins the signer's files in the key backup.
  Ben keeps one secret.
- Keeping the passphrase export alone, or both, contradicts TRUST's plan, and keeping both leaves Ben two secrets to keep apart.
- **Recommendation: confirm**, because one secret kept well is safer than two, and TRUST already counts on it. It is why setting up the suite's
  recovery key is a root ceremony.

### BACKUPRESTORE-P3: where a program for hardware keys runs (awaiting the owner)

On Linux the machine's `dbdatakit` runs inside the host's container, which no USB key reaches. Carla has the hardware key in a safe and the
suite's Linux machines are gone; she has no web page to use it on yet.

- A: the Windows program only, for Windows machines.
- B: a standalone `dbdatakit-recovery` for Windows, Linux and macOS, from the same signed release, run on Carla's own computer. It talks to the key
  through libfido2 (the open-source library programs use to talk to hardware security keys) or Windows' own WebAuthn interface.
- C: none: the words only.
- **Recommendation: B**, since a hardware key in a safe is useless if the only program that reads it runs on a machine that was lost. Build it
  once BACKUPRESTORE-P1 is answered.

### BACKUPRESTORE-P4: copying a running volume (awaiting the owner)

At 02:00 the host copies the Workspace's projects while Dan commits to one. A git object written during the copy may be half there.

- A: copy while the service runs, then check each git repository (`git fsck`) and each store file, and copy again once if one fails.
- B: ask the service, on its local channel, to hold its writes during the copy.
- C: stop the service for the copy.
- **Recommendation: A.** The secret store writes each file by renaming a finished one, and a git repository can be checked, so Dan's work is
  never stopped for a backup.

### BACKUPRESTORE-P5: the backup location on Windows (awaiting the owner)

Eva runs the suite on a Windows server. The services and the host run in the VM, so a folder in the VM is on that same server's data disk, which a
failed disk takes with it.

- A: a share mounted in the VM.
- B: the Windows service copies each finished backup out through the keeper's channel into a Windows folder named in
  `C:\ProgramData\DbDataKit\host.yaml`, where her organisation's Windows backup finds it.
- C: a folder inside the VM only.
- **Recommendation: B.** Eva's Windows backup already covers Windows folders, and the VM needs no network share.

### BACKUPRESTORE-P6: a backup signed by a certificate that has ended or was revoked (awaiting the owner)

A Runner machine burns out. Finn forgets it on the console, which revokes its certificate, and a month later its certificate has ended too. Then he
needs its backup. A stolen machine's key, though, could sign a backup after the theft.

- A: refuse such a backup.
- B: accept it when the certificate was valid at the time in its header and any revocation came later, after Finn confirms, with the machine,
  the time and the revocation date shown.
- **Recommendation: B**, since a lost machine is exactly when a backup is needed, and the dates shown let Finn see a backup made after the loss.

### BACKUPRESTORE-P7: how a host knows it is in recovery mode (awaiting the owner)

Gina installs the suite on a new machine to restore it. Until the keys are back, the host must not make a new master key.

- A: a file `/etc/dbdatakit/host-keys/recovering`, written by the install and removed by `restore finish`.
- B: a line in `host.yaml`.
- **Recommendation: A**, because `dbdatakit restore files` may put back `host.yaml` from the backup set, which would remove a line written there
  by the install halfway through the restore.

### BACKUPRESTORE-P8: saved Workspace work (awaiting the owner)

Hugo saves files in his draft and does not commit for a week. The files are in the daily volume backup and in no remote.

- A: the volume backup only.
- B: the Workspace commits saved work to a draft branch (`draft/<workspace>`) and pushes it to the project's remote, with a setting per project,
  on by default for a project with a remote.
- C: the same with a setting per branch.
- **Recommendation: B**, since a remote keeps Hugo's week of work even when the backup location is lost too. A setting per branch can come later
  if a project needs one.

### BACKUPRESTORE-P9: how often Monitoring asks for a check of the suite's recovery key (awaiting the owner)

Ines set up the suite's recovery key two years ago. Since then a password manager account was closed and the paper words were filed somewhere
unknown. Nobody noticed, because nothing asked.

- A: every 90 days, as a warning that names each passkey and the words with the date of its last check.
- B: every 180 days.
- C: never; the dates are shown only on the Restore page.
- **Recommendation: A**, because a lost passkey is found in a quarter instead of on the day of a disaster, and a check takes a minute.

### BACKUPRESTORE-P10: encryption against a future quantum computer (awaiting the owner)

A backup the organisation keeps for seven years could be read later by a quantum computer, which would break P-256. ML-KEM is the new
encryption standard built to resist such computers; .NET 10 has it, browsers do not yet.

- A: P-256 now, with the header naming the algorithm, so a later version can wrap the data key with ML-KEM as well.
- B: P-256 and ML-KEM together now, which needs ML-KEM in JavaScript for the browser page.
- **Recommendation: A**, because the backups are kept for weeks by default, not years, and adding ML-KEM later is a new header version with no
  change to what the administrator does.

### BACKUPRESTORE-P11: names of the commands (awaiting the owner)

Jo reads `dbdatakit recovery set-up` in the docs and also sees `secret set --recovery`, which means "open a stopped service's store". She
reasonably thinks they are related.

- A: `dbdatakit recovery-key ...` for the key and `dbdatakit restore ...` for a restore.
- B: `dbdatakit recovery ...` for both.
- **Recommendation: A**, because each name says what it acts on, and neither reads as the existing `--recovery`.

### BACKUPRESTORE-P12: who writes the key backups (awaiting the owner)

`docs/architecture.md`, "State, backups and shared formats", says the control service backs up the keys once. Kim's Runner machine keeps its
master key sealed to its TPM, and the control service cannot open it.

- A: each host writes its own machine's key backup, and the control service only sets the location and shows the ages. `docs/architecture.md`
  changes to say so, which only the owner does.
- B: each host sends its keys, encrypted to the suite's recovery key, to the control service, which writes them all into the location.
- **Recommendation: A.** B moves every machine's keys through the control service for no gain, since they are encrypted before they leave.

### BACKUPRESTORE-P13: protecting the backup location from a taken-over machine (awaiting the owner)

An attacker takes over Leo's Gateway machine. Every host writes to the same location, so the attacker could delete every other machine's backups.
A signature makes a forged backup fail; a deleted one is simply gone.

- A: a plain folder or share. Each host deletes its own old backups.
- B: storage that keeps each file unchangeable for a set time (object storage with object lock, or a share with write-once retention). Hosts only
  add files, and the storage's own retention deletes old ones; the host's pruning is off for such a location. The host reaches object storage at
  the address `backup.yml` names; on the gateway network that address becomes an entry of the outbound list the control service gives the host
  with the host API's call `outbound`.
- **Recommendation: B where the organisation has such storage, A otherwise,** with the Restore page saying which the location is, because only B
  survives an attacker on a machine.

---

## For the session: changes the existing task rows would need (not for the subject file)

- **BACKUPRESTORE-1** says each server snapshots "the contents of its volume that a restore needs" itself. In this design the service writes only
  its state snapshot, and the host copies the volume parts and moves everything into the location (BACKUPRESTORE-P4). Its Done when needs the host,
  the keys' and the signer's ages, and each backup reporting as a link.
- **BACKUPRESTORE-2** lists "the group-state keys" and "each zone's OpenBao Raft snapshots" in the key backup. Group keys are in the services'
  secret stores (the Secrets kind, via the volume backup), and the snapshots are their own kind in `vault/`, taken by the active node's host. It also
  needs: the format `suite-backup/1` and `recovery-kit/1`, the signer's acceptance rule for the suite's recovery key (with TRUST's approvers),
  recovery mode and the `restore` steps, and `SecretPrompt` entries.
- **BACKUPRESTORE-3** names "the recovery page on the console". That clashes with the console's existing Restore page (Servers, Restore). The
  backup lines belong on the Restore page; the page that uses recovery passkeys is BACKUPRESTORE-P1's, and with answer A or B it is not on the
  console at all.
- BACKUPRESTORE-7 already gives every written file a kind; this design's six kinds are its list.

## For the owner: corrections to the model discussed so far (not for the subject file)

- **The console's passkey check.** A check that "never unwraps" is safe only while the page's program is honest: the page's script receives
  the PRF result and picks the salt. A check through a taken-over control service is as dangerous as a recovery through it (BACKUPRESTORE-P1).
- **Setting up the key from the console's web UI** is a root ceremony through the control service, which TRUST rules out; BACKUPRESTORE-P1 C
  spells out what allowing it would cost.
- **The name of the recovery page.** It must run at the name the recovery passkeys were registered at, which can, and in BACKUPRESTORE-P1 B does, differ
  from the console's.
- **Recovery passkeys are separate from sign-in passkeys** (now in "Who holds the private half").
- **The suite's recovery key in the policy.** The signer signs any valid policy today, so the policy alone does not protect the key. The signer's
  own record and an approver's assertion do.
- **Encrypting every backup only to the suite's recovery key** would make every ordinary restore on the same machine need the secret, so it would
  be used far more often. Wrapping each file's data key to both the suite's recovery key and the machine's master key avoids that.
- **The `vaults/` folders are not in the configuration repository.** The current subject text lists the Gateway's and the Runner's `vaults/` under
  Configuration (git). They are in each service's volume, and only a volume backup covers them.
- **The key backup holds the master key opened.** With `master_key: tpm` the key on disk opens on no other machine, so the backup must hold the
  key itself, as `key export` does today.
- **Two passkeys are as strong as the weaker one**, since either opens the key alone.

## Faults found in the code (not for the subject file)

- **A master-key rotation leaves the vault node's keys behind (being fixed by a worker).** `dbdatakit key rotate` writes again the services' key
  rings, the signer's ring and the signer's copies, and never `vault-seal.json`, `vault-node.json` or `vault-recovery.json`, which are wrapped
  under a key derived from the master key. Once the rotation deletes the old master key, the host cannot open them: the node does not start and
  OpenBao's recovery key is lost. A host of a cluster with other nodes gets the seal key again from them; a zone with one node, the default on the
  control service's machine, has no other copy. No test rotated the master key with a vault node.
- **The recovery drill never names `host-keys/`.** `docs/backup-and-recovery.md`'s drill restores the master key with `key import`, which holds
  only the `*.key` files, and then the host folders and volumes. A drill that copies only the service folders loses `machine/`, `suite/` and the
  `vault-*.json` files.
- **The host's suite certificate key is a plain PEM file** (`host-keys/suite/key.pem`, mode 0600), while every other key in `host-keys/` is under
  the master key's protection or wrapped by it. With `master_key: tpm` a copy of the disk still carries it.

## Appendix: where each built fact is in the code

Paths are from the repository's root, on `dev` at commit 55a1b2b1b.

- The host folder and the host container's mounts: `Shared/src/DbDataKit.Host/HostSettings.cs:66-69` (`KeyFolder`),
  `Shared/src/DbDataKit.Host/HostContainer.cs:80` (the platform's socket and `Folders` at the same path), `:84` (the signer copies' folder), `:90`,
  `:112` (`/dev/tpmrm0` with `master_key: tpm`); `dist/install.sh:438`, `:455`; `docs/host-service.md:115-116`.
- Each service's host folder and volume: `docs/host-service.md:552-554`; `docs/install.md:60-76`.
- The VM's disks and mounts: `docs/vm-keeper.md:60-83`; the master key and the virtual TPM on Hyper-V: `docs/vm-keeper.md:333-346`; the Windows
  settings file: `docs/host-service.md`, "The two settings files".
- The master key and its export: `Shared/src/DbDataKit.Host/HostMasterKey.cs:49-63` (file, TPM, DPAPI on Windows), `:88-94` (`Ensure` makes a key
  when there is none), `:132` (`Export` backs up the ring alone); `Shared/src/DbDataKit.Secrets.Store/KeyRing.cs:42-45` (`*.key` in the folder
  only), `:54`; `Shared/src/DbDataKit.Secrets.Store/SecretKeyBackup.cs:46-52`; `Shared/src/DbDataKit.Secrets.Store/SystemdCredsKeyProtector.cs:22`.
- The machine key: `Shared/src/DbDataKit.Host/HostMasterKey.Machine.cs:10-31`.
- The host's suite certificate key: `Shared/src/DbDataKit.Host/HostSettings.cs:78`; plain PEM, mode 0600:
  `Shared/src/DbDataKit.Trust/SuiteTrustFolder.cs:53-65`.
- The vault node's keys: `Shared/src/DbDataKit.Host/HostVaultNode.cs:331-343` (the files), `:410-424` (wrapped under `ServiceKey("vault-node")`),
  `:428-452` (opened with the active or the other master key only); a new volume initialised again: `Shared/src/DbDataKit.Host/HostVaultSetUp.cs:83-87`.
- The rotation's parts, without the vault keys: `DbDataHost/src/DbDataHost/HostProgram.cs:1230-1237`; `Shared/src/DbDataKit.Host/HostKeyRotation.cs:43-53`.
- The signer's folder and store: `Shared/src/DbDataKit.Host/HostSigner.cs:23`, `:46` (`FolderOf`); `DbDataHost/src/DbDataHost/HostProgram.Signer.cs:271-274`;
  `Shared/src/DbDataKit.Signer/SignerService.cs:16`; `Shared/src/DbDataKit.Signer/SignerRecords.cs:63-64`.
- The signer in the control service's process: `DbDataKit/src/DbDataKit.Server/ConsoleSuiteTrust.cs:85-93`.
- The signer: a new root at the first start `Shared/src/DbDataKit.Signer/SuiteSigner.cs:78-97`; `replace-keys` refuses another root `:618-623`;
  the root's export `:567-578`; restore and confirmation `:636-650`; a seal key made and only recorded `:287-331`; the sealed root (encrypted
  PKCS#8, PBKDF2-SHA256, 600,000 rounds) `Shared/src/DbDataKit.Trust/SuiteAuthority.cs:89-90`.
- The signer's daily copies: `Shared/src/DbDataKit.Host/HostSignerCopies.cs:24` (format), `:27` (key purpose), `:30` (14 kept), `:42`.
- P-256 and lifetimes: `Shared/src/DbDataKit.Trust/SuiteAuthority.cs:29` (the root, 3,650 days), `:46`, `:61-62`;
  `Shared/src/DbDataKit.Trust/SuiteCredential.cs:14` (30 days), `:54`.
- State backup defaults: `Shared/src/DbDataKit.State.Engines/Housekeeping/StateHousekeepingSettings.cs:26` (24 hours), `:29` (7 kept); the
  snapshot's checks: `docs/backup-and-recovery.md`, "The state backup"; a relative folder in the data folder: `docs/install.md:66-69`.
- `vaults/`: `Shared/src/DbDataKit.Secrets.Vault/VaultChains.cs:7-10`; the Runner's in its volume, before the copies:
  `Shared/src/DbDataKit.Runner/Hosting/RunnerHostSettings.cs:121-124`, `:147`, `DbDataRunner/src/DbDataRunner.Server/RunnerSettings.cs:162`;
  the Gateway's in its volume: `DbDataGateway/src/DbDataGateway.Server/Hosting/GatewayHost.cs:473`,
  `DbDataGateway/src/DbDataGateway.Server/Secrets/SecretsRuntime.cs:63`; `docs/vaults.md:272-286`.
- Passkeys bound to a relying party id: `Shared/src/DbDataKit.Web/Auth/PasskeyOptions.cs:23`, `:56-71`; `Fido2.AspNet` 4.0.1 in
  `Directory.Packages.props:20`. No code asks for the PRF extension today.
- Link health: `Shared/src/DbDataKit.Monitoring/LinkHealth.cs:56-95` (`LinkHealth`, `Evaluate`), `:105` (`LinkBook`).
- The Restore page's backup line: `docs/configuration.md:467-470` (Overview), `:482` (State).
- Commands through Windows: `DbDataHost/src/DbDataHost/HostProgram.Windows.cs:26` (the commands Windows keeps), `:90-104` (the signer's files
  read on Windows), `:117-133` (`PassAsync`), `:139-160` (`InputForAsync`: a hidden prompt or piped input, otherwise nothing), `:345-364`
  (`SecretPrompt`, with `--admin` at `:348-349`).
- The keeper's channel in the VM: `Shared/src/DbDataKit.VmKeeper/VmKeeper.cs:362-382`; `Shared/src/DbDataKit.VmKeeper/GuestChannel.cs:151-165`
  (an argument list, standard input redirected); `DbDataHost/src/DbDataHost/HostProgram.Vm.cs:302` (the host's own program).
- The machine's command on Linux: `Shared/src/DbDataKit.Host/HostContainer.cs:196-206` (`--interactive`, `--tty` at a terminal, `exec ... "$@"`).
- The host passing a command to a service: `DbDataHost/src/DbDataHost/HostProgram.cs:856-886` (1 MiB of input, the hidden prompt for `secret`
  commands); `Shared/src/DbDataKit.Host/ConsoleCommands.cs:30-33` (limits), `:62-79` (argument list, `ExecAsync`).
- What each service keeps and where: `docs/configuration.md:48-172`; the key kinds the Restore page shows: `Shared/src/DbDataKit.Recovery/RecoveryKeys.cs`.
- The root planned into the key backup: `planning/TRUST.md:35-36`. Approval and turning it off: `planning/TRUST.md:62-64`. Approvers' passkeys and
  root ceremonies on the signer's machine: `planning/TRUST.md:67-76`. Command lines and operations: `docs/architecture.md`, "Agents" and "Command lines". Snapshots planned: `planning/OPENBAO.md:92-97`.
