# ENDPOINTS: the Gateway's listeners

## Goal

A Gateway answers end users on one public HTTPS listener that routes by path (identity, apps, store, views, REST feeds, MCP, each under `/-/<module>`, as APPHOSTING's design says), Flight SQL on a port of its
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

## Needs from other subjects

- The join hands a group's pinned ports to a further Gateway instance by the settings' names in `server.yaml` (`GatewayListeners.Reported` and `TakeGroup`: `public.listen`, `flightsql.listen`, `management.listen`).
- ERRORDETAILS-11: every configuration error of the Gateway starts with the location the shared binder gives, the absolute path of `server.yaml` (`error DBP-140 Gateway:Modules (/var/lib/.../config/server.yaml:1:1)`). The refusals of a top-level `listen` and of `pgwire` name the file as `server.yaml` in their own text, but the prefix before them still holds the absolute path; it changes with every other message of the suite.

## Proposed decisions

### ENDPOINTS-P7: the management overview names every listener, not only Flight SQL's (awaiting the owner)

**Context.** The management API's overview (`GET /api/v1/overview`) gives Flight SQL's addresses as `flightsql: { listen: [...] }`, and the console's
Gateway overview shows them under the title. A Gateway has more listeners: the public listener (`public.listen`), where the identity home, apps,
store, views, feeds and MCP answer under their paths; the management API (`management.listen`); and a module that has a `listen` of its own
(`rest.listen`, `apps.listen`). The overview names none of them.

**Scenario.** An administrator opens a Gateway in the console to send a colleague the address of an app. The overview says "serving Flight SQL on
https://0.0.0.0:7821". The public listener's 7820, where the app is at `/apps/sales/`, is not on the screen; the administrator opens Settings, or
`config/server.yaml` on the Gateway's machine, to find it.

**Options.**

1. Keep the overview to Flight SQL's addresses, as built.
2. Add each listener under the name of its setting, in the shape Flight SQL has now: `public: { listen }`, `management: { listen }` and, for a module
   with a listener of its own, `<module>: { listen }` (`rest` for feeds). The console's overview lists each listener with its addresses, and for the
   public listener the path of each module.
3. One list, `listeners: [{ name, listen, paths }]`, which a new kind of listener (`pgwire`) joins without a new field.

**Recommendation.** Option 2: each field is named like the setting an administrator edits, so the screen and `config/server.yaml` use the same
words, and the overview's reader already reads `flightsql.listen` that way.

## Open designs

### The layout and settings of the public listener

Decided in APPHOSTING's design (`planning/APPHOSTING.md`, "Design"): modules under `/-/` with fixed names, health under `/-/` on the public listener,
one base path for the whole listener (APPHOSTING-2); return addresses at a home elsewhere listed with a warning (APPHOSTING-6); trusted proxies on the
public listener (APPHOSTING-5). The root app is a host binding marked as the default app host (APPHOSTING-4), which replaces this subject's root-app task.

### Docs and code that disagree

Found while writing `docs/hosted-pages.md`. Each is a question for a task, not a decision:

- `docs/apps.md` said domain binding is not built, while the same file's section "Names bound to an instance" and the code build it. The three stale sentences were fixed in the docs; nothing else is open there.
- `docs/formats.json` has no entry for `app-instance`, although the definition kind is stored with format 2 when the instance has addresses (format 1 otherwise; `AppInstanceStore.InstanceKind`). APPHOSTING-4 adds the entry when it changes the format.
- `apps instance-save` has `--name`, `--app`, `--pin`, `--title`, `--setting` and `--bind` and no flag for a host binding, so one is set only through `PUT /api/v1/app-instances/{name}` or the Apps screen. Open: whether the command takes the binding's name (APPHOSTING-4).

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
