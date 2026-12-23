# TRUST: one way for trusted suite peers to trust each other

## Goal

The terms used here (DbDataKit service, trusted suite peer, DbDataKit security zone) are defined in `docs/architecture.md`, "Terms".

Every call from one trusted suite peer to another is trusted the same way. The suite has its own certificate authority, held by the signer (below): it issues
every instance and every host a certificate at join that names its kind, its group and its instance, and renews it before it expires. Every call between
peers uses mutual TLS, and each side checks the other's certificate against the suite's authority. What a caller may do is decided by one policy,
authored in the console's configuration and signed by the signer: which kinds and groups may call which service, which data source and which secret. No direction has a
credential, pairing or pinning scheme of its own.

## What exists today

Every certificate is self-signed (`DbDataKit.Hosting.Certificates`, `SelfSigned.cs`), and each direction has its own scheme:

- **The console to a server**: an Ed25519 token per call (`ConsoleTokenIssuer`, `ConsoleTokenValidator`, `ManagementAuthentication` in
  `Shared/src/DbDataKit.Web`), with each server's certificate pinned by its SHA-256 in the console's trust list (`InstanceRegistry`,
  `TrustedCertificates`); renewal by trust-list rollover (`ManagementCertificateEndpoints`).
- **A server to the console**: the join only (`JoinEndpoint`, `JoinClient`, `JoinProtocol`), pinned to the console's thumbprint from the join
  command; older pairing codes (`PairingProof`, `PairingService`) and announcements (`ConsoleAnnouncer`).
- **A host to the console**: requests signed with the host's machine key (`ServiceJoins`, checked by `ConsoleHosts`).
- **A Runner to a Gateway**: a pairing by code (`gateway add --code`, `GatewayPairings`), then tokens the Runner signs with its own key.
- **A Runner or a Gateway to the ODBC proxy**: a client certificate the proxy accepts unchecked (`OdbcProxyListener.cs`) and a grant the console
  signs for one group's certificate, one source and one proxy (`OdbcProxyGrant`, `x-odbc-proxy-grant`); nothing issues grants yet, and only the
  Gateway group has a group certificate (`GroupCertificate.cs`).
- **The console to the identity home**: an OIDC client secret and the home's pinned certificate (`ConsoleHome.cs`).

These local links are not calls between trusted suite peers and keep their own schemes: a container and its host (the host's endpoint and the key it gives each
container), a sandboxed run and the host (`runs.sock`), the Windows service and the keeper's VM (the channel's key), the Windows front and a service
(`X-DbDataKit-Front`), and the Gateway and its 32-bit worker (a secret per launch). People and clients signing in (the identity home, access tokens)
are a person's identity, not a peer's, and are IDENTITY's.

## The design

- **The suite's authority.** At setup, a command on the signer's machine makes a root (ECDSA P-256) that signs only two keys and is then kept only in the
  passphrase-sealed key export (`dbdatakit key export`), off the console's volume: an issuing key for trusted suite peers' certificates and a policy key for the
  policy. A stolen console key is replaced from the root without any peer joining again. The root's certificate is the one trust anchor every peer
  keeps, and the join command pins the root's fingerprint, not the console's own certificate, so a renewed console certificate never breaks a join.
  The signer issues every certificate and signs the policy; the console only carries requests to it and distributes what it issues and signs, and a
  console other than the source console of the suite (CONFIG, "Which console is the source") forwards to the source.
- **A trusted suite peer's certificate.** At join (the service join and the host's `dbdatakit join`), the peer makes its key, which never leaves it, and the
  signer issues a certificate for it, which the console passes on: a URI name `dbdatakit:<kind>:<group>:<instance>` (kinds `console`, `gateway`, `runner`, `workspace`, `proxy`,
  `host`, `vault` (an OpenBao node, its group the DbDataKit security zone), `signer` (below)); group and instance names allow no `:` and no glob
  characters, its addresses as DNS and IP names, client and server use, valid 30 days and renewed at two thirds of its life over the same mutual TLS; an instance the
  console has forgotten is refused renewal. The join keeps its role ceiling, which the certificate carries. Each certificate's start is backdated by
  the library's one clock tolerance, which every check uses.
