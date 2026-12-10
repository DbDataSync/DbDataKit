# APPHOSTING: host names, modules and apps on the Gatew## Goal

A Gateway, or a group of Gateways, is the one public front door for what people open in a browser or call over HTTPS, so no separate web server or
proxy rule is needed per thing.

- **Listeners.** Each listener has its own addresses (IP and port) and rules: the public listener for browsers and HTTP APIs, the Flight SQL listener
  for SQL clients, and the management listener for the console.
- **Modules on the public listener.** Each built-in module (sign-in, store, views, feeds, MCP, apps) is served under a module path an administrator can
  change. A module path or the part under it says when what it serves is an API.
- **Apps.** An app is published as an app instance, which the Gateway serves with sign-in, data access as the signed-in person, and a sandbox. No one
  writes server code to host it.
- **Host names.** A host name is a name the Gateway answers for, with the certificate it serves for that name. A host binding links a host name to the app
  instance (portals included) at its root on the public listener. A module is never the target of a host binding. Host names are one concept, shared
  by the public and Flight SQL listeners, even though each listener stays separate: each serves every name with that name's certificate.
- **The default app host.** One host binding may be marked as the default app host. That mark is the only thing that makes it different from other
  bindings; there is no "root" or "primary" kind.
- **Certificates.** This subject covers which certificate goes with a host name and serving it when a client asks for that name. Importing, renewing and
  storing certificates belong to CERTIFICATES.
- **Nothing takes over the Gateway.** A binding, mount path or app name cannot hide a module or the Gateway's health checks.
- **One group, one answer.** Host names, bindings and certificates are stored once for the group, so every Gateway in it answers the same way.

The subject also holds two tasks outside this design: app code in child processes (APPHOSTING-7) and sign-in proven on real hosts (APPHOSTING-8).

on real hosts.

## Terms

| Term | Meaning |
| --- | --- |
| host name | A DNS name the Gateway answers for, with the certificate it serves for that name. Any listener that uses names uses the same host names. |
| host binding | The link of a host name to the app instance (portals included) at its root on the public listener. |
| default app host | The host binding marked as where apps are served by default. It is an ordinary binding with a mark. |
| sign-in host | The host name marked as the identity home's address: the issuer apps check and the name passkeys are tied to. |
| listener | A port the Gateway accepts connections on, with its own addresses (IP and port), protocol and rules. |
| public listener | The HTTPS listener for browsers and HTTP APIs. |
| module | A built-in Gateway feature served on the public listener: identity, store, views, feeds, MCP, apps. |
| module path | The path a module is served under: `/-/<module>`, after the listener's base path if one is set. |
| app | An authored, packaged web application. |
| app instance | One publication of an app, with its settings, data bindings, roles and host bindings. |
| portal | An app that frames other app instances under one header and home page. |
| mount path | The path an app instance is placed at inside a portal. |
| app frame | The Gateway's page at an instance's address: it runs the app in a sandboxed frame, hands it tokens, and draws the header around it. |
| default portal | How the app frame draws its header and home when the portal an instance belongs to cannot be used, for example when it is not approved: plain suite styling instead of the portal's. |
| console shell | The console's own web interface. It has nothing to do with apps. |
| reserved names | Names and paths an app, mount path or binding may not take: the `/-/` prefix, where the modules live. |
| trusted proxy | A proxy or load balancer in front of the Gateway whose forwarded headers are believed. |
| sign-in return address | The address the identity home sends a person back to after sign-in. |

Not used: "site", "root app", "primary", and "shell" on its own.

## URL examples

As the design has it. `data.example.com` is a name on the host-name list; the public listener listens on an address and port (`public.listen`, for
example `https://0.0.0.0:443`), and any name that reaches that address gets the same answers. A browser trusts the connection only for a name the
name's certificate covers.

**`data.example.com` with nothing bound and no default app host.**

