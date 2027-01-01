# Reading a database while a project is authored

A person who authors a build, sync or store project in the Workspace needs to know what the project's databases hold: which databases, schemas,
tables and columns a connection reaches, what a query returns, whether a connection opens, and whether the login a run will use may do what the
project asks of it. This page says who reads the database for that, with which login, what is kept and where, and what is checked without a
connection at all. It applies to every kind of project; what a sync project checks is [its own section](#a-sync-project).

**Built today:** the catalog cache (`catalog-cache.yaml`, `catalog-cache/2`, below) filled from a Runner channel (**Refresh from a Runner** on the tab
**Catalog**, with the channel picker and the difference shown first, [below](#the-catalog-cache)) or from a Gateway's data source through the console
(**Refresh from a Gateway** on the same tab); the offline readers of the
cache (pickers, a Sync mapping's columns, the target side of Sync's provisioning plan, Build's import of models from the cache); the offline checks of a Sync draft against the cache ([The offline findings](#a-sync-project)); the Runner's slot binding
test, of a published version or of a draft by its package, channel and slot ([below](#testing-a-connection)); a staged version's manual tasks (Sync's `provision`, Build's `status` and `check`, the Store's `deploy` dry run and `contract`
plan); the Runner's built-in package `dbdatakit-metadata` with its tasks `discover`, `describe` and `facts`, and the Runner route a console starts them with
([below](#the-built-in-package-dbdatakit-metadata)); the console's routes that read a connection's shape for a Workspace project from a Runner channel
or a Gateway's data source and describe a query ([below](#how-a-screen-asks-for-a-read)); the shared pieces of the screens ([below](#every-kind-uses-the-same-pieces)):
the channel picker with **Set up for development** (the login stored, the draft's connection copied and the slot bound on the Runner), **Refresh**, **Test**, **Describe columns** and the newest-check card; a Sync mapping's **Preview rows** and a
segmenting strategy's **Try**, answered to the screen and kept nowhere ([below](#rows-and-trials-are-answered-never-kept)); a Sync set's own tasks `discover` and `describe`, which read a connection whose driver is Sync's own, with **Build and stage** where the channel holds no build of the set ([A sync project](#a-sync-project)); a Sync script's **Test**, run in the Workspace's sandbox ([below](#a-scripts-test-runs-in-the-workspaces-sandbox)); a Sync library's **Validate**, run on a Runner ([below](#a-librarys-validation-runs-on-a-runner)). **Not built yet:** everything else on this page (the subjects [AUTHORING](../planning/AUTHORING.md) and
[SYNCAUTHORING](../planning/SYNCAUTHORING.md) build it).

## Who reads: the Runner, with the login the channel binds

Every read of a customer database made for authoring runs on the Runner, as a task in a process of its own, with the login a channel binds to the
project's slot: the slot's `read` role where one is bound, else its `default`. The run is recorded as the person who asked. The Workspace and the console
never open the connection and hold no login for it.

Why: the console and the Workspace are Control, which holds no customer-data login ([architecture.md](architecture.md#what-runs-where)); the Workspace
also runs authors' build children and script compiles, the last place a login should sit. Reading with the bound login has a second reason: the answer
says what the run will be able to read, not what someone else's login sees. Ana's own login sees `hr.salaries` and the run's does not; a cache made with
Ana's login would offer a table no run can read.

A person never reads with a login of their own. A login a person types is used in one way only: as the login of a slot in a channel the person picks, sent
to the Runner once (below). Integrated sign-in (Windows, Entra) cannot be typed or delegated from a browser to a server in any case.

Who may ask: anyone with access to the project, in every channel, production channels included. A read in a production channel is shown with a clear warning that it reads
production (the database and the channel named, shape only, no row) and then goes ahead; no approver role is needed. Some syncs are designed between
systems that have no development copy, and they cannot be designed without reading production's shape. How the suite treats such actions:
[architecture.md](architecture.md#risky-actions). A setting an administrator may turn on to restrict
production reads is a later hardening option.

## The built-in package `dbdatakit-metadata`

The Runner ships a package of its own, `dbdatakit-metadata`, that answers shape only, from `DbDataKit.Metadata`'s readers. It is started for a project's
package, a channel and a slot, resolves the slot through that channel's binding as the binding test does, and refuses a slot the project's package does
not declare. Its tasks:

| Task | Answers | Never |
| --- | --- | --- |
| `discover` | databases, schemas (empty ones too), tables and views, columns with their type text, nullability, primary and unique keys, foreign keys; within the schemas or the name pattern given | a row, a value, a statistic of values |
| `describe` | the columns of a query: the read-only policy (`QueryProbe.RequireReadOnly`) first, then the engine's own describe (`sp_describe_first_result_set` on SQL Server, PostgreSQL's schema-only describe, a wrapped zero-row probe elsewhere) | a row: the query is described, not run |
| `facts` | the server's product and version, the database the connection opens and the database settings a kind's checks name | a value of a table |

The settings `facts` answers, by name: on SQL Server `change_tracking`, `change_data_capture` and `snapshot_isolation` (each `on` or `off`, for the database the connection opens); on PostgreSQL `wal_level` and, where the server has it, `output_plugin_libraries`. Other engines answer the version with no setting.

**How a read is started.** A console calls the Runner for a person it signed in:

```
POST /api/v1/metadata/dev/discover
{"package": "crm-to-dw", "slot": "crm", "inputs": {"schemas": "[\"dbo\"]"}, "on_behalf_of": "Ana"}

202 {"run_id": "01a2...", "task": "dbdatakit-metadata/dev/discover", "package": "crm-to-dw", "slot": "crm", "channel": "dev", "step": "discover", "key": "01a2..."}
```

- The call needs the viewer role and a console's token for a person ([Who may read a database's shape](#who-may-read-a-databases-shape)). A call
  without `on_behalf_of` is refused with 400, and a call from a client that is not a console is refused with 403.
- Which slots may be read depends on what the channel holds of the package:
  - The channel holds a version of the package (served or staged): the slot must be declared by that version; otherwise the answer is 404.
  - The channel holds no version of the package (a draft that was never published there): any slot the channel binds for the package is read, as if
    nothing were published, whatever other channels hold.
- The slot must be bound in the channel; otherwise the answer is 409, which says to bind it on the Runner's Packages page (Bindings).
- The task reads with the connection's read login when the connection has one, else with its default login. The rule that keeps a non-production
  channel off production's connection applies to these reads as it does to the package's own runs.
- The run is recorded as any run is: the audit line `runner.task.run` names the person (`on_behalf_of`) beside the console. A refused call is audited as
  `runner.metadata.read`, without the query.
- The generic run route (`POST /api/v1/tasks/dbdatakit-metadata/...`) refuses the package with 409, because only the metadata route checks the slot.

Inputs: `discover` takes `schemas` (a JSON list; none means every schema), `pattern` (an SQL `LIKE` pattern over table names) and `table` (one table
of the one schema given). `describe` takes `sql`, the query. `facts` takes none. `discover` reads the database the connection opens; another database of the same server is
read through a connection of its own.

**Where the answer is.** Each run keeps its answer in a step named after the task, keyed by the run's id:

- `discover`: a JSON file, one connection of `catalog-cache/2` without its `read` (the caller adds the server and the channel it asked). Its id is the
  `payload` of `GET /api/v1/tasks/dbdatakit-metadata/dev/discover/steps/discover?key=<run id>`, and
  `GET .../steps/discover/payloads/<payload>` returns the file (`RunnerPublishClient.StepsAsync`, then `StepPayloadAsync`).
- `describe`: the step's value, `{"engine": "sqlserver", "strategy": "SqlServerDescribeFirstResultSet", "columns": [{"name": "id", "type": "int",
  "nullable": false}]}`.
- `facts`: the step's value, `{"engine": "sqlserver", "product": "SQL Server", "version": "16.0.4165.4", "database": "App", "settings":
  {"change_tracking": "on", "change_data_capture": "off", "snapshot_isolation": "off"}}`.

A query that writes (`UPDATE crm.orders SET ...`) fails the `describe` run with the read-only policy's reason, before the connection opens.

**Two reads at once.** Runs of the package overlap: when two authors read in `dev` at the same moment, both runs start at once.

**Where it comes from.** Each Runner carries the package in `builtin/dbdatakit-metadata/` beside its program and puts it in a channel the first time a
read is asked there, and again when its own files differ from what the channel serves. In a group whose members run different versions, the channel
serves the version of the member that was asked last. The package runs in the task host, in a process of its own per read. It opens SQL Server,
PostgreSQL, MySQL, MariaDB and Oracle. The name `dbdatakit-metadata` is the Runner's own: a publish of any other package under it is refused (403),
so a run under that name, which runs as the suite's code, is always the Runner's install.

A connection whose driver the built-in package cannot run is read by the project's own package instead, which needs a build staged or served in that
channel. A Sync set has the tasks for it: [Sync's own drivers](#syncs-own-drivers-the-sets-discover-and-describe).

**What a screen offers before a read.** `GET /api/v1/metadata/channels?package=sales-dw` answers the channels the Runner serves, the bindings it holds
for the package in each, and whether it holds a version of the package in any channel. The call needs the viewer role. A console asks it to list the
channels a draft can be read in:

```
GET /api/v1/metadata/channels?package=sales-dw

200 {"package": "sales-dw", "holds_version": false, "channels": ["dev", "prod"],
     "bindings": [{"channel": "dev", "slot": "warehouse", "bound_to": "sales-dw-warehouse-dev"}]}
```

The picker offers first the Runner the catalog cache says the connection was last read from, or else the first Runner the console lists.

### How a screen asks for a read

A Workspace screen asks the console, and the console asks the Runner or the Gateway. The Workspace server only tells the console which package the
project becomes and whether the person may read it. It never calls the Runner or the Gateway and never sees the login.

The console has these routes, each under `api/workspace-catalog/{server}/{workspace}/{project}` (`{server}` is the Workspace server's id in the console, `{workspace}` the
workspace and `{project}` the project's name in it):

| Route | What the console does |
| --- | --- |
| `GET .../channels?runner=&connection=` | lists every channel the Runner serves, whether each binds the connection's slot for the project's package, and the first channel that is not `prod` and binds it (`default`): what the channel picker offers |
| `POST .../read` with `{"runner", "channel", "connection", "schema"?, "table"?, "reader"?}` | starts `discover` for the person and waits up to 10 seconds for it |
| `GET .../read/{run}?runner=&channel=&connection=&reader=` | answers how the run started earlier stands |
| `POST .../describe` with `{"runner", "channel", "connection", "sql", "reader"?}` | starts `describe` of the query for the person and waits up to 10 seconds for it ([below](#how-a-screen-asks-for-a-querys-columns)) |
| `GET .../describe/{run}?runner=&channel=&connection=&reader=` | answers how the description started earlier stands |
| `POST .../facts` with `{"runner", "channel", "connection"}` | starts `facts` (the server's version and the database settings) for the person and waits up to 10 seconds for it ([below](#the-source-settings-in-the-offline-plan)) |
| `GET .../facts/{run}?runner=&channel=&connection=` | answers how the read of the settings started earlier stands |
| `POST .../gateway-read` with `{"gateway", "connection", "data_source"?, "adopt"?}` | asks a Gateway for the tables and columns of one of its data sources, as the person ([below](#a-read-from-a-gateway)) |
| `POST .../binding-test` with `{"runner", "channel", "connection", "role"?}` | asks the Runner's test of the connection's slot in the channel, as the person ([Testing a connection](#how-a-screen-asks-for-a-test)) |

For each call, the console first asks the Workspace server for the project (`GET /api/v1/workspaces/{workspace}/projects/{project}`) as the signed-in person. The answer says
whether the person may read the project and which package the project becomes on a Runner. The Workspace server's refusal is passed on with its own
words. An app or a Store project is not read from a Runner: its kind makes no single package of tasks.

The slot is the one the package makes of the connection's name: lower-case, with every character other than a letter, a digit or `_` turned into `_`
(`CRM-db` is read through the slot `crm_db`). A Build project's connection names already are slot names.

`reader` says which package's task reads the connection:

- No `reader`, or `builtin`: the Runner's built-in package `dbdatakit-metadata`, through the slot of the project's package.
- `package`: the project's own package, for a connection whose driver the built-in package cannot run ([Sync's own
  drivers](#syncs-own-drivers-the-sets-discover-and-describe)).

The console then starts the read on the Runner as the person (`on_behalf_of`). The token it sends carries the person's roles on that Runner, which
decide whether the read may start ([Who may read a database's shape](#who-may-read-a-databases-shape)). A read in a production channel goes ahead: the screen
warns before it asks.

#### Who may read a database's shape

A read (`discover`) and a query's description (`describe`) change nothing, and the console asks for one only after the Workspace server said the
person may read the project. What the person needs on the Runner depends on whose code reads:

- The built-in package `dbdatakit-metadata` is the suite's own code: the viewer role is enough.
- The project's own `discover` and `describe` (`reader: package`, a Sync set's tasks) are the author's code. A viewer starts them only in a version an
  administrator approved in that channel to run outside the sandbox (Run outside the sandbox on the Runner's Packages page), since that approval
  means a person reviewed the code. In any other version they need the operator role, and the Runner's answer says so (403). A dry run or a recorded
  run of them is always the operator's.
- Starting any other task needs the operator role.

For example, Vic holds the viewer role on the Runner `plant`. Vic refreshes the catalog of the connection `warehouse` from `dev`, which the built-in
package reads, and the read starts. Vic then refreshes the connection `crm-api`, which the Sync set's own `discover` reads in version 7: the Runner
refuses, because version 7 was not approved. After an administrator approves version 7 in `dev`, Vic's refresh starts.

What `POST .../read` answers:

- The read finished within 10 seconds: 200, `"state": "done"`, and `cache`, the text of a `catalog-cache/2` file with that one connection, recorded as
  read from the Runner (its name in the console) and the channel. The console checks it with the cache's strict reader first.
- The read is still going: 202, `"state": "running"`, the run's id and `link`, the run's page in the console. The screen asks
  `GET .../read/{run}` until the state changes.
- The read failed: 422, `"state": "failed"`, and the Runner's reason in `error`.

Example: Ana reads the table `dbo.accounts` of the connection `crm` in `dev`.

```
POST /api/workspace-catalog/ws-1/crm-to-dw/crm-to-dw/read
{"runner": "runners-eu", "channel": "dev", "connection": "crm", "schema": "dbo", "table": "accounts"}

200 {"state": "done", "run_id": "01a2...", "link": "/servers/runners-eu/runs?run=01a2...", "channel": "dev", "production": false,
     "connection": "crm", "tables": 1, "columns": 4,
     "cache": "schema: catalog-cache/2\ngenerated_at: '2026-11-22T10:00:04Z'\nconnections:\n  'crm':\n    engine: 'sqlserver'\n    read: {server: 'runners-eu', product: 'runner', channel: 'dev', at: '2026-11-22T10:00:04Z'}\n..."}
```

The screen compares the new entry with the cache it holds and shows the difference before it replaces the entry
([Refresh on request](#the-catalog-cache)).

#### How a screen asks for a query's columns

`POST .../describe` starts the built-in task `describe` on the Runner, for the person, in the channel given, with the login that channel binds to the
connection's slot. The query is described and never run. The console waits up to 10 seconds, as for a read:

- The description finished: 200, `"state": "done"`, the engine, the strategy the engine used, and `columns`, each with its `name`, its `type` as the
  engine names it and `nullable`. Nothing else of the Runner's answer is passed on.
- It is still going: 202, `"state": "running"`, the run's id and `link`. The screen asks `GET .../describe/{run}` until the state changes.
- It failed: 422, `"state": "failed"`, and the Runner's reason in `error`. A query that writes fails here, with the read-only policy's reason.

A query is at most 100,000 characters. The screen decides where the columns go: the kind's own file ([below](#the-catalog-cache)).

Example: Ana describes a query over `crm` in `dev`.

```
POST /api/workspace-catalog/ws-1/crm-to-dw/crm-to-dw/describe
{"runner": "runners-eu", "channel": "dev", "connection": "crm", "sql": "SELECT id, segment FROM dbo.accounts"}

200 {"state": "done", "run_id": "01a3...", "link": "/servers/runners-eu/runs?run=01a3...", "channel": "dev", "production": false, "connection": "crm",
     "engine": "sqlserver", "strategy": "SqlServerDescribeFirstResultSet",
     "columns": [{"name": "id", "type": "int", "nullable": false}, {"name": "segment", "type": "nvarchar(20)", "nullable": true}]}
```

#### A read from a Gateway

A connection that is a data source of a Gateway the console manages can be read through the Gateway's schema call
(`POST /api/v1/data-sources/{name}/schema`). The Gateway reads with its own login and answers names, types and keys, never a row. The console asks it
as the signed-in person, after the Workspace server said the person may read the project. An app is refused: it has no connections.

- `gateway` is the Gateway's id or name in the console. A server that is not a Gateway is refused with 409.
- `connection` is the project's connection the cache entry is for. `data_source` is the Gateway's data source; without it, the connection's name is
  the data source's name.
- The Gateway decides what the person may read. An administrator of the Gateway reads any data source. A publisher reads the data sources the
  console's deploys made.
- A data source made by hand is read only once the person confirmed it. The first call answers 409 with `adopt` (the data source and who made it);
  the screen shows the confirmation and asks again with `"adopt": true`. The Gateway records who adopted it and when.

The answer is 200 with `cache`, the text of a `catalog-cache/2` file holding that one connection, recorded as read from the Gateway (its name in the
console, with no channel). The console checks it with the cache's strict reader first.

Example: Ana reads the data source `dwh` of the Gateway `edge` for the connection `warehouse` of the Build project `sales-dw`.

```
POST /api/workspace-catalog/ws-1/sales-dw/sales-dw/gateway-read
{"gateway": "edge", "connection": "warehouse", "data_source": "dwh"}

200 {"state": "done", "gateway": "gw-1", "gateway_name": "edge", "connection": "warehouse", "data_source": "dwh", "tables": 12, "columns": 96,
     "cache": "schema: catalog-cache/2\ngenerated_at: '2026-11-23T10:00:00Z'\nconnections:\n  'warehouse':\n    engine: 'postgres'\n    read: {server: 'edge', product: 'gateway', at: '2026-11-23T10:00:00Z'}\n..."}
```

The screen shows the difference and replaces the entry on **Accept**, as for a Runner's read.

## Before anything is published: Set up for development

A read in a channel needs the connection's slot bound there. A person who works on a draft can give the project's Runner a development login for a
connection. The console puts the draft's connection on the Runner with that login and binds the slot in the channel the person picks, so reads,
**Test** and runs in that channel use it. The person needs the Runner's admin role for this; nobody binds the slot by hand afterwards.

A draft is read before it is ever published. The channel picker lists every channel the Runner serves, each with the binding it holds for the
connection's slot. The bind works before a channel holds any version of the package, and the Runner's reads (`discover`, `describe`) and its binding
test then read through the slot the channel binds. A channel that holds no version reads as if nothing were published, whatever other channels hold:
Ben, who published `sales-dw` straight to `prod`, can still bind `warehouse` in `dev` and read it there.

Example: Ana makes the build project `sales-dw` with the connection `warehouse`. Nothing of it is on the Runner `plant`, which serves `dev` and `prod`.
On the tab **Catalog** the picker lists `dev` and `prod`, neither bound, and offers **Set up warehouse for development**. Ana sends her development login
for `dev`; the picker then offers `dev`, bound to `sales-dw-warehouse-dev`. **Refresh** reads the tables of `warehouse` and **Test** connects, while
`plant` still holds no version of `sales-dw`.

### How a screen sends a development login

A Workspace screen sends the login to the console, never to the Workspace server:
`POST /api/workspace-dev-logins/<workspace server>/<workspace>/<project>` with the Runner, the channel, the project's connection, the draft, and the login the
person typed (`user` is optional, `password` is required). The shell sends this route to the console even when the screen talks to its Workspace server
through the relay, as it does for the reads above.

What the console does with it:

1. It checks the request: the channel, the connection, the password, the draft, and the user when one is sent. A user has 1 to 256 characters, no space
   at either end and no control character.
2. It asks the Workspace server for the project (`GET /api/v1/workspaces/{workspace}/projects/{project}`) as the signed-in person, as for a read. That request carries no part of
   the login. The answer says whether the person may read the project and which package it becomes on a Runner.
3. It reads the draft's file of the connection from the Workspace server as the person: `connections/<connection>.yaml` of a build or store project,
   `config/connections/<connection>.yaml` of a sync project (`.yml` too). These requests carry no part of the login either. The console reads the file as
   it is saved in the draft, so an edit the person has not saved is not in the copy.
4. It writes the connection's copy from that file. The copy keeps the draft's file (the engine, the address, the extensions) and changes three things:
   its name becomes `<package>-<slot>-<channel>`, its `read_login` and `write_login` are left out, and its `auth` names the user as plain text and the
   password as a reference to the secret the Runner holds. When the person typed no user, the copy takes the user of the draft's `auth`. A file that
   names neither is refused with 400, and a file that does not load, or a connection that is not a database, is refused with 422, before the Runner is
   called.
5. As the signed-in person, it stores the password in the Runner's secret store (`PUT /api/v1/secrets/{name}`), puts the copy
   (`PUT /api/v1/connection-copies/{copy}`) and binds the connection's slot of the package in the channel to the copy
   (`PUT /api/v1/bindings/{channel}/integration/{package}`). The Runner asks for its admin role to store a secret and keep a copy, and records the
   person in its audit. The bind works before the Runner holds any version of the package.

The password is the only secret stored. The user is not a secret: the console gives it back in its answer as plain text, so the screen can show it,
and it is written in the copy's text. The copy holds references only, never a value.

The Runner holds the password under a name of the kind `dev-login`, made of the package, the channel and the slot:
`dbdatakit:runner:dev-login:<package>.<channel>.<slot>:password`. The copy names that secret. A person reading the Runner's secrets overview can tell
from the name that the secret came from a Workspace screen, and for which package, channel and slot.

The console accepts any channel, `prod` included. A person who holds a production login and the Runner's admin role can store it for `prod` the same
way. The password of each channel is stored under its own name and each channel gets its own copy, so a login stored for `dev` is never used by `prod`.

The login never reaches the Workspace server, so it is in none of its state, audit or log. A refusal of the Workspace server or of the Runner is passed
on with its own words. A Runner that holds the bind for an administrator's confirmation (a channel that would use production's connection,
[Channel bindings](channel-bindings.md)) answers 409 with `needsConfirmation`; the login and the copy are on the Runner already, and an administrator
confirms the bind on the Runner's bindings screen. Sending the same set-up again changes nothing that is already there and finishes what was left.

Example: Ana sets up the connection `crm` of the project `crm-to-dw` for `dev` on the Runner `runners-eu`, from her draft `ana-crm`.

```
POST /api/workspace-dev-logins/ws-1/crm-to-dw/crm-to-dw
{"runner": "runners-eu", "channel": "dev", "connection": "crm", "draft": "ana-crm", "user": "ana_dev", "password": "..."}

200 {"package": "crm-to-dw", "connection": "crm", "slot": "crm", "channel": "dev", "production": false,
     "runner": "runners-eu", "runner_name": "runners-eu", "user": "ana_dev",
     "secrets": {"password": "dbdatakit:runner:dev-login:crm-to-dw.dev.crm:password"},
     "file": "config/connections/crm.yaml", "copy": "crm-to-dw-crm-dev", "version": "...", "kind": "database", "bound": true,
     "unresolved": [], "steps": ["Stored the login in runners-eu's secret store as dbdatakit:runner:dev-login:crm-to-dw.dev.crm:password.", "..."]}
```

The copy `crm-to-dw-crm-dev` on `runners-eu`:

```yaml
schema: connection/1
name: 'crm-to-dw-crm-dev'
engine: sqlserver
address:
  host: crm.example
  database: crm
auth:
  mode: sql
  user: 'ana_dev'
  password_secret: 'secret:dbdatakit:runner:dev-login:crm-to-dw.dev.crm:password'
```

The answer names the secret the Runner now holds, never its value. `production` is `true` when the channel is `prod`. `steps` says what the console
did, one sentence each, with a line starting `Warning:` when the copy names a reference the Runner cannot resolve or the draft's file names no address
(a build project's connection file often names none; the run then cannot open the connection until the file names one and the set-up is sent again).

A request without `draft` stores the password only, and the answer has the first lines above without the copy and the bind; nothing is bound until
someone binds the slot on the Runner. Example: a script sends the Runner, `dev`, `crm` and a password with no `draft`, and the Runner holds
`dbdatakit:runner:dev-login:crm-to-dw.dev.crm:password` with no copy naming it.

**Set up for development in the channel picker.** The channel picker offers **Set up `crm` for development** when a channel the Runner lists does not
bind the connection's slot, a production channel as any other, or when the Runner lists no channel. The person picks the channel (the unbound ones, those that are
not production first; `dev` when the Runner lists none), types the user and the password once, and presses **Send the login to `<Runner>`**. When the channel
picked is a production channel, the form shows the warning a read there shows: "This reads production: the shape of crm as the prod channel of runners-eu binds it,
with production's login. Only names and types are read, never a row." The person needs the Runner's admin role for a production channel as for any channel.

The screen sends the login with the draft it shows, by the route above, and keeps nothing of the password. The picker then asks the Runner
again and offers the channel, now bound, so **Refresh** and **Test** read there. An older Runner that cannot list its channels offers only the channels that hold
a version of the package, and none for a package it holds no version of; there the screen shows the answer as "runners-eu holds the login of crm for dev, and dev reads crm through
crm-to-dw-crm-dev.", with each warning under it.

Example: Ben designs a sync from `erp`, a system with no development copy. The Runner `plant` serves only `prod`, which does not bind `erp`. The picker
offers **Set up erp for development** with `prod` and the warning above; Ben types the production login he holds, and the console stores it under
`dbdatakit:runner:dev-login:erp-sync.prod.erp:password` and binds the slot in `prod`. **Refresh** then reads the shape of `erp` in `prod`.

## The catalog cache

What discovery finds is written into the draft's `catalog-cache.yaml`, an unsaved edit the person commits with the draft, so a build, a review and an agent
read the same thing. The cache records, per connection, where and when it was read: the Runner group and the channel (`{server, product, channel}`), so a
mapping made against `dev`'s shape is checked against `prod`'s at staging (below).

The format is `catalog-cache/2`. Per connection it holds the engine, where and when it was read (`read`: the server's name and product, never an
address; the channel for a Runner, none for a Gateway, which reads with its own login), the databases it reaches with every schema of each, the empty ones
too (so a picker can offer a schema that has no table yet), and its tables and views: columns with their type text, nullability and primary key, unique
keys, and foreign keys with the table and columns they reference. A connection whose databases were not read (a Gateway's answer) has `databases: []` and
tables without a database.

The tables are one flat list, each naming its database and schema, beside the `databases` list that holds every schema, the empty ones included; tables
are not nested under their databases and schemas. Every reader (Build's import, Sync's provisioning plan, the pickers) works on a list of tables, and a
diff of the file stays one line per table; what matters is that each table knows its database, so `crm.dbo.orders` and `crm_archive.dbo.orders` are two
entries that never merge. Unique keys are kept, since `discover` answers them and the cache records what it answers.

```yaml
schema: catalog-cache/2
generated_at: 2026-11-18T10:00:04Z
connections:
  crm:
    engine: sqlserver
    read: {server: runners-eu, product: runner, channel: dev, at: 2026-11-18T10:00:04Z}
    databases:
      - {name: crm, schemas: [dbo, staging]}      # staging has no table yet
    tables:
      - database: crm
        schema: dbo
        name: orders
        kind: table
        columns:
          - {name: id, type: int, nullable: false, key: true}
          - {name: customer_id, type: int, nullable: false}
        foreign_keys:
          - {name: fk_orders_customers, columns: [customer_id], references: {schema: dbo, table: customers, columns: [id]}}
```

The strict reader (`DbDataKit.Catalog.Cache`, and its twin `catalogCache.ts` in the browser, run over the same fixtures) accepts these keys and no other:
a key that would carry a row, a value or a statistic of values (`rows`, `sample`, `min`, `distinct`...) or a login is refused by name, and a value that
looks like a password, a connection string, an address with a login or a secret reference is refused wherever it stands. A table names a listed database
and one of its schemas when the connection lists databases. A file of `catalog-cache/1` is refused naming the file: it is deleted and each connection
refreshed, which writes it again as format 2. It is never converted, and a refresh of one connection is refused too while the file is format 1, so
nothing is dropped silently: Ana opens a draft with a format-1 cache of `crm` and `dw` and presses Refresh on `crm`; the refresh says the file is
format 1 and to delete it, and she deletes it and refreshes both. The draft's check, the Catalog tab, a sync project's Provisioning tab and
`import --from-cache` refuse it the same way.

**A build project's mapped models are updated from the cache.** In the Workspace, Build's `project update` and `project model update` compare each
mapped model in scope with its table as the draft's `catalog-cache.yaml` describes it, the way `project import --from-cache` reads it. The Workspace
opens no connection for this and needs no `dbdatabuild` program on its machine. Each mapped model is compared on the first of its connections that the
cache can describe:

- The cache has the connection, with the same engine as the project's connection file: the model is compared with the cached table, and a difference
  is written into the model's file (or, with a check, reported and not written).
- The cache has no entry for the connection, names another engine, or the connection is `odbc` or `flightsql` (their types need the dialect a
  connection loads): the model is listed as skipped, with that reason.

The cache holds no index and no foreign key, so a mapped model keeps the ones written in its file. No dialect is asked either, since only a Flight SQL
server can report its own. Example: the cache says `raw.payments` on `sqlserver` has a column `currency nchar(3)` that `models/raw/payments.yml` lacks;
a check lists `raw.payments` as changed with the new column, and an update writes the column into the file.

**Refresh on request, with the difference shown.** Nothing refreshes by itself. **Refresh** on a connection or on one table reads again in the channel the
cache says it came from; the Designer shows what changed (columns added, removed, retyped) before the cache is replaced, and the draft's check then names
every mapping or model the change touches. The screen makes that comparison itself, against the cache as it holds it, unsaved
edits included; the read answers only the new entry, and nothing of the draft is sent with the request.

On the Files area, the tab **Catalog** has **Refresh from a Runner**. The person picks a connection of the draft, and either the whole connection or one
of its cached tables. The channel picker lists the Runners that joined the console and the channels of the project's package on the chosen Runner:

- The cache says the connection was read from a Runner channel, and that channel still binds the slot: that Runner and channel are offered first.
- Otherwise: the first channel that is not `prod` and binds the slot is offered.
- A channel that does not bind the slot is named, with how to bind it ([Before anything is published](#before-anything-is-published-set-up-for-development)).
- The person picks `prod`: a warning says the read is of production, with production's login, names and types only. **Refresh** still reads.

**Refresh** asks the console ([How a screen asks for a read](#how-a-screen-asks-for-a-read)). When the read takes longer than 10 seconds, the tab
shows a link to the run and keeps following it. When the read ends, the tab lists every table and column added, removed or retyped, then:

- **Accept** puts the new cache in the draft as an unsaved edit, read the same way by the Designer and the other tabs. **Save** keeps it in the draft.
- **Dismiss** leaves the cache as it was.

A read of one table replaces that table and keeps the connection's other tables. A read of the whole connection replaces the connection. The other
connections of the cache stay as they are. A cache the strict reader refuses (a file of format 1, or a damaged one) is not replaced: delete or fix the
file, then refresh again.

Example: on the tab **Catalog** of the draft of `crm-to-dw`, Ana picks `crm` and `dbo.accounts`; the picker offers `dev` on `runners-eu`, where the cache
was read last week. She presses **Refresh**; the tab says "1 column added" and lists `crm.dbo.accounts.segment`. She presses **Accept**: the cache is an
unsaved edit recorded as read from `dev` today, and the chrome counts one unsaved file until she saves.

The same pieces (`ChannelPicker` and `CatalogRefresh` of `@dbdatakit/workspace`) are what a kind's Designer offers on its screens. Under **Refresh**,
the tab also offers **Test `<connection>` in `<channel>`** when the picked channel binds the slot ([Testing a connection](#testing-a-connection)).

**A query's columns** (**Describe columns**, a Build model's query or a Sync query source) go where the kind keeps them: a Sync mapping's column cache, a
Build model's descriptor. The shared piece shows the columns with their types and hands them to the kind's screen on **Use these columns**; the kind
writes them into its file as an unsaved edit.

**A Gateway data source is a second way to fill the cache.** A connection that is already a data source of a Gateway the console manages can be read
through the Gateway's schema call, with the Gateway's own read login ([A read from a Gateway](#a-read-from-a-gateway)). It is the natural source of a
Build model over a served warehouse. No data source is made on a Gateway only so that authoring can read it (a Sync target, or an operational source the
Gateway does not serve).

On the tab **Catalog**, **Refresh from a Gateway** has a Gateway picker (the Gateways the console manages), the draft's connection, and the data source
(blank: the connection's name). **Refresh catalog from `<data source>`** asks the console. The tab lists what changed, then **Accept** puts the new cache
in the draft as an unsaved edit and **Dismiss** leaves the cache as it was. A data source made by hand shows a confirmation first; **Confirm and read**
reads it, and the Gateway records the adoption.

Example: on the tab **Catalog** of the draft of `sales-dw`, Ana picks the Gateway `edge`, the connection `warehouse` and the data source `dwh`, and
presses **Refresh catalog from dwh**. The tab says "Read 12 tables and 96 columns of warehouse from the data source dwh on edge" and "2 tables added". She
presses **Accept**, then saves the draft.

### Offline and live

From the committed cache, with no connection, as the person types: the pickers (databases, schemas, tables, columns), a mapping's or a model's columns and
types, the draft's check (a named table or column missing from the cache, a type the engine's type map does not know, the key columns), the provisioning
plan's target side, Build's import of models from the cache.

Live, as a Runner run in a channel: discovery, a query's columns, the connection test, and everything that depends on the login or on the server's settings
(privileges, change tracking and capture, `wal_level`, slots, the state's schema), through each package's `preflight`.

### What is kept where, and what never is

| What | Where |
| --- | --- |
| the shape of a connection | `catalog-cache.yaml`, committed in the draft |
| a query's columns | the kind's own file |
| check findings, test steps | the Runner's run record (step outputs, under its retention); the newest-check card shows the newest run per channel with its time and link ([below](#every-kind-uses-the-same-pieces)). Not committed: they describe a login at a moment, not the project |
| the rows of a Sync mapping's **Preview rows** and the candidates of a strategy's **Try** | on the screen that asked, after the console took them from the Runner's memory ([below](#rows-and-trials-are-answered-never-kept)); never in the draft, a run record, a log or an audit |
| a row or a value of a table, a sample, a statistic of values (minimum, maximum, distinct values, segment bounds), a login, a connection string, an address | nowhere; the cache's strict reader refuses them by key and by look |

## Testing a connection

**Test** on a connection runs the Runner's slot binding test in a channel: the binding, the connection document, the login's secrets, then a connect
(reach, TLS, login, the server's version), each step said. No row and no sample is shown: a configured test query is run only as the probe, its rows
neither shown nor kept.

A test runs through the Runner in every case. It needs a binding in the channel, not a version: before anything is published it runs in a development
channel once the slot is bound there (Set up for development, above), and after publish in any channel that binds the slot. The binding test reads the
binding, never a staged or served version.

### How a screen asks for a test

A Workspace screen asks the console: `POST /api/workspace-catalog/<workspace server>/<workspace>/<project>/binding-test` with the Runner, the channel, the project's
connection and optionally `role` (`default`, `read` or `write`; `default` when none is given). The draft needs no build.

What the console does:

1. It asks the Workspace server for the project (`GET /api/v1/workspaces/{workspace}/projects/{project}`) as the signed-in person, as for a read. The answer says whether the
   person may read the project and which package it becomes on a Runner.
2. It asks the Runner's binding test for that package, the channel and the connection's slot
   (`POST /api/v1/bindings/{channel}/integration/{package}/test`) as the signed-in person. The Runner asks for its admin role and records the person in
   its audit.
3. It records the test in its own audit as `build.binding_test`, under the person, with the project, the package, the channel and the slot.

The Workspace server is asked only about the project, and it never calls the Runner. A refusal of the Workspace server or of the Runner is passed on in
its own words: a person who may not read the project gets the Workspace server's refusal, and a person who is not an administrator of the Runner gets
"This needs the admin role."

The answer is 200 when the Runner tried the binding, whether the binding passed or failed. `ok` says whether it passed, `step` is the step the Runner
stopped at, and `message` says why in words. `steps` lists the four steps in order, each `passed`, `failed` or `skipped` (not tried):

- `binding`: the slot is bound in the channel.
- `connection`: the Runner has the connection the binding names, and its document loads.
- `login`: every secret the login names resolves on the Runner.
- `connect`: the connection opens.

Example: Ana tests the connection `crm` of the project `crm-to-dw` in `dev`, where an administrator bound the slot `crm` to the Runner's
connection `crm_dev`. Nothing of the project is published yet.

```
POST /api/workspace-catalog/ws-1/crm-to-dw/crm-to-dw/binding-test
{"runner": "runners-eu", "channel": "dev", "connection": "crm"}

200 {"package": "crm-to-dw", "connection": "crm", "slot": "crm", "channel": "dev", "production": false, "role": "default",
     "runner": "runners-eu", "runner_name": "runners-eu", "ok": true, "step": "connect", "connected": true, "bound_to": "crm_dev",
     "message": "The slot 'crm' opened a connection through 'crm_dev'.",
     "steps": [{"step": "binding", "state": "passed"}, {"step": "connection", "state": "passed"},
               {"step": "login", "state": "passed"}, {"step": "connect", "state": "passed"}]}
```

In `prod`, where nothing binds the slot yet, the same call answers `"ok": false`, `"step": "binding"` and "The slot 'crm' is not bound in channel
'prod'.", with the other three steps `skipped`. The answer never holds a row, an address or a login.

A test of a version the console deployed goes through the deploy instead (`POST /api/deploys/{id}/binding-test`,
[Runs of a deployed build](publishing.md#runs-of-a-deployed-build)). Both ask the same test of the Runner.

## Rows and trials are answered, never kept

Some reads show values of a table: **Preview rows** of a mapping and **Try** of a segmenting strategy of a Sync project, **Compare** of two tables of a Build project with **Show values** ticked ([below](#a-build-projects-comparison)), and the
views `semantic_check` and `key_map_show` of a Build project with **read values** ticked ([below](#a-build-projects-checks-and-key-maps)). Each is a manual task of the
project's package, run on the Runner. The console starts it as the signed-in person, and the result is the run's answer: the Runner holds it in
memory, the console takes it once and passes it to the screen, and nothing keeps it. The Runner holds an answer of at most 2,097,152 characters of JSON
(`RunAnswers.MaxAnswerChars`); a larger answer fails the run with "Answer fewer rows.", so a smaller `limit` or `rows` is the fix.

The Sync tasks:

| Task | What it reads | What it answers |
| --- | --- | --- |
| `preview` | the mapped source columns of the mapping's source table, with the mapping's filter (every column of a query source), with the run login the channel binds to the source's slot; 20 rows, or up to 100 when asked | the columns, the rows, and whether more rows follow |
| `try-strategy` | a segmenting strategy run over a mapping and a column as a reload runs it: its SQL on the source or the target with the run login the channel binds, a DuckDB strategy in memory, a script with both connections | every candidate, selected or not: its label, the column, the bounds and whether it is selected |

The strategy is either one the replication has (the input `name`) or the one the person is editing, sent as JSON (the input `strategy`), so it can be
tried before it is saved. The screen also sends the mapping's file as the draft has it, unsaved edits included (the input `mapping_text`). Both tasks
read that mapping with the deployed version's replication, connections and drivers, so a filter typed a moment ago is in the rows. A task started
without `mapping_text` reads the mapping the version has. A mapping file that does not load fails the run, naming the file and the key. The run's
record on the Runner keeps the mapping's text as one of its inputs. A strategy's SQL is the author's own and runs with the login a reload uses, so it can do what that login may do.

### How a screen asks for rows

The screen takes the newest deploy of the draft to a Runner and asks the console to run the task and wait for its answer:

```
POST /api/deploys/01a2.../runs
{"task": "preview", "answer": true, "inputs": {"replication": "orders", "mapping": "dbo.orders", "rows": "20",
                                              "mapping_text": "schemaVersion: 1\nname: dbo.orders\nsources:\n- schema: dbo\n  table: orders\n  filter: \"region = 2\"\n..."}}

200 {"state": "done", "run_id": "01a3...", "runner": "r-1", "runner_name": "runners-eu", "channel": "dev", "production": false,
     "link": "/servers/r-1/runs?run=01a3...",
     "answer": {"replication": "orders", "mapping": "dbo.orders", "connection": "crm", "source": "crm.dbo.orders",
                "columns": ["id", "name"], "rows": [[1, "Ana"], [2, "Ben"]], "more": true, "limit": 20}}
```

What the console answers:

- The run answered within 10 seconds: 200, `"state": "done"`, and `answer`.
- The run is still going: 202, `"state": "running"`, the run's id and `link`. The screen asks `GET /api/deploys/{id}/runs/{run}/answer` until the
  state changes.
- The run failed: 422, `"state": "failed"`, and the reason in `error`. When the database refused the read or the strategy's SQL, the reason has the
  database's own words, which can quote a value of the table. Those words are in the answer only; the run's record says that the read failed and that
  the reason went to the person who asked.
- The answer was taken already, or it waited more than 10 minutes: 410, `"state": "gone"`. Ask again.

Every answer of the call that started the run has `warning`: the Runner's warning when a read slot the channel leaves unbound reads
production's connection, or null. `GET .../runs/{run}/answer` does not repeat it. **Preview rows**, **Try** and **Compare** show that warning
beside the button before the run, and the run's own `warning` once the console answers the call that started it (at most 10 seconds later)
([Channel bindings](channel-bindings.md#a-read-slot-reads-production-when-its-channel-leaves-it-unbound)).

The person needs what every run call needs ([Runs of a deployed build](publishing.md#runs-of-a-deployed-build)): to read the project on the Workspace
server, and the operator role on the Runner. The console's audit names the run, never a value.

A preview and a trial run in every channel the draft was deployed to, production channels included, for the same person and role. In a production channel the rows are
production's, read with the login production binds, so the screen warns above the answer: "This reads rows of production (prod on plant) with the
login production binds. The rows are shown here and kept nowhere." A strategy's **Try** in a production channel runs its SQL on production the same way.

### What the Runner does with an answer

The task hands its answer to the Runner over its socket (the protocol's `Answer`). The Runner keeps it in the memory of the process that ran the task:

- It gives it once, to the console that started the run, for the same person: `GET /api/v1/runs/{id}/answer?on_behalf_of=<person>`. Ben cannot take
  the rows of a preview Ana started.
- It forgets an answer nobody took after 10 minutes. One answer is at most 2 MiB of JSON, and a Runner holds at most 64 MiB of answers, forgetting the
  oldest first.
- It never writes an answer to its state, a step, the run's log or the audit. The run record keeps the inputs (the mapping's text, the strategy's SQL) and
  the outcome.

In a group of Runners, the answer is held by the instance that ran the task. A call that reaches another instance answers `gone`.

Example: Ana edits the strategy `by-month` of the replication `orders` on the Bulk Load sub-tab. She picks the mapping `dbo.orders`, types the column
`placed_at` and presses **Try**. The Runner `runners-eu` runs her SQL on `crm` with the login `dev` binds, and the screen shows "12 candidates of by-month
over placed_at, 3 selected." with each candidate's bounds. She changes the query, presses **Try** again, and then **Update** and **Save settings**.
Nothing of the candidates is in the draft or on the Runner.

Example: version 3 of `crm-to-dw` on `dev` has the mapping `dbo.orders` with no filter. Ana types the filter `region = 2` on the mapping and, before she
saves it, presses **Preview rows**. The screen sends the mapping's file with her filter, and the rows shown are only those of region 2, read with the
connection `crm` of version 3 and the login `dev` binds. The run's record on `runners-eu` keeps the mapping's text she sent.

### A Build project's checks and key maps

The views `semantic_check` (the data checks of the semantic models) and `key_map_show` (the map of a key kept in the target) of the Runs tab read no value unless **read values** (`show_values`) is ticked. With it, the keys or members that break each check, or the business keys of the map, are the run's answer, and the Runs tab shows that answer. The step `view-result` records what is left: for a check its name, status, number of violations and column names; for a map its number of mappings, how many match, the largest integer and where the identity is. The command's output lines are left out, and the run's log gets none of them.

A business key typed as a filter (`text`, `parts`, `contains`) is one of the run's inputs and is recorded with the run.

Example: Ana ticks **read values** on `key_map_show`, names the key `customer_key` and presses **Run**. The tab lists the mappings with their business keys. The run on the Runner records "rows: 2" and none of the business keys it read.

### A Build project's comparison

The tab **Compare** of a build project runs the task `compare` of the refresh package on the version the draft's newest deploy put on a Runner, with the read logins that channel binds. The person picks the connection and the table and what it is compared with (another table, schema or connection), and may give the key, the columns compared (`columns`) and left out (`exclude_columns`). The answer is the document of `connection compare`: the row counts, the columns and type differences, duplicate keys, the rows that differ by column and each column's count of non-null values. With **Show values** ticked (`show_values`, and `limit`, up to 100), it also holds each column's smallest and largest value and sample rows of each difference.

The step `view-result` records the counts, columns and types only: the sample rows, the smallest and largest values and the command's output lines are left out, and the run's log gets none of those lines. No value reaches a run record, a log, an agent or an audit. A comparison runs in every channel the draft was deployed to, `prod` included, with a warning.

Example: Ana compares `marts.orders` with `marts.orders_copy` in `dev`. The tab says one row differs in `amount`. She ticks **Show values** and runs it again: the sample shows the key and `40.00 -> 41.00`. The run on the Runner records "differing: 1" and no amount.

## A script's test runs in the Workspace's sandbox

**Test** on the Scripts tab of a Sync project compiles one script of `config/scripts/` and runs it against generated sample input. The script is the
author's C#, so the Workspace server never runs it in its own process. It runs in the test host (`dbdatakit-testhost`), the same program that runs an
integration's tests ([Running the tests in the sandbox](integrations.md#running-the-tests-in-the-sandbox)), in a container of the Workspace's
sandbox. The test opens no connection and needs no Runner, no build and no channel.

When a person presses **Test** next to a script, the Workspace server does this, as that person (the author role in the project):

1. It reads the script from the draft as saved. A name that is not a script of `config/scripts/`, or rows outside 1 to 50, is refused before
   anything runs.
2. It downloads the packages the script names (`#r "nuget: Id, 1.2.3"`) into a package folder for this run, through the Workspace's outbound list,
   and checks them against the script's lock file. The server compiles and runs nothing at this step. A package that cannot be fetched ends the
   test here, with the resolver's words.
3. It copies the draft's `config/` folder and the package folder into a run folder and starts the test host on it in the sandbox: no network, no
   secret, a time limit of two minutes, and write access only to the run folder. The test host compiles the script with the packages from the run
   folder, runs it against the generated rows, and writes the outcome into the run folder.

The route is `POST /api/v1/workspaces/{workspace}/drafts/{draft}/projects/{project}/scripts/{name}/test` with `{"rows": 3}`; agents call the same operation as the tool
`script_test`. The answer has `ok`, a sentence in `message`, how it ran in `isolation`, the script's name and slot, where the input came from, each
case (the input, the output and a note), the log lines a transform wrote, and `error`. A script that does not compile, that throws, or that does not
exist is still a test that ran: `ok` is false and `error` has the compiler's or the script's words. Like every answer, it is shown on the screen that
asked and kept nowhere.

```
POST /api/v1/workspaces/orders-set/drafts/ada-draft/projects/orders-set/scripts/upper-name/test
{"rows": 3}

200 {"ok": true, "message": "The script upper-name compiled and ran on generated input.", "isolation": "sandboxed", "name": "upper-name", "kind": "sqlColumnExpression",
     "source": "generated sample, ANSI quoting", "cases": [{"input": "Name -> Name (nvarchar(50))", "output": "UPPER(\"Name\")", "note": null}, ...],
     "log": [], "error": null}
```

When no sandbox answers, the Workspace's setting `sandbox.missing` decides, as it does for an integration's tests. With `refuse`, the script does not
run: `isolation` is `refused` and `message` names the setting. With `allow`, the test host runs as a child process of the server with a cleared
environment, the tab labels the result **Unsandboxed (allowed)**, and the management audit records the run under the command
`sync.script.test.unsandboxed`, with the project, draft and script as its target and why no sandbox answered.

Example: Ana edits `config/scripts/upper-name.csx` and saves it. On the Scripts tab she sets 3 sample rows and presses **Test** next to
`upper-name`. The tab shows **In the sandbox** and "upper-name compiled and ran: generated sample, ANSI quoting." with each case. She breaks a
line of the script, saves, and presses **Test** again: the tab shows "Script 'upper-name' did not compile: (1,14) ...".

## A library's validation runs on a Runner

**Validate** on the Libraries tab of a Sync project checks an installed library against one of the draft's connections. It opens that connection
with a login, so it runs on a Runner, as the manual task `library-validate` of the replication set's package, in the channel the person picks. The
Runner opens the connection with the run login the channel binds to the connection's slot. The task declares every connection slot of the set, as
`preview` and `try-strategy` do, because a Runner task declares its connections before anyone picks one. The channel must therefore bind every slot
of the set. Example: a set has the connections `crm` and `dw`. Ana validates `microsoft-data-sqlclient` against `dw` in `dev`, and the run is refused
while `crm` has no binding in `dev`, although the validation opens only `dw`.

The task creates a scratch table on the connection's database, named `DbDataSync_LibraryValidation_` followed by the time and a random part. It
stages three generated rows and writes them into the table through the connection's built-in driver, with the driver's own staging provider and
writer and the library's assemblies from the package. It then drops the table. A scratch table that an earlier run left behind, because its process
stopped, is dropped by the next validation on the same connection once it is five minutes old. The run login therefore needs the right to create
and drop a table in the default schema: `dbo` on SQL Server, `public` on PostgreSQL.

When a person presses **Validate**, the screen does three things through the console, as that person:

1. It asks the Workspace server to build the draft as saved, and waits for the build. A draft that does not build is not validated, and the
   screen shows why the build failed.
2. It stages the build on the Runner and channel chosen beside the button (`POST /api/deploys` with `"serve": false`). The version is staged and
   never served. Production is a channel like any other: when the person picks `prod`, the tab first shows that the version staged there is
   replaced and that the validation creates and drops a scratch table on the connection, and the Runner's roles decide whether the person may
   stage there.
3. It starts `library-validate` on the staged version and waits for its answer (`POST /api/deploys/{id}/runs` with `"answer": true`), as a
   preview does ([How a screen asks for rows](#how-a-screen-asks-for-rows)).

To stage and run, the person needs what every deploy and run needs ([Runs of a deployed build](publishing.md#runs-of-a-deployed-build)): to read
the project on the Workspace server, and the publisher and operator roles on the Runner.

| Input | What it is |
| --- | --- |
| `library` | the library, as its folder under `libraries/` is named; it is the library the connection's driver loads, such as `microsoft-data-sqlclient` for SQL Server or `npgsql` for PostgreSQL |
| `connection` | the connection it is validated against, as its file under `config/connections/` is named |
| `repo_dir` | where the definition is in the package; `repo` |

The answer has the library and the connection, `ok`, the staging provider and the writer that ran, how many rows were written, and `message`. A
library that does not work is still a validation that ran: `ok` is false and `message` says what failed (the connection could not be opened, the
table could not be created, or the provider or the writer failed with the library's words). The run fails when an input is wrong: a name that is
not one, a connection the set does not have, a connection whose driver is not built in, or a library that is not the one the driver needs. Like
every answer, it is shown on the screen that asked and kept nowhere.

```
POST /api/deploys/01a2.../runs
{"task": "library-validate", "answer": true, "inputs": {"library": "microsoft-data-sqlclient", "connection": "dw"}}

200 {"state": "done", "run_id": "01a4...", "runner_name": "runners-eu", "channel": "dev", "production": false, "link": "/servers/r-1/runs?run=01a4...",
     "answer": {"library": "microsoft-data-sqlclient", "connection": "dw", "ok": true, "stagingProvider": "MsSqlStagingTable",
                "writer": "MsSqlMerge", "rowsWritten": 3, "message": null}}
```

Example: Ana installs the package `Microsoft.Data.SqlClient` 5.2.2 on the Libraries tab of `erp-sync`, with the id `microsoft-data-sqlclient`, the
library the SQL Server driver loads. She picks the connection `dw` and leaves `runners-eu` and
`dev` beside the buttons, then presses **Validate** next to the library. The screen says "Building the draft...", then "Staging the build...", then
"Validating...", and shows that the library works on `dw`, with the staging provider and the writer that wrote 3 rows, and a link to the run.

## Checking before production: `preflight`

A package's read-only manual task `preflight` reads its databases with the logins its channel binds and reports findings. Build's runs `connection status`
for each connection, and the Store's runs the `deploy` dry run and the `contract` plan. A Sync set's preflight reads the source and target of each
mapping ([A sync project](#a-sync-project)).

When a person serves a version in a production channel from the publish panel, the console stages it held, runs `preflight` there with production's bound logins,
and shows the findings with the run's link. With no error the console activates the version. An error leaves the version staged until the person
presses **Activate anyway**, and the Runner records that confirmation with the activation. After publish, **Re-check** on the Runs tab runs the same
task on the version the channel serves. [Preflight before activation](publishing.md#preflight-before-activation) has the calls and an example.

## Every kind uses the same pieces

The built-in package, the cache, the channel picker, **Refresh**, **Describe**, **Test** and the newest-check card are one implementation
(`DbDataKit.Authoring`, `Shared/web/workspace`) that each kind's Designer and Files area use. The screens' pieces are exported by `@dbdatakit/workspace`:

| Piece | What it does | Where it shows today |
| --- | --- | --- |
| `useChannelChoice`, `ChannelPicker` | the Runner and the channel to read in; offers **Set up for development** where a channel does not bind the slot | every piece below |
| `CatalogRefresh` | **Refresh** of a connection or one table, the difference shown before **Accept** | the tab **Catalog**; the Sync Designer's Refresh buttons |
| `BindingTest` | **Test**: the Runner's binding test in the picked channel, each step with its state | the tab **Catalog**; **Test** on each endpoint card of the Sync Designer |
| `QueryDescribe` | **Describe columns** of a query, handed to the kind on **Use these columns** | the Sync Designer's card **Query columns** of a mapping whose source is a query; a Build project's native model ([A build project](#a-build-project)) |
| `BuildAndStage`, `buildAndStage` | **Build and stage for `<channel>`**: the draft built, and the build staged in the channel through the console's deploy, where a read by the project's own package needs a build there | under **Refresh** and **Describe columns** when the console answers `needs_build` |
| `NewestChecks`, `NewestCheck` | per Runner and channel the draft was published to, the newest `preflight` run: version, outcome, time, findings, the run's link | the Runs tab, under **Re-check** |
| `usePublishedChannels`, `useNewestRun` | the channels the draft was published to, and the newest run of a task in one of them | the newest-check card; the Sync Designer's **Newest preflight** on the Provisioning sub-tabs |
| `useRunAnswer`, `RunAnswerStatus` | a manual task of the version the draft's newest deploy put on a Runner, run for the person through the console, and its answer ([above](#rows-and-trials-are-answered-never-kept)); a run longer than 10 seconds is followed by its link | the Sync Designer's **Preview rows** and **Try**, and Build's **Compare**; it also shows the run's reads-production warning |
| `ReadsProduction`, `RunnerWarning` | the Runner's reads-production warning for a task of a deploy, asked before the run, and the warning a run carried | every screen listed in [Channel bindings](channel-bindings.md) |

The newest-check card reads the console's deploys of the draft (`GET /api/deploys?workspace_server=&workspace=&project=&draft=`), takes the newest one of each
Runner and channel, and asks the console for the newest run of `preflight` there (`GET /api/deploys/{id}/runs?task=preflight&step=preflight-findings`,
[Runs of a deployed build](publishing.md#runs-of-a-deployed-build)). The run may be of an older version than the deploy's: the preflight a deploy ran
before activation, or a later **Re-check**. A Re-check on the Runs tab replaces the card's run.

The card never shows a **Test** of a connection. The Runner answers a test at once and records it in its audit, so it is not a run the console can
find. The steps of a test are shown where **Test** is pressed. A login that fails shows on the card as an error of the next `preflight`, which reads
every connection with the logins the channel binds.

Example: Ana published `crm-to-dw` to `dev` and `prod` of `runners-eu`. The Runs tab shows two cards. The card of `prod` says "preflight of version 3,
succeeded, finished 2026-11-23T08:00:05Z", links the run, and lists "error crm: Change tracking is off on dbo.orders.". The card of `dev` says "No
preflight has run in dev yet."

- **Build**: discovery of source tables into the cache, then import of models from it; a native model's query columns ([A build project](#a-build-project)); its target's state is its `preflight`.
- **Store**: browses nothing; a model's storage connection is tested and checked by its `preflight`.
- **Sync**: [below](#a-sync-project).

## A build project

**A native model's query columns.** A `kind: native` model holds a query in its engine's own dialect, on one connection ([`DbDataBuild/docs/models.md`](../DbDataBuild/docs/models.md#native)). In the Files area, the model's file has the card **Query columns**: the connection (the model's `connections:`, or the draft's only one, or the one picked), the channel picker, and **Describe columns** on the query in `kind.native.query` or in the `.native.sql` file beside the definition. **Use these columns** writes the query's columns into the model's `columns:`, in the query's order, as an unsaved edit: each with the logical type the engine's type has (the operation `model columns`, the same mapping `project import` uses) and `nullable: false` where it cannot be null. A column the model already declares keeps its other keys. A column whose type has no logical type is left out and named with the reason; cast it in the query.

Example: `models/src/orders_stats.yml` is native with `connections: [warehouse]`. Ana picks `dev`, presses **Describe columns**, sees `id int` and `total decimal(12,2) null`, and presses **Use these columns**: the file's `columns:` now holds `id` as `INTEGER`, not null, and `total` as `DECIMAL(12, 2)`.

## A sync project

**Discovery.** On a new replication's Overview the database pickers list the cache's databases of each connection; a connection with no cache shows
**Refresh catalog** with the channel picker, which runs `discover`. The Table Mappings overview lists the source's cached tables; **Create mappings**
writes a mapping file per ticked table from the cache (columns, types, key; the target's types inferred by Sync's mapping column reader over the cache).
**Refresh** on that overview reads the connection again, on a mapping's cached-metadata card one table, each showing the difference first. **Custom
query, not a table**, then **Describe columns** on the card **Query columns** of Column Mapping, writes the query's columns into the mapping's column
cache (`sourceColumns`: each column's name, type and whether it may be null; a query reports no key).

The pickers, the overview and Column Mapping read the databases, tables and columns from the draft's `catalog-cache.yaml` in the browser
(`catalogCache.ts`), fetched through the Workspace's existing route that reads a draft's file; a refresh not yet saved is held in the browser as an
unsaved edit and read the same way. No server route answers metadata: the server would read the saved file and miss the unsaved edit. Example: Ana
presses Refresh on `accounts`, accepts "1 column added", and opens Column Mapping before saving; the new column is there.

### Sync's own drivers: the set's `discover` and `describe`

The built-in package opens SQL Server, PostgreSQL, MySQL, MariaDB and Oracle with the suite's own readers. Every other connection of a Sync set is read by
the set's own package, with Sync's driver of the connection:

- the connection's engine is a driver the set carries (`drivers/<id>/driver.yaml` or `driver.csx`), DuckDB or Flight SQL;
- the connection binds a `metadataProvider` script (`extensions.sync.scripts.metadataProvider` of its file), whatever its engine. The script answers its
  tables and columns, as it did on the old Sync server.

Every Sync package carries two more manual, read-only tasks for this, over every connection of the set:

| Task | Inputs | What it answers |
| --- | --- | --- |
| `discover` | `connection` (the set's connection), and `schemas` (a JSON list), `pattern` (SQL `LIKE` over table names) or `table` (one table of the one schema given) | one connection of `catalog-cache/2`, as the built-in `discover` answers: the database it reads (below), the schemas of its tables, and each table with its columns, type text, nullability and primary key |
| `describe` | `connection` and `sql` | `{"engine", "strategy", "columns"}`, as the built-in `describe` answers: the read-only policy first, then `SELECT * FROM (<query>) t WHERE 1 = 0` asked for its columns (the provider's schema-only describe when the query cannot be a derived table) |

Each task reads with the login the channel binds to the connection's slot, and keeps its answer in a step named after the task, keyed by the run's id,
as the built-in package does. A driver's catalog lists no unique key, no foreign key, no view apart from the tables, and no schema without a table, so
the cache entry has none of them. A replication may not be named `discover` or `describe`.

Which database `discover` reads:

- The connection binds a `metadataProvider` script: the script is asked for the database the connection file names (`address.database`, or
  `extensions.sync.database` beside a `connection_string`), and for `""` when the file names none. A script that hands the name on to the
  driver's catalog (`c.DriverTables(database, ct)`) then reads that database on SQL Server, whichever database the login opens.
- No script is bound: Sync's driver is asked for `""`, the database the connection opens. A driver that cannot switch database, such as SQLite through a
  YAML driver, reads the file the connection opens.

Example: the connection `erp` has `address: {host: sql01, database: sales}` and binds the script `by-database`. `discover` asks the script for the
tables of `sales`, and the answer lists `sales` as the connection's database.

**Which version runs them.** The console runs the task of the newest build the channel holds: the version staged there, else the version it serves
(`POST /api/v1/tasks/<package>/<channel>/<task>/run` with that `version`). Two cases answer 409 with `"needs_build": true`, the package, the task, the
Runner and the channel:

- the channel holds no build of the set;
- the build it holds was made before the set had these tasks.

```
POST /api/workspace-catalog/ws-1/plant-sync/plant-sync/read
{"runner": "runners-eu", "channel": "dev", "connection": "lite", "reader": "package"}

409 {"error": "runners-eu holds no build of plant-sync in 'dev'. The connection 'lite' is read by the project's own task discover, which runs in a build staged or served there: build the draft and stage it in 'dev' first.",
     "needs_build": true, "package": "plant-sync", "task": "discover", "runner": "r-1", "runner_name": "runners-eu", "channel": "dev", "production": false, "connection": "lite"}
```

**In the Designer.** **Refresh** and **Describe columns** ask with `"reader": "package"` for such a connection, and say why above the button. When the
console answers `needs_build`, the panel offers **Build and stage for `<channel>`**. It builds the draft as the Builds tab's **Build** does, then deploys
the build to that channel of the Runner through the console (`POST /api/deploys` with the channel and no `serve`), as the Builds tab's publish panel
does. Staged is enough: the read runs in the build the channel holds, staged or served (outside `prod` the Runner serves a staged version once it has prepared it). When the build is staged, the panel asks the read again. The
deploy needs every slot the set writes to bound in the channel (a slot the set only reads may stay unbound and reads production's binding,
[DbDataRunner/README.md](../DbDataRunner/README.md#logins-of-a-sync-replication-set)); a slot that is not bound is refused with the Runner's words, and **Set up for development**
binds it. A build reads the saved files, so the panel says when an edit is not saved. In a production channel the panel offers it too, with the warning a
read there shows: the build is staged there with a hold, so the Runner does not serve it and no preflight runs, and the Runner's roles decide whether
the person may stage in a production channel ([publishing.md](publishing.md#preflight-before-activation)).

Example: the set `plant-sync` reads the connection `lite`, whose engine is the set's YAML driver `sqlite.generic`. Ana presses **Refresh catalog** on
the source card in `dev`. The panel says "lite is a sqlite.generic connection, whose driver is Sync's own, so this set's own package reads it, in the
build the channel holds." and, since `dev` holds no build of `plant-sync`, offers **Build and stage for dev**. She presses it; the Workspace builds the
draft, the console stages the build in `dev` of `runners-eu`, and the read runs again: "1 table added". She accepts, and `catalog-cache.yaml` holds
`main.items` with its columns, as an unsaved edit.

**The source.** Offline: from the cache and the files. Live: as checks of the set's `preflight`, with the run login the replication will use, read-only.

| Check | Offline | Live |
| --- | --- | --- |
| the table and every mapped column exist | against the cache | the catalog read again |
| the filter's columns exist and the filter compiles | the columns the filter names, against the cache; a filter the dialect's tokenizer cannot read is "not checked offline" | a zero-row read `WHERE (<filter>) AND 1 = 0` |
| the login can read the table | no | the engine's privilege function (`HAS_PERMS_BY_NAME`, `has_table_privilege`), then the same zero-row read |
| change tracking, CDC or a logical slot is on where the reader's strategy needs it | the database's settings once read with `facts` ([below](#the-source-settings-in-the-offline-plan)), else `unknown` | the database's and the table's setting, `wal_level`, the slot and the publication; a missing one is a provisioning step of the source side |
| every source type is one the driver reads | the driver's type map over the cached type text | the engine's own type of each column |
| a key for a reader or writer that needs one | the cache's key flags | the same, read again |

##### The source settings in the offline plan

The offline plan of the Provisioning tab says `not known from the cache` on the source side of a reader that needs the live server (change tracking, CDC, a logical slot, a trigger). Under the plan, **Read the settings of `<connection>`** runs `facts` in the picked channel as the signed-in person (`POST /api/workspace-catalog/<workspace server>/<workspace>/<project>/facts`, then `GET .../facts/<run>` when it takes longer than the console waits), and the plan is made again with what it answered. A database setting that is off is `missing` (change tracking, CDC, snapshot isolation when the mapping asks for it), and a `wal_level` or an output plugin that stops a slot is `unsupported`, each with its reason. When the settings are all on, the side stays unknown: whether the table has tracking or a replica identity is not a database setting, and `preflight` reads it. Settings of another database than the mapping's source settle nothing. They are sent with each plan request and kept nowhere.

Example: Ana plans `orders`. The source side says it is not known from the cache. She reads the settings of `source-db` in `dev`, and the plan says change tracking is off for the database `App`.

**The target.** Nothing is written, ever, to check it.

| Check | Offline | Live |
| --- | --- | --- |
| the table exists, or provisioning can create it | the provisioning plan from the cache, its create or alter statements shown | the plan again from the live catalog, as `provision` plans before it applies |
| the login can make the changes the mapping's writers make (insert, update, delete); for provisioning, create in the schema and alter the table | no | the engine's privilege functions on the table and the schema; never a trial write |
| types are compatible with the mapping | each source column's inferred type against the target column's | the same, read again |
| the keys agree (the mapping's key against the target's primary or unique key; no key column nullable) | yes | yes |
| where the replication's state is kept (the `tracking:` schema on the target) | the configured place is named | the schema and tables exist or the login may create them |

**The live findings.** Every Sync package carries the task `preflight` beside `provision`. It reads each mapping of each enabled replication
through the connection the channel binds to each connection's slot: the address and the login of that connection, whatever it is named, as a pass
of the drain opens it ([How a Sync set's tasks open their connections](../DbDataRunner/README.md#how-a-sync-sets-tasks-open-their-connections)).
Its input `replication` names one replication; empty, the default, checks them all. A finding's `about` is the connection it was read on.

The preflight writes nothing. It reads the catalogs. It asks the engine whether the login holds a privilege (on SQL Server `HAS_PERMS_BY_NAME`, on
PostgreSQL `has_table_privilege`, `has_schema_privilege` and the table's owner). It runs the read `SELECT <mapped columns> FROM <table> WHERE
(<filter>) AND 1 = 0`. It makes the provisioning plans as `provision` makes them, and never applies them.

Which privileges the preflight asks for on the target: each writer says which changes it makes to the target table, and the preflight asks only for
those. It asks for each writer a pass of the mapping runs: the change processing's, the bulk load's, and the reconcile's when reconcile is on.

| Writer | Asks for |
| --- | --- |
| `ChangeApply`, `MsSqlMerge`, `MsSqlMergeReconcile` | INSERT, UPDATE and DELETE |
| `DeleteInsert`, `MsSqlDeleteInsert`, `MsSqlBulkInsert` | INSERT and DELETE |
| `Scd2` | INSERT and UPDATE |
| `Snapshot` | INSERT |
| `KeyReconcileDelete` | DELETE |
| `KeyReconcileScd2Close` | UPDATE |
| a writer of a driver the project carries | INSERT, UPDATE and DELETE |

Example: the mapping `orders` writes `dw.dbo.orders` with `DeleteInsert`, and the run login of `dw` holds SELECT, INSERT and DELETE on it. The
preflight finds nothing about the login's privileges, because `DeleteInsert` empties the scope and refills it and never updates a row. If the mapping
is changed to `ChangeApply`, the preflight records "The run login of 'dw' may not UPDATE dw.dbo.orders, which the writer 'ChangeApply' does."

How much a live finding weighs:

- Errors, because the first pass would fail on them:
  - a source or target table, or a mapped column, that is not there;
  - a filter or a read of the source that the database refuses;
  - a run login that may not read the source, or may not make a change on the target that one of the mapping's writers makes;
  - change tracking, CDC, a trigger's shadow table or a logical slot that the reader needs and that is off. The finding carries the statements that
    turn it on, the source side of the provisioning plan;
  - a reader or writer that the connection's driver does not have;
  - a state table on the target that is missing and that the run login may not create.
- Warnings: a type that does not fit or may not fit the target column, a type the driver does not read, a key column that is nullable, a mapping key
  that is not the target's primary key, and a reader or writer that matches rows on a key the tables do not give it.
- Information: what is in order, and what was not checked on this engine.

Example: the replication `orders` reads `crm.dbo.orders` with `MsSqlChangeTracking` and writes `dw.dbo.orders` with `ChangeApply`. In `prod`
change tracking is on for the database and off on the table, and the run login of `dw` holds only `SELECT` on `dbo.orders`. The preflight of the
staged version records:

```
error  crm: The reader 'MsSqlChangeTracking' needs the source crm.dbo.orders to be set up first: Enable Change Tracking on [dbo].[orders].
            The statements that do it (the source side's provisioning, which the set's `provision` task applies):
            ALTER TABLE [dbo].[orders] ENABLE CHANGE_TRACKING WITH (TRACK_COLUMNS_UPDATED = OFF);
error  dw:  The run login of 'dw' may not INSERT into dw.dbo.orders, which the writer 'ChangeApply' does.
error  dw:  The run login of 'dw' may not UPDATE dw.dbo.orders, which the writer 'ChangeApply' does.
error  dw:  The run login of 'dw' may not DELETE from dw.dbo.orders, which the writer 'ChangeApply' does.
```

The console keeps the version staged and held. A DBA enables change tracking and grants the login its rights, and Ana runs **Re-check** before she
activates the version.

**The offline findings.** The Workspace runs the offline checks in its own process when it checks a draft, after Sync's own check of the files. It
reads every table mapping against `catalog-cache.yaml` and the connection files, and reports each finding on the mapping's file and line. Example: the
mapping `orders` maps the column `shipped_on`, and the cache's `crm.dbo.orders` has no such column. The Check tab then shows "The source column
'shipped_on' is not a column of crm.dbo.orders in catalog-cache.yaml (read from runners-eu, channel dev at 2026-11-18T10:00:00Z)" on that line of
`config/replications/orders/table-mappings/orders.yaml`. Refresh the connection, or correct the mapping.

How much a finding weighs:

- A table or a column that the mapping names and the cache does not hold is an error. This covers a mapped column, a column a source filter names
  and the table of a relationship. The check fails, and a build stops until the cache is refreshed or the name is corrected, so a build never carries
  a mapping the cache contradicts.
- A source type that does not fit the target column, a type the driver's type map does not know, and a key that does not agree with the target are
  warnings. The Check tab counts them and a build goes on; the set's `preflight` checks them again on the databases.
- What could not be checked offline (no cache, a connection with no entry in it, a filter the lexer cannot read) is a note.

A type is judged by the same code the Sync engine reads it with: the connection's dialect over the shared type tables (`DbDataKit.Dialect`), or a YAML
driver's type map from its `driver.yaml`. So the check and a run never disagree about what a column's type is. A Flight SQL connection's column is
read as an ANSI type name first. When the name is not an ANSI one, it is read as a type of the engine the connection's `dialect` names. Example:
with `dialect: sqlserver`, a column of type `nvarchar(20)` is read as SQL Server's `nvarchar`, and with no `dialect` the check says the driver does
not know it.

Example: Ana's cache of `crm` was read in `dev` a month ago. A DBA has since added `shipped_on` to `dbo.orders`, and Ana maps it. Her check fails with
"The source column 'shipped_on' is not a column of crm.dbo.orders in catalog-cache.yaml". She presses **Refresh** on `orders`, accepts "1 column
added", and the check passes. Her mapping also writes `amount` (`decimal(18,2)`) into an `integer` column of the target; the check warns that it "may
not fit", and she can still build and stage.

What is left unchecked offline, and what the check says:

- The draft has no `catalog-cache.yaml`: the check says so once and does not check the mappings against the databases' shape.
- The cache has errors: they are reported with the file, and the mappings are not checked against it.
- A connection has no entry in the cache: the check names the connection once and leaves the mappings on it unchecked.
- A source filter the lexer of the source's dialect cannot read (a string that is not closed, a `;`, a subquery, parentheses that do not match): the
  filter is reported as not checked offline. A filter that can be read has each name that stands for a column compared with the cached table.
- A target table that is not in the cache: the provisioning plan shows the statement that creates it. Its types are compared once the cache holds it.
- A connection whose driver the draft does not hold as `drivers/<id>/driver.yaml` (a compiled driver, or one installed where the set runs): the check
  names the connection once, and its source types and filters are not checked offline. A driver with a `driver.yaml` in the draft has its source types
  read through that file's type map.
- A reader or writer that the connection's built-in driver does not have (a Kind of a driver the project carries, or of one installed where the set
  runs): whether it needs a key is not checked offline. The check says so once per replication.

**A key where the reader or writer needs one.** The check works out which readers and writers each mapping runs, as the engine does: its change
processing, its bulk load, and its reconcile sweep when that is on. It asks each one that matches rows on a key whether the cache gives it one:

- `ChangeApply` and `KeyReconcileDelete` need the target's primary key.
- `TriggerAudit` and `KeyReconcile` need the source's primary key.
- `Scd2` needs a natural key, stated as its `naturalKey` option or derived from the source's key.
- `MsSqlChangeTracking` and `PgLogicalSlot` need the source's primary key: change tracking reports a change by it, and a logical slot reports a
  delete by the table's replica identity, which is the primary key unless a DBA set another.
- `MsSqlMerge` and `MsSqlMergeReconcile` need the target's primary key, with every key column mapped.

A warning about a generic reader or writer (`ChangeApply`, `KeyReconcileDelete`, `KeyReconcile`, `TriggerAudit`, `Scd2`) quotes its own
refusal: the check calls the rule the engine runs before it reads or writes, so a run that refuses the mapping says the same words. Which key a reader or writer needs comes from the built-in drivers' table (`BuiltInDriverCapabilities` in `DbDataKit.Sync.Drivers.Generic`), the
same table the Workspace answers a connection's capabilities from. Example: Ana picks `MsSqlChangeTracking` for `crm.dbo.audit_log`, which the cache shows without a
primary key. The check warns on the mapping's source table: "The reader 'MsSqlChangeTracking' would refuse this mapping: the source table
crm.dbo.audit_log has no primary key in catalog-cache.yaml".

Example: the replication `orders` reads with `Watermark` and names no writer, so it writes with `ChangeApply`. The cached `dw.public.orders` has no
primary key. The check warns on the mapping: "The writer 'ChangeApply' would refuse this mapping: Table mapping 'orders': target table 'public.orders'
has no primary key". Add the key to the target and refresh the cache, or read the whole table each pass with `BatchReload` and write with
`DeleteInsert`, which needs no key.

**The connection test** is each endpoint card's **Test** (above). The old Sync server's test showed up to 20 sample rows; that is not restored. A
mapping's rows are shown by **Preview rows** under the source filter of the mapping's editor, and a segmenting strategy's candidates by **Try** in its
editor ([Rows and trials are answered, never kept](#rows-and-trials-are-answered-never-kept)).

**Where it shows.** The Check tab's count includes the offline findings; the Provisioning sub-tabs show the offline plan and the newest `preflight` run of
the chosen channel (time, run link, findings per mapping, the card **Newest preflight**); the publish panel runs `preflight` on the staged version before activation. Nothing live is
committed into the draft; the cache and a query's column cache are.

Example: Ana maps `crm.dbo.orders` with the change-tracking reader, against `dev`, where change tracking is on, and publishes to `prod`, where it is off on
that table. Staging runs `preflight` in `prod`, which reports "change tracking is off on dbo.orders" with the statement that enables it, before the
version is served; Ana asks the DBA, presses **Re-check**, and activates. Without it the first scheduled pass would have failed at 02:00.

## Example: a new source, end to end

Ana makes the sync project `crm-to-dw` and adds the connection `crm` (engine, address, database, a secret reference: files only). She presses **Refresh
catalog**; the Designer asks which channel to read from. The Runner has no binding of `crm` in `dev`, so it offers **Set up crm for development**: she types
the development login once, the Runner binds it, and `discover` runs in `dev` for Ana, within the schema `dbo` she gave. Four seconds later the tables are
in the pickers and `catalog-cache.yaml` is an unsaved edit of her draft, recorded as read from `dev` on the group `runners-eu`. A week later a DBA adds
`dbo.accounts.segment`; she presses **Refresh** on `accounts`, sees "1 column added", accepts, and the check names the one mapping over that table. At
publish to `prod`, `preflight` checks the same mappings against production's login before the version is served.
