# How the suite's members trust each other

A **member** is a program that has joined the suite and holds a suite certificate: each instance of the console, a Gateway, a Runner or the
Workspace, the host service on each machine, the ODBC proxy, an OpenBao node and the copy task between vault zones. People and their command lines
are not members: they sign in with their own token.

The suite has its own certificate authority. It issues each member a certificate when the member joins, and renews it before it ends. One policy,
written in the console's configuration repository and signed by the authority, says what each member may do on another. Each member keeps a copy of
the policy and decides by it, so the rules hold while the console is down.

## The suite's authority

The console opens the suite's authority when it first starts. It makes three keys, all ECDSA P-256:

- **The root**, valid ten years. It signs only the two keys below. Its certificate is the one trust anchor every member keeps, and its SHA-256
  fingerprint is what a join command pins.
- **The issuing key**, which signs members' certificates.
- **The policy key**, which signs the published policy.

The console keeps the keys in its secret store. Export the root as soon as the console is set up, so it is kept off the console's volume:

```
$ echo 'a passphrase of twelve characters or more' | dbdatakit-console trust export-root /secure/suite-root.sealed
The suite's root is sealed in /secure/suite-root.sealed and no longer on this console. Keep the file and its passphrase apart, off this machine.
```

Keep the sealed file and its passphrase apart, off the console's machine. The console then holds only the issuing and policy keys.

When the console's issuing or policy key may have been stolen, make new ones from the sealed root:

```
$ echo '<passphrase>' | dbdatakit-console trust replace-keys /secure/suite-root.sealed
The issuing key and the policy key are new. Start the console again: it publishes the policy, and each member renews its certificate at its next check.
```

Members keep their certificates: each renews at its next check, because the policy the console publishes next lists only the new issuing key. A lost
root means every member joins again.

`dbdatakit-console trust status` shows the root's fingerprint, whether the console still holds the root, the policy's number, and the certificates
issued and revoked.

## A member's certificate

A member's certificate is valid 30 days. It names the member as a URI, `dbdatakit:<kind>:<group>:<instance>`:

- `dbdatakit:runner:eu:runner-1`: the Runner `runner-1` of the group `eu`.
- `dbdatakit:console::console-1`: a console, which has no group.
- `dbdatakit:host::m-4f2c`: the host service of a machine.

The kinds are `console`, `gateway`, `runner`, `workspace`, `proxy`, `host`, `vault` (an OpenBao node, whose group is its zone) and `sync` (the copy
task between vault zones). Group and instance names use letters, digits, `.`, `_` and `-`.

The certificate also carries:

- the member's DNS names and addresses, so its listeners can serve it;
- client and server use, so the member presents the same certificate when it calls and when it is called;
- the role ceiling of the join token it joined with, as a second URI: `dbdatakit-ceiling:admin,operator`.

Every fact the certificate carries is a standard field: the policy key's certificate is marked by the URI `dbdatakit-policy:key`, not by a key use of
its own. A private object id under the UUID arc has a number wider than 32 bits, which Windows cannot read, and a certificate holding one cannot be
used there.

Its start is backdated by five minutes, the one clock tolerance every check uses, so a member whose clock is a little behind accepts a certificate
issued a moment ago.

What a certificate says comes from the join token the console made: its kind, group, ceiling and names. A member cannot ask for another kind or group.

## Joining

The console prints the command that joins a server or a machine. It names the console's listener for members and the root's fingerprint:

```
$ dbdatakit-console setup invite runner --group eu --url https://console.example.com:7800
dbdatakit-runner pair --host https://console.example.com:7802 --token k7d2mq4x5vbn6r3ta2wq4zj7pa --suite-root sha256:3f0c...
```

A machine's host service joins the same way, with `sudo dbdatakit join --console https://console.example.com:7802 --token ... --suite-root sha256:...`.

The joining member makes its own key, which never leaves it, and sends a certificate request with the join. The console issues the certificate and
answers it with the join. A renewed console certificate never breaks a join, because the command pins the root.

TLS never sends the root itself, so the joining member first reads the root from `GET /api/v1/trust/root` on the console's listener for members.
It keeps the root only when its fingerprint is the one in the command. Every call after that, the join included, takes only a console certificate
that chains to that root. When the address answers with another root, nothing is sent, and the error names both fingerprints:

```
https://console.example.com:7802 gave the suite's root sha256:9a1e..., which is not the root the command named (sha256:3f0c...), so nothing was sent.
```

## The console's listener for members

Members reach the console on a listener of their own, port 7802 by default (`--members-listen https://0.0.0.0:7802`). People use the console's web
address, 7800 by default. The routes of joining, reading the root, renewing and fetching the policy answer on the listener for members only; on the
web address they are not found.

The listener presents the console's own suite certificate. On a machine whose host service publishes the console, the host publishes 7800 and 7802.

## The policy

The policy is the file `trust-policy.yaml` in the console's configuration repository, format `trust-policy/1`. It says what each member may do on
another:

```yaml
schema: trust-policy/1
stale_days: 7
zones:
  - name: work
    groups: [runner/eu, gateway/main, proxy/windows]
    secrets: [connections/erp/*]
    copy_to: []
rules:
  - caller: runner/eu        # the Runners of the group eu
    call: gateway/main       # may call the Gateways of the group main
    areas: [flight]          # on their Flight listener only
  - caller: runner/eu
    read_source: erp         # may read the source erp
    proxy: proxy/windows     # through the proxies of the group windows
  - caller: gateway          # every Gateway
    read_secrets: [connections/erp/*]
```

