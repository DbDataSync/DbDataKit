# Secrets in a vault

A connection can read a secret from a vault instead of from the service's own store. The secret is written in the connection's file as a
reference that names a vault connection and the secret's place in that vault, and the service reads the value from the vault when it needs it.
The suite reads three kinds of vault:

- **OpenBao.**
- **HashiCorp Vault**, which speaks the same API as OpenBao. The suite reads a vault your organisation already runs; it never ships HashiCorp's programs.
- **Azure Key Vault.**

## The vault reference

A secret in a vault is written `vault:<connection>/<path>[@<version>][#<field>]`:

```yaml
# connections/crm.yml, sent by the console to the Runners that call the API
schema: connection/2
kind: http
name: crm
endpoint: https://crm.example.com/api
sign_in:
  method: api_key
  key_secret: vault:corp/apis/crm#key
```

- `<connection>` is the name of a vault connection (below).
- `<path>` is where the secret is in the vault. In OpenBao and HashiCorp Vault it is the secret's path in the key-value engine (`apis/crm`,
  `db/orders`). In Azure Key Vault it is the secret's name (`orders-password`).
- `@<version>` reads one version of the secret and no other: a number in OpenBao and HashiCorp Vault (`vault:corp/db/orders@3#password`), the
  version's id in Azure Key Vault (`vault:cloud/orders-password@0123abcd`). Left out, the newest version is read. A copy written into another
  vault is read at the version that was written, so a change made in the target vault by hand is not picked up.
- `#<field>` is one field of an OpenBao or HashiCorp Vault secret, such as `#password`. A secret that has one field can leave it out. An Azure Key
  Vault secret has one value, so its reference has no field (or `#value`).

A reference can stand wherever the file takes a secret reference: a login's `password_secret`, a sign-in's `key_secret`, a password inside a
connection string (`Password=vault:corp/db/erp#password`).

The reference holds names only. A path is letters, digits, `.`, `_` and `-` in segments separated by `/`; a `..` segment is refused. A version
is letters and digits.

## A vault connection

A vault connection is a `connection/2` file of kind `openbao`, `hashicorp-vault` or `azure-key-vault`. Its `endpoint` is the vault's address,
`sign_in` says how a DbDataKit service signs in to the vault, and the optional `vault:` section says the rest:

```yaml
schema: connection/2
kind: openbao
name: corp
endpoint: https://vault.example.com:8200
vault:
  zone: main           # the zone whose nodes answer at the address
  mount: secret        # the key-value engine (version 2) the paths are in; secret when left out
  cache: 5m            # how long a value read is kept in memory
sign_in:
  method: client_certificate   # the service's own suite certificate
```

No vault connection holds a secret. Each service signs in as itself: with its suite certificate in OpenBao and HashiCorp Vault, and with the managed
identity of the Azure machine it runs on in Azure Key Vault. A file that names a vault token, an AppRole secret id or an application's client secret
is refused, so no such secret is kept on a machine or sent to a Runner.

The rules the loader checks:

- The address is https. Plain http is taken only on the machine's loopback address (`http://127.0.0.1:8200`).
- `openbao` signs in with `client_certificate` and names its `zone`. `hashicorp-vault` signs in with `client_certificate`. `azure-key-vault` signs in
  with `integrated`.
- `client_certificate` on a vault connection names no certificate file or secret: the certificate is the service's own.
- `mount`, `namespace`, `auth_mount` and `role` belong to OpenBao and HashiCorp Vault; `zone` belongs to OpenBao.

## A zone's vault

Each DbDataKit security zone keeps its secrets in one vault. The zone names it under `vault:` in the trust policy, `trust-policy.yaml` in the
console's configuration repository ([suite-trust.md](suite-trust.md#the-policy)):

```yaml
schema: trust-policy/1
zones:
  - name: work
    groups: [runner/eu, proxy/windows]
    secrets: [connections/erp/*]
    vault:
      provider: openbao
      nodes:
        - machine: runner-1.example.com
        - machine: runner-2.example.com
        - machine: runner-3.example.com
        - machine: report-1.example.com
          voter: false
  - name: cloud
    groups: [gateway/azure]
    secrets: [connections/web/*]
    vault:
      provider: azure-key-vault
```

`provider` says who runs the vault:

