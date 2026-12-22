# DbDataKit.Web

Trust between a console and the servers it manages (plan 13, W12).

## Rules

* **The client calls the server. A server calls a console once, to join it** ("Joining the console" below); every other call is the console calling the server. A server needs no credentials for any console and keeps running (schedules, replication, queries) when every console is gone; monitoring, notifications and run history are pulled by the console. A server calls *another* server only as that server's paired client, for one purpose (a Workspace publishing into a Gateway or a Runner, a Runner telling a Gateway's cache that data changed: see `OwnerScope`), never in a cycle.
* **A server can be paired with several clients** (a team console and an operations console, a standby, another server). Each pairing has its own key and role ceiling and is revoked on its own; nothing assumes the other end is a console.
* **The server is the security boundary.** A console hides what a user may not do, but the server checks every call itself and never trusts the UI.
* **Transport.** The management API is always HTTPS on a listener of its own (on the Gateway never the Flight port, never on the query path). It binds to loopback when the console is on the same machine; a bind address that is not loopback and not covered by TLS gives a start-up warning. Certificates are self-signed by default because the client pins the fingerprint at pairing.
* **Roles follow the command's effect class** (`ManagementAuthorization.RoleFor`): offline-only and target-read-only commands need Viewer; repo-file writes (a project's files and commits) Author; target data writes (run now, pause, cancel, restart) Operator; tracking-table changes and configuration (connections, data sources, replications, schedules, certificates) Admin; anything that changes a target's structure or data under a plan, Approver. The effective role is the lower of the user's role in the token and the client's ceiling; a long operation is authorised when it starts and runs to its end under that user.
* **Several clients at once.** Every write carries the version it was based on (`WriteGuard`) and a stale one is refused with the current version, never merged silently. The server audits the client id and the user of every change, and authors its configuration commits as `user name <console name>`.
* **Secrets.** No console holds database credentials. A secret typed into a console is sent once to the server's management API, which stores it in its own secret store; the console keeps only the reference.
* **A browser reaches a server only through the console** (the console relays every call; see `DbDataKit`'s README), so servers stay off the browser's network and pinned self-signed certificates work.
* **Compatibility.** A console and a server release on their own, so they can differ in version: see "Management API version" below.

## The token

* `ConsoleTokenIssuer` (the console): signs a short-lived (default 5 minutes, at most 10) token with its Ed25519 key. Claims: `iss` (console id), `aud` (the server's instance id), `sub` and `name`, `kind` (`user` or `console`),
  `roles` and per-project `projects`, `jti` (unique), `iat`, `exp`. A token of a person carries `signed_in: true` when the person made the call themselves at a
  console screen: the console's relay sets it for a request signed in with the console's session, and never for a call the console makes for an agent
  working as the person. A server that takes a decision only from a person, such as the Gateway's answer to an agent's step, checks it (`ValidatedToken.SignedIn`). Format: `base64url(header).base64url(claims).base64url(signature)` with header `{"alg":"EdDSA","typ":"dbdata-console","kid":<key fingerprint>}`.
  It travels in a header, so it works through reverse proxies.
* `ConsoleTokenValidator` (the server): the algorithm must be EdDSA and nothing else; the issuer must be a paired console (`IPairedClients`); the signature must verify with that console's key; then audience, expiry
  (30 s of clock skew forgiven), lifetime, the console's **ceiling** (a token claiming a role the ceiling does not allow is refused, not trimmed), and last that the token id has not been seen (`IReplayCache`).
  A refused token is never remembered, so garbage cannot fill the cache. The result carries a `TokenFailure` for the server's log; a caller is only told it was refused.
* `ServerRole` is a set: Viewer, Operator, Author, Approver, Admin. Operator, Author and Approver can read; Admin holds every other role (operator, author, approver and viewer); Author does not approve and Approver does not author; Publisher stands alone (`ServerRoles.Close`).
* `ConsoleSigningKey`: the key pair (BouncyCastle Ed25519, since .NET has none), its fingerprint, the 32-byte seed to keep protected.

## Pairing (server side)

A client is a console, another server or a command line (`ClientKind`); a server that has a state database keeps them in the `paired_client` table of its `trust` module (`StatePairedClients`), and also reads the `pairedClients` list of `server.yaml`, one flow mapping per client (`id`, `name`, `kind`, `publicKey`, `ceiling`, `paired`), which a server without a state database keeps.

* `PairedClientsFile` reads the list (the file's bytes are compared on every `Find`, so an `unpair` made by the command line takes effect on the server's next call) and edits it surgically (comments and the rest of the file stay). An entry that is not valid is skipped and named in `Problems`, never trusted. Edits take a lock between processes.
* `PairingCodes`: `server pair` makes a code (20 characters, 100 bits, shown once; only its hash is kept: in the `pairing_code` table of the `trust` module on a server with a state database, else in `pairing-codes.json` next to `server.yaml`). It works once, expires (10 minutes by default), and five wrong codes in a row cancel every code waiting.
* `PairingService.Pair(request)`: checks the shape of the request, then spends the code and adds the client with the ceiling the code carried. Pairing an id again replaces its entry (a new key). The outcome carries the server's instance id and certificate fingerprint for the client to pin. The HTTPS endpoint that calls it is `PairingEndpoint.MapPairing` (`GET` says which server and API version; `POST` pairs; a refusal is a `403` that does not say why).
* `PairingVerbs.Create(files)`: `pair [--max-role <roles>] [--name <label>] [--minutes <n>]`, `clients`, `unpair <client>` for a product's `server` noun (`Noun.With`). `--max-role` defaults to admin.

## Pairing (client side)

* **The code never crosses the wire.** Both ends hold a key made from the code (the hash the server keeps). The client's proof (`PairingProof.ForRequest`) covers its id, public key, kind and the fingerprint of the certificate it saw; the server's (`ForResponse`) covers its instance id, its certificate and the client. Someone who terminates TLS with their own certificate cannot make either, so the client pins the server it meant to and the server pairs the client that holds the code.
* `PairingClient.PairAsync(url, code, identity, kind, name)`: looks at the certificate, proves, checks the server's proof, and returns a `PairedServer` (instance id, certificate fingerprint to pin, API version, ceiling). `PairingClient.Pinned(fingerprints)` is the handler for every later call: it accepts the certificates of the server's trust list and no other, whatever they chain to. The console renews a server's certificate by adding the next one to that list before the server serves it (`ConsoleCertificateRenewal`, `ManagementCertificateEndpoints`; [docs/install.md](../../../docs/install.md#renewing-the-management-certificates)), so a renewal keeps the link.
* `ConsoleKeyStore` keeps the console's id and signing seed in the secret store (`dbdatakit:server:identity:signing-key`); a damaged entry is reported, never replaced. `InstanceRegistry` is the console's `instances.yaml` (id, name, url, the trust list of the server's certificates as `TrustedCertificates`, API version); an entry with no `certificates:` list is refused, naming the file and saying to join the server again; an entry without a pin, or over plain HTTP, is not trusted.

## Joining the console (`JoinTokens`, `JoinService`, `JoinClient`)

A server joins a console with a single-use token the console made for it (`docs/install.md`, "Pairing"). This library has both halves of the
exchange, the token table, the servers' `pair` command and their join step. The console maps the join route and makes tokens with
`dbdatakit-console setup invite` and its Add a server screen (`/api/join-tokens`: make one, list the waiting ones, cancel one); the Gateway, the Runner and
the Workspace have the `pair` command and run the join step at their start.

**The token.** `JoinTokens.Mint(scope, madeBy)` makes 128 random bits, written as 26 lower-case letters and digits, for one product, a role
ceiling and a group (`JoinScope`). It works for 15 minutes unless the caller gives a lifetime of up to 24 hours. `Normalize` accepts the token in
upper case and with dashes or spaces. The console keeps a `JoinTokenRecord` with the token's id, scope, who made it, when it ends, its refused
tries and whether it was spent or cancelled. In place of the token, the record holds its verifier: the public half of an Ed25519 key that
`JoinTokens.KeyFor` derives from the token with HKDF-SHA256. The verifier checks a join's signature and cannot make one, so a copy of the console's
state is not enough to join a server. `IJoinTokenStore` is where the records live (`MemoryJoinTokenStore` keeps them in memory; a store's `Update`
must be atomic for one record, so two joins cannot both spend a token). `StateJoinTokenStore` keeps them in the `join_token` table of the
`trust` state module: a change to a token is written only while the row's `row_version` is the one read, and made again otherwise, so this holds
on SQLite, SQL Server and PostgreSQL and for two consoles on one database. The table's `ended_at` (the earliest of the expiry, the spend and the
cancel) is the module's retention column, so the state's housekeeping removes a token 30 days after it stopped working.

**The join request file.** `JoinRequestFile` reads and writes `join-request.yaml` in the server's data folder, format `join-request/2`. `suite_root`
is the fingerprint of the suite's root; the console's address is its listener for trusted suite peers (port 7802 by default):

```yaml
# A join this server makes at its next start; the service deletes this file once it has joined. It holds a single-use token: do not copy it.
schema: join-request/2
console: https://console.example.com:7802
suite_root: sha256:3f0c9a5e7d1b2c4f6a8e0d2c4b6a8f0e1d3c5b7a9f1e3d5c7b9a1f3e5d7c9b1e
token: k7d2mq4x5vbn6r3ta2wq4zj7pa
address: https://runner1.example.com:7841
```

`address` is optional: without it the server sends the address it knows for itself. On Linux the file is written readable by its owner only.
`Read` returns null when there is no file. It refuses a file of another schema, a key the format does not have, a missing key or a value that is
not right, and the message names the file. `Delete` removes the file.

**The exchange.** `JoinClient.JoinAsync(file, self, pending)` runs on the joining server:

1. It derives the key from the token and signs a `JoinRequest` with it. The request names a random join id, the token's verifier, the product,
   the server's group if it has one, its instance id and name, the address the console calls it at, the fingerprint of the certificate it presents
   there, its own Ed25519 public key, its compatibility generation and a certificate request for its suite key. The signature also covers the
   suite root's fingerprint from the file, so a request signed for one suite is refused by any other. The token itself is never sent.
2. It reads the suite's root from the console's `GET /api/v1/trust/root` (`SuiteRootPin.FetchAsync`) and keeps it only when its fingerprint is
   the one in the file; TLS sends a chain without its root, so the root is read this way once. It then posts the request to the console's
   `POST /api/v1/join` (`JoinEndpoint.MapJoin`) over TLS that accepts only a certificate chaining to that root. When the console gives another
   root, nothing is sent, and the error names both fingerprints.
3. `JoinService.JoinAsync` on the console checks, in order: the request's shape, the compatibility generation, the token's verifier, the
   signature, that the token is waiting (not spent, expired or cancelled), the product and the group. The request's group must be empty or the
   token's.
4. The console calls the server back at the address the request named (`HttpJoinCallback`), with the certificate the request named pinned. The
   server's `POST /management/v1/join/callback` (`JoinCallbackEndpoint.MapJoinCallback`) answers only for a join id that `PendingJoins` holds,
   and signs the join id, the console, the address and the certificate with the server's key. The console checks that signature with the public
   key the request carried.
5. Only then does the console spend the token. It answers with its id, its name, the key its tokens are signed with, the ceiling, the group and
   the server's suite certificate (`JoinAnswer`), and hands the host the `JoinedServer` to record and pin. The server gets back a `JoinedConsole`; `AsPairedClient()` turns it
   into the paired client that validates the console's tokens.

**The server's group.** A console that passes `IJoinGroups` to `JoinService` is asked about the server's group once the token's checks passed and
before the callback (`PrepareAsync`): it refuses (`JoinGroupDecision.Refuse`, which counts as a refused try and tells the server why) or says what
to hand over (`JoinGroupHandover`). The answer then carries the group's key (`GroupKey`, base64 of 32 bytes), the listen settings of the group's first
instance for a further instance to take (`Listeners`, by their name in the server's settings file, such as `public.listen`) and the link of the group
with its partner group (`Link`, null while there is none), and `JoinedConsole` has the same three. The request carries what the console needs for
that: the server's own listen settings (`JoiningServer.Listeners`) and the key its group already holds, if any (`JoiningServer.GroupKey`). A server
that does not send them, and a console that answers without them, join as before. `ServerJoin.RunAsync` takes `keep`, which keeps what was handed
over (the product puts the key in its own store, a Gateway writes the ports) before the console becomes a client; when it fails, the token is spent, so
the request is deleted and the join step fails naming what could not be kept. The console's own groups are `ConsoleJoinGroups` in `DbDataKit.Server`.

The join route takes no credentials, because a joining server has nothing but its signature: the console's host maps it where its sign-in does not
apply.

**The server's side: `pair` and the join step.** `JoinPairCommand` is the one-word command `<program> pair --host --token
--suite-root [--address] [--repo]` (`--token -` asks for the token without echo at a terminal, or reads the first line piped in). It writes `join-request.yaml` into the server's data
folder and restarts the server's registered service (`ServiceRestarter` of `DbDataKit.Hosting.Cli`: the Windows service, or the systemd unit when it
is installed), then waits up to 90 seconds for the service to delete the request. With no service registered it prints the `server run` command
to start. `ServerJoin.RunAsync` is the join step: with a request in the data folder it joins while the server's listener is up (so it answers
the callback), adds the console as a paired client, keeps the console's address and certificate thumbprint in the group's settings
(`JoinedConsoles`, the setting `joined-console:<console id>`) and deletes the request. A refused join keeps the request and throws
`ServerJoinException` with the console's answer; the server turns it into the join step's failure (`StartupStepException.JoinFailed`), so the
start stops and `startup-failure-<program>.txt` names the console and what it said.

```
$ dbdatakit-runner pair --host https://console.example.com:7802 --token k7d2mq4x5vbn6r3ta2wq4zj7pa --suite-root sha256:3f0c...
Wrote the join request /var/lib/dbdatakit/runner/join-request.yaml; the server joins https://console.example.com:7802 at its next start.
Restarted the service; waiting for it to join ...
Joined https://console.example.com:7802.
```

**Refusals.** Each refusal is a `403`, except a request that is not a join (`400`) and a server more than one compatibility generation away
(`409`, answered before the token is looked at). Every join and every refusal is written to the audit (`IAuditLog`, command `server.join`). The
entry names who made the token and the token's id, never the token's value. A token the console never made is audited as made by `unknown`.
The joining server is told why it was refused only after its signature proved it holds the token (the token was used, it expired, it was made
for a gateway). A server without a valid signature is told only that the console did not accept the join. A wrong signature, another product,
another group and a callback that fails each count as a refused try, and the fifth refused try cancels the token. A wrong console thumbprint is
refused on the joining server alone: the handshake fails, so the console receives nothing to audit and the token stays waiting.

Example: a token minted for scope `runner`, ceiling operator, group `night`, by user `user-7`. The Runner's `JoinClient.JoinAsync` reads the file
above; the console calls `https://runner1.example.com:7841` back, spends the token and audits `server.join` `joined` with `user-7` and the token's
id (`jt-` and 16 hex digits). The Runner gets a `JoinedConsole` with the ceiling operator and the group `night`. A second join with the same file
throws `JoinFailedException` with "The join token was already used", and that refusal is audited too.

## Management API version

`ManagementApi.Version` is the integer version of the management API (plan 13, D17). A server says it at pairing and in the `X-DbData-Api-Version` header of every response (`UseManagementApiVersion()`); a client supports its own version and the one before (`ManagementApi.Supports`), and `ManagementVersionHandler` (what `PairingClient.Pinned` returns) states the client's version on every request and refuses the response of a server outside that range, or one that reports none, with `IncompatibleServerException` and a message that says which side to upgrade. Pairing checks it before it sends anything.

`SuiteCompatibility.Generation` is the **compatibility generation** of the suite (plan 24, section 2; 24a D1 and D2), an integer that a change bumps when it changes a contract between parts. "Release N" in "N and N-1" means a
generation, not a CalVer release. A part works with its own generation and the one before it, so a pair is within N and N-1 when the generations are at most one apart, either way (`SuiteCompatibility.Supports`). A server
states its generation and program version in the `X-DbData-Generation` and `X-DbData-Program-Version` headers of every response (`UseManagementApiVersion()` sets them, so `/version` carries them) and in the pairing hello; a
client states its own in the pairing request and on every call. `PairingClient.PairAsync` refuses a server further apart, and so does the pairing endpoint a client further apart (`409`, before the code is spent), and
`ManagementVersionHandler` refuses it on every call after that, so a server that was upgraded is reached again by the next call, with `IncompatibleServerException` and a message that names both program versions and
generations, how far apart they are and the side to upgrade. The management API integer is checked first and is untouched. A peer that states no generation predates the idea and is taken to be in range. The generation is
recorded where a pairing is: the console's `instances.yaml` (`generation`, rewritten when the server reports another; an older console ignores the key and an entry without it reads as none) and the paired client in the
group's state (the `trust` module's `paired_client.generation`). A single server's `server.yaml` is deliberately not written with it: the Gateway reads those entries with a strict schema, so the key would stop the release before this one from loading its own file after a rollback; an entry that a person gave a `generation` is still read.

## Key rotation

A client replaces its signing key without pairing again. `KeyRotationRequest` carries the new public key signed by the old key (it is the paired client asking) and by the new one (it holds what it registers), over the server's instance id, the client's id, a time and a nonce; `KeyRotationService` (the server, `MapKeyRotation`) checks both signatures, the minute either side of now and that the nonce is new, and replaces the key and nothing else. Old tokens fail on the next call, new ones pass. Asking again for the key already on record, signed by it, succeeds and changes nothing, so a console that did not hear the answer can retry.

`ConsoleKeyRotation.RunAsync(keys, registry)` is the console's side: `ConsoleKeyStore.BeginRotationAsync` makes the new key and keeps it beside the current one, each server is asked to take it, `InstanceRegistry.SetKey` records which key each server has (so the console signs for each server with the key that server knows, `ForKeyAsync`), and only when every server has the new key does `PromoteNextAsync` make it the current one. A server that could not be reached stays on the old key, which keeps working for it; running the rotation again continues.

The role check per command and the audit are in `ManagementAuthorization` and `ManagementIdentity`.

## Publishers and owner scope (`OwnerScope`)

A server client that publishes into a server (a Workspace's publisher key creating Gateway data sources) holds `ServerRole.Publisher`, whose ceiling is set at pairing (`server pair --max-role publisher`). `OwnerScope.Authorize(token, action, object)` is the rule the called server applies on every call: a Publisher may create (the object is then stamped `managed_by: <client id>`, `OwnerScope.Stamp`) and may change or delete only objects carrying its own id; an object made by hand, one that belongs to another client and the server's own policy (`ManagedObject.IsServerPolicy`) are refused with a reason for the log. An Admin is not limited by owner. Taking an object over (`--adopt`) is `OwnerScope.AuthorizeAdopt`: a person's act with the admin role, never a server client's. Taking an object over is `OwnerScope.AuthorizeAdopt` (an administrator's act as a person, never a server client's); the Gateway offers it as `POST /api/v1/data-sources/{name}/adopt` naming the client that takes the data source over (plan 13a, T12).

## Authenticating calls (`ManagementAuthentication`)

`UseManagementAuthentication(validator, refused)` puts the token check in front of every request under `/api/`: the token is read from the `X-DbData-Token` header and validated by `ConsoleTokenValidator`, and the validated token is on the request for the endpoint (`context.ManagementToken()`), which decides what the caller may do with `ManagementAuthorization`. A refused call is a `401` with no body; `refused` hears why, for the server's log. Pairing and key rotation are outside the prefix because a client that is not paired yet has no token. Every server of the suite uses it.

## Development mode (`DevelopmentAdministrator`)

A server started with `server run --development` signs nobody in. A request that brings no credentials is the development administrator, a person
every server names with the same user id and the name `Development administrator`, so the audit of a development instance agrees from the console to
the Gateway. A request that brings credentials is checked as before: a token that is not valid is refused.

What each server does with the flag:

- The console makes the person in its own users at the start, with the role admin. `SessionAuthenticationHandler` takes a request without a session
  as that person (`DevelopmentSignIn` is registered). `/api/auth/status` answers `"development": true`, and the
  web app shows a banner on every page. No first-run invitation is written.
- The Workspace and the Runner keep no people. `UseManagementAuthentication(..., development: true)` takes a call without an `X-DbData-Token` header as
  the person with every server role (`DevelopmentAdministrator.Token`), from a client named `development`.
- The Gateway makes the person in its identity home with every role on its server, and writes their personal access token to `development-token` in
  its data folder, readable by its owner only. A request to the `mcp`, store, feeds, views or apps module without credentials is that person, and an
  agent can send the token instead. Its management API works as the Workspace's.

The start refuses the flag at the folder step, naming it, when a listener is not on a loopback address (`127.0.0.1`, `::1`, `localhost`) or when the
process runs as a Windows service or a systemd unit (`DevelopmentFlag` in `DbDataKit.Hosting.Startup`). Example of a refusal:

```
$ dbdatakit-runner server run --repo ~/dev/runner --listen https://0.0.0.0:7840 --development
The start failed at the folder step: The server would listen on https://0.0.0.0:7840, which is not a loopback address. The flag --development
makes every request without credentials the development administrator, so it is for a server on this machine only. Start the server without
--development, or run it from a shell with every listener on 127.0.0.1, ::1 or localhost. The full reason is in ...
```

`scripts/dev-instance.sh start` starts the four services with the flag and copies the Gateway's token to `.dev/token`.
[docs/cloud-dev.md](../../../docs/cloud-dev.md) describes the development instance, its preview and its MCP tools.

## Audit and authorship

`ManagementIdentity.Entry(token, command, target, outcome, at)` makes the `AuditEntry` for a change (user and console from the token, never a value) and `IAuditLog` records it; every service's is `StateAuditLog` (`DbDataKit.State.Api`), in its state database; `FileAuditLog` keeps JSON lines in a file, for the standalone identity home. `ManagementIdentity.CommitAuthor(token)` gives the name and address a configuration commit is authored by, so the history of a config repository says who changed what and through which
console; `LocalAuthor` does the same for the local channel.

## Write version checks

`WriteGuard` makes a management write name the version it was based on. `RunAsync(key, expectedVersion, currentVersion, write)` takes a per-key lock, reads the current version
under it, and runs the write only if the two match (a null expected version means "create": nothing may be there). A stale write returns `WriteResult.Stale(currentVersion)` (or
throws `StaleWriteException` from `RunOrThrowAsync`), so the caller can read again, merge and retry. What a "version" is stays the caller's choice (a content hash for a file); it is
read from the thing itself every time, so a change made outside the guard is caught too.


## Session sign-in (`DbDataKit.Web.Auth`)

How people sign in to a host with sessions (the console and the identity home): `SessionAuthenticationHandler` (the session cookie, re-read from the state database on every request; no cookie
signs nobody in), `PasskeyService` and `PasskeyOptions` (WebAuthn through fido2-net-lib, the relying-party checks), `BootstrapInvite` (the first-run invitation), `CurrentUser` (who is acting, their roles, and
the author of a config commit) and `Policies`. The accounts, sessions and invitations are the identity state module's (`IdentityUserStore`, `IdentitySessionStore` and `IdentityInviteStore` of `DbDataKit.State`); an account
holds no role.

What a signed-in person may do is the host's answer: a host registers an `IHostRoles`, and the handler puts the roles it gives for the person on the principal as role claims named like server roles
(`admin`, `viewer`, `operator`, ...; `RoleClaims`). The console answers with `admin` for its own accounts (its break-glass administrators) and with what the identity home gives a person of the home in the app
`console`. A host that registers none gives its sessions no role: the identity home's own sessions sign a person in to the home's pages and to their own access tokens (`Policies.SignedIn`), and
everything else there is the console's call through the relay. The policies `Policies.Admin` and `Policies.Viewer` need the role claim `admin` and `viewer`. The settings
`<Product>:Auth:Windows` and `<Product>:Auth:Network` are not read: `AuthOptions.FromConfiguration` refuses a configuration that has either one, naming the setting.

Nothing in it is one product's. `AuthProduct("DbDataKit")` derives the configuration section (`DbDataKit:Auth`), the cookie (`dbdatakit.session`), the scheme, the user-id claim, the invite command and the author a
product's own changes are attributed to, so two products on one machine never share a cookie. A product passes its `AuthProduct` to `AuthOptions.FromConfiguration` and `PasskeyOptions.FromConfiguration` and registers
the handler under `AuthProduct.SchemeName`.

An MCP client's token (`IAgentClientCredentials`): a host that registers one has the handler accept `Authorization: Bearer <token>` for tokens
that start with its `Prefix`. The token signs in as the person who registered the client, and the principal carries the client's name
(`AgentClientClaims`). A host that makes an operation's caller passes the person's caller through `AgentClientClaims.Caller(user, caller)`:
for a principal signed in with a client's token it becomes an agent's call through that client (`OperationConnection.McpClient`, `Via` the
client's name), so the agent data rules and an agent's approvals hold for it. The console registers one (`McpClientCredentials`, over the
`agents` state module's clients; docs/agent-tools.md, "MCP clients").

`CertificateStatusEndpoint` (UI10): `app.MapCertificateStatus(() => certificate)` maps `GET /api/v1/certificate` for a server that presents one certificate (Build, Store, Runner; the Workspace server still has to add it): the subject, issuer, thumbprint, names, `days_left` and `needs_renewal` (inside 30 days of the end), in the shape of the Gateway's route, never the key. A paired console's token with any role is enough. `MapManagementCertificate` adds the staged certificate to that answer, and `MapCertificateRenewal` adds the calls the console renews with: `POST /api/v1/certificate/next`, `POST /api/v1/certificate/switch` and `PUT /api/v1/certificate/console` (admin, audited as `certificate.stage`, `certificate.switch`, `certificate.trust_console`). The console's Monitoring reads it for every server and for the console itself.