- **Every call between trusted suite peers** uses mutual TLS with the peer's certificate on both sides, checked against the suite's root, its validity, and the
  revocation list below. One library does it for every listener and every client (`Shared/src/DbDataKit.Trust`); no peer writes its own check.
- **The policy.** One file in the console's configuration repository (`trust-policy/1`) says what each caller may do: rules of the form "kind and
  group may call this service's area", "a Runner group or Gateway group may read this proxy source", "a group may read these secrets". The signer
  signs it with the policy key and the console publishes it to every trusted suite peer; each peer checks its local copy, so a peer enforces it while the console is down. The
  policy carries a sequence number and its issue time: a peer refuses a lower number than it holds, and a console restored from a backup raises the
  number and asks before it admits again anything forgotten since. A peer with no policy refuses every call except join, renewal and fetching the
  policy; a peer whose policy is older than a day serves and warns on Monitoring. The policy also carries the console's token key, so a server learns
  it from the policy and not from a pairing.
- **Revocation.** Forgetting an instance or a host puts its certificate on the revocation list, published with the policy at once and every hour;
  a peer the console cannot reach accepts a revoked trusted suite peer for at most the certificate's remaining life. Forgetting also ends its OpenBao sign-ins. A lost issuing or policy key is replaced from the offline root; a lost root means every peer joins again.
- **The signer.** The keys that make the suite's trust are held by a DbDataKit service of their own, the signer, not by the console: the issuing key, the
  policy key, the console's management-token key, the console's publisher key (`ConsolePublisherKeyStore`). The signer runs in its own container with no web
  listener; only the console's container reaches it, through the host (as the egress sidecar is reached). It decides by its own rules, not the
  console's word: it issues a certificate only for a join token it recorded when the console made it, and signs a policy only after checking the
  change. A change that widens access (a new trusted suite peer kind or group, a group given a secret or a source, a new copy rule) needs a second
  administrator's approval with a fresh passkey sign-in, which the signer verifies; an install with one administrator can turn this off, and the
  console shows that it is off. A taken-over console can then show and change screens, but cannot issue itself a certificate, read a secret or widen
  the policy alone. The signer's keys are protected by its host's key (the TPM where the host has one) and are replaced from the offline root.
- **Against a taken-over console.** The signer decides from what it can check itself, never from the console's word:
  - It keeps its own list of approvers (a person and that person's passkey public keys) and counts people, not passkeys or sessions. Adding an
    approver or turning approval off needs an existing approver's approval, or a command on the signer's machine. A person who signs in through
    Windows or Entra enrols a passkey for approvals too.
  - A fresh sign-in and an approval are passkey assertions the signer challenges over the digest of the exact change and verifies itself; the
    console only carries them. Each widening change is written to the signer's host's journal, off the console. What remains: one administrator
    using a taken-over console can be shown one change and asked to sign another, which a second approver's own screen catches.
  - Widening changes also include: a vault node or a host added to a DbDataKit security zone, a group's zones, a zone's provider, the stale ceiling and cache limits, a
    first instance on a new host, and the approvers and the approval setting.
  - A certificate renewal is issued only against a request signed with the trusted suite peer's own certificate key and a fresh nonce; a
    service's join reaches the signer through its machine's host, signed by the host's machine key.
  - A secret's write goes to the signer with the person's passkey assertion over it; the signer writes it to the vault. The encrypted value
    carries the secret's name and version, and a DbDataKit service refuses one whose name or version does not match, so an old value cannot be replayed.
  - Root ceremonies (making the root at setup, replacing the issuing or policy key from it) run only as a command on the signer's machine, never
    through the console.
  - The signer's records (approvers, revocations, the policy's number) and a zone's Raft data are never rolled back by an upgrade's way back.
  - The signer signs a short-lived management key for the console (an hour), not each token, so a signer outage stops joins, renewals and the
    hourly signing but not the console's calls; the signer is a link with a deadline in link health. A lost signer key is replaced from the root
    and the old issuing key stays accepted until trusted suite peers renew; a stolen one is revoked at once.
  - The management key lets the console speak for a person only with the identity home's signed sign-in of that person, which the server checks.
