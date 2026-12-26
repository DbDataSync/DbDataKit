# APPHOSTING: host names, modules and apps on the Gateway

## Goal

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
  The host-name list and the bindings are system configuration, kept in the Gateway's part of the console's central configuration repository
  (`gateway/host-names.yaml`, `gateway/bindings.yaml`), and each Gateway serves from its local copy. Certificate values are secrets and stay in the group's secret store.

The subject also holds one task outside this design: sign-in proven on real hosts (APPHOSTING-8).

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
| app instance | One publication of an app, with a name chosen by the person who creates it, the channel it runs, its settings, data bindings, roles and host bindings. |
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
| APPHOSTING-2 | Modules under `/-/`: every module at `/-/<module>` with a fixed name; health at `/-/health/live` and `/-/health/ready` on the public listener; one base path for the whole listener (and whether every module also takes a listed proxy's `X-Forwarded-Prefix` as its base path, which only the apps module reads today); the identity home's API at `/-/identity/api/v1/...`; the per-module `path` settings go; every caller moves (the console's relay, the `health check` commands, install scripts, Compose files, docs) | none | L | each module answers under `/-/` on every name and under a base path; an old `path` setting is refused at start naming it; the console reaches every module; in CI; no doc names 8815 to 8822 as a Gateway port (the modules' examples use the public listener and its `/-/` paths) |
| APPHOSTING-3 | Apps under `/-/apps/`: instances at `/-/apps/<instance>/`, the frame's calls at `/-/apps/<instance>/api/v1/token`, `/data/...`, `/storage`, `/about`, the app's files at `/-/apps/<instance>/_app/...`, the module's own paths at `/-/apps/-/`; the session cookie limited to the instance's path; the apps test (`docs/apps-testing.md`, step 1) publishes the Gateway's public listener alone, with the identity and apps modules under their paths and no `listen` of their own, and registers `https://localhost:<public port>/-/apps/-/callback` | APPHOSTING-2 | M | an app and a portal with a mounted instance work end to end at the new paths (the apps browser stories); the old paths answer 404; a test reads the apps test's setup: no module has a `listen` of its own, one port is published, and the redirect URI is under `/-/apps/` |
| APPHOSTING-4 | Host bindings: an instance bound to a name on the list, or one a wildcard covers, answers at that name's root, and only `/-/` stays the Gateway's there; an unbound name's root redirects to the default app host, otherwise 404 (HTML or JSON); the address kinds `subdomain` and `custom`, the DNS-TXT check and `primary` go; a portal manifest with `addresses` is refused naming the field; `app-instance` gets its `docs/formats.json` entry | APPHOSTING-3 | M | two names reach two instances, every `/-/` path answers on both, an unbound name redirects or answers 404 as configured, a name not on the list is refused when bound, an old manifest is refused; a person signed in on one name is not asked again on another; in CI |
| APPHOSTING-6 | Sign-in return addresses: each bound name's `https://<name>/-/apps/-/callback`, registered at this Gateway's identity home whenever bindings change; with the identity home on another server, the console lists each address to add there and warns while any is missing | APPHOSTING-4 | S | binding and unbinding a name adds and removes its return address at this home; with a home elsewhere the console shows the missing address until it is registered |
| APPHOSTING-8 | Sign-in on real hosts: Entra on a tenant; Entra group overage handled as `Shared/src/DbDataKit.Identity/README.md` says. The home is the Gateway group's identity module (IDENTITY), which already protects its signing keys with the group's key. Windows sign-in moves to the plan CONTAINERS: on Windows through the host's front (built: `docs/host-service.md`, "The Windows front"; run in the test-domain lab on 2026-12-21 with an ordinary domain user from `dc1`: Kerberos, the UPN and the group SIDs at the home, the client's address in the signed header; the steps and results are in the Identity README, with what was not run: a browser's sign-in and a person linked by an existing address), on Linux with a Kerberos account (built: `docs/kerberos.md`, "Windows sign-in on Linux"; checked against the Samba domain in CI, not yet in the lab's Windows domain) | none | M | checked by hand (no tenant in CI): the Entra steps and results in the Identity README; in CI: the identity home on its own signs a person in through a stand-in Entra tenant, and two homes of one group read each other's signing keys with no folder copied |
| APPHOSTING-9 | Low priority (owner, 2026-12-10). The trusted proxies in the form view, with their note: the Gateway's **Server settings** form gets a list field for `public.trustedProxies` (the form has no list field today, so this adds one to the form and its edit route; the YAML view keeps working), and shows beside it that only the public listener and the apps module's own `listen` believe the list, and that a module on a `listen` of its own ignores forwarded headers even from a listed proxy | none | S | a test of the Server settings screen adds and removes an address in the list field, saves, and finds the note beside it; `docs/ui-editors.md` row updated |
| APPHOSTING-10 | **An instance's name is its own, never derived from a channel** (owner, 2026-12-26). An app instance has a name chosen by the person who creates it, unique in the Gateway group, and the channel it runs is a field of the instance; it is served at `/-/apps/<its name>/`, and host bindings name it. No path, address, token audience or storage key is built from a channel name: the `name~channel` form and its exception for `prod` go (`AppInstanceName.Of`/`Split` and their callers `AppInstanceStore.Resolve`, `AppSessions.RolesOn`, `AppsEndpoints` (the preview notice), `AppDataGateway`, `GatewayAppsModule`, `GatewayApps`' preview `path` and `address`, `AppDeploy`'s `PreviewChannel` and `PUT .../channels/preview`, the console's deploy records' `previewInstance`, the Workspace's builds panel, the audience `app:<instance>~<channel>`), and `AppInstanceStore.Save`, `Get` and `RetireInstance`, which store an instance per channel. A preview is an ordinary instance on a non-production channel that names the instance it previews (`previews: billing`) and follows it live (owner, 2026-12-26): who may open it, its settings and bindings are that instance's, it reads that instance's data, and it writes only to its own Store draft layer, and only while its one setting of its own, `preview.writes`, is on (off by default; owner, 2026-12-26); its name defaults to `<app>-<draft>` and can be changed. Two instances may run the same app in one channel with different settings. The `app-instance` definition and the instance routes change in place while the format is open; the Gateway's instance editor gains the name, channel and `previews` fields, and its `docs/ui-editors.md` row ("App instance: version pin, title, settings, data bindings") changes in the same commit; `docs/apps.md` ("Addresses", "Building, previewing and publishing in the Workspace server") describes it. Example: `billing-eu` and `billing-us` both run `prod` at `billing.eu.example.com` and `billing.us.example.com`, and `billing-orders-fix` runs `test` at `/-/apps/billing-orders-fix/` with `previews: billing-eu` | APPHOSTING-4 | M | an apps test publishes those three instances of one app and reaches each at its own path and address; the preview is opened by the people who may open `billing-eu` and its write lands in its draft layer; a second instance with a taken name fails naming both; a reference in the old `name~channel` form fails naming it |

## Needs from other subjects

- CERTIFICATES (an open design): renewing the certificate of a name on the list is its part 8; importing one uses its part 3, the importer.

## Open designs

### Docs and code that disagree about app instances

Found while writing `docs/hosted-pages.md` (moved from ENDPOINTS); settled by APPHOSTING-4:

- `docs/formats.json` has no entry for `app-instance`, although the definition kind is stored with format 2 when the instance has addresses (format 1 otherwise; `AppInstanceStore.InstanceKind`). APPHOSTING-4 adds the entry when it changes the format.

## Shared areas touched

- `DbDataKit.Apps.*`, `DbDataKit.Identity`, `DbDataKit.Hosting.Certificates`, `DbDataGateway.Server` hosting.
- `docs/apps.md`, `docs/serving-layer.md`, `docs/install.md`, `docs/formats.json` (`app-instance`, the Gateway's settings), `docs/ui-editors.md`.
