# ENDPOINTS: the Gateway's listeners

## Goal

A Gateway answers end users on one public HTTPS listener that routes by path (identity, apps, store, views, REST feeds, MCP, each under a path the administrator sets), Flight SQL on a port of its
own, and its management API on a port of its own, on the loopback address by default. A module may still be given a listener of its own by its `listen` setting. A
PostgreSQL wire listener can be added later. Every listener takes a free value of the Gateway's sub-block, pinned, and every instance of a group
listens on the same ports (`docs/install.md`, "Ports"). A client set to an old port finds nothing and is set again.

## What exists today

- One public HTTPS listener (`PublicListener`, `public.listen` in `server.yaml`) serves the identity home, apps, store, views, feeds and MCP
  modules, each under a path set by its `path` setting (`/identity`, `/apps`, `/store`, `/views`, `/feeds`, `/mcp` by default; `docs/serving-layer.md`, "The public listener"); `/` answers 404; a module with a `listen` set listens there instead and has no path.
- Every listener of the Gateway has one `listen` setting; the public listener, Flight SQL and management take free ports of the block 7820 to 7839 at the first start and pin them (`GatewayListeners`); `scripts/check_default_ports.py` checks the block and that no listener has a fixed default again.
- Flight SQL's listener is `flightsql.listen` like every other listener's; a top-level `listen` in `server.yaml`, the environment or the command line stops the start naming `flightsql.listen` (`docs/install.md`, "Ports").
- `pgwire` is a reserved module: `modules: [pgwire]` stops the start with a configuration error saying the protocol is not built, and `pgwire.listen` has no fixed port (`docs/serving-layer.md`).
- The apps host routes by path and host name for app instances (`AppAddress`, `docs/apps.md`); on the public listener it also answers every path of a bound name.
- The identity home is hosted by the Gateway by default; `dbdatakit identity run` hosts it on its own (port 7819, no path), and nothing forwards a Gateway's public
  identity paths to a home elsewhere.
- Traces: the console's relay passes `traceparent` to every host; the serving contract's `TraceId` and the hop through a module are not traced
  (`docs/observability.md`).

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| ENDPOINTS-8 | The root app: a third address kind for the Gateway's own host names (the names its certificate serves), next to `subdomain` and `custom`, with no certificate of its own; the save check says which names the server offers. The root app is an instance address of that kind with path `/` (`AppAddress`, one instance per host and path pair); the instance's pages are `/`, `/_app/...` and `/_token` and it keeps working at `/apps/<instance>/`. Module prefixes answer before the root app, an instance whose name equals a module prefix is refused when it is saved, and the apps module's plain-text hint is answered only under the module's prefix. No `apps.root` setting and no `root: true` flag on the instance. The kind needs its entry in `docs/apps.md`, the Gateway's Apps screen and the `app-instance` row of `docs/ui-editors.md` | none | M | a test: an instance with an address of the new kind on a Gateway host name with path `/` answers its page at `/` and at `/apps/<instance>/`, `/store/api/v1/models` stays the store's, a name that is not one of the server's host names is refused when saved, and an instance named like a module prefix is refused |

## Needs from other subjects

- The join hands a group's pinned ports to a further Gateway instance by the settings' names in `server.yaml` (`GatewayListeners.Reported` and `TakeGroup`: `public.listen`, `flightsql.listen`, `management.listen`).
- ERRORDETAILS-11: every configuration error of the Gateway starts with the location the shared binder gives, the absolute path of `server.yaml` (`error DBP-140 Gateway:Modules (/var/lib/.../config/server.yaml:1:1)`). The refusals of a top-level `listen` and of `pgwire` name the file as `server.yaml` in their own text, but the prefix before them still holds the absolute path; it changes with every other message of the suite.

## Proposed decisions

### ENDPOINTS-P1: a new Gateway joining a group whose first instance runs the earlier release (default, awaiting the owner)

**Context.** The join hands a further Gateway the ports of its group's first instance by the settings' names that instance reported. Flight SQL's
setting is now `flightsql.listen`; an instance of the earlier release reported it as `listen`.

**Scenario.** Group `sales` has one Gateway of the earlier release, which reported `listen: [https://0.0.0.0:7821]`. A second Gateway of this release
joins `sales`. It takes the public and management ports of the group, finds no `flightsql.listen`, and chooses a free port of the block for Flight SQL,
say 7823. Clients and a balancer set for 7821 do not reach the second instance until the first one is upgraded and joins again.

**Options.**

1. As built (the default): no bridge; the release note says a further Gateway does not take the Flight SQL port of a first instance on the earlier release.
2. `TakeGroup` also reads a reported `listen` as `flightsql.listen`, and a removal task drops the bridge later.

**Recommendation.** Option 1: the suite is before its first stable release, a group runs one release once upgraded, and option 2 is an adapter
that needs its own removal task.

