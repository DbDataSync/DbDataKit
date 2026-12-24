# The serving layer

Every endpoint that an end user, their tool or their app connects to is served by **one layer**, built in the DbDataGateway code base: **the serving layer (DbDataGateway; it was DbDataProxy until batch 17)**. The rename (plan 20 O14) was a scripted clean break: product, commands, packages, settings, secret names and screens, with the old names refused by a message (`docs/release-notes/dbdatagateway-rename.md`). Build's and Store's own words for "a server I publish to" (`server proxy`, `proxies.json`) follow in O14b.

Why one layer, in the owner's words:

- **One layer to firewall** in a simple install. End users reach only the serving layer; the back-end servers and the console stay private.
- **One layer to scale out.** A deployment chooses which endpoints each instance hosts.
- **High availability while the back-ends are patched.** Reads, writes of managed data, sign-in and apps keep working when Sync, Build or DbDataStore's server is down.
- **Simpler patching for the back-ends.** The systems that change definitions can take a short outage, because nothing an end user does at runtime depends on them.

## Three layers

| Layer | What it is | Who reaches it |
| --- | --- | --- |
| **Serving layer** | every end-user endpoint, as modules; runs from published definitions; reads and writes the data stores directly | end users, their tools, apps, agents; behind a load balancer when scaled out |
| **Work and authoring** (the Runner group; the Workspace) | the Runner runs everything scheduled or queued (Build's refreshes, Sync's replications, a Store model's deploy, integrations) with the bulk-write and schema-change logins; the Workspace authors and publishes what the serving layer needs | the console; the serving layer only through the paths of `docs/architecture.md`, "What runs where" |
| **Control plane** (the console) | administration through the management APIs | administrators, on the private side |

A console calls servers and a server never calls a console. The serving layer is one more server the console manages (a *serving group*).

## Principles

1. **It runs from published definitions.** The Workspace (and the command lines) publish versioned definitions to the serving group: semantic packages and their data sources of a build project (`semantic-model/<name>`, `data-source/<name>`), entity models of a store project (`entity-model/<name>`), app versions and instances (`app/<name>`, `app-instance/<name>`). They live in the group's `DefinitionStore` (`DbDataKit.State`), keyed by channel and version, each recording what it depends on. Each instance follows the store (`DefinitionFollower`, polled every `state.definitionPollSeconds`, 5 by default), builds a new version before it replaces the one served, switches atomically and keeps the last good version; a version an instance cannot load is reported and leaves the old one serving. Nothing at runtime calls the Workspace or a Runner, so an offline one only delays the next publish or run.
2. **Data paths are direct.** Reads go straight to the databases with read logins. DbDataStore's reads and writes happen in the serving layer, through the `DbDataKit.Store` write path against the model's tables; there is no other data path to a model's rows.
3. **The logins stay split by place** (`docs/architecture.md`, "What runs where"). The serving layer holds read logins and the Store's person-attributed row-write login, kept as the group's secret encrypted with the group key. Bulk-write and schema-change logins (Build's targets, Sync's targets, a Store model's DDL) are bound to slots on the Runner and never reach the serving layer.
4. **Modules, enabled per instance.** One process can host every module, or each instance a few. `modules:` in `server.yaml` lists them (`flightsql`, the default, `apps`, `store`); an unknown or repeated name is refused naming the file; an instance without `flightsql` opens no Flight port. The identity home is on in every instance that serves https, whether or not `modules:` lists `identity`.
5. **Untrusted or heavy work runs in child processes**: app code, the semantic combine, extraction from documents. A crash or a limit stops that one job, not the instance. (Today the combine runs in process under limits; see plan 20.)

## Modules

| Module | Serves | Status and where the code is |
| --- | --- | --- |
| `flightsql` | read-only data sources over Flight SQL | built: `DbDataKit.Serving.FlightSql` |
| semantic | semantic queries and semantic SQL on the source `semantic:<model>` | built, not a listed module: `DbDataKit.Serving.Semantic` wraps the host's core services, configured by `semantic:` in `server.yaml` (see `docs/semantic/architecture.md`) |
| `store` | DbDataStore entities over HTTP: reads now, as of a date, with history; validated writes; change requests in the group's state | built over HTTP (`GatewayStoreModule`, under `/store` on the public listener or on a `listen` of its own); reads over Flight SQL not built |
| `apps` | app front ends and their API: subpath instances, shell page, app tokens (the identity home's, by exchange), app storage, portals, data calls answered in process | built (`GatewayAppsModule`, `DbDataKit.Apps.*`, under `/apps` on the public listener); app code does not run in child processes |
| `identity` | sign-in, the OpenID Connect provider (authorize, token, discovery, signing keys), passkeys, Entra and Windows upstream sign-in | built (`GatewayIdentityModule`, `DbDataKit.Identity`, on the public listener); on in every instance that serves https; a hosted web application that reports its health as an `IServingModule` |
| `views` | published dashboards and reports over REST, rendered as the caller, audited, with drain and health (plan 32 DBR11); and a person's own dashboards and reports (`/api/v1/my/...`, state module `user_views`, DBR12) | built as a library with its own listener: `DbDataKit.Views.Hosting` (`ViewsModule`); **not yet a name in `modules:`**, the Gateway host does not load it (it needs a listener setting and an `IViewsCallers` over the identity home's tokens), see `docs/views.md` |
| `pgwire` | Postgres wire for semantic SQL | not built and not scheduled ([planning/PARKED.md](../planning/PARKED.md), "MDX, XMLA and the extra protocols"). The entry is reserved: `modules: [pgwire]` stops the Gateway at start with a message that names `modules` and says the protocol is not built, and its listener `pgwire.listen` takes a free port of the Gateway's block like the other listeners, never a fixed one such as 5432 |
| `xmla` | XMLA and MDX for Excel PivotTables | not built and not scheduled (only the recording forwarder, `DbDataKit.Tools.XmlaForwarder`, exists; [planning/PARKED.md](../planning/PARKED.md), "MDX, XMLA and the extra protocols") |
| `feeds` | saved queries and semantic requests over REST (JSON, CSV, Arrow IPC), for report servers (`docs/bi-tools-on-semantic-models.md`), Power Query and scripts | built (plan 14a SL31): `modules: [feeds]` and the `rest:` section (`defaultLimit`, `maxRows`; `listen` only for a listener of its own), under `/feeds` on the public listener with the Gateway's certificate; `GET|POST /feeds/api/v1/queries/{model}/{name}` and `POST /feeds/api/v1/query`; JSON, CSV or Arrow IPC (`?format=` or `Accept`); the home's personal access, access and Basic tokens; paging is `limit` only; XML for SSRS and conditional requests are not built |
| `webdav` | DbDataStore documents, with extraction on save | not built |
| `mcp` | the agents' MCP endpoint, acting as the signed-in user with approvals | built (plan 20 O12, `DbDataGateway`, `POST /mcp` on the public listener): see "The mcp module" below. No command line serves MCP: `dbdatakit-gateway ui mcp` is refused with a message that says to connect the agent to this module | <!-- retired-name-ok -->
| `knowledge` | search, show and about over knowledge items, access-filtered; checks and embeds a knowledge project at staging and switches at activation (plan 27 sections 2.2, 2.6) | not built (plan 27a lane KN); no knowledge library, index or embedding connection exists, only the engine check for vector columns, see [knowledge.md](knowledge.md) |
| `backlog` | the API of DbDataBacklog: work items, sprints, boards, over its own state module (plan 27 section 5.1) | not built (plan 27a lane BK: BK02); its state module `backlog` and library `DbDataKit.Backlog` are built (BK01) |

Health per module is on the host's `/health` and `/health/ready`: each of `flightsql`, `identity`, `apps`, `store` and `views` is one component named after the module (`ServingModuleReadinessProbe`). A module that is not started is `Unhealthy`, one that drains is `Degraded`, and a group state database that does not answer turns `identity`, `apps` and `store` to `Unhealthy` and `flightsql` to `Degraded` (it still reads the hand-made sources); `views` reports its own causes (a version it cannot load) too.

## The public listener

Every page and path by module is in [hosted-pages.md](hosted-pages.md).

End users and agents reach the Gateway's HTTP modules on one HTTPS port, the public listener, which routes by path. Flight SQL and the management API keep ports of their own. The table gives the default path of each module; the administrator sets each one with the module's `path` setting (`identity.path`, `apps.path`, `store.path`, `views.path`, `rest.path`, `mcp.path`), and `/` answers 404 on the listener.

| Module | Paths on the public listener |
| --- | --- |
| `identity` | `/identity/...`: the sign-in page, `/identity/invite`, the provider's endpoints, `/identity/.well-known/openid-configuration`, `/identity/api/auth/...`, `/identity/api/invites`, `/identity/api/users`, `/identity/api/access-tokens` |
| `apps` | `/apps/<instance>/...`, and every path of a name bound to an instance (a subdomain or a custom domain) |
| `store` | `/store/api/v1/models/...` |
| `views` | `/views/api/v1/...` |
| `feeds` | `/feeds/api/v1/queries/<model>/<name>` and `/feeds/api/v1/query` |
| `mcp` | `/mcp` (the JSON-RPC endpoint) and `/mcp/api/v1/mcp/approvals/...` |

The listener is set by `public.listen` in `server.yaml`: an address such as `https://0.0.0.0:7820`, or a list of addresses. It uses the Gateway's certificate. With no `public.listen`, the first start takes a free port of the Gateway's block (7820 to 7839) and writes it there. Each module in `modules:` mounts itself on it when it starts, with the paths above; a module that is off answers 404 under its prefix.

A module with a `listen` of its own (`store: { listen: https://127.0.0.1:9443 }`) listens there and is not on the public listener: `https://gateway:9443/api/v1/models` answers and `https://gateway:7820/store/api/v1/models` is a 404. The public listener starts in every case, so a Gateway whose modules all have a `listen` of their own still answers `/health/live` on it.

Example, with `modules: [store, feeds]`, no module `listen` and the public listener on 7820: an OData client reads `https://gateway:7820/feeds/api/v1/queries/sales/orders`, a script reads `https://gateway:7820/store/api/v1/models`, and the identity home's issuer is `https://gateway:7820/identity`.

Each module is still a web application of its own with its own pipeline and sign-in; the listener hands it the request with the prefix moved to `PathBase`, so a module never sees another module's paths. The identity home's issuer is the sign-in host of the host-name list with the home's path, and the apps host's redirect address is the default app host with the apps path (below, "Host names"). The listener's ports are checked against every other port of the Gateway at start (`public.listen` in the diagnostics).

The console's Gateway overview lists every listener with its addresses: the public listener with the host-name list, Flight SQL, management, and each module that has a `listen` of its own. The management API gives the same in `GET /api/v1/overview`, named like the settings (`public`, `flightsql`, `management`, `identity`, `apps`, `store`, `views`, `rest` for feeds, `mcp`), each with its `listen` addresses.

### Behind a proxy or load balancer

A proxy or load balancer in front of the Gateway opens its own connection to the public listener, so the listener sees the proxy's address, and the
host name and scheme the proxy used. The proxy says what the browser used in the headers `X-Forwarded-Host`, `X-Forwarded-Proto` and
`X-Forwarded-For`. The Gateway believes those headers only from the addresses listed in `public.trustedProxies` in `server.yaml`: IP addresses or
CIDR ranges.

```yaml
public:
  listen: https://0.0.0.0:7820
  trustedProxies: [10.0.0.5, 10.1.0.0/16]
```

The listener applies the headers before it routes the request, so the routing by host name and every module see the browser's host name, scheme and
address:

- A request from a listed address: the host name is `X-Forwarded-Host`, the scheme is `X-Forwarded-Proto` and the client's address is the last
  entry of `X-Forwarded-For`. A balancer at 10.0.0.5 that forwards a request for `https://sales.example.com/` with
  `X-Forwarded-Host: sales.example.com` reaches the app bound to `sales.example.com`, and the modules see the browser's address as the client's.
- A request from any other address: the listener removes every `X-Forwarded-*` header, so a client cannot claim another name, scheme or address.
- An empty list (the default): no address is trusted.

The apps module also reads `X-Forwarded-Prefix` from a listed proxy, for an app address with a path ([apps.md](apps.md#names-bound-to-an-instance-ap08)). An entry that
is neither an address nor a range, or a `/0` range, which would trust every client, stops the start and names the entry. The list is read at start:
a change needs a restart. Edit it in the YAML view of the console's Gateway **Server settings** screen or in `server.yaml`.

Only two listeners believe the list: the public listener and the apps module's own `listen`. A module given a `listen` of its own, such as
`store: { listen: https://0.0.0.0:9443 }`, sees the proxy's address and ignores its `X-Forwarded-*` headers, even from a listed proxy. Put the
proxy in front of the public listener.

## Host names

The host-name list is the set of names a Gateway group answers for on its public listener, its Flight SQL listener and every module listener. It is the file `gateway/host-names.yaml` of the Gateway's configuration folder, its local copy of its folder in the console's configuration repository. The console's repository keeps it in `servers/<instance id>/gateway/host-names.yaml` and sends it to every instance of the group. An instance reads the file again as soon as it changes, without a restart. An administrator edits the list on the console's Gateway **Server settings** screen, in the **Host names** card, with the management API (`GET` and `PUT /api/v1/host-names`), or in the console's repository. A save on the Gateway is recorded in the person's name for the console to take, and in the audit as `host-names set`; the group's other instances get it when the console sends the configuration folder back.

```yaml
schema: host-names/1
names:
  - name: data.example.com
    certificate: secret:data-certificate
  - name: "*.apps.example.com"
signInHost: data.example.com
defaultAppHost: data.example.com
publicPort: 443
```

The file is read strictly. An unknown field, a name that is not a DNS name, a mark that names a name not on the list, or another `schema` is refused with the file and the line: a configuration folder the console sends with such a file is refused whole, and a file edited by hand that does not read leaves the last list in use, which the **Host names** card shows. A wildcard is quoted, since a YAML value that starts with `*` is not text. The Gateway does not read a list from its state.

An entry of the list is one of:
- A DNS name, such as `data.example.com`.
- A wildcard, such as `*.apps.example.com`. It covers every name exactly one label under it: `sales.apps.example.com`, but not `apps.example.com` or `a.b.apps.example.com`. A wildcard needs at least two labels after `*.`.

IP addresses are refused, and a name is on the list once (names are compared in lower case, without a trailing dot).

Each entry may name its certificate: `certificate` is a secret reference that holds the certificate as a base64 PFX, and `certificatePassword` a secret reference to its password when it has one. The certificate a client gets depends on the name it asks for (its TLS server name):
- The name is an entry with a certificate, or is under a wildcard entry with one: that certificate.
- The name is on the list without a certificate, and `tls.mode` is `selfSigned`: a self-signed certificate the Gateway makes for every name on the list. It is kept in `dbdatagateway-public-selfsigned.pfx` in the data directory, or in the group's state when the group shares one, and made again when the list gains a name it does not cover or when it nears expiry.
- Any other name: the Gateway's own certificate (`tls:`).

The management listener serves the instance's suite certificate, whatever name is asked for. Only trusted suite peers call it, and they check that certificate against the suite's root, so the list never changes what they trust.

Two names of the list can be marked. A wildcard is never marked:
- The **sign-in host** is the identity home's address: its issuer is `https://<sign-in host>/identity`. Passkeys are tied to this name, so people register their passkeys again after it changes.
- The **default app host** is where links to apps point when no request gives a name: `https://<default app host>/apps/<instance>/`.

With no mark, the address uses `localhost`. The port of both addresses is `publicPort` of the list when it is set, and the listener's own port otherwise. Set `publicPort` when a balancer in front of the group listens on another port than the instances, such as 443, so that every instance gives the same issuer. A change of a mark or of `publicPort` reaches the issuer and the apps host's sign-in at the next start of each instance.

The wildcard entries are also the domains whose names serve app instances: a subdomain address of an instance is `<instance>.<a wildcard's domain>` (`sales.apps.example.com` under `*.apps.example.com`). A subdomain under no wildcard entry is refused when the instance is saved ([apps.md](apps.md), "Names bound to an instance").

When a list is saved, the Gateway checks each name and answers with warnings, without refusing the save:
- The name does not resolve, or resolves to an address that is not this Gateway's (a wildcard is checked as `dbdatakit-check.<domain>`). The addresses of `apps.addresses` count as this Gateway's.
- The entry's certificate cannot be read, or does not cover the name.
- No name is marked as the sign-in host.

Example: a group behind a balancer that listens on 443, with its own certificates.

```json
{
  "names": [
    { "name": "data.example.com", "certificate": "secret:dbdatakit:gateway:data-cert", "certificatePassword": "secret:dbdatakit:gateway:data-cert-password" },
    { "name": "*.apps.example.com", "certificate": "secret:dbdatakit:gateway:apps-cert" }
  ],
  "signInHost": "data.example.com",
  "defaultAppHost": "data.example.com",
  "publicPort": 443
}
```

With this list, people sign in at `https://data.example.com/identity`, an app instance `sales` is at `https://data.example.com/apps/sales/` and, bound as a subdomain, at `https://sales.apps.example.com/`.

The names are on the list only: `tls`, `apps` and `identity` have no setting for a host name or an address.

## What keeps working when a back-end is down

| Down | Keeps working | Waits |
| --- | --- | --- |
| DbDataBuild | every query, including semantic queries, on the last published packages | new or changed packages, refreshes, authoring |
| DbDataSync | every query, on data as of the last replication | replication; its data gets older (monitoring shows freshness) |
| DbDataStore's server | entity reads and writes, change requests | model and structure changes, new rules or permissions |
| The console | everything an end user does | administration, approvals made in the console, monitoring views |
| A serving instance | the others behind the load balancer | nothing, if the group has more than one instance |

Tests of the rows with the back-end not running: `OutageTests` (a serving instance of its own with nothing beside it: no console, no Runner, no Workspace) and `GroupStateTests` (the Gateway group's state, on SQL Server and PostgreSQL). The row for a stopped serving instance waits for the high-availability tests (plan 20 O05).

## High availability, groups and identity

- **Shared state.** Instances of a group share their state on SQL Server or PostgreSQL through `DbDataKit.State`. It holds sessions (a pass-through session's credentials encrypted with the group key, the secret `dbdatakit:gateway:state:session-key`, which every instance must hold), the identity home's tables, one-time values (passkey challenges, Entra attempts, used management tokens), audit, change requests, app storage, the published definitions and each instance's lease. SQLite is for a single instance, and a second instance against SQLite is refused with a message.
- **A serving group is one server.** Its instance id is in the state, so every instance presents the same server id, each with a suite certificate of its own for the group, and on the listeners people reach (when self-signed) one certificate kept in the state. The console publishes into a group as a publishing client; the data sources it publishes are the group's, served by every instance beside the hand-made ones, a hand-made name winning.
- **Identity is a module of the serving layer, on in every Gateway that serves https**, so end users can sign in without reaching the private console. Managing users, groups and roles stays an administrator's job through the management API and the console's Users screen. A console becomes an OpenID Connect client of the home of the first Gateway that joins it ([How a console signs people in](../Shared/src/DbDataKit.Identity/README.md#how-a-console-signs-people-in)). The signing keys are protected with the group's key (`dbdatakit:gateway:state:session-key`), which the console hands each instance at its join; an instance with another key refuses to start.
- **Load balancing is external.** Instances are interchangeable, and Flight SQL tickets and sessions are valid on any instance of the group. NTLM needs a balancer that keeps a connection on one instance.
- **Lineage and monitoring**: each instance records its runs into the group's state; the console pulls them per group.

## The result cache

The core keeps a **result cache** in front of the query service (plan 24a UC12 to UC14 and UC16; `ServingCache.cs` in `DbDataKit.Serving.Abstractions`, wired by the Gateway as `GatewayCache`). It is **off for every definition that does not turn it on**: an owner writes a `cache:` section in the definition (a `connection/2` data source or the semantic package; the keys `enabled`, `ttl`, `scope`, `dataset` ), and publishes it, so the setting is promoted with the definition. Dashboards, reports and apps read through the same query service, so they take the cache setting of what they read; they have no `cache:` key of their own.

What is cached, and what never is:

| | |
| --- | --- |
| Cached | a statement over data on a data source whose definition says `enabled: true`; a semantic query (`kind: query`, or semantic SQL beginning with `SELECT` or `WITH`) on a model whose catalog says so |
| Never cached | a preview, MDX, a description of the catalog, a member listing, `EXPLAIN`, a call of a saved query; a **pass-through** data source (its rows are the caller's own database login's); a data source that **accepts writes** (a write changes it without a message); a model that reads Analysis Services or a data source of those kinds; an answer that is too big for an entry, that fails or passes a limit while it streams, or that was read before a clear |
| Granted | before a request is answered from the cache the Gateway asks, as for a miss, whether the **caller may use every data source** the request reads; an entry another caller made is never a way round a grant |

The key is one SHA-256 over the query as asked (kind, source, text or document, parameters, the limits asked for), the channel, the preview, the published version of the definition (for a data source: a hash of its file's settings, so a republish or a changed login is a new key) and, by `scope`, who the entry is for: `caller` (the caller's id), `rules` (callers the access rules treat alike share an entry: the key holds the access part below, which is exact for them; a model with no rules for the caller keys on all of the caller's directory attributes), or `shared` (no one). In every scope the key also holds the **access part** of the plan (`ServingCachePlan.Access`), one value: the **fingerprint of the caller's resolved rules** (plan 22a GP10, GP11, GP13), made by the resolver (`GatewayAccess.DecisionFor`): the rules' definition, the refresh generation of each rules table, the caller's names that appear in it and the caller's column treatments (see "Column rules" below). So an answer made for a caller who sees a column masked, or who is narrowed to some rows, is never served to one who is not, and a refreshed rules table is another key. A host without the resolver keys a model with column rules alone on the column treatments. A model with row rules is cached only in scope `caller` or `rules` (never `shared`), never for a caller one of whose rules tables is expired, and a rules table's `data.changed` clears every entry of the models that use it. A hit says the same version and channel and adds `cache: hit` to the provenance. A cold or lost cache changes no result.

**What clears it.** (1) The time-to-live of the definition (`ttl`, 5 minutes by default, at most 24 hours): the backstop for a source written outside the suite. (2) A **`data.changed` message** (`data.changed/1`, `DataChangedMessage`): `POST /api/v1/cache/changed` on the Gateway's management API, with the role Publisher or Admin, a JSON object naming `dataset` (the lineage identity, `namespace/name`), `product` (`sync`, `build`, `store`, `runner`) and optionally `run`, `at` and `only_if_served`; any other key is refused by name, so no row data and no text travels in it. With `only_if_served: true` (what the producers send, because they cannot know what a group serves) a group whose lineage graph does not know the dataset **does nothing** and answers `served: false`; the screen counts those as *ignored*, apart from the changes that cleared something. The call is a signed management call, so a forged or replayed message is refused by the channel before it is read. The Gateway maps the dataset to what it serves with its lineage graph (`Impact` of the table reaches the data sources that serve it and the models that read them) and clears those entries; **a dataset the graph does not know clears the whole cache** (a cold cache is never wrong, a stale one can be). (3) An administrator's **clear** on the console's cache screen, per dataset or all. (4) A new published version is a new key, so the old entries are never found again and leave when they expire. A write that is in flight while the clear happens keeps its answer out of the cache (the epoch of the cache).

**Groups.** Each instance keeps its cache in memory. With a group's state (SQL Server or PostgreSQL) the instances share their clears through the state module `serving_cache_epoch`: one row per cache dataset holding a number, its epoch, that only grows, and who and why. **No row data and no result is ever stored in the state.** Every instance reads the epochs every two seconds and clears what it has not seen, so a message that reached one instance reaches them all; with the shared record down an instance still clears itself, and the others fall back to the time-to-live (a miss, never an error). A single instance on SQLite does not use the module.

**What the console shows** (the Gateway's *Cache* screen, `GET /api/v1/cache`): per instance the hits, misses, hit rate, entries, bytes and evictions; the same by dataset; the cache setting of every data source and semantic model (off unless the definition says so, and the reason an enabled one does nothing); and what the cache has heard of data changes (how many, the last, from which product, whether the group shares them), so "events not arriving" is visible and a long time-to-live is not a silent staleness.

**The producers** are in the library `DbDataKit.Serving.Notify` (`DataChangeNotifier`, README beside the code): a product server that finished a dataset sends the message to every Gateway group it is linked with. A completion has no person, so **the server calls as itself**: with its suite certificate and no token, in the Gateway's `data` area, which the trust policy must let its group call ([suite-trust.md](suite-trust.md#a-runner-group-and-a-gateway-group)); the Gateway records the call as the server, with the Publisher role. Delivery is in the background and **never fails the run**: a failure that can pass (Gateway down, timeout, 5xx) is tried once more after 30 seconds, a refusal is not; each is a log warning and a counter. A product with no link sends nothing. Dataset names are the lineage identities the product already gives its tables (`LineageIdentity.Dataset`), so they are the names the Gateway's graph holds.

The views module keeps a result cache of its own in front of the core (`views.cacheSeconds`, see "No module can bypass the rules" below); it is bounded by the same events as this cache. Known limits: a hit is not recorded as a semantic run (SL23: the run record is written by the module a miss goes through); the sizes (64 MB, 8 MB an entry) and the two-second poll are not settings yet.

## Column rules

The column rules of a definition's `access` section (`columns:`, plan 22a GP13) are applied in the core, per caller, at describe time and to every answer; the data sources keep their grants (D9).

- **Who gets what.** A caller's names are their id, their name and their groups (the Gateway's caller holds the home groups as `Roles`), compared ignoring case; a `person` rule names the id or the name, a `group` rule a group. A caller no rule names sees the column as it is. When several rules match one column **the strongest wins: `hide` over `null` over `mask`**, and of two masks the `fixed` one (it shows less than the hash).
- **Hide.** The column is not in the description (`DescribeAsync`, the semantic `describe`, the model browser) and not in an answer. It is unknown to every request kind: grouping, filtering, sorting, a members listing, semantic SQL and a saved query all fail as an unknown name does, and the message does not say that the column exists. The attributes bound to it go, and so does every measure over it, every calculation over such a measure, every measure that filters on it, and the hierarchies, calendars, segments and saved queries that name it: an aggregate over a hidden column is refused as an unknown measure. The table keeps the column for the joins and the row rules that read it, but nothing reaches it.
- **Null.** The column is described (with the property `access: null` and its type) and answered as NULL; a group-by on it is one group.
- **Mask.** Described with `access: mask:fixed` or `mask:hash`. `fixed` is one constant (`********`) for every value, so the length of the value is not shown; `hash` is HMAC-SHA256 under the install's key over the value, per column, cut to 16 hex digits and written `#...`: the same value in the same column always gives the same mask, so a group-by still groups, and a mask cannot be turned back into the value. Only text can be masked: a mask of a column declared as another type is refused when the model loads (`DBD-ACC-008`); a mask of a column of an Analysis Services source, or of one with no plain SQL expression to wrap, is hidden instead, and **the publish answer names each of them in `warnings`** ("The mask on '<column>' of '<dataset>' hides the column instead: <reason>."), so no mask is lost silently. The key is `SemanticModels.MaskKey` (the host's secret); a host that gives none has one key per process. The Gateway gives **the group's key** (`GroupMaskKey`): 32 random bytes made the first time a hash is needed, kept in the group's state encrypted with the group's key (never in the clear, in no secret reference), the same on every instance and after a restart. **Rotation is an explicit act**: `POST /api/v1/access/mask-key/rotate` (admin; `GET` on the same path says whether the group has a key, never its value) or the Gateway's command line verb `access mask-key-rotate` replaces it, which deliberately changes every hash mask; the call is audited and clears the result cache of the instance (the others use the new key within 30 seconds).
- **No probing.** A masked or nulled column can be selected and grouped by and nothing else: a filter, a sort, a join or a calculation on it, and a members search, are refused naming the column (equality on it would find the value).
- **How.** For `null` and `fixed` the model's table is read through a derived table that adds the computed column (`COALESCE(NULLIF(c, c), '********')`; a constant would be refused in a GROUP BY by SQL Server), so the database never returns the value; a `hash` is applied to the result and to a members list, and the key never enters a statement. Each caller's catalog is built once per set of treatments and kept with the model object (a republish is a new object).
- **The cache.** The caller's treatments are part of the resolver's fingerprint (`AccessDecision.Columns`, see "The key" above), which the Gateway's policy puts in `ServingCachePlan.Access`; two callers with the same treatments (and the same row rules) share an entry, two with different ones never do. `SemanticColumnAccess.Fingerprint(model, caller)` is the treatments alone, used by a host without the resolver.
- **With row rules.** The caller's catalog is the column view, restricted by the row plan (`Catalog.Restricted`). The row filter and the rules table's joins read the table's real columns (the derived table of `null` and `mask` keeps them, and `hide` keeps the column in the table), so a row rule on a column that is hidden or masked for the caller filters on the raw value.
- **Entities.** The entity is the dataset and its attribute the column, in the `access.columns` of a Store model. The Gateway has no `IServingEntities` (its `Entities` is null), so the group's Store API applies the treatments itself, on every read of a row (`StoreColumnRules`, called by `GroupStoreApi.RowAsync` and `RowsAsync`, so the `store` module, an app's data call, the views module's reads and the `mcp` read tool all get them): a hidden attribute is not in the row's `values` and not in the model's schema for the caller, a nulled one is `null`, a masked one is `********` or the same keyed hash as the semantic path (the key is the group's, `GroupMaskKey`; with no key a hash mask hides the attribute). Writes are not shaped (QR6). `ColumnShapedEntities` is the same rule for a host that serves `IServingEntities` with Arrow answers; a nulled column is zeroed in the Arrow buffers, not only flagged null. Until 2026-11-13 the Store reads applied the row rules only, so a column rule of an entity model was accepted and never applied (found by the conformance suite below).

## Publishing a definition to the Gateway

The `apps` and `mcp` modules are modules of the Gateway like the others in the table above.

Publishing is the one act that makes a model available: a model that is still being worked on reaches no group until it is published.

**Who may read a published data source is the `grants` section of its published definition** (`connection/2`, written in the connection file of a Build project). A republish replaces the grants completely. The Gateway adds no grants of its own and enforces what the definition says; its data source screen shows the grants read-only. A publish whose grants contradict the Gateway's own settings is accepted.

**The same definition carries the Gateway's serving policy**: `extensions.gateway` (`pass_through`, `classifier`, `metadata`, the limits, `batch_size`, `compression`), replaced whole by a republish. `allow_writes` and `allowed_directories` are not part of a definition: a publish that carries either is refused, and a published data source cannot be edited on the Gateway. A publisher adopts a data source made by hand with `adopt: true`; the replaced file goes to the history, and the answer lists what changed or was dropped. A publisher can replace the serving policy of every data source it publishes, adopted ones included, so give the Publisher role only to people you trust with that.

**Access rules are data in a rules table, published with the definition.** The `access` section of a semantic model or a Store `model` (format 2) names, per dataset, the rules tables that a Build model builds in the same target, the columns matched with them, whether a rule includes or excludes, and the column rules (hide, mask, null). The strict loader of `DbDataKit.Access` refuses what it cannot check against the definition's tables and columns, and a publish reads each rules table and its columns on the data source (a table that cannot be read is refused, naming it). The section is part of the definition's text, so:

- the version's hash covers it, and a change to the rules is a new version;
- a rollback returns the old rules with the old version, and a promotion carries both;
- an instance that reads only format 1 refuses the definition by its format.

The answer of a publish says in `warnings` that the rules table could not be checked against Build's published metadata, because the Gateway does not host the kind `build-metadata` yet.

## Decisions

2. Extraction on save runs in the serving layer, where the document arrives; the extraction definitions come from DbDataStore's server.
3. Approving a data change request is a runtime action in the serving layer, like the write; approving a structure change stays in DbDataStore's server.
4. **The rename is DbDataGateway**, done by `scripts/rename_proxy_to_gateway.py` in batch 17 (plan 20 O14) as a clean break.

## No module can bypass the rules: the conformance suite (plan 22a GP14, plan 24a UC15)

The rules are applied in the core, so the question for every module is whether it reaches rows through the core. Two checks hold every module to that, and a third holds the cache.

**The reference test** (`ModuleReferenceRules` in `DbDataKit.Serving.Conformance`, run by `ModuleReferenceRulesTests` for the shared libraries and `ModuleReferenceTests` for the Gateway's server project): a module project does not reference a connection provider (`Connections.SqlServer`, `.Postgres`, `.MySql`, `.Oracle`, `.Odbc`, `.DuckDb`, `.FlightSql`, `.Files`) or the semantic engine's executors (`Semantic.Connections`, `Semantic.Ssas`), directly or through another project, and the registry (`DbDataKit.Connections`) not directly; and no source file of a module names a type through which a statement runs or the engine scans (`IDbProvider`, `ISourceExecutor`, `QisEngine`, `SqlEmitter`, `DataSourceCatalog`, `ExecuteQueryAsync`, the drivers' own connection classes), outside comments and strings. Every shared project that references a serving library is either a checked module or named as the core, so a new module cannot be forgotten; in the Gateway's project every file is a module unless the list in `ModuleReferenceTests` names it as the core with its reason (the data source catalog and the query and catalog services, the access resolver, the cache policy, the guard of pass-through statements, the Store's own SQL in `GroupStoreApi`, an administrator's connection test). A new file that reaches a data source fails until its author has changed it to ask `IServingQueries` or `IServingEntities`, or has written down why it is the core. The negative tests build a module that does and watch the check fail.

**The module matrix** (`ModuleAccessSuite`, run against the real Gateway by `ModuleAccessConformanceTests` and `StoreAccessConformanceTests`, on SQL Server and PostgreSQL): four people of the identity home (three in a rules group each, one in none) and four questions (revenue by region, the total, the members of an attribute, orders by a column the column rules hide or mask) are put to the core and to each module that reaches data, and every answer must equal the core's: Flight SQL (a semantic request and semantic SQL through a real client), the semantic REST and feeds (a request, semantic SQL and a saved query), an app's semantic call, the `mcp` read tool, the views module's dashboard render, and its subscriptions' export. The Store half (the Store API, the `store` module's listener, an app's data call and the `mcp` entity tool) is held to the rows and columns the rules give each person, written out from the data, because the Store has no serving core to ask. The rules change between runs: a row of the rules table with the producer's `data.changed`, a person joining a group, a new version of the model with another column rule. Each question is asked of each person twice in opposite orders, so what one person's request left in a cache shows when the next asks. The suite reports a question every person gets the same answer to (it cannot tell a bypass) and the (module, question) pairs no module asks. The negative modules (one with a connection of its own to the database, one with a cache of its own whose key leaves the person out) fail the same suite.

**Cache safety** (UC15): `CacheKeyCompletenessTests` shows, for every request kind and every scope, that the access fingerprint, the channel, the preview, the version, the limits, the source and the text are part of the key. On the Gateway (`CacheSafetyConformanceTests`) callers with different rules never share an entry, callers with the same effective rules share one in scope `rules` and not in scope `caller`, a refresh of the rules table and a new version of the model leave no entry of the old rules, a shared scope with rules is refused when the model is published, an entry made while the rules table was fresh is not served once the table is past its maximum age, and the module matrix runs with the cache off, per caller and per rules. **The views module has a cache of its own** (`views.cacheSeconds`, 30 seconds by default, in front of the core): its key holds the person and their groups but not the state of the rules, so until 2026-11-13 it served rows made before a rules table was refreshed, a model published or a data source's groups edited, for up to its time-to-live. Its key now holds the serving cache's epoch (every clear by `data.changed`, by hand or by another instance), the models' generation, the resolver's count of changes and the options' count of changes (`ResolverOptions.CacheBasis`), so any of them leaves no entry to be served.

**Not covered, and why.** MDX and XMLA have no module, `Mdx` is a request kind no host answers; the knowledge module's search and `agents` are not hosted by the Gateway (the reference test holds their projects to the rule); an app's dashboard (`GroupAppViews`) and a custom page's rows run the views resolver through the core and are held by the reference test, not driven (they need an app instance); the Store's as-of and history reads share the row shaping and are tested with the row rules (`EntityRowRulesEngineTests`), not in the matrix; Flight SQL's pass-through statements to a ruled table are GP12's (the case is in the matrix and runs once GP12 is merged); DbDataStore's own server reads are not through the group.

## Known limits of what is built

What a reader of the code should not assume; each is either a deliberate limit or owned by a task in [planning/](../planning/README.md).

- **Modules** (O01): the identity home, the apps host and the store module implement `IServingModule` for its name, drain and health but start themselves as hosted services on their own listeners; `StartAsync(IServingServices)` is their ordinary start, they are not handed the core services.
- **Identity upstreams** (O06b): Entra's group overage (more than 200 groups) gives no groups; Windows on Linux with a keytab is built but untested, there being no KDC in the test environment.
- **Definitions** (O03, O19): a semantic request is pinned to the model version it found when it began and its answer names that version (`ServingProvenance.DefinitionVersion`); a raw SQL request on a published data source does not name a version yet. `expected_version` is checked in the shared state: two publishes at once from the same version leave one winner, and the other gets a `DefinitionConflictException` naming the current version (the unique key on the version number is the guard; tests on SQLite, SQL Server and PostgreSQL).
- **Groups** (O04): Build, Sync and Store run once, they are not groups. Adopting a hand-made data source on a group keeps it the instance's own file. The console shows a group's data sources as the instance it reaches lists them (O20).
- **Store publishing** (O10, O10b): the rules of access are in `model/2`'s `access` section (plan 22a GP01; the group's reads of an entity apply them, GP11); publishing is a command, not the Store's management API or screens, and a model with instances cannot be published yet (the group serves a model's own copy only) (O10c).
- **Semantic** (plan 14a): the combine runs in process under limits, not in a child process (SL27, conditional); semantic state is not in the Gateway's store (SL23, SL25).

## The contract

`DbDataKit.Serving.Abstractions` holds it. `IServingHost` is the small host a fake or a test can implement; the services below are what a module takes.

### Decisions

1. **Libraries plus a thin host.** Each module's protocol code is a `DbDataKit.Serving.*` library with no reference to Gateway. The Gateway host loads modules, configures them from `server.yaml` and supplies the core services.
2. **The core owns the duties; adapters are thin.** An adapter reads credentials and speaks its wire format. The core authenticates, holds sessions, applies access rules and limits, audits, caches and traces. A module is never handed a raw executor.
3. **Services per capability, not one request union.** A module takes only the services it needs.
4. **Sessions are core sessions in shared state**, valid on any instance. Protocol-specific state (a Postgres prepared statement, an XMLA session) is an opaque blob the adapter owns, with a time-to-live.
5. **A query result is an Arrow stream plus provenance**: the schema, counts, the canonical query that ran, the definition version and the channel. Adapters convert it (Postgres rows, an XMLA cell set, JSON).
6. **Access rules (plan 22) are applied inside the core**, on the plan: the caller's attributes are resolved, the row filter is added before execution, columns are hidden or masked in the result; adapters only see filtered data; any cache key includes the attribute values. (Column rules are built for semantic models and the entity read, see "Column rules" under the result cache; the row filter and the resolver for semantic models, see "Row rules in the serving core".)
7. **One rich catalog model.** The core returns the objects a caller may see (datasets with columns, types, keys and descriptions; for semantic models, dimensions, hierarchies and measures; for entities, as-of support) and each adapter renders its own catalog views from it.

### The module contract

`IServingModule`: a `Name` (the one used in `server.yaml`), `StartAsync(services)`, `DrainAsync` (stop taking new work and finish running work, so an instance can be upgraded), `StopAsync` and `Health()` (`Ok`, `Degraded`, `Down`). A module takes the services it needs from `IServingServices`; a service the host does not offer is null.

### Core services

| Service | What a module can ask | Used by |
| --- | --- | --- |
| Identity (`IServingIdentity`) | authenticate credentials; resolve the caller's roles | every module |
| Sessions (`IServingSessions`) | create, resume and close a session; hold the adapter's opaque state | `flightsql`, `pgwire`, `xmla`, `mcp` |
| Query (`IServingQueries`) | run a typed request (SQL pass-through, semantic request, semantic SQL, later MDX) under the caller's limits, channel and draft; cancel | `flightsql`, semantic, `pgwire`, `xmla`, `feeds`, `apps` |
| Catalog (`IServingCatalog`) | describe what the caller may see; server facts | the protocol modules |
| Entities (`IServingEntities`) | as-of reads, validated writes (a row change or a change request, never a table write) | `store`, `apps`, `mcp` |
| Updates (`IServingUpdates`) | statements that change a writable source | `flightsql` |
| Documents, Definitions, Platform | versioned documents and extraction; the current published version per channel with a request pinned while it runs; audit, limits, the result cache, OpenTelemetry, child processes | not in the code yet (published definitions are read through `DefinitionStore`) |

`identity`, `apps` and `mcp` use Identity and Platform and call Query, Entities and Documents in process, as the signed-in user.

### The caller context

Every call carries one `ServingContext`: the caller (identity and roles), the channel (`prod` until channels are built, plan 21) and any preview, the session, a trace id and the client address (for the login throttle and audit). Services take it as their first argument, so no module can leave it out.

### What each module needs

| Module | What it needs from the core | In the contract today | Added when it starts |
| --- | --- | --- | --- |
| `flightsql` | a handshake that trades basic credentials for a token; calls authenticated from a bearer token or basic credentials, with a login throttle keyed on user and client address; SQL with positional typed parameters (prepared statements keep their handle and bound rows as adapter state); updates to writable sources; schemas, tables, columns, primary keys; server facts; a classified database failure mapped to a gRPC status with a fixed sentence; compression per source | all of it: `ServingParameter`, the client address, `IServingUpdates`, `ServingObject.PrimaryKey`, `FactsAsync`, `ServingBackendException` carrying the shared `ConnectionFailure` | built |
| semantic | semantic request, semantic SQL, the catalog of models, an explain that returns the plan without running it | requests, catalog kinds | explain is a statement on the model source, not a service method |
| `pgwire` | a multi-step password exchange (SCRAM), portals and cursors (adapter state), a cancel key per connection, `COPY` as an ingest, `pg_catalog` views from the catalog | sessions, queries, catalog | a multi-leg authentication exchange on the identity service (`ServingCredentials` cannot express a challenge), cancel by session, ingest |
| `xmla` | `Discover` rowsets from the catalog (cubes, dimensions, hierarchies, levels, measures, members, properties, perspectives), `Execute` of MDX into a cell set, sessions | MDX request, catalog kinds `Dimension`, `Hierarchy`, `Level`, `Measure`, sessions | member listing and perspectives in the catalog; a convention for the axes of a cell set in the Arrow schema's metadata |
| `feeds` | paged results with a stable identity for conditional requests, a refresh from a watermark | queries and provenance | a data version in the answer for an ETag, from the platform's result cache |
| `store` | as-of reads, writes that insert, change or delete a row against an expected row version, change requests, history of a row | `IServingEntities.ReadAsync`, `WriteAsync(rows)` | `WriteAsync` becomes a change set (insert, upsert, delete; expected version) answering with the rows applied or the change request made; the HTTP module (`GroupStoreApi`) does this today without the service |
| `webdav` | versioned documents, locks, properties, extraction on save | none | the documents service |
| `apps` | acts as the signed-in user, queries, entities and documents in process | identity (a bearer token from the identity module), queries, entities | documents, when apps need them |
| `mcp` | tools that act as the signed-in user, with the user approving each change as it happens | identity, queries, entities | an approval request on the platform service (ask the signed-in user, wait for the answer): built as the `agents` state module's approval store, in the group's state (see "The mcp module") |
| `identity` | a producer, not a consumer: it issues tokens and holds the sign-in; the core's identity service trusts the issuer it names | identity validates bearer tokens | no change: the module registers its issuer with the core |

Two decisions the review made because the other choice is dearer to undo: a **positional** parameter list, not a dictionary, because Flight SQL and the Postgres wire both bind by position; and the **classified failure is the shared `ConnectionFailure`**, not a new type, so the message a client sees stays word for word what it is.

## The mcp module

The module is a serving module (`IServingModule`, a line named `mcp` on `/health`) of the Gateway that speaks MCP over streamable HTTP, on a listener of its own (`mcp: { address, port: 8822, approvalMinutes: 60 }`, https with the Gateway's certificate, listed in `modules:`).

* **Endpoint.** `POST /mcp`, JSON-RPC (`initialize`, `ping`, `tools/list`, `tools/call`; a batch is answered as a batch; a notification gets 202). Each answer is one JSON document: no stream is opened and no session is kept, so any instance of a group answers any call (`GET /mcp` is 405). The caller is a user of the identity home, by the same tokens as the store module (a service account's or a person's personal access token, or an access token the home issued); without one the answer is 401.
* **The tools are the Gateway's operations.** Each tool runs one of the Gateway's operations (`GatewayOperations`, written with `DbDataKit.Operations`), through the Gateway's own operation pipeline, as an agent's call for the person or service account the token names. Each tool has the operation's own tool name: the operation's words joined by `_`, so `semantic-model query` is the tool `semantic_model_query`. The console offers the same operations to the agents that connect to it, under the same name with `_on_` and the Gateway's name after it ([agent-tools.md](agent-tools.md#the-gateways-tools)). A tool name the module does not offer is answered `There is no tool '<name>'.`:

  | Tool on the module | Operation | Role on the Gateway | What it does |
  | --- | --- | --- | --- |
  | `semantic_model_list` | `semantic-model list` | viewer | lists the semantic models whose data sources the caller's home groups reach |
  | `semantic_model_describe` | `semantic-model describe` | viewer | gives the measures and attributes of a model, as the caller may see them |
  | `semantic_model_query` | `semantic-model query` | viewer | runs a semantic request through the same serving services as Flight SQL; it reads data |
  | `semantic_model_explain` | `semantic-model explain` | viewer | plans a query without running it and gives the scans it would make |
  | `semantic_model_members` | `semantic-model members` | viewer | lists the values of an attribute the caller may see, to choose a filter's value from; it reads data |
  | `view_list` | `view list` | viewer | lists the dashboards and reports published to the group, with the version served |
  | `view_validate` | `view validate` | viewer | checks a dashboard or report document as a person's file is checked, against the models the caller may read, with no explicit `sql` |
  | `dashboard_draft`, `report_draft` | `dashboard draft`, `report draft` | viewer | saves a document as a version of the caller's own user document (a service account's, for an agent's token) |
  | `layout_add`, `view_pin` | `layout add`, `view pin` | viewer | adds a layout to, or pins a widget on, a document of the caller's |
  | `entity_model_list` | `entity-model list` | viewer | lists the master data models published to the group |
  | `entity_model_describe` | `entity-model describe` | viewer | gives a model's entities, as the caller's column rules leave them |
  | `entity_row_list` | `entity-row list` | viewer | reads a page of rows through the caller's row and column rules; it reads data |
  | `entity_row_show` | `entity-row show` | viewer | reads one row by its key, as it is now or as it was at a time (`as_of`), through the caller's row and column rules; it reads data |
  | `entity_row_history` | `entity-row history` | viewer | reads every version of one row, oldest first, through the caller's row and column rules; it reads data |
  | `entity_row_write` | `entity-row write` | author (an administrator of the Gateway holds it too) | writes a batch of changes; the model's own approval still applies |
  | `entity_draft_list`, `entity_draft_show` | `entity-draft list`, `entity-draft show` | viewer | lists a model's drafts, or shows one with each write and whether it still applies, its changes through the caller's row and column rules as for a change request; showing one reads data |
  | `entity_draft_discard`, `entity_draft_submit` | `entity-draft discard`, `entity-draft submit` | author | removes a draft, or submits it as one change request for the model's approver |
  | `change_request_list`, `change_request_show` | `change-request list`, `change-request show` | viewer | lists a model's change requests, who may decide them (`decision_needs`) and whether you may (`can_decide`, from your roles on the Gateway; an agent gets its person's answer, so it can tell an administrator to approve on the Approvals page, though no tool lets the agent decide), or shows one with its changes through the caller's row and column rules; showing one reads data. A change's values are treated as the caller's column rules say, and a change of an entity with row rules is shown only when the caller can read the row it changes now; an insert there has no row yet and is left out. `withheld` counts what was left out. Example: Ada reads East only, so of a request that changes E1 and W1 and adds Z1 she sees the change of E1 and `withheld: 2`. Example: Bo, an author, lists the change requests of a model whose owner approves its changes and gets `decision_needs: an administrator` and `can_decide: false`. An agent never approves or rejects a change request |

  The role is checked by the pipeline before anything runs. A caller without it reads, for example, `'semantic-model query' needs the role 'viewer', and <user id> holds no role here. Nothing ran.` The caller's home groups decide the data sources, the row rules and the column masks of every read, as for Flight SQL. Each tool's input is the operation's input schema, and a property the schema does not list is refused.
* **A read runs at once, as the caller.** `approval_status` also runs at once.
* **A tool that changes something never runs when an agent calls it.** These are `entity_row_write`, `entity_draft_discard`, `entity_draft_submit`, `dashboard_draft`, `report_draft`, `layout_add` and `view_pin`. The call is refused at once when the caller could not do it anyway: the role, the input, and for a draft, the check the draft would get when it is saved. A draft that would be refused is never put to a person. Otherwise the call is recorded as an approval request (who asked, the tool, the arguments and a sentence about it) and the agent is answered `pending approval <id>`. The agent asks `approval_status` with the id: waiting, approved (with what the run gave, or why it did not run), denied or expired. Approving runs the operation through the pipeline again, so the role and the input are checked as the requester is then.
* **The agent data rules of the console do not apply here.** The rules in the console's `agent-policy.yml` hold for the calls an agent makes through the console's `/mcp`; the module does not read them.
* **A person answers it.** The answer is given in one of two places:
  - The console's Approvals page (`/approvals`). It lists the steps waiting on every Gateway the console manages, beside the change requests and the apps that wait there. An administrator clicks Approve or Reject on the step's row, with an optional note. The console sends the answer through its relay to the Gateway's management routes, `GET /api/v1/mcp/approvals[?state=all]` and `POST /api/v1/mcp/approvals/{id}/approve` or `/deny` (`{"note": "..."}`).
  - The same routes on the module, with an access token the identity home issued to a person who signed in.

  Whichever place is used, the Gateway checks that the one who answers is a person who signed in, is not the one who asked, and holds the approver or admin role on this server. It refuses anything else with a 403 that says why:
  - A personal access token or a service account's token is refused, because a token can be handed to an agent.
  - An agent working through the console is refused. The console marks a relayed call as the person's own (`signed_in` in its token) only when the person made it at a console screen, signed in with the console's session. A call the console makes for an agent working as the person carries the same person and roles without that mark. An outside agent's token cannot reach the console's relay at all: the console answers it 403 before anything is sent.

  Approving runs the tool once, as the requester with their roles as they are then, and answers with what it gave. The first answer stands: a second answer, or one after the request expired, gets 409. A denied or expired request never runs. Example: an end user's agent calls `entity_row_write` and gets `pending approval 7c1e...`; Ana, an administrator of the console, approves it on the Approvals page, and the agent's next `approval_status` call answers `approved` with what the write gave.
* **This inbox is the Gateway's own**, for the agents of the Gateway's end users that use the module's endpoint. An agent that reaches the Gateway
  through the console's `/mcp` is approved in the console's inbox instead; the two do not share requests.
* **Approvals expire** after `approvalMinutes` (a request nobody answered in time is expired when it is next looked at, and an answer to it is 409).
* **The store is AG15's**: the `agents` state module's `approval` and `audit_event` tables (origin `mcp`), in the group's state (SQL Server or PostgreSQL), written through `AgentStore.RequestApproval`, `Answer` and `RecordAudit`; no second approval store. Every request, answer and run is an audit row naming the person, the agent (the service account's name) and the step.
* **Limits.** A step is at-most-once: when the instance stops between the answer and the run, the step is recorded as approved and was not run, and the agent asks again. `view_list` does not filter by a view's own grants.

## Row rules in the serving core (plan 22a GP10, GP11)

`AccessResolver` (`DbDataKit.Access`) is the one place that knows what applies to a caller; the Gateway's `GatewayAccess` gives it its ports. For a semantic model that has an `access` section the core does this for every request of every kind (`Semantic`, `SemanticSql`, `Mdx` and `Sql` on `semantic:` all end in the one planner; `Explain`, members, saved queries, feeds and the views module go through it):

- **Names.** The caller's names are the id and the name (a rule of `subject_kind: person` matches either) and the groups of the identity home (`GatewayCaller.Roles`), compared ignoring case. Nobody is exempt: no administrator, owner, service account or subscription runner bypasses a row rule (QR3).
- **The plan.** `RowAccessPlan` maps the caller's rules to the physical tables of the catalog; `SqlEmitter` adds, wherever it reads such a table (the fact table, a joined dimension, a members listing), a **semi-join** to the rules table: `EXISTS (SELECT 1 FROM <rules table> ra1 WHERE ra1.<subject> IN (<the caller's names, as parameters>) AND f.<col> IS NOT DISTINCT FROM ra1.<col> ...)` (SQL Server before 2022 has no such operator, so it gets the same test written out). Several matching rule rows never multiply rows; the text holds no value of a caller; NULL matches only a NULL row of the rules table, so an include rule never matches a NULL value without one and an exclude rule keeps it. A table the rules filter is joined even when the request names none of its columns, and its members are read through the filtered fact rows, never from the whole dimension table. `match all|any` combines the include rules of a group, excludes always subtract (QR1), the dataset's `match` combines its groups; a person with no matching rule row sees no row (D2), and counts and totals are over the filtered rows.
- **Age.** Each rules table has a maximum age (`max_age`, default 1 h). Its age counts from the last `data.changed` that named it (the lineage identity of the table, `POST /api/v1/cache/changed`), or from the day it was first served; the group's record is the table `rules_table_change` of the module `serving_cache_epoch`. Past half the age the last good rules are served and one alert is raised (an audit entry and a log line until GP16 wires delivery); past the age a caller who has rules in the table is refused for the datasets it filters (`ServingDeniedException`, fail closed), and so is anyone when the table cannot be read.
- **What is refused.** A model with rules on a host that has no resolver; a rules table on a pass-through data source (the Gateway has no login of its own to read it with); `cache.scope: shared` (at publish); an entity of a Store model with row rules on a server that has no resolver (`403`, never served unfiltered). Pass-through SQL to a ruled physical table is refused (GP12, below).
- **Store entities (GP11, the entity half).** The group's store API (`GroupStoreApi`: the `store` module's rows routes, the apps host's data calls, the views module's and an agent's reads all end in it) applies the same rules to the reads of an entity of a published Store model. The caller (`StoreCaller`) carries the home groups (`Groups`); a call that came without them (the apps host's token names the person and the roles only) gets them from the home's directory. `StoreEntityAccess` resolves the rules with the same `AccessResolver` and ledger as the semantic path (a `data.changed` for the rules table moves the same generation), and `ModelWriter.ReadAccess` renders the predicate in the Store's own SQL as a semi-join to the rules table: `EXISTS (SELECT 1 FROM <schema.table> r WHERE r.<subject> IN (<names>) AND (<entity>.<col> = r.<col> OR (<entity>.<col> IS NULL AND r.<col> IS NULL)))`, portable between SQL Server and PostgreSQL. The rules table is a table of the model's own connection (`schema.table`), so the filter is one statement in the database that holds the entity; it is the same include/exclude (QR1), strict-NULL and nobody-is-exempt (QR3) semantics. A row the caller may not read is **not there**: it is not in a list, and a get, an `as_of` read or a history of it answers `404 has no such row` exactly as for a row that never existed (existence is never revealed); an entity with history judges each version by its own values (v1 in East, v2 in West: an East reader gets v1 in the history and as of a date then, and nothing for the open row). A list of a ruled entity also answers `total`, the rows the caller may read in all, so a count never shows the table's. A rules table past half its age is served and alerted once; past its age (or unreadable) the entity is refused with `403` to a caller who has rules in it (D2). The names a rules table holds are read once per generation: a new subject (a group with no row before) shows after the table's `data.changed`, a new row of a subject already in the table shows at once. A SQLite state engine holds the ledger and the definitions only (the entity data lives on SQL Server or PostgreSQL, so there is no SQLite read to filter). The Store's own server (`DbDataStore`) does not apply the rules: its reads are not through the group (the model is published to the group to be read with rules).
- **Row rules limit reads only.** Writes to a Store entity keep the Store's own roles and approvals: a person may still change a row they cannot read. The publish answer of an entity or Store model that has row rules carries this as a `warnings` entry. **Where the `warnings` of a publish answer are shown:** the Build command line (`semantic publish` prints `warning: ...` lines and adds a `warnings` list to its `data`). The Gateway's and the console's own screens do not publish a model (the Gateway's Models screen only lists, serves an earlier version and retires; the console relays no publish), and the Workspace server publishes a store or build project's models; GP15's rules screen shows the reads-only warning on its own page. **Open:** the Workspace's publish form (`PublishForm`, `publishedLine` in `Shared/web/workspace/src/model.ts`) is to render the `warnings` array of its publish result in the same way (`publish-warning`); it does not yet.
- **Why can or can't I see this (GP15).** `dbdatakit-gateway access explain <person or group> --model <name> [--dataset <table or entity>] [--kind person|group] [--row <column>=<value> ...]` and `GET /api/v1/access/explain` answer from **the one resolver and the one row predicate the reads use** (`AccessResolver`, `RowPredicate`, which now also reads a row in memory: `Evaluate`): the names the rules see (id, name, home groups, as the rules table spells them), for each rule the rows of its rules table that name the caller, whether the given row is included and which rule decided (a group's includes combine by its `match`, an exclude always subtracts, QR1), the column rules that apply with the treatment that wins (hide, then null, then mask), each rules table's state (`fresh`, `stale`, `expired`), its age, when it was last refreshed (the last `data.changed`; none yet means it counts from the day it was first served) and the warnings. The only thing the explanation adds is reading the rules table's rows (`IRulesTableReader`: the Gateway's data source for a semantic model, the Store's own connection for an entity). The row is compared as text: NULL equals only NULL, numbers as numbers (`10` equals `10.0`), everything else exactly, case included, where a database's collation may be less strict; `--row column=null` is NULL, a quoted value is literal text. A row needs the dataset's columns every rule of it reads, else the explanation says which are missing and gives no verdict. **Who may ask:** an administrator asks about anyone; any other caller only about themselves (the token's person: `403` for another person or for a group), so nobody learns the rules rows of another: the rows an answer lists are those that name the person asked about and the groups they are in. `access coverage` / `GET /api/v1/access/coverage` (administrator) lists, per rule, the combinations of values in the filtered dataset that no row of the rules table covers (NULL counted, with the number of rows that carry each): nobody a rule would include reads them. Both verbs are `NotForAgents` (who sees what is not for an agent to enumerate), explain and coverage by an administrator are audited. The **Access rules** screen of the Gateway (rail entry `Access rules`) shows per model its rules, column rules, rules tables with state and age, the warnings (the reads-only warning of a Store model in a banner), an explain form (a viewer's is fixed to themselves), the coverage check and the key for hash masks with a rotate that waits for a second click.

### Pass-through SQL to a table with rules (plan 22a GP12, QG3)

A rule lives on a model's dataset, but the dataset is a physical table, and a Flight SQL client can also name that table in its own SQL. **A statement that names a physical table a served model puts rules on (row rules or column rules, a semantic model's table or an entity of a published Store model) is refused**, whatever the data source's grants say: `ServingDeniedException` (Flight SQL `PERMISSION_DENIED`) naming the table, the rules (`row rules 'region_of_group'; column rules on 'customer' (mask)`) and the model that holds them, and saying to ask the model (`semantic:<model>`, or the Store). It covers every way a client sends SQL to a raw data source: a `Sql` request, a prepared statement, a Flight SQL update, and what an app, a view or an agent runs as SQL against a data source. A request for a model (`semantic:...`) and the scans the semantic module plans itself are not pass-through: the model applies the rules to them. A data source no model puts rules on, and a table on it nobody ruled, are untouched (D9: the data source's own grants decide); a rules table is not ruled by being one.

- **One index.** `RuledTables` (Gateway) holds the set of ruled physical tables per serving data source, built from the `access` sections of the served semantic models (the table behind each ruled dataset, its `source`, on the serving data source its `x_source` maps to) and of the published entity models (the entity's name in the model's schema, `model` or `model__instance`, on the model's data source). It is rebuilt when the set of served definitions changes: a publish, a rollback or a retire replaces the model object, and the next statement or listing sees it (a model taken out of service frees its tables, put back it closes them again).
- **The scan is lexical and conservative** (`TableNameScan`, `DbDataKit.Access`; a statement parser per dialect is a later slice, if wanted). It finds every identifier of the statement and the dotted chain it sits in, with quoting (`"a"`, `[a]`, `` `a` ``), case, comments and blanks between the parts ignored (`dbo . /* c */ [Orders]` is `dbo.orders`). A name matches a ruled table when its last part is the table's name, **whatever its qualifier** (a table of the same name in another schema is refused too; for a Store entity the qualifier, when there is one, must be the model's schema). It fails closed: the text of a comment, a string literal and a dollar-quoted string is scanned as statement text too (it may be `query_to_xml('select * from orders')`), so a literal `'orders'` is refused as well; a statement that runs text the scan cannot see (`EXEC`, `EXECUTE`, `sp_executesql`, `OPENQUERY`, `OPENROWSET`, `OPENDATASOURCE`, a statement that starts with `DO`, a PostgreSQL `U&"..."` identifier) is refused on a data source that has a ruled table. **Limits:** a table reached through a view, a synonym, a function, a procedure or a trigger, a name built from pieces at run time and one written in an encoding (hex, `char()` lists) are not found: keep a model's tables out of views the same login can read, and give the Gateway's login on a data source with rules no more than the models need. A reserved word that is also a ruled table's name (`order`) is refused wherever it appears on that data source.
- **The listing.** Flight SQL's `GetTables` (and the columns and keys asked of a table) on a raw data source leaves a ruled table out, by the same match as the scan; the model lists its own datasets (`GetTables` on `semantic:<model>`: its dimensions, attributes, measures, hierarchies and saved queries), which is the only way to see the data of the table. The model is listed for every caller who may reach its data source, whatever the rules table says of them: a caller with no rule row gets no rows (D2), and a rules table that is expired or cannot be read refuses the request, not the listing.
- **A second model over a ruled table.** If model A puts rules (row or column) on a physical table and a second published model B reads the same table (a semantic model's table, an entity of an entity model) without rules of its own for it, publishing B succeeds and its answer carries a `warnings` entry: `Model 'A' puts access rules on 'dbo.orders' of data source 'wh'; this model reads the same table and does not apply them.` (`RuledTables.UnappliedWarnings`, called by `AccessPublishNotes.ForSemantic` and `ForEntity` from the per-kind routes and the shared publish API). B's own rules for the table, any rules, even different ones, give no warning; a model that is retired or removed puts no rules on anything, so it gives none; B's own republish never warns about B. The warning is computed from the models served at the time of the publish, so it is not repeated when A changes later: a publish of B again says it.
- **Not covered.** The Gateway has no Postgres wire protocol yet (`pgwire` in the table of modules): it would call the same guard. A second model without rules over the same table is not refused, it is warned at publish (below): its own requests are its own. A rules table is readable through pass-through (its subject names are as open as the data source's grants make them).
