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
| ENDPOINTS-12 | The management overview names every listener: `public: { listen, hostNames }` (the host-name list with its sign-in host and default app host marks), `management: { listen }`, `flightsql: { listen }`, and `<module>: { listen }` for a module with a listener of its own (`rest` for feeds), each named like its setting; the console's Gateway overview lists them | APPHOSTING-1 | S | a management test reads each listener's addresses and the list from the overview; the console's overview test shows them |

## Needs from other subjects

- The join hands a group's pinned ports to a further Gateway instance by the settings' names in `server.yaml` (`GatewayListeners.Reported` and `TakeGroup`: `public.listen`, `flightsql.listen`, `management.listen`).
- ERRORDETAILS-11: every configuration error of the Gateway starts with the location the shared binder gives, the absolute path of `server.yaml` (`error DBP-140 Gateway:Modules (/var/lib/.../config/server.yaml:1:1)`). The refusals of a top-level `listen` and of `pgwire` name the file as `server.yaml` in their own text, but the prefix before them still holds the absolute path; it changes with every other message of the suite.

## Proposed decisions

None.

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

## Shared areas touched

- `DbDataGateway.Server` hosting, `DbDataKit.Serving.*` module registration, `DbDataKit.Identity` (issuer and redirect URIs), `DbDataKit.Apps.*` (addresses).
- `scripts/check_default_ports.py`, `docs/suite-listeners-and-auth.md`, `docs/serving-layer.md`, `docs/release-notes-pending.md`.