### ENDPOINTS-P2: a top-level `listen` pinned by an earlier start is refused, not moved (default, awaiting the owner)

**Context.** An earlier Gateway wrote the Flight SQL port it chose at its first start to `config/server.yaml` as a top-level `listen`. The
refusal does not tell a line the Gateway wrote from one a person wrote.

**Scenario.** A Gateway pinned `listen: https://0.0.0.0:7821` at its first start. After the upgrade it does not start; its startup-failure file reads
"The Gateway's top-level `listen` is gone: Flight SQL's listener is set by `flightsql.listen` ...", and the administrator rewrites the line as
`flightsql: { listen: https://0.0.0.0:7821 }`.

**Options.**

1. As built (the default): refuse it like a hand-written one; the release note says how to move the line.
2. At start, move a top-level `listen` under `flightsql:` in `server.yaml` and log the change.

**Recommendation.** Option 1: the Gateway never rewrites a setting silently, and the message says exactly what to write.

### ENDPOINTS-P3: the management overview keeps its field name `listen` (default, awaiting the owner)

**Context.** The management API's overview (`GatewayActivity`) has a field `listen` with Flight SQL's addresses, which the console's Gateway screen
shows. It now reads `flightsql.listen`.

**Scenario.** An administrator opens a Gateway in the console; the overview call answers `"listen": ["https://0.0.0.0:7821"]`, and the screen shows
it as Flight SQL's address, unchanged.

**Options.**

1. As built (the default): keep the field `listen`, so the console and any script that reads the overview are unchanged.
2. Rename it `flightSql.listen` (or nest it as `flightSql: { listen }`) with a management API version change and the console's screen following.

**Recommendation.** Option 1 now; rename it in the next change that bumps the management API version anyway.

### ENDPOINTS-P4: `pgwire` in `modules` is a configuration error with exit code 2 (default, awaiting the owner)

**Context.** While its protocol is not built, a Gateway that lists `pgwire` does not start. The refusal could be a configuration error or a failed
step of the start.

**Scenario.** An administrator writes `modules: [flightsql, pgwire]`. The Gateway exits with code 2, like any configuration error, and
`dbdatagateway config check` reports the same message before any start: "`pgwire` (the PostgreSQL wire listener) is in `modules`, and its protocol
is not built in this version of the Gateway, so the Gateway does not start with it."

**Options.**

1. As built (the default): a configuration error on `modules`, found before any port is bound and by `config check`.
2. A failure of the listeners step of the start, written to the startup-failure file with the step's name.

**Recommendation.** Option 1: it is found earliest, and `config check` catches it before a restart.

### ENDPOINTS-P5: `pgwire` is left out of the modules a hint suggests (default, awaiting the owner)

**Context.** A name in `modules` that is no module is refused with a fix listing the modules to choose from.

**Scenario.** An administrator writes `modules: [flighsql]`. The message says "`flighsql` is not a module of this server" and its fix lists
"Use flightsql, identity, ...", without `pgwire`.

**Options.**

1. As built (the default): leave `pgwire` out of the hint while it cannot run.
2. List it, marked as reserved.

**Recommendation.** Option 1: a hint should offer only what the Gateway can start with.

### ENDPOINTS-P6: the scheme of a chosen `pgwire.listen` is `https`, as a placeholder (default, awaiting the owner)

**Context.** A listener's address is read by `ListenUrl`, which takes `http` and `https` only. The PostgreSQL wire protocol is plain TCP that
negotiates TLS on the same port, so neither scheme says what it is. While the module refuses to start, the address is never chosen or written. The
Gateway's settings screen in the console has no field for `pgwire.listen` yet.

**Scenario.** Once the protocol is built, a Gateway with `modules: [flightsql, pgwire]` and no `pgwire.listen` would pin
`pgwire: { listen: https://0.0.0.0:7823 }` at its first start.

**Options.**

1. As built (the default): `https` stands for "TLS required"; the task that builds the protocol keeps it or changes it.
2. A `tcp` scheme in `ListenUrl` (`tcp://0.0.0.0:7823`), with TLS set by the Gateway's `tls` section.
3. Decide nothing now; the task that builds the protocol writes the address form and adds the settings screen's field.

**Recommendation.** Option 3: the address form belongs with the protocol, and nothing reads it before then.

## Open designs

### The layout and settings of the public listener

Built: every module under a `path`, the identity home's pages, calls and issuer under `/identity`, the apps host's redirect URIs under the apps path. What is still open:

- **Health and version.** Today the public listener answers `/health/live` only; `/health`, `/health/ready` and `/version` are on the management listener. Open: whether all four stay at the root of every listener, which a load balancer in front of the public listener would need.
- **A path change and apps.** `apps: { path: /a }` gives `/a/<instance>/`, and the redirect URIs the host registers at its own home follow it (they are reconciled at each start and each instance save). A redirect URI already registered at a home elsewhere, for an instance or a bound name, is not changed: open, whether the answer of the save lists each `redirect_uri`, as it does for an address.
- **A reverse proxy.** A request through a reverse proxy that sets `X-Forwarded-Host` to a bound name is not claimed by the apps host on the public listener (only the `Host` header is read). APPHOSTING-4 decides it.

