# TRUST: one way for the suite's members to trust each other

## Goal

A **member** is any program that has joined the suite and holds a suite certificate: each instance of the console, a Gateway, a Runner or the
Workspace, the host service on each machine, the ODBC proxy, an OpenBao node and the copy task between vault zones. People and their command
lines are not members: they sign in with their own token.

Every call from one member to another is trusted the same way. The console is the suite's certificate authority: it issues every
instance and every host a certificate at join that names its kind, its group and its instance, and renews it before it expires. Every call between
members uses mutual TLS, and each side checks the other's certificate against the suite's authority. What a caller may do is decided by one policy
the console publishes from its configuration: which kinds and groups may call which service, which data source and which secret. No direction has a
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

These local links are not calls between members and keep their own schemes: a container and its host (the host's endpoint and the key it gives each
container), a sandboxed run and the host (`runs.sock`), the Windows service and the keeper's VM (the channel's key), the Windows front and a service
(`X-DbDataKit-Front`), and the Gateway and its 32-bit worker (a secret per launch). People and clients signing in (the identity home, access tokens)
are a person's identity, not a member's, and are IDENTITY's.

## The design

- **The suite's authority.** At its setup the console makes a root (ECDSA P-256) that signs only two keys and is then kept only in the
  passphrase-sealed key export (`dbdatakit key export`), off the console's volume: an issuing key for members' certificates and a policy key for the
  policy. A stolen console key is replaced from the root without any member joining again. The root's certificate is the one trust anchor every member
  keeps, and the join command pins the root's fingerprint, not the console's own certificate, so a renewed console certificate never breaks a join.
  Only the source console of the suite issues certificates and signs the policy (CONFIG, "Which console is the source"); another console forwards.
- **A member's certificate.** At join (the service join and the host's `dbdatakit join`), the member makes its key, which never leaves it, and the
  console issues a certificate for it: a URI name `dbdatakit:<kind>:<group>:<instance>` (kinds `console`, `gateway`, `runner`, `workspace`, `proxy`,
  `host`, `vault` (an OpenBao node, its group the zone), `sync` (the copy task, OPENBAO-4), `signer` (below)); group and instance names allow no `:` and no glob
  characters, its addresses as DNS and IP names, client and server use, valid 30 days and renewed at two thirds of its life over the same mutual TLS; an instance the
  console has forgotten is refused renewal. The join keeps its role ceiling, which the certificate carries. Each certificate's start is backdated by
  the library's one clock tolerance, which every check uses.
- **Every call between members** uses mutual TLS with the member's certificate on both sides, checked against the suite's root, its validity, and the
  revocation list below. One library does it for every listener and every client (`Shared/src/DbDataKit.Trust`); no member writes its own check.
- **The policy.** One file in the console's configuration repository (`trust-policy/1`) says what each caller may do: rules of the form "kind and
  group may call this service's area", "a Runner group or Gateway group may read this proxy source", "a group may read these secrets". The console
  publishes it, signed with the policy key, to every member; each member checks its local copy, so a member enforces it while the console is down. The
  policy carries a sequence number and its issue time: a member refuses a lower number than it holds, and a console restored from a backup raises the
  number and asks before it admits again anything forgotten since. A member with no policy refuses every call except join, renewal and fetching the
  policy; a member whose policy is older than a day serves and warns on Monitoring. The policy also carries the console's token key, so a server learns
  it from the policy and not from a pairing.
- **Revocation.** Forgetting an instance or a host puts its certificate on the revocation list, published with the policy at once and every hour;
  a peer the console cannot reach accepts a revoked member for at most the certificate's remaining life. Forgetting also ends its OpenBao sign-ins. A lost issuing or policy key is replaced from the offline root; a lost root means every member joins again.