- `openbao`, the default: an OpenBao cluster the suite runs. `nodes` names the machines whose host service runs one of its nodes, by the name the
  machine's join token named (the console's own machine: its full host name). The host's certificate names that machine, spelled as the token spells
  it; a host that joins under another name is refused ([suite-trust.md](suite-trust.md#a-machines-name)). The machine's name is also the node's name in its cluster.
- `hashicorp-vault` or `azure-key-vault`: a vault your organisation runs. Such a zone names no nodes. The services of the zone read it through
  their vault connections ([A vault connection](#a-vault-connection)).

What an OpenBao zone runs: a node on each machine its `nodes` names, and nowhere else, the console's own machine included. The voters are one,
three or five: Raft accepts writes while a majority of the voters is up, so three survive one lost machine and five survive two. A node marked
`voter: false` keeps a copy and answers reads, and does not vote.

A policy that names no zones at all has one zone, `main`, which holds every secret. It names that zone's vault at its top, in the same form:

```yaml
schema: trust-policy/1
vault:
  nodes:
    - machine: console-1.example.com
rules:
  - caller: runner/eu
    read_secrets: [connections/erp/*]
```

Setup writes this `vault:` when the host of the console's machine first joins: the host makes its own join token with
`dbdatakit-console setup invite host --machine <its name> --vault-node`, and the console adds the machine to `trust-policy.yaml` when the policy
names no zones and no vault yet. It prints `The trust policy names console-1.example.com as the machine of the OpenBao node of zone 'main'.` A
policy that names zones, or a vault for `main` already, is left as it is. Until the policy names a machine, no node runs and the zone's secrets
cannot be read; the Trust policy screen marks the zone so. A console that runs with no host service has no node.

The signer issues a node's certificate, the zone's reconciler's and the seal key only to the host of a machine the policy it signed last names, and
revokes them once a policy no longer names the machine, for zone `main` as for every other. Which machine is the console's never enters it: the
policy says where each node runs, so a console that was taken over cannot place a node anywhere without changing the policy, and a change that adds
a node is one the signer names as widening.

The host service of each machine reads the policy and runs the node the policy places on its machine, with the zone's other machines as its peers
([host-service.md](host-service.md#the-vault-node)). A machine that holds a node and runs no service joins the console with a token that names no
service. The console's own machine joins under its full host name, which `dbdatakit host list` shows. A machine the policy takes a node off has its
node removed from the cluster ([A node that leaves the zone](#a-node-that-leaves-the-zone)).

Choose a node on each of three machines when the zone's secrets must stay readable while one machine is down. A zone's secrets are only on its
own nodes: the clusters of two zones never copy from each other. For example, a Gateway in a DMZ belongs to a zone of its own, and the work zone's
logins are never on its machine.

The policy is refused when it is saved, with the line, when:

- a zone has another number of voters: `the zone 'work' has 2 voting nodes; a cluster has one, three or five, so that a majority stays up (mark the
  others 'voter: false')`;
- a zone names no `vault:`, or an `openbao` vault names no `nodes`: `the zone 'work' names no vault; name the machines of its OpenBao nodes under
  'vault: nodes'`, or `the zone 'work' keeps its secrets in openbao and names no node`;
- the policy names zones and a `vault:` at its top: with zones, each zone names its own;
- a machine holds nodes of two zones: a machine's host runs one node;
- a zone of `hashicorp-vault` or `azure-key-vault` names nodes;
- a machine is not a DNS name or an IPv4 address.

A new node or another provider is a change that widens the policy: the signer names it, and Monitoring raises an alert that the policy now lets
"the machine runner-4.example.com hold a vault node of the zone work".

The console's Trust policy screen, under Servers, lists each zone with its provider and its nodes. A node whose machine has not joined the console
is marked, since its host cannot run the node until the machine joins. An agent reads the same list with the tool `zone_list`.

On the gateway network ([host-service.md](host-service.md#the-gateway-network)), the console gives the host of its machine the Runner's outbound
list with port 8200 of each node of the Runner group's zones added. A node on the machine the console's address names is that machine, which the Runner reaches at
`https://host.internal:8200`:

```
{"api":2,"call":"outbound","service":"runner","entries":["https://api.example.com","https://runner-2.example.com:8200","https://host.internal:8200"]}
```

The nodes of a zone reach each other on ports 8200 and 8201. Open both between the machines of a zone, and 8200 from the machines of the zone's
services.

### A node that leaves the zone

When the policy no longer places a node on a machine, that machine's host removes the node's container at its next look and keeps its volume. The
zone's reconciler on another machine of the zone then removes the node from the Raft cluster (`sys/storage/raft/remove-peer`) at its next pass
([The zone's rules](#the-zones-rules)), so the machine that left is no longer a voter and takes no part in the cluster's majority. It removes only
from a part of the policy inside its staleness ceiling that places its own machine, and only the nodes that part no longer places: a node the policy
still places stays in the cluster however long it is down. For example, a zone of `runner-1.example.com`, `runner-2.example.com` and
`runner-3.example.com` loses `runner-3.example.com` from the policy; the next pass on `runner-1.example.com` removes `runner-3.example.com`, and the
log says so:

```
warn: DbDataKit.Host.HostVaultReconciler[0] The host removed the node runner-3.example.com from the OpenBao cluster of the zone work: policy number 43 no longer places it there.
```

A removal is committed by a majority of the voters left after it, so a node removed while another voter is down can leave a cluster that never
reaches a majority again. Before it removes anything, the reconciler counts which nodes answer: the leader's autopilot calls the node healthy, the
node answers the reconciler at its own address on port 8200, unsealed, with its node certificate, and within 5 seconds the node has applied the
Raft log as far as the reconciler's own node knows it committed (`sys/leader`). The autopilot alone still calls a node healthy for some seconds
after it stopped, and a node that was just started again answers before the leader's log reaches it. Removing a voter then can leave the leader
without a majority, and it would step down. The reconciler removes the nodes that do not answer first, and holds back a removal when fewer than a
majority of the voters left after it answer; the pass stops there and the next pass tries again. For example, the policy takes
`runner-2.example.com` and `runner-3.example.com` out of the zone, and the host of `runner-3.example.com` has already removed its node: the pass removes
`runner-3.example.com` first, while `runner-1.example.com` and `runner-2.example.com` still make a majority, then `runner-2.example.com`. If instead
`runner-2.example.com` stays in the policy but is restarting, the pass keeps `runner-3.example.com`, since `runner-1.example.com` alone is not a
majority of the two voters left, and the log says so:

```
warn: DbDataKit.Host.HostVaultReconciler[0] The host keeps the node runner-3.example.com in the OpenBao cluster of the zone work for now: policy number 44 no longer places it there, but 1 of the 2 voters left after its removal answer and are up to date (runner-1.example.com), which is no majority. The next pass tries again.
```

When a change takes two of three voters out at once and both their nodes stop before a pass runs, the cluster has no majority, cannot remove them
and takes no writes. Start one of the removed nodes again (place its machine back in the zone) until the reconciler has removed them, or restore a
snapshot ([Snapshots of the cluster](#snapshots-of-the-cluster)).

A removed node does not rejoin on the data it kept. To place its machine in the zone again, remove the node's volume first
(`docker volume rm dbdatakit-vault`); the host then makes a new node, which joins the cluster and copies its data. The kept volume matters only for a
zone whose one node was taken off the machine, where nothing else holds its secrets: leave that volume until the secrets are elsewhere.

### The node's certificate

Each OpenBao node presents a suite certificate of the kind `vault`, which names its zone and its machine:
`spiffe://suite.example.com/vault/work/runner-2.example.com`. The zone's services check it before they sign in ([OpenBao](#openbao)), and the nodes check each
other's when they join.

The host of the node's machine asks the console for it, with its own suite certificate:

1. The host makes a new key, and signs the request with the key of its own certificate.
2. The console finds the zone whose node the policy places on the machine the host's certificate names.
3. The signer checks the same against the policy it signed last, and issues the certificate for the machine's name. It takes the machine from the
   host's certificate and the placement from the policy alone.

The host keeps the certificate in its key folder with the key wrapped under its master key (`vault-node.json`). It asks for a new one two thirds
of the way through the certificate's 30 days, and at once when the policy moves the machine to another zone. It writes a new certificate into the
running node, which reads it again with no restart.

A refused request is in the host's log with the console's reason, and the host asks again after 10 minutes:

```
warn: DbDataKit.Host.HostVaultCertificate[0] The host could not get a certificate for its vault node spiffe://suite.example.com/vault/work/runner-2.example.com: The console at https://console.example.com:7802 refused: the trust policy places no zone's OpenBao node on the machine runner-2.example.com
```

When the signer signs a policy that no longer places a node on a machine, it revokes that node's certificate, and forgetting a machine's host
revokes the certificate of its node. From the next policy on, two checks refuse a revoked certificate:

- A service of the zone checks the node's certificate against the revocation list of the policy it holds each time it connects to read a secret,
  and does not sign in to a revoked node.
- The cluster's certificate sign-in (`auth/cert`) refuses a revoked certificate at every role, once a host of the zone has written the policy's
  revocation list into the cluster ([The zone's rules](#the-zones-rules)). This list is checked only at that sign-in.

### The seal key

A zone's OpenBao nodes share one seal key, with which each node unseals itself at its start (OpenBao's static seal), so no person types a key
after a restart. Each host keeps it in its key folder, wrapped under its master key (`vault-seal.json`). No one else keeps it: the signer makes it
and keeps only that it did, and the console carries it only sealed for one host. A host that loses it gets it again from a host of the cluster.

The signer makes the key for the host of the cluster's first node: the zone's first node with a vote.

1. The host makes a P-256 key for the request, and signs a request naming the zone, its node and that key's public half with the key of its suite
   certificate.
2. The console checks that the policy places the zone's node on the host's machine, and passes the request to the signer.
3. The signer checks the same against the policy it signed last, makes a key of 32 random bytes, and seals it for the request's key (ECDH with a
   key of its own made for this answer, then AES-256-GCM). It records that it gave the zone's key, to which machine and when.
4. The host opens it with its request key and keeps it.

Until the cluster is set up, the first node's host that asks again gets a new key, so an answer lost on its way does not leave the cluster without
one. A policy that no longer runs the zone's cluster ends the record: a zone named again starts a new cluster with a new key.

Every other host gets the key from a host of the cluster, through the console:

1. The host signs a request in the same way, and the console keeps it in memory for an hour. The host asks again at each of its looks with the
   same request key and a new signature, which carries the time it was made.
2. Each host that keeps the key asks the console for the requests of its zone at each of its looks. It checks each one itself: the requesting
   host's certificate chains to the suite's root, is not revoked, names exactly one machine, the node the request names, which the policy it
   holds places a node of the zone on, and the request is signed with that certificate's key for a seal key's request within the last hour (with
   the suite's clock tolerance). It then seals the key for the request's key and
   gives it to the console. A host that joined with a token made for `m9.example.com` holds a certificate for `m9.example.com`, so its request for
   the key of the node `m2.example.com` is not answered.
3. The requesting host takes the sealed key at its next look and keeps it.

A request that fails one of those checks is not answered, and the giving host's log says why:

```
warn: DbDataKit.Host.HostVaultSealKey[0] The host did not give the seal key of the zone work for a request that waits at the console: the policy this host holds places no node of the zone 'work' on the machine m9.example.com of dbdatakit:host::h-9
```

The console sees only sealed keys, and cannot change a request's key without the requesting host's signature failing, nor hand a host a request
it kept from more than an hour ago. A new host's node starts
once the host keeps the seal key and the node's certificate; until then its log says which it waits for.

### Setting up the cluster

A new OpenBao cluster is empty until someone initialises it: OpenBao's `sys/init` answers once with a root token, which may do anything in the
cluster, and a recovery key, with which a person can later make a new root token. The host of the zone's first node does it, with no person, at
the first look after its node answers:

1. It calls `PUT /v1/sys/init` on the node's API address over TLS, checking that the node presents the certificate of the zone's node on its
   machine and presenting that certificate itself, and asks for one recovery key.
2. It keeps the recovery key in its key folder, wrapped under its master key (`vault-recovery.json`), before it does anything else.
3. With the root token, which stays in the host's memory and is never written, an argument or an environment variable, it mounts the key-value
   engine (version 2) that holds the zone's secrets at `secret`, and turns on OpenBao's certificate sign-in (`auth/cert`) with two roles, each with a policy of the same name
   ([What a node may do when it signs in](#what-a-node-may-do-when-it-signs-in)):
   - `dbdatakit-nodes`: a client certificate made with the suite's issuing key whose suite name is a node of the zone (`spiffe://suite.example.com/vault/work/*`)
     signs in, for an hour at most.
   - `dbdatakit-reconciler`: a client certificate made with the suite's issuing key whose suite name is a reconciler of the zone
     (`spiffe://suite.example.com/reconciler/work/*`) signs in, for an hour at most.

   Each role names the issuing key the node's own certificate was made with, not the root, so a certificate made with an issuing key that was
   replaced signs in at no role ([When the suite's keys are replaced](#when-the-suites-keys-are-replaced)).
4. It revokes the root token (`auth/token/revoke-self`), and keeps the cluster's id, which `GET /v1/sys/seal-status` answers without a sign-in, in
   `vault-recovery.json` beside the recovery key.
5. It tells the signer, through the console (`POST /api/v1/trust/vault/seal/set-up`), that the zone's cluster is set up, with the cluster's id,
   signed with the key of its suite certificate. The signer keeps the id, and only the host of the zone's first node can report it. From then on
   the signer makes no second seal key for the zone, and a host that lost its key gets it from a host of the cluster.

Only the host can make the first call. The node always asks its caller for a certificate issued under the suite's root
(`tls_require_and_verify_client_cert`), and refuses any other caller at the TLS handshake, before OpenBao reads the call. A program on the network
that holds no suite certificate therefore cannot initialise a new cluster before its host does, and cannot reach any other call of the API either.
The host presents its node's certificate, the other nodes theirs when they join, and the zone's services their own when they sign in to read a
secret, so the node asks for one after the set-up and after a restart too. Fewer programs can then disturb a node, and its configuration never
changes: the host keeps no record of whether the node should be open, no node restarts when the set-up finishes, and a restart cannot leave a
node open by mistake. The certificate does not stop a program that holds one, such as a Runner or a Gateway of any zone: it can still initialise
an empty node first, or start or cancel a `generate-root` attempt ([A cluster someone else initialised](#a-cluster-someone-else-initialised)).

A person therefore works on a node from inside its container, with the shell shown below. On a machine where the host runs in the keeper's VM,
that means a shell inside the VM over SSH. A tool on another machine cannot call a node, because no command hands a person or an outside tool a
suite certificate: `curl https://runner-1.example.com:8200/v1/sys/health` from an administrator's laptop fails with a TLS error, and so do a
backup job that takes its own snapshot, a metrics scraper and a load balancer's health check. `dbdatakit status` on the machine reads the
cluster's health, and the host takes the cluster's snapshots ([Snapshots of the cluster](#snapshots-of-the-cluster)).

A set-up that fails is in the host's log and is tried again a minute later, from the step where it stopped. The first try often fails: it comes
as soon as the node has its files, before OpenBao's server answers on its address. Once the set-up finishes, the host looks at the cluster at
once ([The cluster's health in Monitoring](#the-clusters-health-in-monitoring)), so its health and its first snapshot are there a few seconds
later rather than at the watch's next look.

The other nodes join the first one with their own certificates and unseal themselves with the seal key; nothing more is done on their machines.

The recovery key stays in the first node's host's key folder until the suite's key backup exists; nothing yet copies it off the machine. A person
who needs a root token makes one from it with OpenBao's own `generate-root` calls. The console never sees the root token or the recovery key.
The host itself uses it, with no person present, only to finish a set-up that stopped half way (below) and to rewrite the cluster's own roles
when they name a replaced issuing key ([When the suite's keys are replaced](#when-the-suites-keys-are-replaced)).

When the host stops between the initialisation and the revocation, its next look finds the cluster initialised with its recovery key kept and not
yet set up: it makes a new root token from the recovery key (`sys/generate-root`), finishes the steps, and revokes that token, whether the
steps worked or not; a revocation that fails is logged as an error, since a root token has no time limit. For this, and so the first node's
host can rewrite the cluster's own roles after a restore, each node's listener allows `sys/generate-root` without a token
(`disable_unauthed_generate_root_endpoints = false`); a caller still needs a suite certificate to reach the listener and the recovery key to
finish one. A host stopped half way whose node's volume is new finds a cluster that is
not initialised and initialises it again, replacing the recovery key it kept. Once the set-up has finished, the host never initialises its node
again by itself ([A node that lost its cluster](#a-node-that-lost-its-cluster)).

A person calls the node's API from a shell in the node's container, where `bao` presents the node's certificate. On the first node's machine,
with the machine's name in `BAO_TLS_SERVER_NAME`:

```
docker exec -it -e BAO_ADDR=https://127.0.0.1:8200 -e BAO_TLS_SERVER_NAME=runner-1.example.com \
  -e BAO_CACERT=/run/dbdatakit-vault/authority.pem -e BAO_CLIENT_CERT=/run/dbdatakit-vault/node.pem \
  -e BAO_CLIENT_KEY=/run/dbdatakit-vault/node.key dbdatakit-vault sh
```

A host in the keeper's VM runs its containers inside the VM: open the shell there, over SSH as the user `core`, with a key given when the VM was
made (`dbdatakit vm create --ignition`, [vm-keeper.md](vm-keeper.md)); `dbdatakit vm status` prints the VM's address. A VM made without a key
offers no shell, and is made again with one.

To make a root token from the recovery key in that shell, call `sys/generate-root` with `bao write`. OpenBao's own `bao operator generate-root`
asks another path, `sys/generate-root-token`, which the node refuses without a token. The token comes back encoded with the attempt's one-time
password, and the last lines decode it:

```
bao write -f sys/generate-root/attempt                                     # prints nonce and otp
bao write -field=encoded_token sys/generate-root/update nonce=<nonce> key=-  # the recovery key in base64, typed on standard input
e=<encoded_token>; o=<otp>; e=$(printf '%s' "$e" | tr '_-' '/+'); while [ $(( ${#e} % 4 )) -ne 0 ]; do e="$e="; done
printf '%s' "$e" | base64 -d | od -An -v -tu1 > /tmp/e; printf '%s' "$o" | od -An -v -tu1 > /tmp/o
awk 'NR==FNR{for(i=1;i<=NF;i++)k[n++]=$i;next}{for(i=1;i<=NF;i++)printf "%c",xor($i,k[m++])}END{print ""}' /tmp/o /tmp/e; rm /tmp/e /tmp/o
```

No command hands a person the recovery key yet: it stays wrapped under the master key of the first node's host until the suite's key backup
exists. Revoke a root token as soon as the work is done (`bao token revoke -self`).

### A cluster someone else initialised

The host of the zone's first node may find its node's cluster initialised while it keeps no recovery key and its own set-up never ran. That is right when another host set the
cluster up: the policy made another machine the zone's first, or the host's key folder was made again after the set-up. The signer records each
set-up (step 5 above), so the host asks it, through the console (`POST /api/v1/trust/vault/seal/state`):

- The signer records a set-up of the cluster the node holds (the same id): the host leaves the cluster as it is and uses it.
- The signer records a set-up of another cluster: someone initialised the node again after the set-up. The host refuses it, as for a node that
  lost its cluster ([A node that lost its cluster](#a-node-that-lost-its-cluster)).
- The signer records none: someone other than the host initialised the cluster, for example a program holding a suite certificate that reached
  the node first, and holds its root token. The host refuses the cluster. Its log says so at the error level, and the zone's rules are not
  written into it, so no group gets a role there and no service of the zone signs in to it:

  ```
  fail: DbDataKit.Host.HostVaultSetUp[0] The OpenBao cluster of the zone work is initialised while this host keeps no recovery key and the signer has no record of the zone's set-up: someone else initialised it. ...
  ```

The link `vault-rules` of the host fails with the reason `refused` and a deadline at once. `dbdatakit status` on the first node's machine prints it
as an error, and the console's Monitoring shows it when that machine is the console's
([The cluster's health in Monitoring](#the-clusters-health-in-monitoring)):

```
link       error: vault-rules (https://runner-1.example.com:8200): past its deadline of 2026-12-28 10:00:00Z: no service of the zone gets a role in its cluster (last failure: refused, the OpenBao cluster of the zone 'work' was initialised by someone other than the host of its first node: ...)
```

To recover, start the cluster again. On each machine of the zone, stop the host's container (`docker stop dbdatakit`), remove the node's
container and its volume (`docker rm -f dbdatakit-vault`, `docker volume rm dbdatakit-vault`), and start the host's container again
(`docker start dbdatakit`). The first node's host then initialises the cluster at its next look, the other nodes join it, and the error goes at
the reconciler's next pass.

The other program held a suite certificate, since the node's listener takes no other caller. The initialisation itself is in no log but the
node's own (`dbdatakit logs vault`), with the line `core: security barrier initialized` and no caller, and the host's log has no line
`The host initialised the OpenBao cluster` at that time. The calls made after it are in the node's [audit log](#the-audit-log), each with the
address it came from, and a sign-in with a certificate names the certificate. Look there, and in the network's own records, such as a firewall's
log of port 8200, for the machine that called the node, and forget on the console each peer of that machine you cannot account for.

The host of the first node asks the signer again every minute while it refuses the cluster, so a set-up the signer records later is used without
a restart.

### A node that lost its cluster

Once the cluster is set up, the host of the zone's first node checks at each look, and before each pass of the zone's rules, that its node still
holds the cluster it set up: it reads the cluster's id from `GET /v1/sys/seal-status`, which answers without a sign-in, and compares it with the
id it keeps in `vault-recovery.json`. Every other host of the zone does the same against the id the signer recorded from the first node's host
(`POST /api/v1/trust/vault/seal/state` answers it), before each pass of the zone's rules, so no host writes the zone's rules into a cluster
someone else initialised, even when every node of the zone lost its volume.

- The node holds that cluster: the host uses it.
- The node is not initialised, and the zone has no other node: the node's volume was lost after the set-up, and every secret of the zone with
  it. The host does not initialise the node again by itself, since a snapshot may bring the cluster back, and anyone with a suite certificate
  could otherwise initialise the empty node first and be trusted. It refuses the node, as an error.
- The node is not initialised, and the zone has other nodes: OpenBao joins a node that is not initialised to the peers its configuration names
  (`retry_join`), so the host waits for it to hold the cluster again. The link `vault-rules` fails with the reason `answer` meanwhile, and Monitoring warns after an hour.
- The node holds another cluster: someone initialised the empty node, and holds that cluster's root token. The host refuses it, as an error.

On the zone's other machines, a node that is not initialised waits to join the cluster, and a node that holds another cluster than the one the
signer recorded is refused, as an error:

```
fail: DbDataKit.Host.HostVaultSetUp[0] The host does not use the OpenBao cluster of the zone work, and no host of the zone writes the zone's rules into it: the OpenBao node of the zone 'work' on this machine holds the cluster 3c422f67-..., and the signer recorded the cluster c808c508-... as set up by the host of the zone's first node: someone else initialised it. ...
```

A cluster set up before the hosts kept its id has none recorded. The first node's host keeps the id its node holds at its first look after the
upgrade and reports it to the signer; the other hosts compare theirs with it from then on. Until the signer has an id, a host cannot compare, uses
the cluster and logs a warning once. The id taken then is the one the node holds at that time, so it proves nothing about who initialised the
cluster: check such a zone once in the first node's host's log from before the upgrade (`docker logs dbdatakit`), where a line that the cluster
was "initialised by another host", with no other host the zone's first, means someone else holds its root token. Set such a zone up again as
below.

A refusal as an error is the same as for [a cluster someone else initialised](#a-cluster-someone-else-initialised): the host writes no rule into
the node, its log says why at the error level, and its link `vault-rules` fails with the reason `refused` and a deadline at once:

```
link       error: vault-rules (https://runner-1.example.com:8200): past its deadline of 2026-12-28 10:00:00Z: no service of the zone gets a role in its cluster (last failure: refused, the OpenBao cluster of the zone 'work' is no longer initialised: its only node lost its volume after the host set it up, and every secret of the zone with it; ...)
```

A person on the first node's machine then chooses one of two ways back:

- Restore a snapshot of the cluster ([Snapshots of the cluster](#snapshots-of-the-cluster)). The restored cluster has the id the host kept, so the
  host uses it again at its next check, with its secrets and its rules, and the error goes.
- Start the cluster again with no secrets: `dbdatakit vault reset` on the first node's machine. When the node holds another cluster, first stop
  the host's container, remove the node's container and its volume, and start the host's container again, as above, on every machine of the
  zone whose node holds that cluster.

  ```
  $ sudo dbdatakit vault reset
  At its next look, if its OpenBao node is not initialised, the host sets up the cluster of the zone 'work' again: a new cluster with no secrets, a new recovery key, and the zone's rules written again. If the node still holds the cluster the host set up, the host changes nothing. `dbdatakit status` shows the link vault-rules once the host has done either.
  ```

  The host then initialises the node as a new cluster, as in [Setting up the cluster](#setting-up-the-cluster), keeps the new recovery key and
  id, and reports the new id to the signer, which keeps it in place of the old. The zone's other nodes join the new cluster, their hosts compare
  their nodes' id with the new one, and the zone's reconcilers write the zone's rules into it. Write the zone's secrets again. Only the host of
  the zone's first node can report an id, and it reports a new one only after it initialised its node itself, which after the set-up it does
  only once a person ran this command. The command only marks the host's record in `vault-recovery.json`; it changes nothing on a host that sets no cluster up, and
  says so.

### Snapshots of the cluster

A one-node cluster whose disk is lost loses every secret of its zone, and a cluster of three loses them all when its machines go together. The host
of a node therefore keeps a snapshot of its zone's cluster once a day in a folder its settings name:

```yaml
vault:
  image: ghcr.io/<owner>/dbdatakit-vault@sha256:<digest>
  backup_directory: /backup/vault   # an absolute folder of the machine, best on another disk or a mounted share
```

Each snapshot is `vault-<zone>-<date>.snap`, OpenBao's own Raft snapshot (`GET /v1/sys/storage/raft/snapshot`), readable by root alone. The host
takes the first one of a day at its first look once its zone's cluster is set up, signed in as its node (below), and keeps the newest 14. Every
host whose settings name a folder takes its own; one is enough for a cluster.

A snapshot holds the cluster's data as the cluster stores it: encrypted under the cluster's keys, which the zone's seal key protects. It opens only
in a cluster unsealed with that seal key, so a copy of the folder alone reads no secret. Keep the seal key's host (its key folder and its master
key) backed up as well: a snapshot without the seal key opens nowhere.

The host's container mounts the folder at the same path. A folder added to `host.yaml` after the host's container was made is not mounted until the
container is made again with `dbdatakit container handover --image <the host image it runs>`
([host-service.md](host-service.md#a-handover)); until then no snapshot is taken, and the link `snapshot` says why.

A snapshot is restored in the first node's container, whose `bao` presents the node's certificate (the shell in
[Setting up the cluster](#setting-up-the-cluster)); the node's listener refuses a call from any program without a suite certificate. The restore
needs a root token of the cluster it is restored into:

- Into a node that lost its volume ([A node that lost its cluster](#a-node-that-lost-its-cluster)), the person initialises the empty node in the
  container and uses the root token that answers. The snapshot replaces that cluster, its token and its recovery key with the zone's own, so
  nothing of it is kept. The host refuses the node as another cluster until the restore finishes.
- Into a cluster that runs, the person makes a root token from the recovery key, which no command hands a person yet.

On the first node's machine, for a node that lost its volume (tried on a node of this release, `docker cp` copies the snapshot in):

```
docker cp /backup/vault/vault-work-2026-12-24.snap dbdatakit-vault:/tmp/vault-work.snap
docker exec -it -e BAO_ADDR=https://127.0.0.1:8200 -e BAO_TLS_SERVER_NAME=runner-1.example.com \
  -e BAO_CACERT=/run/dbdatakit-vault/authority.pem -e BAO_CLIENT_CERT=/run/dbdatakit-vault/node.pem \
  -e BAO_CLIENT_KEY=/run/dbdatakit-vault/node.key dbdatakit-vault sh
bao operator init -recovery-shares=1 -recovery-threshold=1                 # prints a root token
BAO_TOKEN=<that root token> bao operator raft snapshot restore -force /tmp/vault-work.snap
rm /tmp/vault-work.snap
```

The node opens the snapshot with the zone's seal key, which the host gives it, and comes back with the cluster's id, its secrets, its rules and
its recovery key, which the host still keeps.

A snapshot taken before the suite's keys were replaced holds roles that name the old issuing key; the host of the first node rewrites them at its
reconciler's next pass ([When the suite's keys are replaced](#when-the-suites-keys-are-replaced)).

### What a node may do when it signs in

A host signs in to its zone's cluster with its node's certificate only to look after the cluster. The policy `dbdatakit-nodes` grants exactly these
calls, and nothing else:

| Path | Capability | What the host does with it |
| --- | --- | --- |
| `sys/storage/raft/autopilot/state` | `read` | reads the cluster's health: which servers are healthy and how many voters may still fail |
| `sys/storage/raft/snapshot` | `read` | takes the day's snapshot of the cluster into the folder its settings name |
| `auth/token/revoke-self` | `update` | ends its sign-in when it is done, rather than at the end of its hour |

The sign-in carries no other policy, OpenBao's `default` included. A machine that holds a node's certificate therefore cannot read or write a
secret, write a policy or a certificate role, mount an engine, restore a snapshot or remove a node from the cluster. OpenBao answers each such call
`403 permission denied`. A person who must do one of these makes a root token from the recovery key with OpenBao's `generate-root` calls, and
revokes it afterwards.

The other steps need no node sign-in:

- The set-up runs with the root token, which the host revokes at its end.
- The host's check that its node answers is `GET /v1/sys/health`, which OpenBao answers without a token; the host presents its node's
  certificate, as every caller of the node's listener must.
- A node joins the cluster through Raft's own join (`retry_join`): it proves itself with its certificate over TLS and answers the leader's
  challenge, without a token.

The policy `dbdatakit-reconciler` is for the program that writes the cluster's rules from the suite's signed policy: a policy for each group that
reads secrets, the certificate roles that map a suite certificate to those policies, and the removal of nodes the policy no longer places. It grants
only these:

| Path | Capability | Why |
| --- | --- | --- |
| `sys/policies/acl` | `list` | to find the policies the signed policy no longer names |
| `sys/policies/acl/*` | `create`, `read`, `update`, `delete`, `list` | to write each group's policy |
| `auth/cert/certs` | `list` | to find the certificate roles the signed policy no longer names |
| `auth/cert/certs/*` | `create`, `read`, `update`, `delete`, `list` | to write each certificate role |
| `auth/cert/crls/dbdatakit` | `create`, `update` | to write the revocation list of the certificate sign-in |
| `sys/storage/raft/configuration` | `read` | to find the cluster's nodes |
| `sys/storage/raft/autopilot/state` | `read` | to see which of them answer |
| `sys/storage/raft/remove-peer` | `update` | to remove a node the signed policy no longer places |
| `auth/token/revoke-self` | `update` | to end its sign-in when it is done |

Its role takes a certificate whose suite name is of the kind `reconciler` with the zone as its group (`spiffe://suite.example.com/reconciler/work/runner-1.example.com`),
never a node's certificate. The signer issues one to the host of each machine that holds a node of the zone, with the same checks as the node's
certificate, and the host renews it as it does the node's ([The node's certificate](#the-nodes-certificate)); it is revoked with the node or the
host. A revoked reconciler certificate signs in no more once the reconciler of another machine of the zone writes the revocation list that names it.
In a zone of one node no other machine writes that list, so the revoked certificate signs in to that node until it ends (30 days at most); its
key is on the same machine as the node, which the revocation takes out of the zone. Its key stays in the host's key folder, wrapped under the host's master key (`vault-reconciler.json`), and never enters the node's container. For example, someone who breaks into the OpenBao container on
`runner-2` and reads the node's key can read the cluster's health and take a snapshot, which opens only with the seal key, but cannot change the
cluster's rules: for that they must also take the host, which is root on the machine.

Writing policies and certificate roles is as strong as the root token: a program that may write both can grant itself any path. The role is kept
apart from the nodes' so that this right belongs to one certificate, of one kind, kept on the host. OpenBao does not limit it further: the grants
above let the sign-in write any policy and any role, `dbdatakit-nodes` and `dbdatakit-reconciler` included. The host's code is what keeps it to
the policies and roles whose names start with `dbdatakit-read-`, to `read` on the zone's secrets, to certificates made with the issuing key the
key list names, and to the issuing key of the two cluster roles ([When the suite's keys are replaced](#when-the-suites-keys-are-replaced)). Whoever
holds the reconciler's certificate and key can therefore do anything in the cluster until the certificate is revoked and a revocation list naming
it is written.

### When the suite's keys are replaced

`dbdatakit signer replace-keys` makes a new issuing key, and the root signs a key list that names it
([suite-trust.md](suite-trust.md#the-key-list)). Every certificate role of a zone's cluster names the issuing key the key list names, so a
certificate made with the old one signs in at no role once the roles are rewritten:

1. The zone's part of the next policy carries the new list. At its next pass, each machine's reconciler signs in with its certificate, still made
   with the old key, and writes every role with the new issuing key: the read roles, then `dbdatakit-nodes`, then `dbdatakit-reconciler`.
2. Its own certificate now signs in nowhere, so the host renews it at once and passes again with the new one. The host renews the node's
   certificate too, as soon as it holds the new list, and gives it to the node.
3. A Runner or Gateway of the zone signs in again once it has renewed its certificate, within ten minutes of the new list.

On another machine of the zone whose reconciler comes later, the roles already name the new key: its sign-in is refused, it renews its
certificate and passes again. Between the first pass and each service's renewal, a service of the zone cannot sign in, and its reads of
secrets not in its cache fail.

The node's listener still takes any certificate under the suite's root at the TLS handshake, the replaced key's included. The handshake is not
what decides access: every suite certificate already passes it, the current Runners' and Gateways' of every zone included, and with one a caller
reaches only what OpenBao answers without a sign-in ([Setting up the cluster](#setting-up-the-cluster)). Reading a secret or changing a rule
needs a sign-in at a role, and every role names the listed issuing key. A listener that took only the listed key would also refuse the
reconciler's old certificate, which moves the roles in step 1, and OpenBao reads its listener's authorities only when it starts, so each
change of keys would restart every node.

A snapshot restored after `replace-keys` brings back roles that name the old issuing key. For example, the administrator runs `replace-keys` on
3 January and the zone `work` moves its roles within ten minutes; on 10 January a disk fails and the administrator restores
`vault-work-2027-01-02.snap` on `runner-1`. Every Runner and Gateway of the zone, the nodes' own sign-in (daily snapshots) and the reconcilers of
every machine of the zone are refused, and no certificate can sign in to write the roles again. The host of the zone's first node, which keeps
the recovery key, rewrites them at its reconciler's next pass, with no person:

1. Its reconciler asks for it only when its certificate is made with the issuing key the key list names, the policy does not revoke it, and its
   sign-in at its own role is still refused. A certificate made with a replaced key, or revoked, is refused for that reason, and nothing is asked.
2. The host makes a root token from the recovery key (`sys/generate-root`), and with it a token of its own that lasts 60 seconds, cannot be
   renewed, and holds only the policy `dbdatakit-repin`: reading and writing the roles `dbdatakit-nodes` and `dbdatakit-reconciler`, and ending
   itself. It revokes the root token at once, before any role is read.
3. With that token it reads both roles. It rewrites them with the listed issuing key only when a role names other certificates; when both
   already take the listed key, the refusal has another cause, and the host writes nothing and logs an error that says so.
4. It revokes the token, whether the write worked or not, and the reconciler signs in again.

The reconciler asks once for each key list. A refusal that comes back under the same list, before any sign-in at its role succeeds, asks no more,
so a refusal with another cause does not use the recovery key at every pass; a sign-in that succeeds lets the next refusal ask again. The first
node may be a standby: OpenBao passes each of these calls on to the active node.

The recovery key is then used with no person present whenever this sign-in is refused, once per key list, and the roles are written only when
they name a replaced key. The only other time the host uses it is to finish a set-up that stopped half way.

The log says what was done:

```
info: DbDataKit.Host.HostVaultSetUp[0] The host made a root token of the zone work's cluster from its recovery key, to rewrite the cluster's own roles, which refused the zone's reconciler.
warn: DbDataKit.Host.HostVaultSetUp[0] The certificate of the zone work's reconciler, made with the issuing key the key list names, was refused at its role: dbdatakit-nodes and dbdatakit-reconciler named another issuing key (a snapshot from before the keys were replaced?). The host rewrote the roles dbdatakit-nodes and dbdatakit-reconciler with the listed issuing key, using a token made from the recovery key.
```

A revocation that fails never hides the error that was on its way out; it is logged as an error that names the token left valid. The token the
roles were written with ends within its 60 seconds. A root token has no time limit: a person with a root token of their own lists the cluster's
tokens with `bao list auth/token/accessors`, finds the one whose policies are `root` with `bao token lookup -accessor <accessor>`, and revokes it
with `bao token revoke -accessor <accessor>`, from a shell in the node's container ([Setting up the cluster](#setting-up-the-cluster)).

The other hosts keep no recovery key; their reconcilers are refused until the first node's host has rewritten the roles, and then pass.

### The zone's rules

Which service reads which secret of a zone is written once, in the trust policy's `read_secrets` rules
([suite-trust.md](suite-trust.md#the-trust-policy)). The host of each machine that holds a node of the zone turns them into the cluster's own rules,
signed in with the zone's reconciler certificate:

1. It fetches the zone's part of the signed policy (`reconciler/<zone>`) from the console with that certificate, and checks the signature against
   the suite's root. The part holds the zone, the rules whose caller is a group of the zone with the paths of the zone's secrets, the
   certificates of the zone's nodes and reconcilers, and the revoked certificates of those and of the groups that read the zone's secrets
   ([suite-trust.md](suite-trust.md#each-peers-part-of-the-policy)). It refuses a part whose number is lower than the policy the host holds, so
   a console restored from an older backup cannot take back a revocation or a rule.
2. For each group that reads secrets it makes an ACL policy and a certificate role, both named `dbdatakit-read-<kind>-<group>`
   (`dbdatakit-read-gateway` for a rule on every group of a kind, only in a policy that names no zones). The policy grants `read` on each path in the engine `secret`, and nothing else;
   the role takes a client certificate made with the issuing key the part's key list names ([suite-trust.md](suite-trust.md#the-key-list)) whose
   suite name is of that group (`spiffe://suite.example.com/runner/eu/*`), for an hour at most,
   with no other policy, OpenBao's `default` included.
3. It signs in under `dbdatakit-reconciler` and writes the sign-in's revocation list first (below). Then it writes each policy and role, removes
   each `dbdatakit-read-` policy and role the signed policy no longer names, records until when the rules stand, removes from the cluster each node
   the policy no longer places ([A node that leaves the zone](#a-node-that-leaves-the-zone)), writes `dbdatakit-nodes` and then
   `dbdatakit-reconciler` with the listed issuing key and their own names and policies, and revokes its sign-in. It changes nothing else of the
   two cluster roles.

For example, with this rule a Runner of the group `eu` signs in at the role `dbdatakit-read-runner-eu` and reads `connections/erp/login`:

```yaml
rules:
  - caller: runner/eu
    read_secrets: [connections/erp/*]
```

```hcl
path "secret/data/connections/erp/*" {
  capabilities = ["read"]
}
```

A secret's name in the policy is its path in the engine, and a trailing `*` takes every path that starts so. A path that holds anything but
letters, digits, `.`, `_`, `-` and `/` (or a `..` part) is left out of the cluster's rules, and the host's log names it. A Runner of `us`, the
console, or any group no rule names, finds no role that takes its certificate (a rule reads secrets only for a Gateway, a Runner, a Workspace or
an ODBC proxy; the host leaves out a rule of any other kind and names it in its log): its sign-in is refused, and the read fails naming the secret
([When a read fails](#when-a-read-fails)).

The revocation list is an X.509 CRL that the host writes at `auth/cert/crls/dbdatakit` at every pass, with the serial of each revoked
certificate in the zone's part: a Runner's, a Gateway's, a node's, a reconciler's, the console's or a host's. OpenBao refuses a sign-in at any role
whose certificate's serial is on the list. It reads only the serials: it checks neither the list's issuer nor its signature, so the host signs the
list with a key it makes for that list and throws away. The list counts as the suite's because only the zone's reconcilers may write it, from the
signed policy. For example, when the console forgets the Runner `runner-1` of the group `eu`, the next pass puts its certificate's serial on the
list; `runner-1` is refused signing in, while `runner-2` of `eu` still reads `connections/erp/login`. The host's log names the serials when the
list changes:

```
info: DbDataKit.Host.HostVaultReconciler[0] The host wrote the OpenBao rules of the zone work from policy number 42: written none; removed none; revoked serials 3F2A...
```

The rules stand only as long as the policy they were written from: the policy's staleness ceiling
([suite-trust.md](suite-trust.md#on-each-trusted-suite-peer)), 7 days from the part's issue time by default. Each pass records that time in the
cluster, in the policy `dbdatakit-rules-until`, which no role names and which grants nothing. Once it has passed and a host's reconciler has no
fresh part of the policy (the console does not answer, or answers with a part past the ceiling or with a number lower than the one the host holds),
it removes every `dbdatakit-read-` role and policy and fails the link `vault-rules` as an error. A service then signs in to no role and reads nothing
from the vault. A fresh part writes the rules back at the next pass. So a console that keeps answering with last month's part cannot keep a forgotten
Runner reading: after 7 days the cluster takes the rules away. Because the time is kept in the cluster, a host that alone cannot reach the console
leaves the rules another host's reconciler keeps fresh. A host writes rules only from a part inside its ceiling.

```
fail: DbDataKit.Host.HostVaultReconciler[0] The host removed the read rules of the zone work: dbdatakit-read-runner-eu. the rules of the zone 'work' stood until 2026-12-28 10:00:00Z, the staleness ceiling of the policy they were written from, and the host has no newer part of the policy: ...
```

The host writes the rules every 10 minutes, and at once after the set-up and after it gets a new reconciler certificate. Every host of the zone
does the same; writing the same rules again changes nothing. A host writes them only once the signer records that the host of the zone's first
node set the cluster up: before each pass it asks, through the console (`POST /api/v1/trust/vault/seal/state`). The host that set the cluster up
knows it already and does not ask. Until then, and while the console does not answer the question, the pass writes nothing and fails the link
`vault-rules` with the reason `answer`, which Monitoring warns of after an hour. A zone whose cluster someone else initialised gets no rules at all
([A cluster someone else initialised](#a-cluster-someone-else-initialised)). A change to the policy reaches the cluster at the next pass. When the console does
not answer, the cluster keeps the rules written last, and the host's log and its link `vault-rules` say why the pass failed
([The cluster's health in Monitoring](#the-clusters-health-in-monitoring)):

```
warn: DbDataKit.Host.HostVaultReconciler[0] The host could not write the OpenBao rules of the zone work from the policy: ...
```

### OpenBao

The suite runs OpenBao itself, one cluster per DbDataKit security zone. The service reads the key-value engine, version 2 (`GET /v1/<mount>/data/<path>`, with
`?version=<n>` for a pinned version), after signing in with its suite certificate through OpenBao's certificate method (`auth/cert/login`).
The service presents the issuing certificate its own was issued under beside it; the zone's roles trust that issuing key's certificate. `vault.role` names the role when the method has several; `vault.auth_mount` names the method's mount when
it is not `cert`.

Before it signs in, the service checks the node it reached with the suite's trust library: the node's certificate must chain to the suite's root,
be on the console's published list of issued certificates, not be revoked, and be of the kind `vault` with the connection's zone as its group
(`spiffe://suite.example.com/vault/main/node-1`). A node of another zone, or a server with any other certificate, is not signed in to, and the read fails with words
that say so. The service's certificate is offered to that node only.

A token got by signing in is kept in memory until shortly before its lease ends. When the vault refuses it earlier, the service signs in again once.
The service makes a new client for each vault connection every hour, so a renewed suite certificate is used within the hour.

### HashiCorp Vault

A HashiCorp Vault your organisation runs is read the same way. Its certificate method trusts the suite's root, and a role there maps a service's
certificate to the rules of what it may read. The service checks the vault's certificate with the machine's trusted authorities, or with
`tls.ca_file` for this connection only.

### Azure Key Vault

The service reads `GET /secrets/<name>[/<version>]` of the vault's address (`https://myvault.vault.azure.net`). It signs in with `integrated`: the
managed identity of the Azure virtual machine it runs on, with no secret in the file. Give that identity the role "Key Vault Secrets User" on the
key vault. A zone on Azure Key Vault has one key vault per group, so a group's machines read only its own secrets.

```yaml
schema: connection/2
kind: azure-key-vault
name: cloud
endpoint: https://dbdatakit-cloud.vault.azure.net
sign_in:
  method: integrated
```

A service that does not run in Azure reaches an Azure Key Vault zone only through a copy of its secrets that the source zone's secret copier writes;
it never signs in to Azure itself.

## The audit log

Every node records every request it answers after it is unsealed: which certificate read or changed which path, when, and whether it was allowed.
The file is `/openbao/file/audit/audit.log` on the node's volume (`dbdatakit-vault`; on Windows, inside the keeper's VM). Secret values and tokens
appear in it only as keyed hashes. A request signed in with a certificate carries the certificate's common name and the role that took it, so a
Runner's read names `spiffe://suite.example.com/runner/eu/rn1`.

The node's configuration file declares the audit device, so no one can turn it off or add another through OpenBao's API, not even with a root
token: `DELETE /v1/sys/audit/file` answers `cannot disable configuration-managed audit device`.

A node that cannot write its audit log refuses every request, and a full disk stops it writing. The services then run on the values they keep, for
up to 24 hours, and the zone's reconciler cannot write the revocation list. The host checks the volume each minute and raises the link
`vault-audit` as an error when the volume is 95% full or has less than 2 GiB free. On the console's machine the link shows on Monitoring with the
host's other links. The host of any other machine gives the console no links ([The cluster's health in Monitoring](#the-clusters-health-in-monitoring)),
so its `vault-audit` and `vault-audit-copy` links show only in that machine's `dbdatakit status` and the host's log. Watch the free space of those
machines yourself.

The host of each node looks after its log:

- Once a day it renames the file to `audit-<date>.log` and tells the node to start a new one. It compresses the renamed file.
- It removes files older than the days the settings keep, 30 unless an administrator chose otherwise.
- With a syslog server named, it sends that server a copy of each line, as RFC 5424 messages with RFC 6587 framing over TCP or TLS. The host sends the
  copy from its own process on the machine's network; the node's container has no outbound list. A server that does not answer delays only the copy;
  the node goes on answering requests. The host goes on from the last line it sent once the server answers, and the link `vault-audit-copy` shows the
  failure.

### The settings

An administrator sets the days kept (7 to 3650) and the syslog server on the console's Monitoring page, under **Vault audit log**, or with the
operation `vault-audit set`. They are stored in `vault-audit.yaml` of the console's configuration repository:

```yaml
schema: vault-audit/1
log:
  days: 30
  syslog: "tls://logs.example.com:6514"
  syslog_ca: "-----BEGIN CERTIFICATE-----\n..."
```

`syslog_ca` is for a `tls://` server whose certificate the machine's own authorities did not sign. The host of each node asks the console for the
settings each minute (`POST /api/v1/trust/vault/audit-settings` on its listener for peers, with its certificate and no signed proof, since the
settings hold no secret), and the console answers only a host on a machine the policy places a node on. The
host keeps the last answer, so the settings stay in force while the console is down. At least 7 days are kept, so a person who takes over the
console cannot remove last week's log by changing this setting.

Whoever controls the console chooses where every node's copy goes. An administrator, or a person who has taken over the console, can name any
`tcp://` or `tls://` address, including one on the node's own machine such as `127.0.0.1:514`, and a `syslog_ca` of their own. Within a minute every
node's host connects to it from the machine's network. It sends the current file from its start, then each new line. The lines hold the paths read,
certificate names, operations and the addresses calls came from. Secret values and tokens appear only as keyed hashes. Over `tcp://` the lines cross
the network unencrypted. Whatever the console sets, each node keeps its own files for at least 7 days.

### Searching it

The same screen searches the log by certificate and time (the operation `vault-audit search`, for an administrator). The certificate is part of
its suite name or common name, such as `runner/eu`, `runner rn1` or `spiffe://suite.example.com/runner/eu/rn1`; without a time, the last 24 hours are searched, and 200
entries are answered, at most 500. Example: after a login leaked, an administrator searches `rn1` for the week and sees each path the Runner read.

A search reads the log of the node on the console's own machine, which that machine's host searches. The console has no way to call another
machine's host, so it names the other nodes it did not search; their logs are on their own machines, and a syslog server holds a copy of every
node's. On a machine whose node you search by hand, the files are on the volume `dbdatakit-vault` under `audit/`.

## Where a service finds its vault connections

- **The console** keeps vault connections on its Connections page, beside the other connections it keeps (`connections/<name>.yml`), and sends
  them to the services that read from them. The page has a form for each vault kind. The console itself reads no value from a vault and does not
  sign in to one: Test of a vault connection says so, and Monitoring shows whether each service reaches the vault. A connection the console uses
  itself (mail, a webhook, a model provider) keeps its secret in the console's store, and a `vault:` reference in one fails with words that say so.
- **A Runner** reads the files in the `vaults/` folder of its directory, then the copies the console handed it. When the console sends a Runner a
  connection whose secrets are in a vault, it sends the vault connection first, so the Runner can read the secret as soon as it has the copy. A file
  in `vaults/` wins over a copy of the same name.
- **A Gateway** reads the files in the `vaults/` folder of its data directory.
- **A model folder of the Store** reads the files in its own `vaults/` folder.
- **Sync and the Workspace** do not read `vault:` references. Sync names its secrets by name in its own store, and the Workspace's only secret is
  its state login, which stays in its own store.

For example, a Runner with this file reads `vault:corp/db/orders#password` in a slot's login:

```
<runner directory>/vaults/corp.yaml
```

A secret a service needs before it can reach a vault is kept in the service's own store: its state login, its certificate's key and password, the host's
master key, the console's authority key and the group keys.

## How long a value is kept

A value read from a vault is kept in the reading service's memory for the connection's `vault.cache` time: `90s`, `5m` (the default), `2h`, up to
`24h`. `off` reads the vault every time. A value is never written to disk by the service. A changed connection file is read again on the next use,
and the values kept for the old file are not used.

## When the vault does not answer

A service can keep the last value it read of each secret in its own encrypted store and run on it while its vault does not answer: the vault is not
reached, or it answers 5xx or 429. Every secret has an age limit of 24 hours from the last read; the policy has no setting to change it for one
secret. Past its limit, the read fails:

```
The vault connection 'corp' did not answer, and the last value of 'db/orders' this service read (2026-12-21 10:00:00Z) is older than its limit of 24h.
```

The copy is one entry of the service's store per secret (`dbdatakit:server:vault-cache:<hash>`), encrypted like every other entry. The vault provider
writes nothing to disk itself; the service decides whether it keeps a copy. The Gateway and the Runner keep one; the console keeps none.

A service drops the copy of a secret its policy no longer lets it read from that vault: when it keeps a newer policy, and when it starts. For
example, a Gateway keeps `connections/erp/login`, and a policy arrives that no longer grants its group that path: the copy is deleted at once. If
the vault stops answering afterwards, the read fails with the vault's error. While the vault answers, it decides each read, and the service keeps no
copy of what the policy does not grant. A policy grants a copy when a rule lets the service's group read the path and, in a policy that names zones,
the zone of the vault connection holds the path and the group. A copy from a vault your organisation runs (`hashicorp-vault`,
`azure-key-vault`) is not covered by the policy's rules and stays until its age limit.

A kept value is used only while the service's trust policy is fresh. A service whose policy was issued more than the staleness ceiling ago (7 days by
default) reads no secret at all, kept or not, until it reaches the console again:

```
This service reads no secret now, so 'db/orders' of the vault connection 'corp' is not read: this peer's policy ...
```

## The vault link in Monitoring

Each time a service asks a vault, it records the link `vault` to that vault connection with its other links ([link health](suite-trust.md#link-health)):

- The vault answered: the link's last success, and no deadline.
- The vault was not reached, refused the TLS handshake, refused the read, or answered 5xx or 429: the link's last failure, with its reason class
  (network, certificate, refused or answer).
- The service answered with a value it kept from before the outage: the link's deadline is when that value becomes too old, and Monitoring
  raises an error a day before it.

The service answers the link in `GET /api/v1/links` beside its `policy` and `renewal` links, and the console's Monitoring shows it. Example: a Gateway
whose vault `corp` stopped answering at 10:00 shows, after an hour, a warning that the link `vault` to `corp` has failed since 10:00 with the reason
`network`, and its deadline, "reads of 'db/orders' stop", at 10:00 the next day.

## The cluster's health in Monitoring

The host of each node looks at its zone's cluster every 10 minutes, as the node: it signs in with the node's certificate under the role
`dbdatakit-nodes` ([Setting up the cluster](#setting-up-the-cluster)), presenting the issuing certificate it was issued under beside it, which
the role trusts, reads what OpenBao's autopilot says of the cluster
(`GET /v1/sys/storage/raft/autopilot/state`), takes the day's snapshot when one is due, and revokes the sign-in. It records two links with its
other links ([link health](suite-trust.md#link-health)):

- `raft`, to its node's address: the last time the autopilot called the cluster healthy, or why not. A cluster the autopilot calls unhealthy fails
  the link with the reason `answer`, naming how many more voters it can lose and each server that is not healthy:

  ```
  raft (https://runner-1.example.com:8200): failing for 2 hours (last failure: answer, the autopilot of the zone 'work''s cluster says it is not healthy: it can lose 0 more voters; not healthy: runner-3.example.com (voter, last contact 2h0m0s)); last worked at 2026-12-24 08:00:00Z.
  ```

- `snapshot`, to the folder (or `vault.backup_directory` when none is named): the deadline is when the newest snapshot becomes three days old, so Monitoring raises an error once it is two days
  old. When the settings name no folder, the host of the zone's first node fails the link with the reason `answer` and a warning after an hour:
  `no snapshots of the zone 'work''s OpenBao cluster are kept: name a folder of the machine in the host's settings, `vault: {backup_directory: /backup/vault}``.
  The hosts of the zone's other nodes record no `snapshot` link when they keep none.

The host's reconciler records a third link at each pass of [the zone's rules](#the-zones-rules):

- `vault-rules`, to its node's address: the last time the host wrote the zone's rules and revocation list, or why not. A sign-in or a write the
  node refused fails the link with the reason `refused`, and so does a part of the policy the console refused or answered older; before the host
  holds a reconciler certificate the link fails with the reason `certificate`, and before the signer records the cluster's set-up with the reason
  `answer`. Monitoring warns once it has failed for an hour; it has no deadline, since the cluster keeps the rules written last. Rules removed
  because they are past the policy's staleness ceiling ([The zone's rules](#the-zones-rules)), a cluster someone else initialised, and a first node
  that lost the cluster its host set up, are the exception: the link gets a deadline at once and is an error
  ([A cluster someone else initialised](#a-cluster-someone-else-initialised), [A node that lost its cluster](#a-node-that-lost-its-cluster)):

  ```
  vault-rules (https://runner-1.example.com:8200): failing for 2 hours (last failure: refused, POST v1/auth/cert/login answered 400: ["invalid certificate or no client certificate supplied"]); last worked at 2026-12-24 08:00:00Z.
  ```

The host looks after the node's [audit log](#the-audit-log) each minute and records two more links:

- `vault-audit`, to its node's address: the last time the volume had room for the log. A volume that is nearly full makes the link an error at once.
  A log the host could not look after fails it with the reason `answer`.
- `vault-audit-copy`, to the syslog server, when the settings name one: the last time the copy was sent, or why not.

The host of the console's machine gives its links to the console with its health ([host-service.md](host-service.md#the-host-api)), and the
console answers them in its own `GET /api/v1/links`, each peer marked `host:`, so Monitoring shows them on the console's rows. The hosts of
other machines give the console no links: their cluster's health shows in their own `dbdatakit status`. On any machine,
`dbdatakit status` looks at the cluster in the same way and prints its health and snapshots, without taking one:

```
raft       the zone work's cluster is healthy, as its node https://runner-1.example.com:8200 sees it
snapshots  of the zone work's cluster in /backup/vault: 14, the newest of 2026-12-24
```

## When a read fails

The error names the vault connection and the path, never a value:

| What happened | The message says |
| --- | --- |
| Nothing answers at the vault's address | "The vault connection 'corp' (https://vault.example.com:8200) could not be reached to read 'db/orders': the connection was refused" |
| The node's certificate is not a vault node's of the connection's zone | "The vault connection 'corp' (https://vault.example.com:8200) reached a server whose certificate is not a vault node's of the zone 'main', so the service did not sign in there." |
| The vault does not take the service's certificate: no role takes it, or in a suite-run zone no rule lets its group read a secret of the zone, or the policy revoked it | "The vault connection 'corp' was refused signing in with this service's suite certificate to read 'db/orders' (at auth/cert; HTTP 400): no role of the vault takes this service's certificate (in a suite-run zone: no rule lets its group read a secret there, or the certificate was revoked)." |
| The service holds no suite certificate | "The vault connection 'corp' signs in with this service's suite certificate, and this service holds none." |
| The service has not joined yet | "... and this service has not joined yet, so it holds none." |
| The service's policy is past the staleness ceiling | "This service reads no secret now, so 'db/orders' of the vault connection 'corp' is not read: ..." |
| The vault's rules do not let the service read the secret | "The vault connection 'corp' was refused reading 'db/orders' (HTTP 403)" |
| There is no secret at that path, or no such version | "The vault connection 'corp' has no secret at 'db/orders'." |
| The secret has no such field | "The secret 'db/orders' in the vault connection 'corp' has no field 'pwd' (its fields: password, user)." |
| The service has no vault connection of that name | "This service has no vault connection 'corp'." |
| The vault answers 5xx or 429 (sealed, busy, no leader) | "... did not answer reading 'db/orders' (HTTP 503); it may be sealed, busy or without a leader." |

A failure to reach the vault, and a 5xx or 429 answer, may pass when the service tries again later. The others need a person to fix the vault,
its rules or the connection.

## How an OpenBao cluster answers when nodes stop

A cluster of three or five nodes keeps one leader, chosen by the Raft voters, and the other nodes are standbys. Checked with OpenBao 2.7.4, three
nodes, each unsealed with the same static seal key:

| What stops | A read with a token the service holds | A sign-in with the service's certificate |
| --- | --- | --- |
| Nothing | Any node answers, standbys too, from their own copy | Any node |
| The leader | The others choose a new leader within seconds; any node answers | Any node that is up |
| Two of three nodes (no majority) | The node that is up answers from its own copy | Refused with HTTP 500, "active cluster node not found" |
| Every node, then one starts again | The node unseals from its seal key file with no person, and answers | Refused until a majority is up |

A sign-in writes a token into the cluster, so it needs the leader; a read does not. A service therefore keeps its token and uses it until shortly
before it ends, and a sign-in refused with HTTP 500 counts as the vault not answering: the service reads the last value it kept
([When the vault does not answer](#when-the-vault-does-not-answer)) until a majority is back.

## Testing without a vault

`DbDataKit.Testing.Vault` is a fake vault for tests: it answers the calls of OpenBao's and Azure Key Vault's APIs that the suite makes, on the
loopback address, with what the test puts in it (`Shared/src/DbDataKit.Testing.Vault/README.md`).