| URL | What answers | What it serves |
| --- | --- | --- |
| `https://data.example.com/` | the public listener | 404: an HTML page for a browser, JSON otherwise |
| `/-/health/live`, `/-/health/ready` | the public listener | the health checks |
| `/-/identity/...` | identity module | sign-in and account pages (HTML), the OpenID Connect endpoints, and `/-/identity/api/v1/...` for the sign-in API and access tokens |
| `/-/store/api/v1/models/<model>/entities/<entity>/rows` | store module, JSON | master data: read, write, drafts, approvals |
| `/-/views/api/v1/dashboards/<name>` | views module, JSON (export returns a file, print an HTML page) | dashboards and reports |
| `/-/feeds/api/v1/queries/<model>/<name>` | feeds module, JSON | saved and ad-hoc semantic queries |
| `/-/mcp` | MCP module, one MCP endpoint | tools for AI agents |
| `/-/apps/sales/` | apps module, the app frame (HTML) | the "sales" app instance |
| `/-/apps/sales/_app/...` | apps module, files | the app's own files, loaded in the frame's sandboxed frame |
| `/-/apps/sales/api/v1/token`, `/data/...`, `/storage`, `/about` | apps module, JSON | the frame's calls, made as the signed-in person |
| `/-/apps/hub/`, `/-/apps/hub/reports/` | apps module | the "hub" portal's home, and the instance at mount path `reports` in it |
| `/-/apps/-/...` | apps module | the app frame's script and the sign-in return address |
| `data.example.com:7821` | Flight SQL listener, gRPC | SQL for BI tools and drivers, with `data.example.com`'s certificate |

**`portal.example.com` bound to the "hub" portal and marked as the default app host.** `https://portal.example.com/` is the hub portal's home and
`/reports/` the instance at that mount path. `https://data.example.com/` now redirects to `https://portal.example.com/`. Every `/-/` path answers on
both names.

**`sales.example.com` bound to the "sales" instance.** `https://sales.example.com/` is the sales app; every other path outside `/-/` is the app's.
`/-/apps/sales/` keeps working on every name.

**`sales.apps.example.com`, covered by the wildcard entry `*.apps.example.com`.** Binding the "sales" instance to it needs no new entry on the list;
the wildcard's certificate serves it.

**A base path of `/data`, behind a proxy that serves the Gateway at `https://example.com/data/`.** The store is at `/data/-/store/api/v1/...`, the
sales app at `/data/-/apps/sales/`, and a bound name's app at `/data/`.

**`sql.example.com` on the list.** BI tools connect to `sql.example.com:7821` and get that name's certificate; nothing is bound for Flight SQL.

## Design

- **One list of host names for the group.** It replaces `tls.hostnames`. The Gateway answers each name on the list, and every name serves the modules.
  Each name has its certificate: the self-signed certificate covers every name on the list by default, or an administrator gives one per name. The public and
  Flight SQL listeners serve every name on the list with that name's certificate. A host binding adds an app instance at the root of a name on the list. An entry may be a wildcard
  (`*.apps.example.com`, with its certificate), which covers any name one label under it; it replaces `apps.domain`.
  `identity.publicUrl` and `apps.publicUrl` become a choice of a name from the list. Every bound name is on the list or covered by a wildcard on it,
  so a name cannot be taken by an app without the administrator adding it there.
- **Two marks on the list.** The sign-in host is the identity home's address: the issuer apps check and the name passkeys are tied to, so moving it
  makes every person register their passkeys again. The default app host is where links to apps point when no request gives a name. They may be the
  same name. They replace `identity.publicUrl` and `apps.publicUrl`.
- **Modules live under `/-/`, apps own every other path.** On every name, bound or not, each module is at `/-/<module>` (`/-/identity`,
  `/-/store`, `/-/views`, `/-/feeds`, `/-/mcp`, `/-/apps`), so no app, mount path or binding can hide a module. `-` cannot start an app or instance
  name, so the prefix is the only reserved path. Module names under it are fixed; an administrator cannot rename them. The whole public listener may
  sit under one base path instead (for example `/data`, giving `/data/-/store/...` and apps under `/data/...`), for a Gateway behind a proxy that
  serves it at a sub-path.