- **The signer.** The keys that make the suite's trust are held by a member of their own, the signer, not by the console: the issuing key, the
  policy key, the console's management-token key and the Azure parts issuer's key (OPENBAO). The signer runs in its own container with no web
  listener; only the console's container reaches it, through the host (as the egress sidecar is reached). It decides by its own rules, not the
  console's word: it issues a certificate only for a join token it recorded when the console made it, and signs a policy only after checking the
  change. A change that widens access (a new member kind or group, a group given a secret or a source, a new copy rule) needs a second
  administrator's approval with a fresh passkey sign-in, which the signer verifies; an install with one administrator can turn this off, and the
  console shows that it is off. A taken-over console can then show and change screens, but cannot issue itself a certificate, read a secret or widen
  the policy alone. The signer's keys are protected by its host's key (the TPM where the host has one) and are replaced from the offline root.
- **Fresh sign-in for sensitive actions.** Setting or rotating a secret, changing the policy, making a join token, forgetting a member and exporting
  keys each need a passkey sign-in made in the last few minutes, not only an open session, so a stolen session cannot do them.
- **What a certificate says comes from the join.** Its kind, group, ceiling and names are those of the join token the console made, never what the
  member asks for; every outbound call names the kind and group it expects, and the library refuses any other.
- **The list of issued certificates.** The console publishes, signed with the policy, the serial, kind and group of every certificate it issued;
  a member or a vault node refuses a certificate not on the list, so a console key used outside the console's own code shows on every peer. Every new
  instance and every policy change that widens a secret or source read raises an alert on Monitoring.
- **A ceiling on staleness.** A policy and revocation list carry an issue time and a next-update time. The console signs them again every hour
  even when nothing changed (a new issue time, the same content), pushes them, and a member also asks for them when an hour passes without one, so
  freshness measures contact with the console, not change. A member whose copy was issued more than 7 days ago (the default; a setting of the suite)
  refuses secret reads, proxy source reads and calls from peers until it has a newer one, so a cut-off member cannot honour a removed rule for ever;
  its cached secrets stay usable while its policy is fresh.
- **Link health, one model for every link between members.** Each member records, for every link it depends on (the console's policy and renewal, its
  vault, the ODBC proxy, a Gateway it notifies, its host), the last success, the last failure with its classified reason, and the deadline the link's
  freshness sets (the policy's 7 days, a certificate's end, a cached secret's limit). It reports them with its status, and the console's Monitoring
  shows every member's links in one view, warns when a link has failed for an hour, and raises an error a day before a deadline. Example: a Gateway
  in a DMZ whose firewall blocks the console shows "policy: last fetched 3 days ago, refused by network; reads stop in 4 days". The model lives in
  `DbDataKit.Monitoring` beside the run health, and every link of this subject and of OPENBAO reports through it.
- **Zones in the policy.** Each group belongs to named zones; a rule that grants a secret or a source outside the group's zones is refused when the
  policy is saved, and each zone names the zones it may copy secrets to (none by default).
- **A restored console** sets the policy's number to at least the current time, so it is above anything published before.
- **People's command lines** sign in pinned to the root's fingerprint, as the join is, never trusting a certificate on first use.
- **What a taken-over console can do** is written in `docs/security.md`: it can show and change screens and ask the signer for what the signer's
  rules allow; it holds no signing key and sees no secret's value. The published certificate list, the alerts and the vaults' audit logs, kept off
  the console, show any attempt.
- **The console's calls to a server** keep the console's token for what a person may do (it carries the person's claims, which is IDENTITY's), over
  mutual TLS that proves the caller is the console.
- **The Windows front** passes a member's calls to the console through unopened, on a listener of the console for members (as it passes 7822, 7840
  and 7860), so the member's certificate reaches the console; the front checks the certificate of each service it serves with the library.
- **Command lines that publish or manage from a person's desk** (`RunnerPublishClient`, `StorePublishing`, `AppsRemote`, `group-key take`) are a
  person, not a member: they use the person's access token (IDENTITY) over TLS checked against the suite's root, with no pairing code.
