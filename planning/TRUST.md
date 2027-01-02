# TRUST: one way for trusted suite peers to trust each other

## Goal

The terms used here (DbDataKit service, trusted suite peer, DbDataKit security zone) are defined in `docs/architecture.md`, "Terms".

Every call from one trusted suite peer to another is trusted the same way. The suite has its own certificate authority, held by the signer (below): it issues
every instance and every host a certificate at join that names its kind, its group and its instance, and renews it before it expires. Every call between
peers uses mutual TLS, and each side checks the other's certificate against the suite's authority. What a caller may do is decided by one policy,
authored in the console's configuration and signed by the signer: which kinds and groups may call which service, which data source and which secret. No direction has a
credential, pairing or pinning scheme of its own.

## What exists today

The authority, the certificates, the signed policy and the calls between trusted suite peers are built (`docs/suite-trust.md`,
`Shared/src/DbDataKit.Trust`, `SuiteListener`, `SuiteClient` and `SuiteAccess` in `Shared/src/DbDataKit.Web`):

- **The console to a server**: mutual TLS with the console's suite certificate, expecting the server's kind, group and instance, and a token per call for
  the person's claims, checked against the console key the policy carries (`PolicyConsoles`).
- **A server or a host to the console**: the join by token, then its suite certificate on the console's listener for peers (7802).
- **A Runner to a Gateway**: its suite certificate, in the areas the policy's `call` rule names (`data`, `lineage`), to the Gateways its group's
  `runner.yaml` lists under `gateways`.
- **A Runner or a Gateway to the ODBC proxy**: its suite certificate; the proxy decides each source read by the policy's `read_source` rule.
- **People-facing listeners** keep certificates of their own: the console's web address, and the Gateway group's public and Flight SQL listeners,
  which share one certificate in the group (`GroupCertificate.cs`; `docs/suite-trust.md`, "The certificate a person's client sees").
- **The console to the identity home**: an OIDC client secret and the home's pinned certificate (`ConsoleHome.cs`).

These local links are not calls between trusted suite peers and keep their own schemes: a container and its host (the host's endpoint and the key it gives each
container), a sandboxed run and the host (`runs.sock`), the Windows service and the keeper's VM (the channel's key), and the Windows front and a service
(`X-DbDataKit-Front`). People and clients signing in (the identity home, access tokens)
are a person's identity, not a peer's, and are IDENTITY's.

## The design