- **Health is a module path too.** On the public listener the health checks are at `/-/health/live` (and `/-/health/ready`), with no exception to the
  rule. The console, Workspace and Runner keep `/health/live` at their root, since nothing on them can collide with it.
- **Every app instance is at `/-/apps/<instance>/` on every name.** That address is stable and nothing can take it. Shorter addresses come from a host
  binding (the instance at the root of a name) or a portal (the instance at its mount path inside a portal bound to a name). The apps module's own
  paths, such as the app frame's script and the sign-in return address, are under `/-/apps/-/`.
- **A name with nothing bound.** Its root `/` redirects to the root of the default app host; with no default app host, and for every other path outside
  `/-/`, it answers 404 (an HTML page for a browser, JSON otherwise).
- **No ownership check.** Only an administrator adds a name to the list, and the list is the control. When a name is added, the Gateway says whether it
  resolves to this Gateway and whether the certificate covers it, as a warning, so a name can be added before its DNS record exists. The DNS-TXT
  check of `custom` app addresses goes.
- **The management listener is outside the list.** It keeps its own self-signed certificate, which the console pins when the Gateway joins, so
  replacing a public certificate never changes what the console trusts.
- **Trusted proxies are the public listener's.** `public.trustedProxies` lists the proxies whose forwarded headers (`X-Forwarded-Host`, `-Proto`,
  `-For`) are believed. The listener applies them once, before it routes by host name, so every module sees the real host name, scheme and client
  address. `apps.trustedProxies` goes.
- **Sign-in return addresses.** Each bound name's return address is `https://<name>/-/apps/-/callback`. With the identity home on this Gateway, the
  Gateway registers them whenever bindings change. With the identity home on another server, the console lists each address to add there and warns
  while any is missing; the Gateway never writes to another server's identity home.
- **No host names in an app's manifest, no `primary`.** Only administrators put names on the list and bind them. A portal manifest's `addresses`
  field goes: loading a manifest that still has it fails with a message naming the field and saying host names are set by the administrator. The
  `primary` mark on an app address goes; the sign-in host and default app host marks replace it.
- **A path says when it is an API.** Under a module path, an HTTP API is at `<module path>/api/v<n>/...`. A protocol endpoint whose shape a standard
  sets keeps that shape: OpenID Connect's endpoints under `/-/identity`, and the MCP endpoint `/-/mcp`. Everything else under a module path is a page.
  Store, views and feeds already follow it; the identity home's API becomes `/-/identity/api/v1/...`.
- **The app frame's calls are per instance under `/-/`.** The token, data, storage and about calls are at `/-/apps/<instance>/api/v1/token`,
  `/data/...`, `/storage` and `/about` on every name, so each instance's session cookie stays limited to its own path and a bound name's root is
  entirely the app's. The app's own files, which the frame loads in its sandboxed frame, are at `/-/apps/<instance>/_app/...` on every name; at a
  bound name's `/` the app frame answers.

## What exists today

