# TRUST: one way for the suite's parts to trust each other

## Goal

Every call from one part of the suite to another is trusted the same way. The console is the suite's certificate authority: it issues every
instance and every host a certificate at join that names its kind, its group and its instance, and renews it before it expires. Every call between
parts uses mutual TLS, and each side checks the other's certificate against the suite's authority. What a caller may do is decided by one policy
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

These local links are not calls between parts and keep their own schemes: a container and its host (the host's endpoint and the key it gives each
container), a sandboxed run and the host (`runs.sock`), the Windows service and the keeper's VM (the channel's key), the Windows front and a service
(`X-DbDataKit-Front`), and the Gateway and its 32-bit worker (a secret per launch). People and clients signing in (the identity home, access tokens)
are a person's identity, not a part's, and are IDENTITY's.

## The design

- **The suite's authority.** The console makes an authority key and certificate (ECDSA P-256) at its setup, kept in its own store; its certificate
  is the suite's root, which every part receives at join and keeps as its only trust anchor for calls between parts. A second console of the suite
  uses the same authority (CONFIG, "Which console is the source").
- **A part's certificate.** At join (the service join and the host's `dbdatakit join`), the part makes its key, which never leaves it, and the
  console issues a certificate for it: a URI name `dbdatakit:<kind>:<group>:<instance>` (kinds `console`, `gateway`, `runner`, `workspace`, `proxy`,
  `host`), its addresses as DNS and IP names, client and server use, valid 90 days. The part renews it over the same mutual TLS from 30 days before
  its end; an instance the console has forgotten is refused renewal.
- **Every call between parts** uses mutual TLS with the part's certificate on both sides, checked against the suite's root, its validity, and the
  revocation list below. One library does it for every listener and every client (`Shared/src/DbDataKit.Trust`); no part writes its own check.
- **The policy.** One file in the console's configuration repository (`trust-policy/1`) says what each caller may do: rules of the form "kind and
  group may call this service's area", "a Runner group or Gateway group may read this proxy source", "a group may read these secrets". The console
  publishes it, signed with the authority's key, to every part; each part checks its local copy, so a part enforces it while the console is down.
- **Revocation.** Forgetting an instance or a host puts its certificate on the revocation list, published with the policy; certificates are short
  enough that the list stays small. A lost authority key means every part joins again; the authority's key is in the console's backup.
- **The console's calls to a server** keep the console's token for what a person may do (it carries the person's claims, which is IDENTITY's), over
  mutual TLS that proves the caller is the console.
- **OpenBao** signs parts in by these certificates and takes its rules from the same policy (OPENBAO), so secrets add no second trust scheme.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| TRUST-1 | **The authority, certificates and the library** (owner, 2026-12-22): the console's authority made at setup and kept in its store; a certificate issued at the service join and at the host's join, renewed from 30 days before its end; `Shared/src/DbDataKit.Trust` checks a peer for every listener and client (root, validity, kind, group, the revocation list); `trust-policy/1` read, signed by the console and published to every part with the revocation list; `docs/formats.json` entries and the `docs/ui-editors.md` row for the policy | none | L | a test joins a Runner and a Gateway and each presents a certificate the other accepts; an instance forgotten on the console is refused by both and cannot renew; a policy not signed by the authority is refused naming the file |
| TRUST-2 | **Every call between parts on the standard** (owner, 2026-12-22): the console's calls to servers and the hosts' calls to the console move to mutual TLS checked by the library (the per-server trust list, its rollover and the host's signed requests go); the Runner's calls to a Gateway use the standard and the policy (the code pairing goes: `gateway add --code`, `gateways.json`, `GatewayNoun`, `GatewayPairings`, `GatewayPairingApi`, and the console's `server link`); the ODBC proxy accepts only certificates of the suite and decides each source read by the policy (the grant goes: `OdbcProxyGrant`, its issuer, its validator, `x-odbc-proxy-grant`); the pairing codes and announcements go; the console's policy screen edits who may call what | TRUST-1 | L | the CI suites of the console, the Gateway, the Runner and the proxy pass with no pinned trust list, no pairing code and no grant left in the code; a Runner of a group the policy does not list is refused a proxy source naming the source and its group |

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