- **Fresh sign-in for sensitive actions.** Setting or rotating a secret, changing the policy, making a join token, forgetting a trusted suite peer and exporting
  keys each need a passkey sign-in made in the last few minutes, not only an open session, so a stolen session cannot do them.
- **What a certificate says comes from the join.** Its kind, group, ceiling and names are those of the join token the console made, never what the
  trusted suite peer asks for; every outbound call names the kind and group it expects, and the library refuses any other.
- **The list of issued certificates.** The console publishes, signed by the signer with the policy, the serial, kind and group of every certificate
  the signer issued; a trusted suite peer refuses a certificate not on the list, so an issuing key used outside the signer shows on every peer. Every new
  instance and every policy change that widens a secret or source read raises an alert on Monitoring.
- **A ceiling on staleness.** A policy and revocation list carry an issue time and a next-update time. The signer signs them again every hour
  even when nothing changed (a new issue time, the same content), the console pushes them, and a trusted suite peer also asks for them when an hour passes without one, so
  freshness measures contact with the console, not change. A peer whose copy was issued more than 7 days ago (the default; a setting of the suite, at most the certificates' 30 days, per group where a site is offline for long; a signed policy can also be imported from a file, and a stale peer still accepts a pushed policy)
  refuses secret reads, proxy source reads and calls from peers until it has a newer one, so a cut-off peer cannot honour a removed rule for ever;
  its cached secrets stay usable while its policy is fresh.
- **Each trusted suite peer gets only its DbDataKit security zones' part of the policy**: the rules, issued certificates and secret names of the zones it belongs to, so a
  Gateway in a DMZ does not learn the work zone's peers or secrets.
- **Link health, one model for every link between trusted suite peers.** Each peer records, for every link it depends on (the console's policy and renewal, its
  vault, the ODBC proxy, a Gateway it notifies, its host), the last success, the last failure with its classified reason, and the deadline the link's
  freshness sets (the policy's 7 days, a certificate's end, a cached secret's limit). It reports them with its status and shows them in `dbdatakit status`; the console also records each peer's last fetch itself, so a
  peer that stops reporting still shows; the console's Monitoring
  shows every peer's links in one view, shows a failure's reason class (not its text) to the viewer role, warns when a link has failed for an hour, and raises an error a day before a deadline. Example: a Gateway
  in a DMZ whose firewall blocks the console shows "policy: last fetched 3 days ago, refused by network; reads stop in 4 days". The model lives in
  `DbDataKit.Monitoring` beside the run health, and every link of this subject and of OPENBAO reports through it.
- **Zones in the policy.** Each group belongs to named DbDataKit security zones; a rule that grants a secret or a source outside the group's zones is refused when the
  policy is saved, and each zone names the zones it may copy secrets to (none by default).
- **A restored console** sets the policy's number to at least the current time, so it is above anything published before.
- **People's command lines** sign in pinned to the root's fingerprint, as the join is, never trusting a certificate on first use.
- **What a taken-over console can do** is written in `docs/security.md`: it can show and change screens and ask the signer for what the signer's
  rules allow; it holds no signing key and sees no secret's value. The published certificate list, the alerts and the vaults' audit logs, kept off
  the console, show any attempt.
- **The console's calls to a server** keep the console's token for what a person may do (it carries the person's claims, which is IDENTITY's), over
  mutual TLS that proves the caller is the console.
- **The Windows front** passes a trusted suite peer's calls to the console through unopened, on a listener of the console for peers (as it passes 7822, 7840
  and 7860), so the peer's certificate reaches the console; the front checks the certificate of each service it serves with the library.
- **Command lines that published or managed from a person's desk** (`RunnerPublishClient`, `StorePublishing`, `AppsRemote`, `group-key take`) get
  no sign-in of their own: publishing and managing are console operations (CLI). Their pairing codes and the stores that kept the pairings go; a
  path that only worked through a pairing goes with it, and `group-key take` reaches an instance with the console's own certificate.
- **OpenBao** signs trusted suite peers in by these certificates and takes its rules from the same policy (OPENBAO), so secrets add no second trust scheme.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| TRUST-1 | **The signer and the rules against a taken-over console** (owner, 2026-12-22). Built and described in `docs/suite-trust.md`: the authority (root, issuing and policy keys), certificates at the service and host joins with renewal over the console's listener for trusted suite peers (mutual TLS and a signed nonce), `DbDataKit.Trust`, `trust-policy/1` published signed every hour with the revocation and issued lists, the stale ceiling (at most 30 days), link health with Monitoring, and `trust status`, `export-root`, `replace-keys` and `confirm-restore` on the console's command line. What is left: the signer, a DbDataKit service of its own in its own container reached only from the console's container through the host, takes the issuing, policy, management-token and publisher keys out of the console and issues and signs by its own rules (a certificate only for a join token it recorded, a policy only after checking the change); its own approver list and a second administrator's passkey approval for widening changes (an install setting, on by default with two or more administrators), with the passkey challenges made over the change's digest and verified by the signer, and each widening change written to the signer's host's journal; a fresh passkey sign-in for setting or rotating a secret, changing the policy, making a join token, forgetting a peer and exporting keys; a service's join reaching the signer through its machine's host, signed with the machine key, and renewals issued by the signer against the peer's signed request; secret writes through the signer (with OPENBAO-3); `trust export-root` and `trust replace-keys` moved from the console's machine to the signer's, and setup that does not finish until the root is exported; the signer's records never rolled back by an upgrade's way back; a short-lived management key (one hour) the signer signs for the console, the signer a link with a deadline; the identity home's signed sign-in of the person the console speaks for, which a server checks; each peer sent only its zones' part of the policy; the stale ceiling per group and a signed policy imported from a file; `dbdatakit status` showing a peer's links, and the console recording each peer's last fetch itself | none | L | the console's container holds no signing key; a certificate for a join token the signer did not record is refused; a widening policy change without a second approval is refused; a sensitive action with only an old session is refused; a peer of a zone is sent no rule, certificate or secret name of another zone; `dbdatakit status` on a peer shows its links, and a peer that stops reporting still shows its last fetch on Monitoring |
| TRUST-2 | **Every call between trusted suite peers on the standard** (owner, 2026-12-22): the console's calls to servers and the hosts' calls to the console move to mutual TLS checked by the library (the per-server trust list, its rollover and the host's signed requests go); the Runner's calls to a Gateway use the standard and the policy (the code pairing goes: `gateway add --code`, `gateways.json`, `GatewayNoun`, `GatewayPairings`, `GatewayPairingApi`, and the console's `server link`); the ODBC proxy accepts only certificates of the suite and decides each source read by the policy (the grant goes: `OdbcProxyGrant`, its issuer, its validator, `x-odbc-proxy-grant`); the pairing codes, announcements and the bundle token go (`PairingClient`, `ConsoleAnnouncer`, `ConsoleBundle`), and the command lines that used codes lose them with no sign-in added (the Store's `gateway` noun, `model publish` and `model unpublish`, and `apps ... --to` go, since they reached a Gateway only through a pairing; `group-key take` drops `--code`); the trust-list machinery goes (`ConsoleKeyRotation`, `KeyRotation`, `ConsoleCertificateRenewal`, `CertificateStatusEndpoint`, `OwnCertificate`); the Gateway's `GroupCertificate` goes (the instance certificate names the group); `GatewayLineageClient` and the data-change calls (`DataChangeNotifier`, `RunnerDataChanges`) use the standard; the console's token key reaches servers in the policy (`ConsoleSigningKey`, `ControlRunApproval`); the Windows front passes peers' calls to the console through and checks the services' certificates; the console's policy screen edits who may call what; with them go `PairingCodes` and `pairing-codes.json`, the console's `server pair`, `server pending-list`, `server confirm` and `server reject`, `server join`'s code input, `instance add` and the group join route, each removed command answered as an unknown command, and the `docs/ui-editors.md` row "Serving-group pairings of a product server" goes; `DbDataKit/docs/scale-out.md` is rewritten for joins by token, and the docs that describe pairing are updated: `DbDataKit/README.md`, `DbDataRunner/README.md` (its pairing parts), `DbDataGateway/README.md` (lines 174 to 188), `DbDataStore/README.md`, `DbDataWorkspace/README.md`, `Shared/src/DbDataKit.Web/README.md`, `Shared/src/DbDataKit.Hosting.Local/README.md`, `Shared/src/DbDataKit.State/README.md`, `docs/agent-tools.md`, `docs/apps-testing.md` and `docs/publishing.md` | TRUST-1 | L | the CI suites of the console, the Gateway, the Runner and the proxy pass with no pinned trust list, no pairing code and no grant left in the code; a Runner of a group the policy does not list is refused a proxy source naming the source and its group |

## Proposed decisions

### TRUST-P2: trusted suite peers join and renew on a listener of the console's own, port 7802 (awaiting the owner)

A machine with a Runner joins with `dbdatakit join --console https://console.example.com:7802 --token ... --suite-root sha256:...`; its Runner
renews its certificate on the same port every 20 days. People keep using `https://console.example.com:7800`. The join, the root, renewal and the
policy answer on 7802 only; on 7800 they are not found. On Windows the front passes 7802 through unopened, as it passes the management APIs, so
the trusted suite peer and the console see each other's suite certificates end to end; the front's own certificate no longer matters to a join, and
`dbdatakit front served` with its `front-certificates.json` (format `host-front-certificates`) is removed.

- A (built, recommended): a listener for trusted suite peers on 7802. The web address keeps the browser's TLS (the front's certificate on Windows, a
  certificate a person trusts), and the peers' listener asks for a client certificate without asking browsers for one. An administrator opens
  7802 wherever peers on other machines reach the console.
- B: one listener that asks for a client certificate optionally. A browser may then offer a person's certificate on the console's sign-in page,
  and on Windows the front, which ends TLS for 7800, would have to pass a trusted suite peer's certificate in a header the console trusts.

### TRUST-P3: a joining trusted suite peer reads the suite's root before it sends anything (awaiting the owner)

TLS never sends a self-signed root, so a trusted suite peer that holds only the root's fingerprint from its join command cannot check the console's chain
from the handshake alone. Example: `sudo dbdatakit join --console https://console.example.com:7802 --suite-root sha256:3f0c... --token ...` first
reads `GET /api/v1/trust/root`, accepting any certificate for that one read, keeps the root only when its SHA-256 is `3f0c...`, and then sends the
join over TLS that takes only a chain to that root. A wrong root sends nothing and names both fingerprints.

- A (built, recommended): read the root first. The read sends nothing secret, and the fingerprint proves the root, so the unchecked read cannot be
  used to pass for the console.
- B: put the whole root certificate in the join command (about 700 characters of base64). No extra read, but a command too long to type or read
  aloud, and a fingerprint is what a person compares by eye.

## Needs from other subjects

- OPENBAO: its sign-in by certificate uses TRUST-1's certificates, and its rules come from the policy.
- TRUSTZONES: TRUSTZONES-1's link between a Gateway group and a Runner group is a rule of the policy and the addresses, with no link credential of
  its own.
- ODBCPROXY: ODBCPROXY-4 and ODBCPROXY-5 read through the proxy under the policy (TRUST-2).

## Shared areas touched

`Shared/src/DbDataKit.Web` (tokens and management authentication), `Shared/src/DbDataKit.Join`, `Shared/src/DbDataKit.Hosting.Certificates`,
`Shared/src/DbDataKit.Host`, `Shared/src/DbDataKit.OdbcProxy`, the console's servers and configuration screens, `docs/formats.json`,
`docs/ui-editors.md`, `docs/configuration.md`, `docs/install.md`, `docs/odbc-proxy.md`, `docs/suite-listeners-and-auth.md`, `docs/security.md`.