Built, before the design: every module under a `path` setting (`/identity`, `/store`, `/views`, `/feeds`, `/mcp`, `/apps`) on the public listener;
health at `/health/live`; app instances at `/apps/<instance>/` with the frame's calls at `/_token`, `/_data`, `/_storage` and `/_about` under it;
app addresses of kind `subdomain` (under a wildcard entry of the host-name list) and `custom` (with its own certificate secret and a DNS-TXT
check), with `primary`, SNI certificates and redirect URIs for them (`docs/apps.md`, `docs/serving-layer.md`, "The public listener").
The trusted proxies are built (`docs/serving-layer.md`, "Behind a proxy or load balancer"): `public.trustedProxies`, applied by the public listener
before it routes by host name; `apps.trustedProxies` is refused at start. The host-name list is built (`docs/serving-layer.md`, "Host names"): names and wildcards in the group's state, a
certificate per name on the public, Flight SQL and module listeners, the sign-in host and default app host marks, `publicPort`, warnings on save,
the console's Host names card; `tls.hostnames`, `apps.domain`, `identity.publicUrl` and `apps.publicUrl` are refused at start. Cookies are already host-only per name and there is one issuer. On a bound name, which module paths
answer depends on the order the modules start in. App code runs in the apps module's process. Windows sign-in on a domain-joined host and Entra
sign-in on a tenant run with fakes in CI only (`Shared/src/DbDataKit.Identity/README.md`, "Not yet run on a real host"); Windows sign-in on Linux
with a keytab is untested.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| APPHOSTING-2 | Modules under `/-/`: every module at `/-/<module>` with a fixed name; health at `/-/health/live` and `/-/health/ready` on the public listener; one base path for the whole listener; the identity home's API at `/-/identity/api/v1/...`; the per-module `path` settings go; every caller moves (the console's relay, the `health check` commands, install scripts, Compose files, docs) | none | L | each module answers under `/-/` on every name and under a base path; an old `path` setting is refused at start naming it; the console reaches every module; in CI |
| APPHOSTING-3 | Apps under `/-/apps/`: instances at `/-/apps/<instance>/`, the frame's calls at `/-/apps/<instance>/api/v1/token`, `/data/...`, `/storage`, `/about`, the app's files at `/-/apps/<instance>/_app/...`, the module's own paths at `/-/apps/-/`; the session cookie limited to the instance's path | APPHOSTING-2 | M | an app and a portal with a mounted instance work end to end at the new paths (the apps browser stories); the old paths answer 404 |
| APPHOSTING-4 | Host bindings: an instance bound to a name on the list, or one a wildcard covers, answers at that name's root, and only `/-/` stays the Gateway's there; an unbound name's root redirects to the default app host, otherwise 404 (HTML or JSON); the address kinds `subdomain` and `custom`, the DNS-TXT check and `primary` go; a portal manifest with `addresses` is refused naming the field; `app-instance` gets its `docs/formats.json` entry | APPHOSTING-3 | M | two names reach two instances, every `/-/` path answers on both, an unbound name redirects or answers 404 as configured, a name not on the list is refused when bound, an old manifest is refused; a person signed in on one name is not asked again on another; in CI |
| APPHOSTING-6 | Sign-in return addresses: each bound name's `https://<name>/-/apps/-/callback`, registered at this Gateway's identity home whenever bindings change; with the identity home on another server, the console lists each address to add there and warns while any is missing | APPHOSTING-4 | S | binding and unbinding a name adds and removes its return address at this home; with a home elsewhere the console shows the missing address until it is registered |
| APPHOSTING-7 | App code in child processes, and the apps module's calls to `semantic` in process as the signed-in user | none | L | a crash of one app's process does not stop another app; a semantic call from an app runs as the person |
| APPHOSTING-8 | Sign-in on real hosts: Entra on a tenant; Entra group overage handled as `Shared/src/DbDataKit.Identity/README.md` says; the identity home on its own offers the upstream sign-ins (Entra, Windows) as the Gateway's identity module does; a group of identity homes protects its signing keys with the group's key instead of a data-protection folder copied between them. Windows sign-in moves to the plan CONTAINERS: on Windows through the front (CTRHOST-8), on Linux with a keytab (KERBEROS-5), both checked first in the spike's test domain (CTRIMAGE-12) | none | M | checked by hand (no tenant in CI): the steps and results in the Identity README; in CI: the identity home on its own signs a person in through a stand-in Entra tenant, and two homes of one group read each other's signing keys with no folder copied |

## Needs from other subjects

- SANDBOX: the child processes of APPHOSTING-7 run app code, which is author code; SANDBOX's open design "Later" runs them in a process sandbox.
- CERTIFICATES (an open design): renewing the certificate of a name on the list is its part 8; importing one uses its part 3, the importer.

## Proposed decisions

### APPHOSTING-P1: the port of the sign-in host's and default app host's addresses is `publicPort` of the list (default, awaiting the owner)

**Context.** The issuer and the apps address were `identity.publicUrl` and `apps.publicUrl`, full addresses with a port. The marks name a host only.