What the policy allows:

- A member may do only what a rule allows. The console may call every member, because it manages them. Every member may call the console, to renew
  its certificate and fetch the policy.
- `caller`, `call` and `proxy` name a kind and a group: `runner/eu`, `gateway` or `gateway/*` (any group).
- A rule does one thing: calls a service (`call`, with `areas` or every area), reads a source through an ODBC proxy (`read_source`, with `proxy`
  or any proxy), or reads secrets (`read_secrets`, paths with a trailing `*` for every path that starts so).
- Each zone names the groups that belong to it, the secrets its vault holds and the zones it may copy secrets to. When the policy names zones, a
  rule that reads a secret or a source grants only what a zone of the caller's group holds. A rule outside the group's zones is refused when the
  policy is read, naming its line.
- `stale_days` is the staleness ceiling below, from 1 to 30 days, 7 when it is not set.

A file that cannot be read is refused, naming the file, the line and what is wrong. The console keeps publishing the last policy it could read.

The console publishes the policy to every member as `published-policy/1`, signed with the policy key. The published policy also carries:

- a number, which grows whenever what the policy says changes;
- its issue time and the time of the next update, one hour later;
- the revocation list;
- the serial, kind and group of every certificate the console issued;
- the issuing keys in use;
- the console's token key.

A member refuses a policy that the suite's policy key did not sign, naming where it came from, and a policy with a lower number than the one it holds.

The console signs the policy again every hour even when nothing changed: the same number, a new issue time. It pushes the policy to every server it
manages at once when the policy changes, and every hour. A member also fetches it when it has held its copy for an hour.

Every policy change that lets a member read a secret or a source it could not read before raises an alert on Monitoring, and so does every member
that joins.

## Revocation

Forgetting an instance or a machine on the console revokes every certificate issued for it. The console publishes the revocation list with the next
policy, at once. Each member refuses a revoked certificate. A member that cannot reach the console accepts a revoked certificate until it hears of
the revocation, and at most until the certificate ends. The console refuses to renew a revoked certificate.

A member also refuses a certificate that is not on the console's list of issued certificates. A certificate made with a copy of the issuing key,
outside the console, shows on every peer as a refusal.

## On each member

Each member keeps its trust in the folder `trust/` of its volume:

| File | What it holds |
| --- | --- |
| `authority.pem` | the suite's root |
| `issuing.pem` | the issuing key's certificate it was issued under |
| `certificate.pem` | its own certificate |
| `policy.json` | the published policy it holds |
| `console.txt` | the address of the console's listener for members |

The key of its certificate is in the member's secret store. A host service keeps its key in `host-keys/suite/key.pem`.

A member checks every peer's certificate the same way: it chains to the suite's root through a listed issuing key, it is valid now, it is for client
and server use, it names one member, it is not revoked, it is on the list of issued certificates, and it names the kind and group the caller
expected. A call to another member names exactly one kind and group, and the check refuses a server of the right kind in another group.

Every ten minutes the member checks its trust:

- When its policy is an hour old or older, it fetches the policy.
- When its certificate is two thirds through its life, or the policy no longer lists the issuing key it was issued under, it renews it.

What a member does when it has gone without a fresh policy:

- More than a day: it serves, and its link health warns on Monitoring.
- More than the staleness ceiling (`stale_days`, 7 by default): it refuses secret reads, source reads and calls from every peer but the console,
  until it has a newer policy. A policy the console pushes is still taken. So a member cut off from the console cannot honour a removed rule for ever.
- No policy at all: it refuses every call from a peer but the console.

## Renewal

A member renews its certificate on the console's listener for members, with its current certificate in the TLS handshake. The renewal also carries
a proof: the new key's certificate request, a random value and the time, signed with the member's current key. The console takes each random value
once, and only within the clock tolerance, so a recorded renewal cannot be replayed.

The console refuses a renewal:

- from a certificate it revoked, or one it did not issue;
- without the proof, or with a proof signed by another key;
- while it is waiting for a person to confirm a restore (below).

## A restored console

The policy's number is never below the current time in seconds. A console restored from a backup therefore publishes above anything it published
before. When a member holds a higher number than the console's own, the console knows it was restored. It then refuses every renewal until a person
checks what was forgotten since the backup and runs `dbdatakit-console trust confirm-restore`.

## Every call between members

Every call from one member to another uses mutual TLS. Each side presents its suite certificate and checks the other's with the check above. One
library, `DbDataKit.Trust`, makes that check for every listener and every client.

## Planned changes

- **In progress**: The keys that make the suite's trust move into a member of their own, the signer, in its own container reached only from the
  console's container. The signer issues and signs by its own rules, keeps its own list of approvers, and asks a second administrator to approve a
  change that widens access. A sensitive action on the console needs a fresh passkey sign-in. Until then the console holds the issuing and policy keys.
- **In progress**: The calls between members move to the standard above. Today the console still calls a server with its per-call token over the
  server's pinned certificate, a Runner still pairs with a Gateway by code, and the ODBC proxy still takes a grant. When the move is done, those
  schemes are removed, and the console's policy screen edits the policy.
- **Planned**: Each member is sent only its zones' part of the policy: the rules, issued certificates and secret names of the zones it belongs to.
- **Planned**: The staleness ceiling can be set per group, and a signed policy can be imported from a file on a member that cannot reach the console.