- **We keep our own signer, and it stops growing** (owner, 2026-12-29, after a Fable review of this direction). Two comparisons made with the owner on 2026-12-29 (SPIRE, OpenBao's PKI engine, step-ca, AD CS, Teleport; not kept)
  found that a product could replace only issuing, joining and renewing certificates, about a third of the trust code; the policy each peer enforces
  while the console is down, one OpenBao cluster per zone with its reconciler, and the defences against a taken-over console stay ours under every
  option. So the signer gains no new certificate-authority features beyond the open work here and the security review's findings. The suite moves to
  SPIRE (SPIFFE's reference server) for issuing and joining when one of these happens (owner, 2026-12-29): the suite runs on Kubernetes;
  the signer must run in more than one place (two consoles, or a standby); a customer needs SPIFFE interoperability that publishing the suite's
  trust bundle cannot meet; an outside review after TRUST-1 and the key list (`docs/suite-trust.md`, "The key list") finds a high-severity flaw in the signer's protocol; or the next
  certificate-authority feature is about to be built. Kubernetes and more than one console are both intended eventually, so the move to SPIRE is
  expected, not only possible: it is planned together with whichever of the two comes first. On Kubernetes no host service starts the containers,
  and SPIRE proves a service from Kubernetes' own facts; more than one signer must share keys and records, which SPIRE's servers do over one
  database. Peers are named in SPIFFE's form
  (`docs/suite-trust.md`, "A trusted suite peer's certificate"), so after that move the names in the policy, OpenBao's roles and the logs stay the same; the issued and revocation lists still need a
  source. The owner marks `signer-protocol` frozen in `docs/formats.json` only after a security review by a person or firm that did not write it.
- **The suite's authority.** At setup, a command on the signer's machine makes a root (ECDSA P-256) that signs only two keys and is then kept only off the machine:
  today in its passphrase-sealed export (`signer export-root`), later in the suite's key backup (BACKUPRESTORE-2), never on the console's volume: an issuing key for trusted suite peers' certificates and a policy key for the
  policy. A stolen console key is replaced from the root without any peer joining again. The root's certificate is the one trust anchor every peer
  keeps, and the join command pins the root's fingerprint, not the console's own certificate, so a renewed console certificate never breaks a join.
  The signer issues every certificate and signs the policy; the console only carries requests to it and distributes what it issues and signs, and a
  console other than the source console of the suite (CONFIG, "Which console is the source") forwards to the source.
- **A trusted suite peer's certificate.** At join (the service join and the host's `dbdatakit join`), the peer makes its key, which never leaves it, and the
  signer issues a certificate for it, which the console passes on: a SPIFFE ID `spiffe://<trust domain>/<kind>/<group>/<instance>`, with no group segment for a kind that has no group (kinds `console`, `gateway`, `runner`, `workspace`, `proxy`,
  `host`, `vault` (an OpenBao node, its group the DbDataKit security zone), `reconciler`); group and instance names allow no `/` and no glob
  characters, and each kind has a fixed number of segments, its addresses as DNS and IP names, client and server use, valid 30 days and renewed at two thirds of its life over the same mutual TLS; an instance the
  console has forgotten is refused renewal. The join keeps its role ceiling, which the certificate carries. Each certificate's start is backdated by
  the library's one clock tolerance, which every check uses.
- **Every call between trusted suite peers** uses mutual TLS with the peer's certificate on both sides, checked against the suite's root, its validity, and the
  revocation list below. One library does it for every listener and every client (`Shared/src/DbDataKit.Trust`); no peer writes its own check.
- **The policy.** One file in the console's configuration repository (`trust-policy/1`) says what each caller may do: rules of the form "kind and
  group may call this service's area", "a Runner group or Gateway group may read this proxy source", "a group may read these secrets". The signer
  signs it with the policy key and the console publishes it to every trusted suite peer; each peer checks its local copy, so a peer enforces it while the console is down. The
  policy carries a sequence number and its issue time: a peer refuses a lower number than it holds, and a console restored from a backup raises the
  number and asks before it admits again anything forgotten since. A peer with no policy refuses every call except join, renewal and fetching the
  policy; a peer whose policy is older than a day serves and warns on Monitoring. The console's tokens carry a management key the signer signed for
  an hour, and the policy names the suite's publisher keys, so a server learns both from the signer and not from a pairing (`docs/suite-trust.md`).
- **Revocation.** Forgetting an instance or a host puts its certificate on the revocation list, published with the policy at once and every hour;
  a peer the console cannot reach accepts a revoked trusted suite peer for at most the certificate's remaining life. Forgetting also ends its OpenBao sign-ins. A stolen issuing or policy key is replaced from the offline root (`dbdatakit signer replace-keys`, while the signer still holds its keys); a lost signer folder or root means a new root and every peer joins again (`docs/suite-trust.md`).
- **The signer.** The keys that make the suite's trust are held by a DbDataKit service of their own, the signer, not by the console: the issuing key, the
  policy key, the suite's publisher key; it signs the console's management key for an hour. The signer runs in its own container with no web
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
    hourly signing but not the console's calls; the signer is a link with a deadline in link health. A stolen signer key is replaced from the root (a lost one means a new root)
    and the root signs a key list naming the new keys; each peer refuses what the old keys sign from the moment it holds the new list, and a peer
    the console does not reach takes the old keys until it learns of it (`docs/suite-trust.md`, "The key list").
  - The management key lets the console speak for a person only with the identity home's signed sign-in of that person, which the server checks.
- **Fresh sign-in for sensitive actions.** Setting or rotating a secret, changing the policy, making a join token, forgetting a trusted suite peer and exporting
  keys each need a passkey sign-in made in the last few minutes, not only an open session, so a stolen session cannot do them.
- **What a certificate says comes from the join.** Its kind, group, ceiling and names are those of the join token the console made, never what the
  trusted suite peer asks for; every outbound call names the kind and group it expects, and the library refuses any other.
- **The list of issued certificates.** The console publishes, signed by the signer with the policy, the serial, kind, group and SHA-256 fingerprint of every
  certificate the signer issued that has not ended and is not revoked; a trusted suite peer refuses a certificate not on the list by all four, so an issuing key used outside the signer shows on every peer. Every new
  instance and every policy change that widens a secret or source read raises an alert on Monitoring.
- **A ceiling on staleness.** A policy and revocation list carry an issue time and a next-update time. The signer signs them again every hour
  even when nothing changed (a new issue time, the same content), the console pushes them, and a trusted suite peer also asks for them when an hour passes without one, so
  freshness measures contact with the console, not change. A peer whose copy was issued more than 7 days ago (the default; a setting of the suite, at most the certificates' 30 days, per group where a site is offline for long; a signed policy can also be imported from a file, and a stale peer still accepts a pushed policy)
  refuses secret reads, proxy source reads and calls from peers until it has a newer one, so a cut-off peer cannot honour a removed rule for ever;
  its cached secrets stay usable while its policy is fresh.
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
- **What a taken-over console can do** is written in `docs/security.md`: it can show and change screens and ask the signer for what the signer's
  rules allow; it holds no signing key and sees no secret's value. The published certificate list, the alerts and the vaults' audit logs, which each
  node keeps on its own volume for at least 7 days whatever the console sets, show any attempt.
- **The console's calls to a server** keep the console's token for what a person may do (it carries the person's claims, which is IDENTITY's), over
  mutual TLS that proves the caller is the console.
- **The Windows front** passes a trusted suite peer's calls to the console through unopened, on a listener of the console for peers (as it passes 7822, 7840
  and 7860), so the peer's certificate reaches the console.
- **Command lines that published or managed from a person's desk** (`RunnerPublishClient`, `StorePublishing`, `AppsRemote`, `group-key take`) get
  no sign-in of their own: publishing and managing are console operations (CLI). Their pairing codes and the stores that kept the pairings go; a
  path that only worked through a pairing goes with it, and `group-key take` reaches an instance with the console's own certificate.
- **OpenBao** signs trusted suite peers in by these certificates and takes its rules from the same policy (OPENBAO), so secrets add no second trust scheme.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| TRUST-1 | **The signer and the rules against a taken-over console** (owner, 2026-12-22). Built and described in `docs/suite-trust.md`: the authority (root, issuing and policy keys), certificates at the service and host joins with renewal over the console's listener for trusted suite peers (mutual TLS and a signed nonce), `DbDataKit.Trust`, `trust-policy/1` published signed every hour with the revocation and issued lists, the stale ceiling (at most 30 days), link health with Monitoring, and `trust status`, `export-root`, `replace-keys` and `confirm-restore` on the console's command line; the signer's rules in `DbDataKit.Signer` (protocol `signer/1`, records `signer-records/1`), a certificate only for a join token it recorded and a join signed with it over the root, a renewal only of a certificate it issued and did not revoke, a policy only from a text that reads, numbered from its own records; on the console's machine the host runs the signer in a container of its own image with no network (`docs/host-service.md`, "The signer"), the signer makes its own root and keys at its first start, the console reaches it only through the host API's call `signer`, a console whose store still holds keys of a signer in its process is refused at its start, and `dbdatakit signer export-root|replace-keys|restore|confirm-restore|status` run on that machine; the host keeps a sealed copy of the signer's records each day in the folder `host.yaml` names, the newest 14, and `dbdatakit status` warns when none is named (`docs/host-service.md`, "Copies of the signer's records"); the signer runs in the console's process when the console runs with no host service or under a host started by hand. The signer holds the publisher key and signs each version the console deploys, and signs the console's management key for an hour; the policy names the publisher keys and every group takes a signature only from them, the Publishers screens list them, and the console's Monitoring has its `signer` link with the key's deadline; `dbdatakit signer revoke-console` revokes the console's own certificate when the console lost its key (`docs/suite-trust.md`, "The console's management key" and "When the console lost its key"; `docs/publishing.md`, "Who signs a version"). Each peer holds only its group's part of the policy, a group may have its own staleness ceiling (`groups:`), `dbdatakit signer export-policy` and `dbdatakit policy import` carry a part to a machine that cannot reach the console, `dbdatakit status` prints the host's links, and the console records each server's last fetch in its own link book (`docs/suite-trust.md`, "Each peer's part of the policy", "A peer that cannot reach the console" and "Link health"). What is left: the signer signs a policy only after checking the change; its own approver list and a second administrator's passkey approval for widening changes (an install setting, on by default with two or more administrators), with the passkey challenges made over the change's digest and verified by the signer, and each widening change written to the signer's host's journal; a fresh passkey sign-in for setting or rotating a secret, changing the policy, making a join token, forgetting a peer and exporting keys; a service's join reaching the signer through its machine's host, signed with the machine key; the console's own `trust export-root`, `trust replace-keys` and `trust confirm-restore` removed, and setup that does not finish until the root is exported; the identity home's signed sign-in of the person the console speaks for, which a server checks; the console records the links of servers and of the host of its own machine, so the links of the hosts of other machines show only in their own `dbdatakit status`: each host sends its links with its fetch of the policy (`POST /api/v1/trust/policy`, over its suite certificate), and the console keeps each host's last links in memory and adds them to `GET /api/v1/links`, each marked with the host's machine, so Monitoring shows them; a host that stops fetching shows its links as they were (owner, 2026-12-27). It changes the trust protocol, so it is built after the review in `planning/SECURITYREVIEW.md` | SECURITYREVIEW-1, TRUST-8, TRUST-10, TRUST-11, TRUST-12 | L | a certificate for a join token the signer did not record is refused; a widening policy change without a second approval is refused; a sensitive action with only an old session is refused; the ways a taken-over console gets a certificate today each need the approval: recording a join token, and a policy that places a vault node or widens a grant (the flag that said the caller is the console's machine goes in TRUST-11); the widening check compares the old and new policy's effective grants (each peer's role ceiling, who calls whom, who reads which path in which zone, where nodes run, a zone's `groups` and `secrets`, `copy_to`, the staleness ceiling, a proxy's address), with a test for moving a group into a zone and for widening a zone's `secrets`; the console revoking its own certificate needs the approval |
| TRUST-8 | **The role ceiling out of the certificate** (owner, 2026-12-29). Peers are named in SPIFFE's form and the trust domain is set at setup and written into the root (`docs/suite-trust.md`, "A trusted suite peer's certificate" and "The trust domain"). What is left: the role ceiling (`dbdatakit-ceiling:`, `SuiteAuthority.cs`) leaves the certificate, so a certificate carries exactly one URI, its SPIFFE ID, as SPIFFE's X.509 rule asks, and a renewed certificate has its ceiling at once. The security review found that a ceiling kept in the policy text the console writes could be raised by a taken-over console before TRUST-1's widening check exists (`planning/SECURITYREVIEW.md`, finding 4), so where the ceiling goes is the owner's answer to that finding; the review recommends the signer writing each part's ceilings from its own records (the token's ceiling kept on the certificate's row). Until then a certificate carries its name and at most one ceiling URI, and a certificate with any other URI is refused. Why not now: the owner has not answered the security review's finding on where the ceiling goes | none | S | an issued certificate has exactly one URI and its role ceiling is read by its name from where the owner's answer puts it, also straight after a renewal; a certificate with a second URI of any scheme is refused; a console that edits the policy text cannot raise a ceiling |
| TRUST-10 | **A server join issues only a server's kinds** (owner, 2027-01-02; the security review's finding on the signer's server join). Today `SuiteSigner.JoinAsync` refuses a machine's token only when `SuiteKinds.ForProduct(token.Product)` is null, and `ForProduct("host")` returns `host`. A taken-over console can then make a token for the product `host`, send the signer a server join with it, and get a `host` certificate for any address it states, such as the machine of a vault node; with that certificate the signer's `vault` call issues it the zone's vault and reconciler certificates. The fix: `JoinAsync` issues only the kinds a server joins as (`gateway`, `runner`, `workspace`, `proxy`), by a list of allowed kinds, and refuses every other kind (`host`, `console`, `vault`, `reconciler`) naming the kind. `docs/suite-trust.md`, "A machine's name", says that a machine's token joins only by the host join. | none | S | a `DbDataKit.Signer.Tests` test: a server join with a recorded token for the product `host` is refused naming the kind, and issues no certificate; a server join as each of `gateway`, `runner`, `workspace` and `proxy` is issued |
| TRUST-11 | **The policy names the machine of every vault node** (owner, 2027-01-02; the security review's finding on the console-machine flag). Today a zone whose policy names no node has one OpenBao node "on the console's machine", and the signer takes which host that is from the console's request (`ConsoleMachine`), so a taken-over console holding any host certificate can get the default zone's vault and reconciler certificates and its seal key; `RevokeUnplaced` keeps every vault and reconciler certificate of such a zone. The fix: `trust-policy/1` always names the machine of each vault node, the default zone's included; setup writes the console's machine into the default zone, and a policy whose OpenBao zone names no node fails to read naming the file and the zone (open format, changed in place, with a release note). The signer issues a vault, reconciler or seal answer only for a machine the policy names, and the flag `ConsoleMachine` leaves the signer protocol, the console (`ConsoleSuiteTrust.PlacedAsync`) and the host. `RevokeUnplaced` treats the default zone like any other, so it revokes a vault or reconciler certificate whose machine the policy does not name. `docs/suite-trust.md` and `docs/vaults.md` describe it. | none | M | a `DbDataKit.Signer.Tests` test: a `vault` call from a host certificate of a machine the policy does not name is refused for the default zone; the same call from the named machine is issued; a vault certificate of a machine the policy no longer names is revoked by `RevokeUnplaced`; a `DbDataKit.Trust.Tests` test: a policy whose OpenBao zone names no node fails naming the file and the zone; the console's setup test finds the console's machine named in the default zone |
| TRUST-12 | **Only servers read secrets and sources** (owner, 2027-01-02; the security review's finding on `read_secrets` and `read_source`). Today the rule reader places no limit on a rule's caller kind, so a signed policy with `caller: console` and `read_secrets: ["*"]` makes the zone's reconciler write the role `dbdatakit-read-console`, and the console's own certificate reads every secret of the zone; the same holds for `host`, `vault` and `reconciler`. The fix: `TrustPolicy.Read` refuses a `read_secrets` or `read_source` rule whose caller kind is not `gateway`, `runner`, `workspace` or `proxy`, naming the file and the line; the reconciler (`HostVaultRules.From`) skips such a rule in the part it is given and logs it, so a policy signed before the change cannot carry it; the ODBC proxy refuses a source read from any other kind. The list of kinds is defined once, in `DbDataKit.Trust`. | none | S | a `DbDataKit.Trust.Tests` test: a `read_secrets` rule and a `read_source` rule for each of `console`, `host`, `vault` and `reconciler` fail naming the line, and one for `runner` reads; a `DbDataKit.Host.Tests` test: `HostVaultRules.From` over a part with a `console` read rule writes no role for it |

## Proposed decisions

## Needs from other subjects

- OPENBAO: its sign-in by certificate uses TRUST-1's certificates, and its rules come from the policy.

## Shared areas touched

`Shared/src/DbDataKit.Web` (tokens and management authentication), `Shared/src/DbDataKit.Join`, `Shared/src/DbDataKit.Hosting.Certificates`,
`Shared/src/DbDataKit.Host`, `Shared/src/DbDataKit.OdbcProxy`, the console's servers and configuration screens, `docs/formats.json`,
`docs/ui-editors.md`, `docs/configuration.md`, `docs/install.md`, `docs/odbc-proxy.md`, `docs/suite-listeners-and-auth.md`, `docs/security.md`.