**Scenario.** A group of two Gateways sits behind a balancer that listens on 443; each instance's public listener is on 7820. The administrator marks
`data.example.com` as the sign-in host and sets `publicPort: 443` on the list (the Public port field of the Host names card). Both instances give the
issuer `https://data.example.com/identity`. Without `publicPort`, each would give `https://data.example.com:7820/identity`, which a browser coming
through the balancer does not match, and two instances on one machine with different ports would give different issuers.

**Options.**

1. As built (the default): one optional `publicPort` on the list for both addresses; unset, the listener's own port.
2. Always the listener's port, no setting: a group behind a balancer on another port cannot sign in.
3. A port per mark (`signInPort`, `appsPort`), for a balancer that publishes the two on different ports.

**Recommendation.** Option 1: one port covers a balancer in front of the group, and a second field can be added if a site needs two.

### APPHOSTING-P2: with no sign-in host marked, the issuer is `localhost` (default, awaiting the owner)

**Scenario.** An administrator adds `data.example.com` and `*.apps.example.com` to the list and marks nothing. The identity home's issuer stays
`https://localhost:<port>/identity`, and the Host names card and the answer of `PUT /api/v1/host-names` warn that no sign-in host is marked. Reordering
the list never moves the issuer.

**Options.**

1. As built (the default): `localhost` until a name is marked, with a warning.
2. The first name of the list that is not a wildcard: a list in a new order moves the issuer and people's passkeys stop working.
3. A Gateway with the identity module on refuses to start until a sign-in host is marked: a fresh install could not start without the console.

**Recommendation.** Option 1: the issuer moves only when an administrator marks a name.

### APPHOSTING-P3: a change of a mark or of `publicPort` reaches the issuer and the apps host's sign-in at the next start (default, awaiting the owner)

**Scenario.** An administrator marks `home.example.com` as the sign-in host in place of `data.example.com`. Certificates and the subdomain check use
the new list within seconds; the identity home keeps issuing tokens as `https://data.example.com/identity` until each instance starts again, and the
Host names card says so under Save.

**Options.**

1. As built (the default): at the next start of each instance.
2. At once: the identity home and the apps host's OpenID client read the issuer on every request. This changes the identity module's start-up and the
   apps host's client registration, more than this task's size, so it would be a task of its own.

**Recommendation.** Option 1 for now: moving the sign-in host is rare and makes every person register their passkeys again, so a restart is a small
part of that change.

### APPHOSTING-P4: the list holds DNS names only; an IP address is refused (default, awaiting the owner)

**Scenario.** An administrator types `10.0.0.5` on the list. The card says "10.0.0.5 is an IP address; the list holds DNS names." and Save stays off;
`PUT /api/v1/host-names` answers 400 with the same words and adds that a client that connects by address gets the Gateway's own certificate. A client that connects by IP address gets the Gateway's own certificate, which covers the
loopback addresses and the machine's names.

**Options.**

1. As built (the default): DNS names and wildcards only.
2. IP addresses too, each with a certificate whose subject alternative names hold the address.

**Recommendation.** Option 1: a passkey and a cookie are tied to a name, and public certificates are issued for names.

### APPHOSTING-P5: how a wildcard entry is checked on save (default, awaiting the owner)

**Scenario.** An administrator adds `*.apps.example.com`. The Gateway resolves `dbdatakit-check.apps.example.com` (a name nobody binds) and warns when it
does not resolve to this Gateway (a local address or one of `apps.addresses`); with a wildcard DNS record it resolves, without one it does not. The
check waits at most 3 seconds per name.

**Options.**

1. As built (the default): resolve one made-up name under the wildcard.
2. Do not check wildcards: a missing wildcard DNS record is found only when an instance is bound.

**Recommendation.** Option 1: it finds a missing wildcard record when the list is saved, and a warning never stops the save.

### APPHOSTING-P6: `X-Forwarded-Prefix` is believed by the apps module only (default, awaiting the owner)

**Scenario.** A proxy at 10.0.0.5, listed in `public.trustedProxies`, serves the Gateway at `https://www.contoso.test/planning/` and sends
`X-Forwarded-Prefix: /planning`. The apps module routes `/planning/a` to the instance bound at `www.contoso.test/planning`, as it did with
`apps.trustedProxies`. The store, views, feeds, identity and MCP modules ignore the header: their links do not carry `/planning`. A client that is
not a listed proxy cannot send the header to any module, because the listener removes it.