### Docs and code that disagree

Found while writing `docs/hosted-pages.md`. Each is a question for a task, not a decision:

- `docs/apps.md` said domain binding is not built, while the same file's section "Names bound to an instance" and the code build it. The three stale sentences were fixed in the docs; nothing else is open there.
- `docs/formats.json` has no entry for `app-instance`, although the definition kind is stored with format 2 when the instance has addresses (format 1 otherwise; `AppInstanceStore.InstanceKind`). `scripts/check_formats.py` does not fail on it. Open: the entry (current 2, previous 1, open or frozen) and its row in `docs/ui-editors.md` (the Gateway's Apps screen edits it). Adding it is a shared-file change that touches a stored format, so it waits for the owner.
- `primary` on an address is stored, shown and checked (at most one per instance), and no routing or redirect reads it. `docs/apps.md` says "the subpath is the primary address when none is". Open: what a primary address is for (the address the shell page redirects to, the one in the catalog's links, the one an app's `redirect_uri` lists first), or removing the field.
- `apps instance-save` has `--name`, `--app`, `--pin`, `--title`, `--setting` and `--bind` and no address flag, so an address is set only through `PUT /api/v1/app-instances/{name}` or the Apps screen. Open: whether the command takes `--address host[,path]`.
- The apps module answers every unmatched path with a plain-text hint ("An app is at /apps/<instance>/"). With a root app (ENDPOINTS-8) an instance address with path `/` makes `/` the app's, so the hint is answered only under the module's prefix, where a path that is no instance keeps it.

### Waiting for review: the clean break, the identity home and traces

These were tasks, moved here for further review because each overlaps another subject's open work. Each keeps its
earlier task text and test so it can become a task again.

**Clean break for clients on the old ports.** Clean break for clients: the release notes, `docs/suite-listeners-and-auth.md` and `docs/quickstart.md` list each old port and where its new one is read (the console's Servers page, or the Gateway's pinned settings); the app manifest's and the views' absolute addresses, the identity issuer and the redirect URIs follow the public listener; `dist/compose/quickstart-apps.yml` and its scripts move to the public listener, dropping the two module `listen` settings (identity 8817, apps 8818) for one published port with the modules under their prefixes, and the redirect URI they register becomes `https://localhost:<public port>/apps/-/callback`

*Its test was:* a test signs in through the public listener and an app's redirect URI resolves under it; a test reads the quickstart: no module has a `listen` of its own, one port is published and the registered redirect URI is under the apps prefix; `check_docs_commands.py` passes; no doc names 8817 to 8822 as a current port

*Why here:* `dist/compose` is also changed by INSTALLER-18 and INSTALLER-26; the quickstart should change once, in an order the three agree.

**Traces through the public listener and a module.** Traces through the public listener and a module: the serving contract's `TraceId` is the W3C trace id; a request through the public listener and into a module is one trace; spans carry the person's user id (never a name, a secret or a parameter value); the console's status and pairing calls to a server carry `traceparent` like its relayed calls

*Its test was:* a test with an in-memory exporter finds one trace with the listener's span and the module's span as its child, and the contract's id equal to it; a span names the caller's user id and no parameter value; a status call's server span shares the console's trace id

*Why here:* "The console's status and pairing calls" include code pairing, which INSTALLER-20 deletes; which calls carry `traceparent` depends on what survives.

**The identity home behind the firewall.** The identity home behind the firewall: the public listener forwards the identity paths to a home that runs on its own (`identity.forward_to`)

*Its test was:* the sign-in test passes with the home in another process reached only through the Gateway's public listener

*Why here:* It touches how the identity home runs, whose program is an open design in `planning/CLI.md` ("One program for every service, or one per service").

**The identity home on its own.** The identity home on its own (`dbdatakit identity run`) gets a settings file; with it `--listen` takes a list of addresses, and its issuer, pages and calls move under `/identity` like the Gateway's home

*Its test was:* a home on its own listens on two addresses; its discovery document is at `<address>/identity/.well-known/openid-configuration`

*Why here:* The identity home's own program is an open design in `planning/CLI.md` ("One program for every service, or one per service").

*Open questions:* the order against INSTALLER-18, INSTALLER-20, INSTALLER-26 and CLI's open design on the identity home's program; whether
each still applies once those land.

## Shared areas touched

- `DbDataGateway.Server` hosting, `DbDataKit.Serving.*` module registration, `DbDataKit.Identity` (issuer and redirect URIs), `DbDataKit.Apps.*` (addresses).
- `scripts/check_default_ports.py`, `docs/suite-listeners-and-auth.md`, `docs/serving-layer.md`, `docs/release-notes-pending.md`.
