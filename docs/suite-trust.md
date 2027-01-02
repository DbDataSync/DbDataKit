# How trusted suite peers trust each other

A **trusted suite peer** (a peer, for short) is anything that holds a suite certificate and is named in the trust policy: each DbDataKit service (the
control service, a Gateway, a Runner, the Workspace, the host service on each machine, the ODBC proxy) and each OpenBao node. People are not
peers: they work through the console, which calls each service for them ([People](#people)). The terms are defined in [architecture.md](architecture.md#terms).

The suite has its own certificate authority, whose keys the signer holds. The signer issues each trusted suite peer a certificate when the peer joins,
and renews it before it ends. One policy, written in the console's configuration repository and signed by the signer, says what each peer may do on
another. Each peer keeps a copy of
the policy and decides by it, so the rules hold while the console is down.

## The suite's authority

The signer opens the suite's authority when it first starts. It makes three keys, all ECDSA P-256:

- **The root**, valid ten years. It signs only the two keys below. Its certificate is the one trust anchor every trusted suite peer keeps, and its SHA-256
  fingerprint is what a join command pins.
- **The issuing key**, which signs trusted suite peers' certificates.
- **The policy key**, which signs the published policy and the console's management key ([The console's management key](#the-consoles-management-key)).

It also makes the suite's **publisher key**, Ed25519, which signs each version the console deploys to a group
([publishing.md](publishing.md#who-signs-a-version)). The policy names it, so every group takes a version it signed.

Each certificate names its key, so no two keys anywhere share a name. The tag is the first 16 hex digits of the key's identifier:

```
CN=DbDataKit suite root 5c1e9a07d3b2f468 console-7f3a
CN=DbDataKit suite issuing key 0a4d7c2e91b8f356
CN=DbDataKit suite policy key e83f0b6c2d17a945
```

Windows looks for a certificate's issuer by name. When a trusted suite peer on Windows presents its certificate, .NET adds the issuing key's
certificate and the root to the machine's Intermediate Certification Authorities store, because Windows' TLS sends only the certificates it finds
in a store. Adding the root there does not make Windows trust it. A machine that holds the certificates of a replaced key or of another suite never
takes one of them for the issuer it is looking for, because their names differ.

The signer keeps the keys in its secret store. Export the root as soon as the console is set up, so it is kept off the console's machine. Where
the signer runs decides the command:

- The signer runs in its own container: as root on the console's machine, `dbdatakit signer export-root <file>`
  ([host-service.md](host-service.md#the-signers-commands)).
- The signer runs in the console's process: `dbdatakit-console trust export-root <file>`.

```
$ sudo dbdatakit signer export-root /etc/dbdatakit/suite-root.sealed
Passphrase:
Confirm passphrase:
The suite's root is in /etc/dbdatakit/suite-root.sealed, sealed under the passphrase, and the signer no longer holds it. Keep the file and the passphrase apart, off this machine; `dbdatakit signer replace-keys` reads it.
```

Move the sealed file off the console's machine, and keep it and its passphrase apart. The signer then holds only the issuing and policy keys. The
file is written in a folder the host's container mounts from the machine, such as `/etc/dbdatakit`, and the command refuses any other
([host-service.md](host-service.md#the-signers-commands)).

When the issuing or policy key may have been stolen, make new ones from the sealed root, with `dbdatakit signer replace-keys <file>` on the
signer's machine, or `dbdatakit-console trust replace-keys <file>` when the signer runs in the console's process:

```
$ echo '<passphrase>' | sudo dbdatakit signer replace-keys /etc/dbdatakit/suite-root.sealed
The signer made a new issuing key, policy key and publisher key under the root sha256:3f0c.... The servers and machines renew their certificates at their next check; versions signed with the old publisher key stay, and new ones are signed with the new key.
```

The root signs a new key list naming the new keys ([The key list](#the-key-list)), and the console publishes it with the next policy at once.
Each peer then refuses what the old keys sign: a policy, a management key, a new version, and every certificate made with the old issuing key,
the console's and its own included. Each renews its certificate at its next check, within ten minutes, and calls with the new one. The policy
names the new publisher key and still names the old one, marked as replaced: a group keeps serving the versions the old key signed and refuses a
new version signed with it.

`replace-keys` stops calls between peers for a while. A peer that holds the new list refuses a peer that has not renewed yet, and the other way
round, until both ends renew: up to ten minutes for a peer the console reaches. A peer the console does not reach keeps the old list and still
takes what the old keys sign until it hears of the new list, so a stolen key is refused on each peer from the moment that peer learns of the
new list, not before. A group that lives on imported policies ([A peer that cannot reach the console](#a-peer-that-cannot-reach-the-console))
stops calling its peers once it imports a part with the new list, because it cannot renew without the console; carry the import there only
when the console can be reached again soon, or join the group again.

### The key list

The root signs a numbered list of the keys that are in force: the issuing key, the policy key and the publisher key, each by its fingerprint
(format `key-list/1`). The signer makes the first list when it makes the keys, and a new one at each `replace-keys`. Every policy carries the
list beside it, and the console's listener for peers gives it to anyone (`GET /api/v1/trust/keys`), as it gives the root: the root's signature
proves it, wherever it came from.

```json
{"key_list": "<base64 of {schema, number, issued, authority, issuing, policy, publisher}>", "signature": "<the root's ECDSA signature>"}
```

The list's number is the time in seconds when it was made, and one above the list it replaces when that is higher. Keys restored from an older
copy of the signer and replaced again therefore never get a number a peer already holds.

Each peer keeps the highest list it has seen in `trust/key-list.json`, and decides with it:

- a policy signed by a policy key the list does not name is refused, and so is a policy that carries a list with a lower number than the one held;
- a management key signed by a policy key the list does not name is refused;
- a certificate made with an issuing key the list does not name is refused, the console's as well as a server's;
- a publisher key other than the one the list names is taken as replaced, so a new version it signed is refused.

The console keeps the signer's list in its own trust folder too, each time it reads the signer's keys, so `dbdatakit-console instance list`
checks a server's certificate against it while the console is stopped.

A list with a lower number than the one held is refused, naming where it came from. So is a list with the same number that names other keys,
which the signer never makes: a person runs `replace-keys`, which makes a list with a higher number.

```
The key list from the console at https://console.example.com:7802 is key list 1798105200 (issuing key 0a4d7c2e91b8f356, policy key e83f0b6c2d17a945), and this peer holds key list 1798105200 (issuing key 6b1f..., policy key 92c4...): two lists of one number name different keys, so the newer is not used.
```

A peer whose `key-list.json` does not read refuses every policy, management key and peer certificate with one message, naming the file. Its next check
reads the list again from the console's listener for peers and writes the file again.

A policy that carries no key list is refused, naming where it came from and the command that makes one: a signer whose keys were made before it
kept a key list signs no policy until `replace-keys` makes the keys again with their list.

The console's renewal route still takes a certificate made with a replaced issuing key, so a peer can renew after `replace-keys`. The signer
renews it only when the certificate is on its own list of issued certificates and the peer proves it holds the certificate's key, so a
certificate made outside the signer with a stolen issuing key is still refused.

`replace-keys` works only on a signer that still holds the suite's issuing key: it reads the root from the file and refuses a root that is not the
one the signer's issuing key was made under. The export cannot put a root back into a signer that lost its keys (see "What brings the signer back"
below). A lost root means every peer joins again.

`sudo dbdatakit console trust status` shows the root's fingerprint, whether the signer still holds the root, the policy's number, the certificates
issued and revoked, and where the signer runs:

```
$ sudo dbdatakit console trust status
The suite's root is sha256:3f0c...; it is kept only in its sealed export.
The policy is number 1798105200; 6 certificates are current, 1 of them revoked.
The keys are held by the signer in the console's process.
```

## The signer

The signer holds the suite's keys and decides by its own rules what it issues and signs. The console asks it; the signer refuses what its rules do
not allow, and the console passes the refusal on:

- **A server's certificate**: only for a join token the console recorded with the signer when it made the token, still waiting, and only when the
  join is signed with that token over the suite's root. The certificate names the token's kind and group, the signer keeps the token's ceiling
  on the certificate's row ([A peer's role ceiling](#a-peers-role-ceiling)), and it marks the token spent, so a token joins once.
- **A machine's host certificate**: the same, for a machine's token, signed by the host service's join. The certificate names the machine the token
  names, and the signer issues none for a machine that holds a host's certificate already ([A machine's name](#a-machines-name)).
- **A renewal**: only of a certificate the signer issued and did not revoke, with the proof signed with the peer's current key (see "Renewal"), and
  never while it waits for a person to confirm a restore. The new certificate names what the old one named.
- **The console's own certificate**: once, while the signer holds no current certificate for a console. After that the console renews it like any
  peer.
- **The policy**: only from a policy file that reads. The signer numbers it, and lists the certificates it issued and revoked and the publisher
  keys from its own records.
- **The console's management key**: only for the console's current certificate, with the request signed with that certificate's key
  ([The console's management key](#the-consoles-management-key)).
- **A version's signature**: only of a version's message (`dbdatakit-definition/1` or `/2`, [publishing.md](publishing.md#who-signs-a-version)),
  with the publisher key. The signer signs nothing else with it.

A join token lives at most a day, and the signer refuses to record one for a product that does not join the suite.

The signer keeps what it did in its records: the tokens recorded with it, the certificates it issued and revoked, the last policy it signed, and
the random values of the peers' proofs it took in the last ten minutes.
Where the signer runs:

- **The host service runs the console from its image**: the host runs the signer in a container of its own, `dbdatakit-signer`, with no network
  ([host-service.md](host-service.md#the-signer)). The console's container reaches it through its host, and no other container can. The signer
  keeps its keys in a secret store of its own and its records in `records/signer-records.json`, both in the host folder `/etc/dbdatakit/signer`.
- **The console runs with no host service, or under a host service started by hand from its program**: the signer runs in the console's
  process. It keeps its keys in the console's secret store and its records in `signer/signer-records.json` in the console's volume. The suite's
  development instance and some of its checks run this way.

A signer in its own container makes its root and keys at its first start, as a new install does. Keys never move from one signer to another. A
console whose host runs the signer stops at its start when its own secret store still holds the keys of a signer that ran in its process, or its
volume still holds that signer's records. The message names the store and the records file:

```
The console's host runs the signer in a container of its own, which makes its own keys, and the console's secret store /volume/secrets/secrets.yaml holds the suite's keys of a signer that ran in the console's process (dbdatakit:server:trust:authority, dbdatakit:server:trust:root), and /volume/signer/signer-records.json holds its records. This release does not move them: set this install up again, and join its servers and machines to it again.
```

Set such an install up again on its machines, then join each server and each machine to it with a new command from the Add a server screen.

The records are a file of the signer's own, apart from the state database, so the console's database login cannot change them and an upgrade's
way back leaves them as they are. The state backup does not hold the file. With the signer in the console's process, only a copy of the console's
volume, taken while the console is stopped, holds it ([backup-and-recovery.md](backup-and-recovery.md)). With the signer in its own container,
a copy of the host folder `/etc/dbdatakit/signer`, taken while the signer's container is stopped, or the host's sealed daily copies
(`signer.backup_directory`) keep it.

What brings the signer back depends on what was lost:

- **The records, with the keys kept**: a copy of them. With the signer in its own container, `dbdatakit signer restore <file>` puts back the
  newest of the host's sealed daily copies (`signer.backup_directory`, [host-service.md](host-service.md#copies-of-the-signers-records)). With the
  signer in the console's process, a copy of the console's volume holds `signer/signer-records.json`. Restoring an older copy works: the signer
  finds it was restored when a peer proves, with its certificate's key, that it holds a policy number at or above the signer's own (see "A restored console").
- **The records, with no copy**: nothing rebuilds them. The signer then lists no certificate as issued, so every peer refuses the others and the
  signer refuses every renewal. Each server and each machine joins again with a new command from the Add a server screen.
- **The keys**: the signer's secret store, `secrets/` in `/etc/dbdatakit/signer` (or the console's secret store, with the signer in the console's
  process). A signer that finds no issuing key at its start makes a new root and new keys, as at a new install. Every peer holds the old root and
  refuses certificates under the new one, so each server and each machine joins again. The sealed root export does not avoid this: `replace-keys`
  refuses an export whose root is not the signer's new one, and no command puts an old root back into a signer. The host's sealed copies hold the
  records only, not the keys. Restoring the whole folder from a copy of it, taken while the signer's container was stopped, keeps the old root
  on a machine with the same host master key: the folder's key ring opens only with that key or its export.
- **The issuing or policy key may have been stolen**, with the signer still running: the sealed root, as above. `replace-keys` makes a new issuing
  key and a new policy key under the same root and a key list that names them, and no peer joins again.

## A trusted suite peer's certificate

A trusted suite peer's certificate is valid 30 days. It names the peer by its SPIFFE ID, a URI of the form
`spiffe://<trust domain>/<kind>/<group>/<instance>`; a kind that has no group has no group segment:

- `spiffe://suite.example.com/runner/eu/runner-1`: the Runner `runner-1` of the group `eu`.
- `spiffe://suite.example.com/console/console-1`: a console, which has no group.
- `spiffe://suite.example.com/host/m-4f2c`: the host service of a machine.

The kinds with a group are `gateway`, `runner`, `proxy`, `vault` (an OpenBao node, whose group is its DbDataKit security zone, and which also
copies secrets to the zones its zone may copy to) and `reconciler` (the program on the host of a machine that holds a zone's node, which writes the
zone's OpenBao rules from the policy; its group is the zone and its instance the machine, [vaults.md](vaults.md#the-zones-rules)). The kinds
without one are `console`, `workspace` and `host`. A Runner or a Gateway whose join token and settings name no group is in the group `main`, the
group a server's settings default to, and an ODBC proxy in the group `windows`. Group and instance names use letters, digits, `.`, `_` and `-`; a
group has at most 64 of them, an instance at most 253, the length of a DNS name, since a vault node's instance is its machine's name. A segment
that is empty, `.` or `..` is refused.

Each kind has a fixed number of path segments, so a name reads back one way only. A peer refuses a certificate whose name has another number of
segments than its kind has, whose trust domain is not the suite's, or that names a peer the way an earlier release did. The reason for the last
reads:

```
its certificate names no peer of the suite: 'dbdatakit:runner:eu:runner-1' is a suite name of an earlier release; names are
spiffe://<trust domain>/<kind>/... now, so set the install up again and join each server and machine again
```

OpenBao's certificate roles match names with a glob in which `*` also matches `/`. The role for the Runners of the group `eu` takes
`spiffe://suite.example.com/runner/eu/*`, and no certificate of another kind or group matches it: each kind has its own segment count, and no
certificate with more segments than its kind has is ever issued. A role always names the trust domain, so a certificate of another suite never
matches it, even at a vault that once trusted that suite's root.

The certificate carries its name written byte for byte as `SuiteName` prints it, and every check compares the name as a string.

### The trust domain

The trust domain is the first part of every name. The administrator gives it when the install is set up, in the `signer` section of `host.yaml`
on the console's machine:

```yaml
signer:
  trust_domain: suite.example.com
  backup_directory: /backup/signer
```

Without it, the signer makes one at its first start, such as `dbdatakit-7f3a9c21e0b4`. A trust domain is lowercase letters, digits, `.`, `-` and
`_`, at most 255 of them. The signer writes it into the root's certificate as its one URI, `spiffe://suite.example.com`, so every peer reads it
from the root it already pins. It never changes: `replace-keys` and `restore` keep the root, and a signer that already holds its keys keeps their
trust domain whatever `host.yaml` says later. A signer in the console's process makes its own trust domain.

The certificate also carries:

- the trusted suite peer's DNS names and addresses, so its listeners can serve it;
- client and server use, so the trusted suite peer presents the same certificate when it calls and when it is called.

Its name is its one URI, as SPIFFE's X.509 rule asks: a certificate with a second URI, of any scheme, is refused. A certificate of an earlier
release that carried the role ceiling as a second URI (`dbdatakit-ceiling:admin`) is refused the same way, and its peer joins again. The role
ceiling is in the signed policy ([A peer's role ceiling](#a-peers-role-ceiling)).

Every fact the certificate carries is a standard field: the policy key's certificate is marked by the URI `dbdatakit-policy:key`, not by a key use of
its own. A private object id under the UUID arc has a number wider than 32 bits, which Windows cannot read, and a certificate holding one cannot be
used there.

Its start is backdated by five minutes, the one clock tolerance every check uses, so a trusted suite peer whose clock is a little behind accepts a certificate
issued a moment ago.

What a certificate says comes from the join token the console made and recorded with the signer: its kind, group and names. A trusted suite
peer cannot ask for another kind or group.

### A peer's role ceiling

A server's role ceiling is the most the console may grant a person there: a token of the console that claims more is refused. The person who makes
the join token chooses it (the Add a server screen's roles, `setup invite runner --role operator`), the console records it with the signer with the
token, and the signer keeps it on the row of the certificate the join issues. Each renewal keeps it, and a new join of the same name replaces it
with the new token's.

The signer writes the ceilings into every policy it signs, from its own records, under `ceilings`, keyed by each peer's full name:

```json
"ceilings": { "spiffe://suite.example.com/runner/eu/runner-1": ["viewer", "operator"] }
```

A group's part lists only its own peers' ceilings. A server reads its ceiling from the signed policy it holds, by the name its certificate carries,
so a renewed certificate has its ceiling at once. A server whose policy lists no ceiling for its name, or that holds no policy or one that does not
read, takes no token of the console.

The console cannot set or raise a ceiling: `ceilings` in `trust-policy.yaml` fails when the policy is read, naming the line
(`line 4: the key 'ceilings' is not the policy's to set: the signer writes each peer's role ceiling from the join token it recorded, and a new join
changes it`). To change a server's ceiling, make a new join token with the roles you want and join the server again.

## Joining

The console prints the command that joins a server or a machine. It names the console's listener for trusted suite peers and the root's fingerprint:

```
$ sudo dbdatakit console setup invite runner --group eu --url https://console.example.com:7800
dbdatakit-runner pair --host https://console.example.com:7802 --token k7d2mq4x5vbn6r3ta2wq4zj7pa --suite-root sha256:3f0c...
```

A machine's host service joins the same way, with `sudo dbdatakit join --console https://console.example.com:7802 --token ... --suite-root sha256:...
--machine runner-1.example.com`, the machine its token was made for ([A machine's name](#a-machines-name)).

The command names the port two above the console's web address. When the console was started with `--peers-listen` on another port, give that
address to `setup invite` as `--peers-url https://console.example.com:9443`; it must have the same host as the console's address.

The joining trusted suite peer makes its own key, which never leaves it, and sends a certificate request with the join. The console hands the join to
the signer, which issues the certificate, and answers the join with it. A renewed console certificate never breaks a join, because the command pins
the root. A server's join gets a certificate only as a Gateway, a Runner, a Workspace or an ODBC proxy: the signer refuses a server's join whose
token is for a machine, and names the kind, because a host's certificate names the machine a zone's vault node may run on and is issued only by the
machine's join ([A machine's name](#a-machines-name)). The console lists the server as soon as the signer issues the certificate, and the server serves it once the answer reaches it, a moment later. For a minute after a server joins, the console asks it again for
up to 10 seconds when it still serves the certificate it had before, so a call made right after the join waits instead of failing.

Before it spends the token, the console calls the server back at the address the join names and checks that the server presents the certificate the
join names. A server that has not joined yet names the certificate it serves until then. A server that holds a suite certificate serves that one, so a
join it makes again names the suite certificate. This happens when the host service makes a service's container again at an upgrade and writes a new
join request for it: the Runner or the Gateway joins again under its instance id and gets a new suite certificate. Were the join to name the other certificate, the
console would refuse every try with `it presented the certificate sha256:11a3..., not sha256:4195... as the join said` and cancel the token after
its last try.

TLS never sends the root itself, so the joining trusted suite peer first reads the root from `GET /api/v1/trust/root` on the console's listener for peers.
It keeps the root only when its fingerprint is the one in the command. Every call after that, the join included, takes only a console certificate
that chains to that root. When the address answers with another root, nothing is sent, and the error names both fingerprints:

```
https://console.example.com:7802 gave the suite's root sha256:9a1e..., which is not the root the command named (sha256:3f0c...), so nothing was sent.
```

The command names the root's fingerprint rather than the whole root certificate, because a fingerprint is short enough to read aloud and compare by
eye, while the certificate is about 700 characters of base64. The first read sends nothing secret, and the fingerprint proves the root, so that one
unchecked read cannot be used to pass for the console.

### A machine's name

A machine's token names the machine it joins: the name or address the console calls the machine's services at, such as `runner-1.example.com`. The
person who makes the token names it (the Add a server screen's "The machine", `setup invite host --machine`, the agent tool `join_token_create`
with `machine`), the console records it with the signer, and the command the console prints passes it to `dbdatakit join --machine`.

A machine's token joins only by the machine's join (`dbdatakit join`); a server's join with it is refused and leaves the token unspent. The signer
writes the token's name into the host's certificate, not the name the joining host states. The name matters beyond the host itself: the
signer issues a zone's vault node and reconciler certificates to the host whose certificate names a machine the policy names as a node, and a host
of the zone's cluster hands the zone's seal key only to such a host. The policy names the machine of every node, the console's own included, so
the signer never takes the console's word for which host is on its machine ([vaults.md](vaults.md#a-zones-vault)). So a token made for `runner-1.example.com` gets a certificate for
`runner-1.example.com` and nothing more. The host's certificate names that machine, spelled as the token spells it; a host that joins under another
name is refused.

- **A host that states another name** is refused, and the refusal names both, so a person sees the mistake rather than a certificate under a name
  they did not expect: `The join token was made for the machine runner-1.example.com, and this host joins as runner-2.example.com. Run the command as
  the console printed it (with --machine runner-1.example.com), or make a new command for runner-2.example.com on the console.` A name that differs
  only in letter case is the same machine; the certificate carries the token's spelling.
- **A machine that holds a host's certificate** that has not ended and is not revoked gets no second one, even with a token made for it:
  `the machine runner-1.example.com holds a host's certificate already (spiffe://suite.example.com/host/h-4f2c, serial ..., until ...): forget the machine first
  (sudo dbdatakit host forget runner-1.example.com on the console's machine), which revokes it`. The console spends the token before the signer
  refuses, so the console adds `The token is spent: forget the machine, then make a new command and run it.` Forgetting the machine revokes its
  certificates, its vault node's and its reconciler's, and a new token then joins it under a new host id. This holds for the console's own
  machine too: its host, once the machine is forgotten, joins again by itself.
- **A host's certificate recorded before the signer kept its machine** takes the one machine the certificate names at its next renewal, so the
  machine gets no second certificate from then on.
- **A token made before tokens named their machine** names none, and its join is refused with `The join token names no machine`. Make a new command
  for the machine.

A host of the zone's cluster also checks the name itself before it gives the seal key: the asking host's certificate must name exactly one machine,
the node the request names ([vaults.md](vaults.md#the-seal-key)).

## The console's listener for trusted suite peers

Trusted suite peers reach the console on a listener of their own, port 7802 by default (`--peers-listen https://0.0.0.0:7802`). People use the console's web
address, 7800 by default. The routes of joining, reading the root, renewing, fetching the policy and a host's requests for its vault node's certificate
(`POST /api/v1/trust/vault`, [vaults.md](vaults.md#the-nodes-certificate)), for the certificate of its zone's reconciler (`POST
/api/v1/trust/vault/reconciler`, [vaults.md](vaults.md#what-a-node-may-do-when-it-signs-in)) and for its zone's seal key (`POST /api/v1/trust/vault/seal`,
`.../seal/waiting`, `.../seal/given`, `.../seal/set-up`, `.../seal/state`, [vaults.md](vaults.md#the-seal-key)) and for the audit log's settings
(`POST /api/v1/trust/vault/audit-settings`, [vaults.md](vaults.md#the-settings)) answer on the listener for peers only; on the web address they are
not found.

The listener presents the console's own suite certificate. On a machine whose host service publishes the console, the host publishes 7800 and 7802.

The peers have a listener of their own so that it can ask every caller for a client certificate while the web address never asks a browser for
one: a browser that offered a person's certificate on the sign-in page would confuse people, and on Windows the front, which ends TLS for 7800, would
otherwise have to pass a peer's certificate on in a header the console trusts. The front passes 7802 through unopened. An administrator opens port 7802
in the firewall of the console's machine wherever peers on other machines reach the console.

## The policy

The policy is the file `trust-policy.yaml` in the console's configuration repository, format `trust-policy/1`. It says what each trusted suite peer may do on
another:

```yaml
schema: trust-policy/1
stale_days: 7
groups:
  gateway/dmz:
    stale_days: 2            # a group's own staleness ceiling
zones:
  - name: work
    groups: [runner/eu, gateway/main, proxy/windows]
    secrets: [connections/erp/*]
    copy_to: []
    vault:                   # where the zone keeps its secrets: an OpenBao cluster on these machines
      nodes:
        - machine: runner-1.example.com
rules:
  - caller: runner/eu        # the Runners of the group eu
    call: gateway/main       # may call the Gateways of the group main
    areas: [data, lineage]   # to tell them of changed data and read their lineage
  - caller: runner/eu
    read_source: erp         # may read the source erp
    proxy: proxy/windows     # through the proxies of the group windows
  - caller: gateway/main     # the Gateways of the group main
    read_secrets: [connections/erp/*]
```

What the policy allows:

- A trusted suite peer may do only what a rule allows. The console may call every peer, because it manages them. Every peer may call the console, to renew
  its certificate and fetch the policy.
- `caller`, `call` and `proxy` name a kind and a group: `runner/eu`, `gateway` or `gateway/*` (any group).
- A rule does one thing: calls a service (`call`, with `areas` or every area), reads a source through an ODBC proxy (`read_source`, with `proxy`
  or any proxy), or reads secrets (`read_secrets`, paths with a trailing `*` for every path that starts so).
- Only a server reads a secret or a source: the caller of a `read_secrets` or `read_source` rule is a Gateway, a Runner, a Workspace or an ODBC
  proxy. A rule that names a console, a host, a vault node or a reconciler is refused when the policy is read, naming its line:
  `line 12: a console reads no secret: a rule with 'read_secrets' names a caller of the kinds gateway, runner, workspace, proxy`. A peer also
  grants no such read whatever its copy of the policy says, and a zone's reconciler writes no role for such a rule and names it in the host's log,
  so a policy signed before this check grants nothing by it.
- An area is a part of a service's management API that a trusted suite peer other than the console may call. A Gateway has two: `data`, where a
  Runner tells it that a task wrote a dataset (`POST /api/v1/cache/changed`), and `lineage`, where a Runner reads its lineage graph
  (`GET /api/v1/lineage`). Every other path of a service's management API is the console's alone, whatever the policy says.
- Each zone names the groups that belong to it, the secrets its vault holds, the zones it may copy secrets to, and its vault: an OpenBao cluster
  the suite runs on the machines it names, or a vault your organisation runs ([vaults.md](vaults.md#a-zones-vault)). A policy with no zones names
  the vault of its one zone, `main`, under `vault:` at its top. When the policy names zones, a
  rule that reads a secret or a source grants only what a zone of the caller's group holds. A rule outside the group's zones is refused when the
  policy is read, naming its line.
- `stale_days` is the staleness ceiling below, from 1 to 30 days, 7 when it is not set.
- `groups` sets a group's own staleness ceiling (`stale_days`, from 1 to 30 days), in place of the policy's, for a group whose machines should stop
  sooner (a Gateway in a DMZ) or may run longer cut off (a Runner on a ship). A group's settings name one group: `gateway/dmz`, never `gateway`.

A file that cannot be read is refused, naming the file, the line and what is wrong. The signer refuses it as well, and the console keeps publishing
the last policy the signer signed.

An administrator edits the policy on the console's Trust policy screen, linked from the Servers page. The screen saves the text only when it reads as a policy,
commits it to the configuration repository and publishes it at once; a text that does not read is refused with the line and the reason, and
nothing changes.

The console publishes the policy to every trusted suite peer as `published-policy/1`, signed by the signer with the policy key. The published policy
also carries:

- a number, which grows whenever what the policy says changes;
- its issue time and the time of the next update, one hour later;
- the revocation list;
- the serial, kind, group and SHA-256 fingerprint of every certificate the signer issued that has not ended and is not revoked;
- the issuing keys in use;
- the publisher keys: the current one, and each one the signer replaced, with when ([publishing.md](publishing.md#who-signs-a-version));
- the ODBC proxies joined to the console: the name it lists each under, its instance id, its group and the address of its Flight listener
  ([The ODBC proxy](#the-odbc-proxy)). The console names them, and the signer lists only a proxy it holds a current certificate for, of the same
  instance and group, so the policy never gives an address for a proxy the signer did not issue;
- the part it is (`for`, below): a group such as `runner/eu`, `host`, or none for the whole policy, which only the console holds.

A trusted suite peer refuses a policy that the suite's policy key did not sign, naming where it came from, and a policy with a lower number than the one it holds.

The console has the signer sign the policy again every hour even when nothing changed: the same number, a new issue time. It pushes the policy to every server it
manages at once when the policy changes, and every hour. A trusted suite peer also fetches it when it has held its copy for an hour.

Every policy change that lets a trusted suite peer read a secret or a source it could not read before raises an alert on Monitoring, and so does every peer
that joins.

## Each peer's part of the policy

The console holds the whole policy. Every other trusted suite peer is sent only the part for its group, so a peer of one zone learns no rule,
certificate or secret name of another zone unless a rule of its own names that group. The signer signs each part with the whole policy, with the same number, and the console sends each
server its group's part when it pushes, and the caller's part when a peer fetches or renews.

A group's part (`runner/eu`) holds:

- the zones its group belongs to, with their secrets and vaults;
- the rules that name its group, as the caller, the service called or the proxy; a proxy's part also holds each rule that reads a source through any
  proxy, when the rule's caller shares a zone with the proxy;
- the issued and revoked certificates of the groups those zones and rules name, of the console and of the hosts, and of its zones' vault nodes;
- the ODBC proxies of those groups;
- its group's staleness ceiling, as the part's own `stale_days`.

Zones limit only the rules that read a secret or a source. A rule that calls a service may name a group of another zone, or every group of a kind,
and the parts of both sides then name each other. With `caller: runner` and `call: gateway/dmz`, the part for `gateway/dmz` holds that rule and the
certificates of every Runner group, `runner/eu` included, though `runner/eu` is in the zone `work`; it still holds no rule and no secret name of `work`.
Write a call across zones with the caller's group (`runner/eu`) to tell the other zone only about that group.

The hosts' part (`host`) holds each zone's name and vault (for a policy that names no zones, the `vault:` at its top), which tell a host the vault
nodes it runs, and no group, secret or rule; and the
certificates of the console, the hosts and the vault nodes.

A zone's reconciler part (`reconciler/work`) holds the zone with its groups and secrets, without the zones it copies to; each rule that reads secrets whose caller is a group of
the zone, with only the zone's secrets in it; the certificates of the console, the hosts and the zone's nodes and reconcilers; and the revoked
certificates of those and of the groups that read the zone's secrets, which the host writes into the cluster's revocation list. It holds no other
zone, no rule that calls a service or reads a source, and no ODBC proxy. A host fetches it with the reconciler's certificate each time it writes
the zone's OpenBao rules, refuses it when its number is lower than the policy the host holds, and keeps no copy.

A policy that names no zones has one zone that holds everything, so each group's part holds the whole policy but the other groups' own ceilings.

For the policy in [The policy](#the-policy) with a second zone `dmz` of the group `gateway/dmz`: a Runner of `runner/eu` holds the zone `work`, the
three rules that name `runner/eu`, and the certificates of `runner/eu`, `gateway/main`, `proxy/windows`, the console, the hosts and the vault of
`work`. It does not learn that `gateway/dmz` exists, nor the secrets of `dmz`.

A peer takes the whole policy or its own group's part, and refuses another group's part, naming where it came from:

```
The published policy pushed by the console is the part for gateway/dmz; this peer is gateway/main and takes only its own part.
```

## A peer that cannot reach the console

A trusted suite peer cut off from the console stops at its staleness ceiling ([On each trusted suite peer](#on-each-trusted-suite-peer)). To keep a
group of such peers serving, an administrator carries its part of the policy to their machines in a file:

1. On the console's machine, `dbdatakit signer export-policy runner/eu runner-eu.json` has the signer sign the part for `runner/eu` of the last
   policy it signed again, with the same number and a new issue time. `host` exports the hosts' part.
2. On each machine of the group, `dbdatakit policy import runner-eu.json` has the host check the file against the suite's root it holds and keep it
   under `host-keys/suite/imported/`. It refuses the whole policy, a part signed by another suite, and a part older than the one it kept, naming
   the file. The hosts' part is also the host's own policy from then on.
3. At its next check, within ten minutes, each service of that group on the machine asks its host for its part (the host API call `policy`,
   [host-service.md](host-service.md#the-host-api)) and keeps it when it is newer than the one it holds. A service asks only for its own kind's
   part.

The file holds no secret: a part of the policy names groups, rules and secret paths, never a value. It is enough for as long as the peer's
certificate lasts, and the console's link health still shows the peer's last fetch ([Link health](#link-health)).

## Revocation

Forgetting an instance or a machine on the console has the signer revoke every certificate it issued for it. The console publishes the revocation
list with the next policy, at once. Each trusted suite peer refuses a revoked certificate. A peer that cannot reach the console accepts a revoked certificate until it hears of
the revocation, and at most until the certificate ends. The signer refuses to renew a revoked certificate.

A trusted suite peer also refuses a certificate that is not on the signer's list of issued certificates. The list names each certificate by its
SHA-256 fingerprint as well as its serial, kind and group, and a peer and the console compare all four. A certificate made with a copy of the
issuing key, outside the signer, shows on every peer as a refusal, even when it copies the serial, kind and group of a certificate on the list:

```
the certificate of spiffe://suite.example.com/runner/eu/runner-1 (serial 5F1C..., sha256:9b2e...) is not on the console's published list of issued certificates
```

A peer refuses a published policy whose list names a certificate with no fingerprint, naming where the policy came from, and fetches a new one
from the console.

## On each trusted suite peer

Each trusted suite peer keeps its trust in the folder `trust/` of its volume:

| File | What it holds |
| --- | --- |
| `authority.pem` | the suite's root |
| `issuing.pem` | the issuing key's certificate it was issued under |
| `certificate.pem` | its own certificate |
| `policy.json` | the published policy it holds |
| `key-list.json` | the highest key list it has seen ([The key list](#the-key-list)) |
| `console.txt` | the address of the console's listener for trusted suite peers |
| `links.json` | its links and when each last worked ([Link health](#link-health)) |

The key of its certificate is in the trusted suite peer's secret store. A host service keeps its key in `host-keys/suite/key.json`, wrapped under its master key
([The host's suite key](host-service.md#the-hosts-suite-key)).

A trusted suite peer checks every peer's certificate the same way: it chains to the suite's root through the issuing key its key list names, it is valid now, it is for client
and server use, it names one peer, it is not revoked, it is on the list of issued certificates by its fingerprint, and it names the kind and group the caller
expected. A call to another peer names exactly one kind and group, and the check refuses a server of the right kind in another group.

Every ten minutes the trusted suite peer checks its trust:

- When its policy is an hour old or older, it fetches the policy.
- It reads the key list from the console's listener for peers and keeps it when it is newer. When the policy it holds carries an older list, it
  fetches the policy at once.
- When its certificate is two thirds through its life, or its key list no longer names the issuing key it was issued under, it renews it.

What a trusted suite peer does when it has gone without a fresh policy:

- More than a day: it serves, and its link health warns on Monitoring.
- More than the staleness ceiling (its group's `stale_days`, or the policy's, 7 by default): it refuses secret reads, source reads and calls from every trusted suite peer but the console,
  until it has a newer policy. A policy the console pushes is still taken. So a peer cut off from the console cannot honour a removed rule for ever.
- No policy at all: it refuses every call from a trusted suite peer but the console.

## Renewal

A trusted suite peer renews its certificate on the console's listener for peers, with its current certificate in the TLS handshake. The renewal also carries
a proof signed with the peer's current key over:

- the call it is for: `renew` (and, for the other calls a peer signs, `vault`, `management-key`, `seal`, `seal-waiting`, `seal-given`,
  `seal-set-up`, `seal-state` and `held`);
- the name asked for: the peer's own name for a renewal, the vault node's or reconciler's name a host asks a certificate for, and the caller's own
  name for the other calls;
- the request: the new key's certificate request for a renewal;
- a random value and the time.

So a proof made for one call or one name is refused by every other: a host's proof for the certificate of `spiffe://suite.example.com/vault/work/m2.example.com`
does not get it the reconciler's certificate, and a proof for the seal key does not renew a certificate. The signer takes each random value once,
and only within the clock tolerance of its own time, and keeps the values it took in its records for twice the tolerance, so a recorded proof
cannot be replayed, also after the signer restarts. The console checks the proofs of `seal-waiting` and `seal-given` itself, for their call,
name and time; they never reach the signer.

The signer refuses a renewal:

- from a certificate it revoked, one it did not issue, or one that ended;
- without the proof, with a proof signed by another key or for another call or name, or with a random value it took before;
- while it is waiting for a person to confirm a restore (below).

## Link health

Each trusted suite peer records the links it depends on: the console's policy (`policy`) and renewal (`renewal`), and each vault connection it reads
secrets from (`vault`, [docs/vaults.md](vaults.md#the-vault-link-in-monitoring)). A host that runs a vault node also records its cluster's
health (`raft`), its snapshots (`snapshot`) and the zone's rules it writes (`vault-rules`, [docs/vaults.md](vaults.md#the-clusters-health-in-monitoring)). The console records its link to the
signer (`signer`), whose deadline is the end of its management key ([The console's management key](#the-consoles-management-key)). For each link it keeps when a
call last worked, when one last failed and why, and the deadline after which it stops doing something. The policy's deadline is its staleness
ceiling; the renewal's is the end of the peer's certificate; a vault's is when the oldest value the peer is using from before an outage becomes
too old.

The console records each server's `policy` link too, on its own side: when the server last fetched the policy or renewed its certificate, or the
console last pushed the policy to it, with the deadline of the part it holds. So a server that stops reporting, whose own links the console can no
longer read, still shows on Monitoring with its last fetch, and as an error from a day before its policy runs out.

Each service keeps its links in a file, `links.json`: a server in its trust folder (`trust/links.json`), the console in its volume and a host in
`host-keys/suite/links.json`, so a restart loses no record of when a
link last worked. `dbdatakit status` prints the host's links on its machine
([host-service.md](host-service.md#the-hosts-links)).

A failure is one of four kinds: `network` (the other end could not be reached), `certificate` (the TLS handshake failed), `refused` (the other end
answered and refused the call) and `answer` (the other end answered with an error of its own).

Each service answers `GET /api/v1/links` with its links, and the console's Monitoring reads them from every server it manages:

- a link that has failed for an hour shows as a warning, with when it last worked;
- a link within a day of its deadline shows as an error, naming what stops then; the `signer` link, whose key lasts an hour, only within 20 minutes of
  its end, once the console missed a renewal:

```
policy (https://console.example.com:7802): secret reads, source reads and calls from peers stop at 2026-12-29 10:00:00Z, in 23 hours, unless it works before (last failure: network, No such host is known).
```

A person with the viewer role sees the kind of failure without its message.

## The console's management key

The console signs the token of each call it makes to a service with a key it makes in memory, its **management key**. The console never writes the
key anywhere. The signer signs the key's public half for one hour with the policy key, as `management-key/1`: the console's id, the key, when it
was signed and when it ends. The console asks for this with its own suite certificate, signing the request with that certificate's key, so a copy
of the console's volume does not get one. The signer refuses a certificate that is not the console's current one, or that it revoked.

The console asks for a new key 40 minutes after the last. Each token carries the signed key, and a service checks it:

- the policy key signed it, under the suite's root the service holds;
- it names the console that issued the token;
- its hour has not ended, with the suite's clock tolerance.

A token whose management key fails any check is refused as one of an unknown issuer. A console that took over a stolen copy of the console's
volume holds no management key, and one it held ends within the hour.

The console records its link to the signer for Monitoring as `signer`. When the signer cannot be reached, the console keeps using the key it holds
and asks again each minute. The link's deadline is the end of that key's hour, when the console's calls to the servers stop:

```
signer (the signer's container, through the host): the console's calls to the servers stop at 2026-12-29 10:00:00Z, in 50 minutes, unless it works before (last failure: network, Connection refused).
```

## When the console lost its key

The signer issues the console's own certificate once, while it holds no current certificate for a console. A console that lost the key of its
certificate (its secret store was lost, or set up again) cannot renew it, and the signer refuses it a new one. On the signer's machine, as root:

```
$ sudo dbdatakit signer revoke-console
The signer revoked spiffe://suite.example.com/console/console-7f3a. Restart the console: it is issued a new certificate, and the next policy lists the old one as revoked.
```

The command revokes only the console's certificates. The servers keep theirs, and they take the console's new certificate because the signer
issued it. Run it only when the console lost its key: a console still running with the revoked certificate gets no new management key,
so its calls to the servers stop within the hour.

## A restored console

The policy's number is never below the current time in seconds. A signer whose records were restored from a backup therefore signs above anything it
signed before. Each peer tells the console the number of the policy it holds when it fetches the policy, renews, or asks for a vault node's or reconciler's certificate, signed with the key of its
suite certificate (the call `held`, see "Renewal"). The signer keeps its own highest number in its records and takes a peer's number at or above it
only when:

- the peer's certificate chains to the suite's root through the signer's issuing key and is not one the signer revoked (it need not be in the
  records, since a certificate renewed after the backup is not);
- the proof is signed with that certificate's key for the call `held` and that number, within the clock tolerance, with a random value not used
  before;
- the number is at most an hour above the signer's time: the signer signed no number further ahead.

A number the console passes on without the peer's proof, or one far above the time, changes neither the next number nor the signer's mode. The signer
signs the policy as before, and the console raises an alert on Monitoring that says why it was not taken:

```
The signer did not take the policy number a peer holds: a peer says it holds policy number 9223372036854775000, more than 60 minutes above the signer's time (1798531200); the signer signed no such number.
```

When a trusted suite peer proves it holds a number at or above the signer's own, the signer knows its records were restored. It then refuses every
renewal until a person checks what was forgotten since the backup and runs `dbdatakit signer confirm-restore` on the signer's machine
(`dbdatakit-console trust confirm-restore` on a console run from a checkout with no host service, where the signer runs in the console's process;
under the host service that command refuses and says to run `dbdatakit signer ...` on the signer's machine).

## Every call between trusted suite peers

Every call from one trusted suite peer to another uses mutual TLS. Each side presents its suite certificate and checks the other's with the check above. One
library, `DbDataKit.Trust`, makes that check for every listener and every client.

A service's management listener presents its suite certificate once it has joined, and its own certificate before. It asks every caller for a
certificate and decides by the one it is given:

- **The console** calls with its certificate and a token for each call. The token names the person who acts and their roles, and carries the
  console's management key; the service checks the management key against the suite's root, then the token with it, and grants at most the role
  ceiling its signed policy lists for it ([A peer's role ceiling](#a-peers-role-ceiling)). A token is taken only from a connection that
  presented the console's certificate, so a token copied from the console cannot be used from anywhere else.
- **Another trusted suite peer** calls with its certificate and no token, and only in an area the policy gives its kind and group. A call the
  policy does not allow is answered `403` with the reason, which the caller's link health shows:

  ```
  the policy does not let runner group eu call the area data of gateway group main
  ```
- **A caller with no certificate** is refused.

Each service names the console's address only once, when it joins; it never keeps a list of the clients that may call it.

## A Runner group and a Gateway group

The console links each Gateway group with one Runner group. Over the link, the Runner group tells the Gateway group that a task wrote a dataset and
reads its lineage, and the link lets the Gateway group ask the Runner group to run a task. A Runner group may be linked with several Gateway groups;
a Gateway group has one Runner group, so each request it makes to run a task has one Runner group to go to.

A link is three things in the console's configuration repository, so every instance of both groups holds it and keeps it while the console is down:

- `gateways` in the Runner group's `runner.yaml` names the Gateway group and the management address of each of its instances, the first instance's
  first. The Runner sends a call to the group to the instance that answered its last call, and on to the next while one cannot be connected to
  ([install.md](install.md#joining-the-console)); the console writes the list again when an instance of the Gateway group joins or is forgotten, and a Runner group with a limited outbound list gets
  each instance on it ([Where the Runner connects](../DbDataRunner/README.md#where-the-runner-connects)):

  ```yaml
  gateways:
    - gateway/edge https://gateway.example.com:7822
    - gateway/edge https://gateway-2.example.com:7822
  ```

- `gateway/link.yaml` in the Gateway group's folder names the Runner group and its management address; a Gateway group with a limited outbound list
  gets that address on it, and loses it when the link moves or ends
  ([Where the Gateway connects](../DbDataGateway/README.md#where-the-gateway-connects)):

  ```yaml
  schema: gateway-link/1
  runners:
    - runner/eu https://runner.example.com:7840
  ```

- `trust-policy.yaml` has a rule for each direction:

  ```yaml
  rules:
    - { caller: runner/eu, call: gateway/edge, areas: [data, lineage] }
    - { caller: gateway/edge, call: runner/eu, areas: [runs] }
  ```

Each side calls the other with its own suite certificate, and takes only a certificate that names the group the entry names. The policy decides each
call. The rule for the Gateway group names the Runner's area for peers, `runs`, where the Gateway asks the Runner group to run a task
([A Gateway group asks its Runner group to run a task](#a-gateway-group-asks-its-runner-group-to-run-a-task)).

The console makes a default link once for each new group, after it has taken in the configuration folder of the group's first server, so the link is written
over them:

- A Gateway group joins for the first time: the console links it with the Runner group that joined first.
- A Runner group joins for the first time: the console links it with every Gateway group that has no Runner group yet.
- The policy names zones: the console links only groups that share a zone, so a Gateway group in a DMZ zone is not linked with a Runner group of the
  work zone until an administrator links them.
- An instance joins a group that is already linked: the instance reads the link from its group's folder, and the policy's rule names the group, so its
  calls are allowed at once. A group whose link an administrator removed is not linked again by default.

A group counts as new while its folder in the console's repository holds only the files the console copies into every Gateway's and Runner's folder
itself: the install's lifecycle (`lifecycles/default.yaml`) and the alert settings (`alerting/`). The console writes those before it takes in the
server's own files, so a new Gateway's folder already holds the lifecycle when its files arrive, and it is still linked.

An administrator links, moves and removes links on the Servers page, where the card "Links of Runner groups and gateway groups" lists each link and
each group with no partner. An agent uses the console's tools `server_link`, `server_unlink` and `server_link_list`. Linking a Gateway group that is
linked with another Runner group moves it: the old Runner group's entry and the old rules are removed in the same commit.

How a link ends:

- An administrator removes it: both groups' entries and the policy's rules for the pair go, and each side's next call is refused.
- An administrator removes the rules from the policy on the Trust policy screen: the entries stay, and the calls are refused.
- The console forgets a server: its group's links go with it, and its certificate is revoked, so its calls are refused even by a peer that still
  holds the old policy.

Monitoring warns, on the console's own rows, of each Gateway group with no Runner group and each Runner group with no Gateway group, and of each link
that is not whole: a side whose settings do not name the other, or no rule in the policy. Both groups keep running without a partner:

```
The Gateway group edge is linked with no Runner group, so it cannot ask one to run a task and no Runner group tells it of changed data. Link it with a Runner group on the Servers page.
```

## A Gateway group asks its Runner group to run a task

A person on a Gateway screen can start a task that runs on the linked Runner group, such as a "Re-send invoice" button on an app screen. The Gateway
never runs the task itself. It writes the request to its outbox, sends it to the Runner group, and waits up to 10 seconds for the run to end:

- The run ends within 10 seconds: the screen shows its outcome, or its failure in the Runner's words.
- The run takes longer: the Gateway answers with the request's id and where the run is (queued or running). The screen reads it again only when
  the person presses **Check again** in the open popup.
- The Runner group has not taken the request: it waits in the outbox, and the Gateway answers why it waits (the Runner group cannot be reached,
  the Gateway group is linked with none, the policy refuses the call, or the task is busy) and that the task runs once that is over.

The outbox is in the Gateway's state database, so a request survives a restart of the Gateway and any instance of the group sends it. A request
that cannot be delivered is sent again after 1, 2, 4 seconds and on, up to 30 seconds between tries, until the Runner group takes it. These
requests wait in the outbox:

- The Runner group does not answer, or answers that it is stopping or failing (`503`, `500`).
- The policy refuses the call (`403`), because the rule for the pair of groups is missing; the request waits until an administrator adds it.
- The task takes one run at a time and a run of it is queued or running (`409 busy`); the request is sent again after 2 seconds.

Any other answer also waits.

A request waits at most one hour. One the Runner group has not taken by then expires: it leaves the outbox without being sent, **Check again**
says the task was not run, and the Gateway's audit records `run-request.expired` with the task, the request's id and the person. A click made
while the Runner group was away for a day never starts the task when the group comes back; the person clicks again if it is still wanted.
The hour covers a restart or an upgrade of the Runner group. A longer wait would start a run hours after the click, when the person may have
done the work another way. A request the Runner group took within the hour is a queued run, and it runs whenever the Runner gets to it.

A Gateway group with a limited outbound list reaches its Runner group because the console writes the Runner group's address into that list when
it links them ([DbDataGateway README](../DbDataGateway/README.md#where-the-gateway-connects)); the host's egress sidecar applies the same list.

These requests end at once, with the Runner's reason, and are never sent again:

- The Runner group serves no such task (`404`).
- The task creates, alters or drops tables (`422`): such a task starts only from the console, after a person approves its statements.
- The request is malformed, or names an input that is the Runner's own, one that starts with `dbdatakit.` (`400`): a Gateway asks for neither a
  dry run nor a recorded run.

The Runner runs a request under the request's id, and queues it ahead of the scheduled runs, so the person waiting is served before work that waits
for nobody. A request delivered twice is the same run: the Gateway makes the id from its group, the person and the idempotency key the screen made
when the button's popup opened, so a click sent again runs nothing more. The run records the person the Gateway names, with what they clicked and
the Gateway beside them (`Ada Lovelace (through billing-portal 2, widget orders, link resend-invoice) (sent by gateway gw-1)`), and the Runner's audit records the request's id and the Gateway group (`requested_from: gateway group
edge`). The person is given no role on the Runner.

The Runner's routes in the area `runs`, which only a Gateway of a group the policy names calls, with its suite certificate and no token:

```
POST /api/v1/run-requests        {"id": "6f1c…", "task": "billing/prod/resend-invoice", "inputs": {"invoice": "4711"}, "on_behalf_of": "Ada Lovelace"}
     202 {"id": "6f1c…", "state": "queued"}
GET  /api/v1/run-requests/6f1c…  200 {"id": "6f1c…", "task": "billing/prod/resend-invoice", "state": "finished", "outcome": "succeeded", "succeeded": true, "finished_at": "…"}
```

A Gateway reads only its own group's requests. The console starts runs with its own route, as a person, and never through these.

## The console's own reads of a Runner

The console reads a Runner's run history and its quality checks as itself when nobody is signed in, such as the alert watcher, which reads the checks
every minute by default. It calls with its suite certificate and a token of its own, which names the console and holds the
viewer role. For these reads the console sends the token only for `GET` of the run history (`/api/v1/runs` and the routes under it) and of the quality checks
(`/api/v1/quality` and `/api/v1/quality/history`), and refuses any other call before the Runner is asked. The Runner's audit names the console as the
reader.

The console makes these other calls of a server as itself, with a token of the same kind:

- for its alerts, it reads a server's certificate (`/api/v1/certificate`), state backup and links;
- for the alerts a Runner or a Gateway sends itself, it reads the server's connection copies (`GET /api/v1/connection-copies`) with the viewer role
  and writes them (`PUT /api/v1/connection-copies/<name>`) with the administrator role, or the highest role the server lets this console grant if that
  is lower.

## The ODBC proxy

The ODBC proxy takes only callers that present a suite certificate. It reads a source for a caller only when the policy has a `read_source` rule for
the caller's kind and group, naming the source and, when the rule names one, the proxy's group. A refusal names the source and the caller's group:

```
The policy does not let runner group eu read the source erp through this proxy (proxy group windows).
```

A Runner's connection that reads through the proxy names the joined proxy and the source (`proxy: winsrv01`, `source: erp`). The Runner finds the
proxy's address, group and instance in the published policy, and takes only a certificate that names that proxy: its kind, its group and its
instance ([odbc-proxy.md](odbc-proxy.md#how-the-runner-finds-the-proxy)). A proxy that joins publishes the policy again, so the services learn of it at
once. The list is part of the signed policy, so only the policy key can change where a Runner connects. Every service sees
every proxy's name and address; that lets it read nothing, since what a service may read is set by the `read_source` rules alone.

A Gateway's model names the joined proxy the same way, in its Analysis Services connection: `proxy=winsrv01;source=erp`. The Gateway finds the
proxy in the published policy and takes only a certificate that names that proxy
([odbc-proxy.md](odbc-proxy.md#analysis-services-through-the-proxy)).

## People

A person is not a trusted suite peer and holds no suite certificate. A person works through the console, which calls each service as that person
with its own certificate; a service's command line acts only on that service's own data directory, on its machine.

### The certificate a person's client sees

A listener a person reaches serves the certificate an administrator bound to it. When none is bound, it serves the certificate generated for that
service. Suite certificates are never served there, because browsers and BI tools do not trust the suite's root.

For a Gateway group, the generated certificate is one certificate that every instance of the group shares, kept in the group's state. A person
opens `https://sales.example.com/apps/` and a BI tool connects to `sales.example.com:7821`. Whichever instance of the group `sales` answers, the
client sees the same certificate, so it is trusted once. The Gateway's host-name list binds a certificate to a name
([serving-layer.md](serving-layer.md#host-names)). The Gateway's management listener is not reached by people; it serves the instance's suite
certificate.

The rule is the same on Linux and on Windows. On Windows the host's front serves people's ports, as the container platform's port forwarding does
on Linux: the client checks the certificate the front serves, which is the one bound to the name, or the one generated
([host-service.md](host-service.md#the-windows-front)). The front's hop to the service in the keeper's VM is checked no more than the hop through
port forwarding on Linux. Calls between trusted suite peers pass through the front unopened.

## Planned changes

- **In progress**: The signer keeps its own list of approvers and asks a second administrator to approve a change that widens access. A
  sensitive action on the console needs a fresh passkey sign-in. The console's setup does not finish until the root is exported, and the console's
  `trust export-root`, `trust replace-keys` and `trust confirm-restore` go, leaving the host's `dbdatakit signer` commands.