**Options.**

1. As built (the default): the listener applies `X-Forwarded-Host`, `-Proto` and `-For`, and leaves `X-Forwarded-Prefix` from a listed proxy for the
   apps module, which needs it for app addresses with a path.
2. The listener also applies `X-Forwarded-Prefix` as every module's base path: every module's links work behind a proxy at a sub-path. This overlaps
   the listener's base path setting of APPHOSTING-2, so it is better decided with that task.

**Recommendation.** Option 1 until APPHOSTING-2 lands; then the base path setting, or option 2, gives every module the prefix.

### APPHOSTING-P7: a `/0` range in `public.trustedProxies` is refused (default, awaiting the owner)

**Scenario.** An administrator writes `public: { trustedProxies: [0.0.0.0/0] }` to trust "every proxy on the network". The Gateway does not start:
the diagnostic on `Public.TrustedProxies[0]` says the entry is not taken because a `/0` range would trust every client. With it, any client could
claim another client address, host name or scheme by sending the headers.

**Options.**

1. As built (the default): refused, by the parser the suite's other hosts already use for forwarded headers (`ForwardedHeadersPolicy`).
2. Taken, with a warning at start.

**Recommendation.** Option 1: the administrator controls the file, but `/0` is never what a site with a proxy means, and listing the proxy's address
or network is as quick as writing `/0`.

### APPHOSTING-P8: only the public listener and the apps module's own listener apply the trusted proxies (default, awaiting the owner)

**Scenario.** `store: { listen: https://0.0.0.0:9443 }` puts the store module on a port of its own, behind the same balancer at 10.0.0.5. Requests
on 9443 keep the balancer's address and the scheme and host it connected with, and their `X-Forwarded-*` headers are not read. The apps module on a
`listen` of its own applies `public.trustedProxies`, as it applied `apps.trustedProxies` before.

**Options.**

1. As built (the default): the public listener, and the apps module's own listener.
2. Every module listener applies `public.trustedProxies`: each module's start adds the same step, a change in five modules.

**Recommendation.** Option 1: a proxy is put in front of the public listener, and option 2 can follow if a site runs a module on its own port behind a
proxy.

### APPHOSTING-P9: `public.trustedProxies` is edited as text on the Server settings screen (default, awaiting the owner)

**Scenario.** An administrator opens the Gateway's **Server settings** screen in the console, switches to the YAML view, adds
`trustedProxies: [10.0.0.5]` under `public:` and saves. The screen checks the text with the Gateway's validator (a bad entry is shown on its line),
and the Gateway reads the list at its next start. The form view has no field for the list.

**Options.**

1. As built (the default): the YAML view, like `apps.allowedPackages` (`docs/ui-editors.md`, state partial).
2. A list field in the form view: the form has no list field today, so this adds one to the Gateway's settings form and its edit route.

**Recommendation.** Option 1: the list is a few addresses set once per site.

## Open designs

### Docs and code that disagree about app instances

Found while writing `docs/hosted-pages.md` (moved from ENDPOINTS); both are settled by APPHOSTING-4:

- `docs/formats.json` has no entry for `app-instance`, although the definition kind is stored with format 2 when the instance has addresses (format 1 otherwise; `AppInstanceStore.InstanceKind`). APPHOSTING-4 adds the entry when it changes the format.
- `apps instance-save` has `--name`, `--app`, `--pin`, `--title`, `--setting` and `--bind` and no flag for a host binding, so one is set only through `PUT /api/v1/app-instances/{name}` or the Apps screen. Open: whether the command takes the binding's name.

## Shared areas touched

- `DbDataKit.Apps.*`, `DbDataKit.Identity`, `DbDataKit.Hosting.Certificates`, `DbDataGateway.Server` hosting.
- `docs/apps.md`, `docs/serving-layer.md`, `docs/install.md`, `docs/formats.json` (`app-instance`, the Gateway's settings), `docs/ui-editors.md`.
