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

Today's behaviour, with a note where the design changes something or a question is open. The default module paths are used throughout.

**A Gateway with no host bindings, reached as `data.example.com`.** The listener listens on an address and port (`public.listen`, for example
`https://0.0.0.0:443`). Any name that reaches that address gets the same answers: the machine's name, its full DNS name, an alias such as
`data.example.com`, or the IP itself. The browser trusts the connection only for names on the Gateway's certificate: by default a self-signed one
with the machine's name, its full DNS name, `localhost`, the loopback addresses and every name in `tls.hostnames`; otherwise the certificate the
administrator configured.

| URL | What answers | What it serves |
| --- | --- | --- |
| `https://data.example.com/` | the public listener | a JSON 404 (changes once a default app host is set, below) |
| `/health/live` | the public listener | "Healthy", for load balancers |
| `/identity/...` | identity module | sign-in pages (HTML), the OpenID Connect endpoints, and `/identity/api/...` for the sign-in API and access tokens |
| `/store/api/v1/models/<model>/entities/<entity>/rows` | store module, JSON | master data: read, write, drafts, approvals |
| `/views/api/v1/dashboards/<name>` | views module, JSON (export returns a file, print an HTML page) | dashboards and reports |
| `/feeds/api/v1/queries/<model>/<name>` | feeds module, JSON | saved and ad-hoc semantic queries |
| `/mcp` | MCP module, one MCP endpoint | tools for AI agents |
| `/apps/sales/` | apps module, the app frame (HTML) | the "sales" app instance |
| `/apps/sales/_app/...`, `/_token`, `/_data/...` | apps module | the app's files, and its calls made as the signed-in person |
| `/apps/hub/`, `/apps/hub/reports/` | apps module | the "hub" portal's home, and the instance at mount path `reports` in it |
| `data.example.com:7821` | Flight SQL listener, gRPC | SQL for BI tools and drivers |

**`sales.example.com` bound to the "sales" instance.** `https://sales.example.com/` serves the sales app at the name's root; `/apps/sales/` on
`data.example.com` keeps working. Open: which module paths answer on a bound name. Today `/identity` does and the others do not, only because of the
order the modules start in.

**`data.example.com` marked as the default app host, bound to the "hub" portal.** `https://data.example.com/` serves the hub portal's home, and every
module path keeps answering on that name. Not built (ENDPOINTS-8).

**Module paths changed** (`apps.path: /a`, `store.path: /data/store`). `/a/sales/` serves the sales app and `/data/store/api/v1/...` the store; the old
paths answer 404.

**`sql.example.com` on the list.** BI tools connect to `sql.example.com:7821` and get the certificate for that name; nothing is bound for Flight SQL.
Not built.

Open, about path shape: store, views and feeds already put `/api/v1` under their module path; MCP has no API marker, identity mixes pages with
`/identity/api/...`, and the apps module mixes the app frame with API calls such as `/_token` and `/_data` under each instance's path.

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

- App address bindings on the apps listener (`AppAddress`, `AppAddresses`: name, kind, path, certificate secrets, primary; `app-instance` format 2),
  DNS-TXT verification, SNI certificates and redirect URIs for those bindings (`docs/apps.md`).
- Not built: the home's side of redirect URIs when the host client is held by another identity home, certificate renewal of a bound name, bindings for
  anything but the apps module, forwarded headers from listed proxies, cookie scope per site.
- App code runs in the apps module's process; the semantic calls are not in process as the signed-in user.
- Windows sign-in on a domain-joined host and Entra sign-in on a tenant run with fakes in CI only (`Shared/src/DbDataKit.Identity/README.md`,
  "Not yet run on a real host"); Windows sign-in on Linux with a keytab is untested.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| APPHOSTING-1 | The host binding table on the public listener: a host name maps to a site (an app instance, a portal, the views or the store under a path); at a host name bound to an app instance, `/apps/...` is refused when the apps path is another (a test) | none | M | two host names on one listener reach two portals; an unbound name answers 404 |
| APPHOSTING-2 | SNI certificates and DNS-TXT verification for every bound host name (generalised from app bindings) | APPHOSTING-1 | M | a TLS client sees each name's certificate; an unverified name is refused at bind time |
| APPHOSTING-3 | Redirect URIs per site, including the home's side when the host client is held by another identity home | APPHOSTING-1 | S | sign-in on two sites returns to each; removing a binding removes its redirect URI at the home |
| APPHOSTING-4 | Forwarded headers accepted only from listed proxies | none | S | a request through a listed proxy keeps the client address and scheme; the same headers from another address are ignored |
| APPHOSTING-5 | Certificate renewal for bound host names (`RenewBeforeDays`), with an alert before expiry | APPHOSTING-2 | S | a fake clock past the window renews and the listener serves the new certificate without a restart |
| APPHOSTING-6 | Cookies scoped per site, and one sign-in issuer shared by every site, each site a client of it | none | M | sessions of site A are not sent to site B; a person signed in on one site is signed in on another through the shared issuer |
| APPHOSTING-7 | App code in child processes, and the apps module's calls to `semantic` in process as the signed-in user | none | L | a crash of one app's process does not stop another app; a semantic call from an app runs as the person |
| APPHOSTING-8 | Sign-in on real hosts: Windows sign-in on a domain-joined host, Entra on a tenant, Windows on Linux with a keytab; Entra group overage handled as `Shared/src/DbDataKit.Identity/README.md` says; `dbdatakit identity run` offers the upstream sign-ins (Entra, Windows) as the Gateway's identity module does; a group of identity homes protects its signing keys with the group's key instead of a data-protection folder copied between them | none | M | checked by hand (no domain, KDC or tenant in CI): the steps and results in the Identity README; in CI: `identity run` signs a person in through a stand-in Entra tenant, and two homes of one group read each other's signing keys with no folder copied |

## Needs from other subjects

- SANDBOX: the child processes of APPHOSTING-7 run app code, which is author code; SANDBOX's open design "Later" runs them in a process sandbox.
- The public listener exists (`docs/serving-layer.md`, "The public listener"): a module mounts on it by a path prefix, or by a claim on the request, as the apps host claims the names bound to an instance. Binding a host name to a portal, the views or the store is APPHOSTING-1.

## Shared areas touched

- `DbDataKit.Apps.*`, `DbDataKit.Identity`, `DbDataKit.Hosting.Certificates`, `DbDataGateway.Server` hosting.
- `docs/apps.md`, `docs/formats.json` (`app-instance` bindings if widened), `docs/ui-editors.md`.
