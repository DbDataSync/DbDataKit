# Listeners, protocols and authentication across the suite

What each service listens on and how each way of proving who you are is used. The libraries (`DbDataKit.*`) have no listeners of their own; they
are mounted into these services.

## 1. Services, listeners and protocols

| Service | Listener (default) | Protocol | TLS | Who may connect, and what it carries |
| --- | --- | --- | --- | --- |
| **The console** (`dbdatakit-console server run`) | `https://localhost:7800`, or the next free port of 7800 to 7819, kept in `settings.yaml` (`--listen`) | HTTPS (HTTP/1.1 and 2): the web app, the API behind it, the sign-in controllers, `/health*` and `/version` | the console's own certificate | People (browsers); the relay below |
| | the listener for trusted suite peers: port 7802 on the web address's host, or `--peers-listen` | HTTPS: the suite's root (`GET /api/v1/trust/root`), the joins (`POST /api/v1/join`, `POST /api/v1/join/host` and a machine's service tokens), renewal (`POST /api/v1/trust/renew`), the policy (`POST /api/v1/trust/policy`), a vault node's certificate (`POST /api/v1/trust/vault`), the certificate of the zone's reconciler on the node's machine (`POST /api/v1/trust/vault/reconciler`) and its zone's seal key (`POST /api/v1/trust/vault/seal`, `.../seal/waiting`, `.../seal/given`, `.../seal/set-up`, `.../seal/state`), the audit log's settings (`POST /api/v1/trust/vault/audit-settings`) | the console's suite certificate, and the peer's own on renewal, the policy, a vault node's and a reconciler's certificate and the audit log's settings ([suite-trust.md](suite-trust.md#the-consoles-listener-for-trusted-suite-peers)) | Servers and machines joining; peers renewing their certificate and fetching the policy |
| | same listener, `/relay/<server>/api/...` and `/relay/<server>/hubs/...` | HTTPS in, then HTTPS out to the managed server over mutual TLS with the suite certificates; SignalR (WebSocket) for the hubs | in and out | The console calls a managed server as the signed-in person (a signed token) and relays the answer |
| **The Gateway** (public listener) | `public.listen` (every address; a free port of the Gateway's block, 7820 to 7839, chosen at the first start) | HTTPS (HTTP/1.1 and 2): the identity home, apps, store, views, feeds and MCP, each under its path; a module with a `listen` of its own answers there instead | per name asked: the certificate the group's host-name list gives it, else the Gateway's own (`docs/serving-layer.md`, "Host names") | People (browsers), apps, scripts, report servers and agents |
| **The Gateway** (Flight listener) | `flightsql.listen` (every address; a free port of the block, chosen at the first start) | gRPC over HTTP/2: Arrow Flight SQL (`Handshake`, `GetFlightInfo`, `DoGet`, prepared statements, and `DoAction` for the standard Flight SQL actions only), and semantic requests on a source `semantic:<model>` | `Tls.Mode`: `SelfSigned`, `File`, `Store`, or `None` (credentials then travel as Basic); a name on the group's host-name list gets the certificate the list gives it | Database clients (ADBC, JDBC, ODBC bridges) and the Runner's tasks |
| **The Gateway** (management listener) | `management.listen` (the loopback address; a free port of the block, chosen at the first start), on by default (`management.enabled: false` turns it off; it needs TLS) | HTTPS (HTTP/1.1 and 2): `/api/v1/...` (with `/api/v1/state` and the maintenance mode), the join's callback, `/health*`, `/version`. A management path on the Flight port is a 404 and the reverse | its suite certificate once it joined (its own certificate before); it asks for the caller's | The console (its suite certificate and a signed token); a Runner in the areas the trust policy gives its group; a person's command line with a home access token |
| | local channel (`management.localChannel: true`) | one request per message on a named pipe (Windows) or a Unix socket (`channel.sock`) | none; the operating system's access list or file mode decides | The command line on the same machine, as an administrator |
| **The Runner** (`dbdatakit-runner server run`) | `https://localhost:7840`, or the next free port of 7840 to 7859, kept in `server.yaml` (`--listen`) | HTTPS: `/api/v1/...`, the join's callback, webhooks (`/api/v1/webhooks/...`), `/health*`, `/version` | its suite certificate once it joined (its own certificate before); it asks for the caller's | The console (its suite certificate and a signed token), a webhook sender with an HMAC signature |
| | `run/` in its volume | a Unix socket | none; mode 0700 | The task processes the Runner started |
| **The Workspace** (`dbdatakit-workspace server run`) | `https://localhost:7860`, or the next free port of 7860 to 7879, kept in `server.yaml` (`--listen`) | HTTPS: `/api/v1/...`, the join's callback, `/health*`, `/version` | its suite certificate once it joined (its own certificate before); it asks for the caller's | The console (its suite certificate and a signed token) |
| **The ODBC proxy** (`dbdatakit-proxy-x64`, `dbdatakit-proxy-x32`) | management on the first free port of its block (`listen:`, for example 7880); Flight on the next (`flight_listen:`) | HTTPS for management; Arrow Flight over gRPC for reads | its suite certificate; the Flight listener requires the caller's suite certificate | The console on management; on Flight, a Runner or Gateway whose group the trust policy lets read the source ([odbc-proxy.md](odbc-proxy.md)) |
| **Child processes under `DbDataKit.Hosting.Children`** (a parent that starts a child) | a named pipe (Windows), a Unix socket (elsewhere), or loopback TCP when asked | the child's own message protocol | the operating system | The parent that started it |
| **XMLA forwarder** (a test tool, `Shared/tools/DbDataKit.Tools.XmlaForwarder`) | a TCP port it is told | raw TCP forwarding to SQL Server Analysis Services, with a recording | none | Test runs only; not shipped |

Every server that a console manages answers the same things on its management listener: `GET /health/live`, `GET /health` and `/health/ready`,
`GET /version` (all without a token). A server joins the console once, at a start with a join request in its data folder: it calls the console's
`POST /api/v1/join` and receives its suite certificate; every later call is made over mutual TLS with the suite certificates
([suite-trust.md](suite-trust.md#every-call-between-trusted-suite-peers)). The Gateway, the Runner, the Workspace and the ODBC proxy join the same way.

### Default ports

* The console, the Runner and the Workspace listen on the suite's ports, 7800 to 7899, each in a sub-block of its own: the console 7800 to 7819
  (default 7800, and 7802 for its listener for trusted suite peers), the Runner 7840 to 7859 (default 7840), the Workspace 7860 to 7879 (default 7860).
  With no `--listen`, a first start takes the default or the next free port of the sub-block and writes it to the server's settings file
  (`listen:`), and later starts use it (`docs/install.md`, "Ports").
* The Gateway's three listeners (public, Flight SQL and management) take free ports of its block, 7820 to 7839, at the first start. A module with a
  `listen` of its own listens there and is not on the public listener.
* No two services share a default port, and no default is one of Windows' default ports (`scripts/check_default_ports.py` fails when one is).

### Safe defaults to know about

* **The Gateway's management API in a container.** On a machine it is bound to the loopback address, on a port of the Gateway's block (7822 on a
  Gateway that found 7820 to 7822 free). The container image listens on 7822 on the container's addresses
  (`DBDATAKIT_Gateway__Management__Listen=https://0.0.0.0:7822` in `dist/images/Dockerfile.gateway`), so the console reaches it over the network
  the host service gives the two. The image does not expose the port, and the host service publishes it on the machine's addresses only when its
  settings name 7822 under the Gateway's `publish` ([host-service.md](host-service.md#the-settings-file)). Every call needs a token, but keep the
  port off public interfaces.
* **Health probes accept any certificate on loopback only.** A service's `health check` (the shared `HealthProbeClient` with
  `TrustLoopbackCertificate`) and the update helper's `VersionHealthProbe` accept the self-signed certificate when the address is this machine's
  own: they send a GET and read a status code and a version, never a secret. An address anywhere else is validated normally.

## 2. Authentication methods and the services that use them

Each service checks these itself on the listener named. A console calling a server through the relay is not a second method: the server sees the
signed token.

Columns: **Con** the console; **Gw-P** the Gateway's public listener; **Gw-F** its Flight listener; **Gw-M**
its management listener; **Run** the Runner; **Wks** the Workspace; **Prx** the ODBC proxy; **Local** local-only channels (the Gateway's local
channel, the Runner's task socket).

| Method | What it is | Con | Gw-P | Gw-F | Gw-M | Run | Wks | Prx | Local |
| --- | --- | :-: | :-: | :-: | :-: | :-: | :-: | :-: | :-: |
| **Passkey sign-in, session cookie** | WebAuthn passkey after an invitation; an opaque session id in a cookie. At the console the passkey is one of its break-glass administrators', who hold `admin`; at the home the person's roles are the home's assignments and group mappings | yes (break-glass administrators) | yes (identity module) | | | | | | |
| **Invitation** | A single-use link (`/invite#<code>`) that registers a passkey; the console's first administrator's comes from `FIRST-RUN.txt`, everyone else's from the home | yes (break-glass administrators) | yes (identity module) | | | | | | |
| **Windows sign-in (Negotiate / NTLM)** | The home's `<issuer>/upstream/windows` trades a negotiated Windows identity for a session at the home; the SID is the credential, the UPN the address, and the group SIDs are the person's Windows groups, which the home's group mappings turn into roles at each sign-in. On Linux the home takes Kerberos only, with one of the Gateway's Kerberos accounts, and reads the groups over LDAP (`docs/kerberos.md`, "Windows sign-in on Linux"). When the host service runs the Gateway on Windows, the host's front negotiates and hands the home the person, with the client's address, in a signed header (`docs/host-service.md`, "The Windows front") | | yes (identity module) | | | | | | |
| **Entra sign-in** | The home is an OpenID Connect client of an Entra tenant; the id token's `groups` claim is the person's Entra groups, mapped the same way | | yes (identity module) | | | | | | |
| **OpenID Connect, relying party** | Authorization code with PKCE; the console keeps the home's refresh token protected and asks again for the person's roles every 5 minutes | yes, once a Gateway joined | | | | | | | |
| **OpenID Connect, provider** | Discovery, JWKS, ES256 id and access tokens, refresh tokens, groups mapped from Entra and Windows groups | | yes (identity module) | | | | | | |
| **Home access token** (`ddk_<id>_<secret>`) | A personal access token or a service account's, made at the home; sent as `Authorization: Bearer`, or as the password of Basic credentials. The console checks an MCP client's token at the home at each call (the answer kept for a minute); the Gateway checks it against the home's store | yes (`/mcp`) | yes | yes (handshake or `Bearer`) | | | | | |
| **Console token** (`X-DbData-Token`) | A short-lived (default 5 minutes) Ed25519-signed token naming the person, their roles and a ceiling; its audience is the server's instance id; a token id is spent once | issues it | | | yes | yes | yes | yes (management) | |
| **Join token** | A single-use, 128-bit token the console makes (`setup invite`, the Add a server screen; 15 minutes by default, up to 24 hours), scoped to one product, a role ceiling and a group. The server calls the console's `POST /api/v1/join` once, on the console's listener for trusted suite peers, over TLS checked against the suite's root the command names, with a proof made from the token and a request for its suite certificate; the console keeps only a verifier, calls the server back, issues its suite certificate, and hands a Gateway or a Runner its group's key | issues and checks it | | | yes (joins) | yes (joins) | yes (joins) | yes (joins) | |
| **Suite certificate (mutual TLS)** | The certificate the suite's authority issues each trusted suite peer at its join and renews before it ends (30 days); each side presents its own and checks the other's kind and group; a peer other than the console calls only in the areas the trust policy gives its group ([suite-trust.md](suite-trust.md)) | issues it; presents it | | | yes | yes | yes | yes | |
| **Flight handshake, Windows (UPN)** | The handshake with the person's UPN as the user name and their Windows password, checked by the operating system (Windows only), resolved to the home user who holds that verified address (`Auth: windows: true`); throttled per user and client address | | | yes | | | | | |
| **Pass-through database credentials** | The client's user and password are written into the data source's connection and the database is the authority; a rejected login counts in the throttle | | | yes | | | | | |
| **JWT bearer / OIDC token** | `authorization: Bearer <jwt>` on each call, validated against an authority's keys or a shared HMAC key; mappings turn claims into data-source access | | | yes | | | | | |
| **Webhook signature** | `X-Signature: sha256=<HMAC of the body>` with the source's secret; replays are refused | | | | | yes | | | |
| **Client certificate and signed credential** | The caller's own certificate on the connection and a credential the console signed for that certificate's group, one source and one proxy | | | | | | | yes (Flight) | |
| **Operating-system access** | File mode or pipe access list on the local channel, a pipe or socket to a child, the Runner's task socket | | | | | | | | yes |

### Roles

Servers a console manages use one set of five roles, carried in the console token: **Viewer, Operator, Author, Approver, Admin** (`ServerRole`). A
joined server's **ceiling**, which the signed trust policy lists for it by name, caps what a token may claim; a token that claims more is refused, not trimmed. Admin holds the four other
roles, so a ceiling of Admin lets a token claim any of them. Author does not approve, and Approver does not author. A person's roles on a server
are the identity home's assignments and group mappings for that server; the console's break-glass administrators hold Admin on every server,
within the ceiling. Example: Vic holds Viewer on the console and no assignment on the Runner `runner-eu`, so the Runner's screens refuse him until an
administrator gives him a role there at the home. The Gateway's Flight clients have
no roles: a client may use the data sources that name one of its person's home groups, its token mappings or its pass-through setting, and a Gateway
publisher adds the publishing role on management.

### Credentials the services use outward

| Service | To | How |
| --- | --- | --- |
| Gateway | the databases | the data source's connection (mapped account, pass-through, integrated, token) with secrets resolved through `secret:` references |
| Runner | the databases and outside systems its tasks use | each slot's binding to a connection, with the login resolved from the Runner's own store; a Gateway as an Arrow Flight SQL source with the Flight handshake |
| Console | every joined server | its suite certificate, and a token signed with its management key, which the signer signs for an hour and the token carries ([suite-trust.md](suite-trust.md#the-consoles-management-key)); the server's peer name is recorded in `instances.yaml` ([configuration.md](configuration.md#what-a-join-records)) |
| Console | the identity home of the Gateway group `identity.home` names, the first Gateway that joined unless one is named | the client id and secret of its OpenID client, which the console registered there itself; the secret is in the console's secret store (`dbdatakit:server:identity-home:client-secret`), and the home's certificate is pinned to the fingerprint the Gateway reported |

## 3. Planned

* **A REST listener for semantic queries and a REST API generally**: Flight keeps its own endpoints.
* **A PostgreSQL wire-protocol listener** for semantic and saved queries.