- **OpenBao** signs members in by these certificates and takes its rules from the same policy (OPENBAO), so secrets add no second trust scheme.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| TRUST-1 | **The authority, certificates and the library** (owner, 2026-12-22): the root made at setup and kept only in the sealed key export, with an issuing key and a policy key the console keeps; the join command pins the root; a certificate issued at the service join and at the host's join, valid 30 days and renewed at two thirds of its life, with one clock tolerance; `Shared/src/DbDataKit.Trust` checks a peer for every listener and client (root, validity, kind, group, the revocation list); `trust-policy/1` read, signed with the policy key, numbered so an older one is refused, and published to every member with the revocation list and the console's token key; `docs/formats.json` entries and the `docs/ui-editors.md` row for the policy; the policy and revocation list signed again every hour with a new issue time even when unchanged, pushed and also fetched by a member after an hour without one; the stale ceiling a setting, 7 days by default; link health in `DbDataKit.Monitoring` (last success, last failure and reason, deadline per link) reported by every member and shown on the console's Monitoring, with a warning after an hour of failure and an error a day before a deadline; the signer (its own container, reached only from the console's container through the host) holds the issuing, policy, management-token and Azure parts issuer keys and issues and signs by its own rules, with a second administrator's passkey approval for widening changes (an install setting, on by default with two or more administrators); a fresh passkey sign-in for setting or rotating a secret, changing the policy, making a join token, forgetting a member and exporting keys (owner, 2026-12-22) | none | L | a test joins a Runner and a Gateway and each presents a certificate the other accepts; an instance forgotten on the console is refused by both and cannot renew; a policy not signed by the authority is refused naming the file; an unchanged policy is signed again each hour and a member cut off from the console shows the failing link and its deadline on Monitoring; the console's container holds no signing key, a certificate for a join token the signer did not record is refused, a widening policy change without a second approval is refused, and a sensitive action with only an old session is refused |
| TRUST-2 | **Every call between members on the standard** (owner, 2026-12-22): the console's calls to servers and the hosts' calls to the console move to mutual TLS checked by the library (the per-server trust list, its rollover and the host's signed requests go); the Runner's calls to a Gateway use the standard and the policy (the code pairing goes: `gateway add --code`, `gateways.json`, `GatewayNoun`, `GatewayPairings`, `GatewayPairingApi`, and the console's `server link`); the ODBC proxy accepts only certificates of the suite and decides each source read by the policy (the grant goes: `OdbcProxyGrant`, its issuer, its validator, `x-odbc-proxy-grant`); the pairing codes, announcements and the bundle token go (`PairingClient`, `ConsoleAnnouncer`, `ConsoleBundle`), and the command lines that used codes use a person's access token; the trust-list machinery goes (`ConsoleKeyRotation`, `KeyRotation`, `ConsoleCertificateRenewal`, `CertificateStatusEndpoint`, `OwnCertificate`); the Gateway's `GroupCertificate` goes (the instance certificate names the group); `GatewayLineageClient` and the data-change calls (`DataChangeNotifier`, `RunnerDataChanges`) use the standard; the console's token key reaches servers in the policy (`ConsoleSigningKey`, `ControlRunApproval`); the Windows front passes members' calls to the console through and checks the services' certificates; the console's policy screen edits who may call what | TRUST-1 | L | the CI suites of the console, the Gateway, the Runner and the proxy pass with no pinned trust list, no pairing code and no grant left in the code; a Runner of a group the policy does not list is refused a proxy source naming the source and its group |

## Proposed decisions

## Needs from other subjects

- OPENBAO: its sign-in by certificate uses TRUST-1's certificates, and its rules come from the policy.
- TRUSTZONES: TRUSTZONES-1's link between a Gateway group and a Runner group is a rule of the policy and the addresses, with no link credential of
  its own.
- ODBCPROXY: ODBCPROXY-4 and ODBCPROXY-5 read through the proxy under the policy (TRUST-2).

## Shared areas touched

`Shared/src/DbDataKit.Web` (tokens and management authentication), `Shared/src/DbDataKit.Join`, `Shared/src/DbDataKit.Hosting.Certificates`,
`Shared/src/DbDataKit.Host`, `Shared/src/DbDataKit.OdbcProxy`, the console's servers and configuration screens, `docs/formats.json`,
`docs/ui-editors.md`, `docs/configuration.md`, `docs/install.md`, `docs/odbc-proxy.md`, `docs/suite-listeners-and-auth.md`, `docs/security.md`.
