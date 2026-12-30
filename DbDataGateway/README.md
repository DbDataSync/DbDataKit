# DbDataGateway

An Apache Arrow Flight SQL gateway for relational databases. Clients speak standard Arrow Flight SQL to the gateway;
the gateway runs their queries against existing databases through ODBC or an ADO.NET provider and streams the results
back as Arrow record batches, **compressed**. Its main job is shrinking result sets on the wire, but it does not
dictate how you use it.

```
Flight SQL client ──gRPC/TLS──▶ DbDataGateway (x64) ──▶ SQL Server / DuckDB / PostgreSQL / 64-bit ODBC drivers
```

* .NET 10, Kestrel. It runs in a Linux container under the host service (`dbdatakit`, [docs/host-service.md](../docs/host-service.md)), which
  starts it and joins it to the console, on Linux and on Windows (in the VM keeper's VM). Its release is one linux-x64 zip (framework-dependent, needs
  the .NET 10 runtime), which its image is built from. Analysis Services sources and Windows password sign-in (`Auth.Windows`) are Windows-only: a
  Linux server refuses a configuration that asks for them, naming the setting. An Analysis Services model is read through the ODBC proxy
  on a Windows machine ([docs/odbc-proxy.md](../docs/odbc-proxy.md)).
* A data source reads only the 64-bit ODBC drivers installed beside the Gateway. A source behind a 32-bit or Windows-only driver is read
  by a Runner task through the 32-bit ODBC proxy (`dbdatakit-proxy-x32`, [docs/odbc-proxy.md](../docs/odbc-proxy.md)).
* It generates its own self-signed TLS certificate.

## Engines

<!-- engine-support:begin gateway -->
| Engine | Gateway source | Semantic emitter |
| --- | --- | --- |
| DuckDB | yes | yes |
| Microsoft SQL Server | yes | yes |
| ODBC | yes | no |
| PostgreSQL | yes | yes |

**yes** built and run against a real engine, **unverified** built and never run against one, **planned** not built. Generated from the engine registry; the notes behind each cell are in [engine-support.md](../docs/engine-support.md).
<!-- engine-support:end -->

## Quick start

```powershell
./build/publish.ps1                 # -> artifacts/publish/win-x64 (dbdatakit-gateway.exe)
cd artifacts/publish/win-x64
./dbdatakit-gateway.exe identity service-account-add --name me && ./dbdatakit-gateway.exe identity token-create --account me --name laptop   # a home user and its personal access token (shown once)
# edit %ProgramData%\DbDataKit\gateway\config\server.yaml (see config.example\), then:
./dbdatakit-gateway.exe server run         # run in a console (there is no default command); --repo <folder> runs it on another data directory
./dbdatakit-gateway.exe query run --insecure --user me --datasource erp --sql "SELECT 1"   # asks for the token: Password or token of me:
```

On first start the gateway writes `dbdatagateway-selfsigned.pfx` and `.cer` to its data directory
(`%ProgramData%\DbDataKit\gateway` by default, `/var/lib/dbdatakit/gateway` on Linux; `DBDATAKIT_DATA_GATEWAY` or the folder `gateway` under `DBDATAKIT_DATA` moves it, `Gateway:DataDirectory` wins over both, and `--repo <folder>` on the command line wins over all of them). Import the `.cer` into clients that
should trust it. The certificate covers localhost and the machine name/FQDN, and is
renewed when those change or it nears its end (it lasts 365 days and is renewed 30 days before it ends, and the new one is served without a restart; `/health` reports its state). The gateway renews it itself in the background, joined to a console or not; once it has joined, its calls with other trusted suite peers use its suite certificate, which it renews at the console ([docs/install.md](../docs/install.md#renewing-the-services-certificates)). Use `Tls:Mode = File` for your own PFX, or `Tls:Mode = Store` to take a certificate from the certificate store (`Tls:CertificateThumbprint`,
or `Tls:CertificateSubject` and the gateway uses the one that is valid for longest; `Tls:StoreLocation` is `LocalMachine` by default). The service account
needs read access to the private key. A running gateway picks up a renewed store certificate within hours; `DbDataGateway cert show|check` describes it. The names clients reach the public and Flight SQL listeners at, each with its certificate, are the group's host-name list, edited on the console's Server settings screen (`docs/serving-layer.md`, "Host names"); the management listener always serves the certificate above.

The generated PFX is encrypted with a random password, kept in the gateway's own secret store as
`dbdatakit:server:tls:pfx-password` ([docs/install.md](../docs/install.md#the-servers-own-certificate)). The PFX and a data directory the gateway
creates are restricted to the service identity, Administrators and SYSTEM. A PFX that the stored password does not open is replaced by a new
certificate, and the gateway is then joined to the console again with a new command from the Add a server screen. A `.pfx.pwd` file in the data
directory is not read: the start logs it as ignored, and it can be deleted. A `Tls:CertificatePassword` set in the configuration is still honoured for the self-signed file; remove it to use the password in the
store. Manage the certificate with `DbDataGateway cert show|ensure|renew|check`.

## JSON output

Every command takes `--format json` and writes one document instead of text: `{ schema, command, tool_version, exit_code, ok, data, messages, errors }`. `data` is what the command found or did
(its shape is the command's own, listed in `schemas/output.schema.json`), `messages` and `errors` are the lines the text form writes to standard output and standard error, and `exit_code` is the code text mode
exits with (0 done, 1 the answer is no or it failed, 2 used wrongly). The schema is generated from the commands and a test fails when it is out of date (`UPDATE_GOLDEN=1` rewrites it).

## PDF export component

Exporting a dashboard or report to PDF needs a pinned Chromium, the bundled fonts and the print page (about 420 MB installed). They are a release asset of their own, `dbdatakit-gateway-export-v<version>-<rid>.zip`, not part of the product zips:

```
dbdatakit-gateway export install [--version <release>] [--source <folder or https address>] [--dir <folder>] [--rid linux-x64|win-x64] [--force] [--repo <data directory>]
dbdatakit-gateway export status [--repo <data directory>]
```

`install` downloads the zip for this platform from this release (or `--source`, a folder or an https address that holds the release's files, for a host with no internet; `DBDATAKIT_EXPORT_RELEASE_BASE` does the same), checks it against the release's `SHA256SUMS` and the pins inside it, installs it in the data directory's `export-component` folder and sets `views.export` in `server.yaml`; a changed byte is refused naming the file and nothing is installed. The program embeds the Chromium and font pins it was tested with, for a line only: `verified: the browser and fonts this program was tested with` when the component carries them, and a warning (`this component carries Chromium X (this program was tested with Y): installed as the release pins it`) when it carries others, which is installed all the same. On a host with no internet copy the release's `dbdatakit-gateway-export-v<version>-<rid>.zip` and `SHA256SUMS` into one folder and run `dbdatakit-gateway export install --source <folder>` (`dist/README.md`, "A host with no internet"). Restart the gateway afterwards. The console's **Server settings** screen has the same as a button ("PDF export component", administrators only, audited). See `docs/views.md`, "The export component".

## Containers and health

The host service runs the Gateway in its container and restarts it after a crash; the Gateway registers no service with Windows or systemd itself,
and the noun `service` stops with a message that names the host service. A start that fails writes why to
`startup-failure-dbdatakit-gateway.txt` in the logs folder of its data directory: the step that failed, the account it ran as, the folders and the
exception. `dbdatakit logs gateway` on the machine prints the container's output. The next start that succeeds removes the file
([docs/install.md](../docs/install.md), "Logs and the startup-failure file").

The gateway answers `GET /health`, `/health/live`, `/health/ready` and `/version` on its HTTP/2 listener, and on stop waits for
running queries (`Gateway:Hosting:DrainSeconds`, default 30) before shutting down. `Gateway:Hosting:MaxConcurrentRequests`
(default 1000) caps in-flight requests; further ones get 503. `sudo dbdatakit gateway health check` probes the local gateway on the `flightsql.listen` address of its settings (`--repo` names its data folder; HTTP/2, TLS
certificate accepted for loopback only) and exits 0 or 1, for a container HEALTHCHECK.

## Server info (GetSqlInfo)

`GetSqlInfo` is answered per data source, chosen with the `x-datasource` header (or the user's default). With no
data source selectable it describes the gateway alone.

| Flight SQL id | Value |
| --- | --- |
| `FLIGHT_SQL_SERVER_NAME` | The backend product: `Microsoft SQL Server`, `DuckDB`, or for ODBC what the driver reports (`DBMS_NAME`); `DbDataGateway` with no data source |
| `FLIGHT_SQL_SERVER_VERSION` | The backend version when the database can be reached (what the shared catalog reader reports: `SELECT version()` without the leading `v` for DuckDB, the connection's server version for SQL Server, `DBMS_VER` for ODBC); otherwise the gateway version |
| `FLIGHT_SQL_SERVER_ARROW_VERSION` | The Apache Arrow library version |
| `FLIGHT_SQL_SERVER_READ_ONLY` | `true` when the data source has no `AllowWrites` (see the caveat under Limitations) |
| `FLIGHT_SQL_SERVER_SQL` / `_SUBSTRAIT` / `_CANCEL` / `_BULK_INGESTION` | `true` / `false` / `false` / `false` |
| `SQL_IDENTIFIER_QUOTE_CHAR` | `"` for SQL Server and DuckDB; the driver's own character for ODBC |
| `SQL_IDENTIFIER_CASE`, `SQL_QUOTED_IDENTIFIER_CASE`, `SQL_NULL_ORDERING` | SQL Server and DuckDB only: case-insensitive; nulls sort low (SQL Server) or at the end (DuckDB) |

## Parameters

Prepared statements accept parameters the standard Flight SQL way: prepare, bind a record batch with `DoPut`, execute.
ADBC (`cursor.execute(sql, params)` / `executemany`) and the gateway's own `GatewayFlightClient.QueryAsync(sql, [..])` do
this for you.

* Mark parameters with `?`, bound in column order. SQL Server sources also accept `@name` markers; the Arrow column
  names are used as the parameter names. Markers inside string literals, quoted identifiers and comments are ignored.
* `CreatePreparedStatement` reports one parameter-schema field per `?` marker (`parameter_0`, `parameter_1`, ...). The
  gateway cannot know the types the database expects without running the statement, so the fields are Arrow `Null`
  ("any"); bind whatever types you have. `@name` markers are matched by the names you send and are not listed.
* A query takes one row of parameters. An update runs once per row (a batch insert) and returns the summed count.
* Supported Arrow types: booleans, integers, floats, decimals, strings, dates, timestamps, times, binary and nulls.
* Values are bound through the provider's parameter API, never spliced into the SQL. ODBC drivers that reject 64-bit
  parameters get values that fit in 32 bits as 32-bit integers.

## Releases and installation

DbDataGateway lives in the DbDataKit repository. Work happens on short feature branches and reaches `main` by pull request (rebase
merge); `.github/workflows/dbdatagateway-ci.yml` runs on the pull request and again on `main`: the suite, on Linux. A release is cut by dispatching `.github/workflows/dbdatagateway-release.yml` against `main` (or `-f sha=<commit>` for an older
commit on it), which needs a green CI run for that exact commit. It builds with `scripts/package.sh` and publishes a GitHub release in this
repository containing `dbdatakit-gateway-v<version>-linux-x64.zip`, its PDF export component, `SHA256SUMS` and `install.sh`, tagged `dbdatakit-gateway/v<version>`; it pushes no
branch. The version is the UTC build time, `YYYY.M.D.HHmm` (for example `2026.10.17.1530`); a `-beta` suffix marks a prerelease. See
`docs/releases.md` at the repository root.

Releases of the other products are published in the same repository, so a DbDataGateway release is recognised by its
`dbdatakit-gateway/v` tag. GitHub's own "latest release" is not used (it is one marker for the whole repository).

The host service installs the Gateway from the suite's images ([docs/host-service.md](../docs/host-service.md)). `install.sh` installs the zip for
running the Gateway as a process ([`dist/README.md`](../dist/README.md)).

## Configuration

Settings are YAML files in the `config` folder of the data directory: `/data/config` in the Gateway's container, `%ProgramData%\DbDataKit\gateway\config` or
`/var/lib/dbdatakit/gateway/config` for a process with no folder named (`DBDATAKIT_DATA_GATEWAY`, `DBDATAKIT_DATA`, `Gateway:DataDirectory` and
`--repo` name another):

```
config/
  server.yaml            listen, tls, secrets, compression, hosting, logging switches, schemaVersion
  gateway/auth.yaml        sessions, lockout, pass-through, Windows sign-in, JWT and its mappings
  gateway/link.yaml        the Runner group the group is linked with and its address, written by the console (docs/suite-trust.md, "A Runner group and a Gateway group")
  connections/<name>.yaml  one data source per file, in the shared connection format (connection/1); the file name is the data source name
```

A Gateway joined to a console runs from a local copy: the console keeps the folder in its configuration repository, under
`servers/<instance id>/`, and sends it to the Gateway after each change (`DbDataKit/README.md`, "The servers' configuration"). The Gateway keeps
`.config-copy.json` in the folder: the console's commit the files are and each file's hash. When the console is down, the Gateway starts and runs
from the files it holds. A change made on the Gateway, through its management API or by hand, is recorded in that file and taken into the console's
repository at its next pass. A file changed both on the Gateway and in the console, or a changed file with a secret's value written in it, holds
the Gateway back until a person keeps one side; the Gateway's read of its copy and its log say why. Every gateway of a group follows the configuration folder the
console sent to one of them through the group's state, keeping its own listen addresses in `server.yaml`.

A data source is the same file a Sync or Build connection is (`schema: connection/1`): `engine` (`sqlserver`, `odbc`, `duckdb`, `postgres` or `flightsql`), `connection_string` (or `address` for SQL Server, or a whole-string `connection_string_secret`), the login as `auth: { mode: sql, user: ..., password_secret: env:NAME }` (a reference, never the password; a plaintext credential in the connection string is refused), `tls`, `timeouts: { command_s: ... }`, and what only the gateway has under `extensions.gateway` (`pass_through`, `classifier`, `allow_writes`, `metadata`, `allowed_directories`, the limits, `batch_size`, `compression`; snake_case keys). **`allow_writes` and `allowed_directories` are not part of any published definition**: a publishing client's definition that carries either is refused (403, naming the field and the line), and a publish replaces the whole file, so a data source a client publishes is read-only and reads no directories outside its database. Editing a published data source file on the gateway is not supported (the next publish overwrites it); nothing guards against it. A source that cannot write connects with the read login and one that can with the write login. A data source file of earlier releases (no `schema:`) is refused with a message naming it.

The first start creates `server.yaml` with only `schemaVersion: 2` if there is none. Defaults are in the code, not in a shipped file, and
`config.example/` beside the executable has one example of each file with every option. Keys are camelCase in the files (matched ignoring case).
Layers, lowest first: the files, `DBDATAKIT_` environment variables (`DBDATAKIT_Gateway__FlightSql__Listen=https://0.0.0.0:9000`; the other `DBDATAKIT_*` variables of the suite, such as `DBDATAKIT_DATA`, are not under `Gateway` and are ignored here), the command line (`--Gateway:FlightSql:Listen=https://0.0.0.0:9000`).
`DataDirectory` itself comes from the command line, the environment or the default, never from a file, since the files live in it. Data sources,
compression and auth settings reload without a restart; the listener and certificate need one.

**The Gateway reads only these files, the environment and the command line.** A JSON settings file beside the executable or in the data
directory, such as `appsettings.json`, is not read.

### The management API

A console manages a gateway through an API on a listener of its own (`management:` in `server.yaml`). **It is on by default** (plan 33 D15): https on `management.listen` (a free port of the Gateway's block, 7820 to 7839, chosen at the first start and written to `server.yaml`) with the gateway's generated self-signed certificate (`Tls.Mode` SelfSigned, the default), bound to the loopback address `127.0.0.1` unless `management.listen` names another address, never the Flight port. A fresh install is therefore reachable only from its own machine, and every call needs the console's suite certificate and token, so nothing can use it until it has joined a console. A console reaches it at the port written in `server.yaml` (`https://localhost:7822` in the container image), or at the address of this machine when `management.address` is `0.0.0.0` or a reachable address (the container image listens on the container's addresses, so a console in another container on the same network reaches it; the image does not expose the port, and the host service publishes it on the machine only when its settings name 7822: it is the administration API, keep it off public interfaces). **To turn it off, set `management: { enabled: false }`** (`DBDATAKIT_Gateway__Management__Enabled=false`): nothing listens on the port then, and no console can reach the gateway. The API is https only: with `Tls.Mode: None` a configuration must also say `management.enabled: false`, or it is refused at start naming both fixes (choose another TLS mode, or turn the management API off).
The two are kept apart by the connection they arrive on, not by number: a management path on the Flight port is a 404, and the management port answers only its own paths and the shared `/health` and `/version`.

* **The suite certificate**: once joined, each instance serves its own suite certificate on the management listener, for the group and the group's instance id, and takes a call only from the console (with its token) or from another service the trust policy lets in ([docs/suite-trust.md](../docs/suite-trust.md)). `server id` prints the instance id a console lists the gateway under; it is kept in the group's state, so every instance of the group shares it ([docs/configuration.md](../docs/configuration.md#the-gateway)). `--repo` names the data directory.
* **Joining the console**: `dbdatakit-gateway pair --host <console address> --token <token> --suite-root sha256:<hex> [--name <name>] [--repo <data directory>] [--no-restart]` is the command `sudo dbdatakit console setup invite gateway` prints, and you type it on a Gateway run from a checkout. It writes `join-request.yaml` into the data directory and says to start the gateway with `server run`; the gateway joins the console at its start, after its listeners are up. The console calls the gateway back on the management listener and pins its certificate there, so the management API must be on; a refused join stops the start, and the startup-failure file says what the console answered.
* **Calls** carry the console's short-lived signed token (`X-DbData-Token`), and each call needs a role: `GET /api/v1/about` (viewer), `GET /api/v1/config` (admin: every effective setting with the file and line, environment variable or default it came from, secrets masked, and what the validator says) and `GET /api/v1/state` (viewer: the engine, the connection with secrets masked, the modules' versions in the registry against this binary, the migrations pending, where each setting came from and the other live instances) and `GET`/`POST /api/v1/state/maintenance` (viewer reads, admin sets `{"enabled": true, "reason": "..."}`: the server answers 503 with `Retry-After` and the reason to everything but these calls, the health endpoints and an administrator, and reports `idle` when what was in flight has finished; audited as `state.maintenance`, refusals too; nothing is persisted, a restart leaves maintenance). See `Shared/src/DbDataKit.State.Api/README.md`. `POST /api/v1/config/validate` (admin: `{"files": {"connections/erp.yaml": "..."}}` says whether the configuration would be valid with those files in place of the current ones; nothing is written). No answer contains a secret: a test writes a marker into every place a secret can be set and looks for it in every answer.
* **Data sources** (admin): `GET /api/v1/data-sources` lists the files of `connections/` with their version (a hash of the text), `GET .../{name}` reads one, `PUT .../{name}` with `{"text": "schema: connection/1 ...", "expected_version": "<hash>" or null to create}` writes one, `DELETE .../{name}?expected_version=<hash>` removes one, `POST .../{name}/test` connects and runs `SELECT 1`. A write is validated with the rest of the configuration as it would be once written, and refused with the diagnostics (nothing is written) if that would make it invalid; a write based on a version that is not the current one is a 409 with the current version; a write is applied at once (no restart: the next query uses it), recorded with the person who made it for the console's configuration history, and noted in the management audit (who, which console, what, the outcome; never content), which is in the state database. A failed test answers with the failure kind and code, never the driver's text.
* **Adopting a data source** (a person with the admin role): a data source made by hand, or by another client, is handed to a publishing client (the console) with `POST /api/v1/data-sources/{name}/adopt` (`{"client": "<client id>"}`), after which that client changes and removes it like one it made; `GET /api/v1/clients` (admin) lists the server clients that can take one over (id and name); a server client cannot be handed one this way, and a source with `extensions.gateway` is refused (409) unless the body says `"adopt": true` (the next publish by the client replaces the whole file with its definition, the file as it was is recorded first, and the answer lists `replaced_by_next_publish`). **A publishing client adopts a data source made by hand itself** by publishing over it with `"adopt": true` (`PUT /api/v1/data-sources/{name}`, Build's Publish tab): without it the write is a 409 that says so; with it the definition replaces the file, the file as it was is recorded first, and the answer has `adopted`, `changes` (every field the definition added, changed or dropped, by dotted name; connection values are named, not repeated) (a file's `allow_writes` and `allowed_directories` are among the dropped). A data source another client manages is not adopted by anyone. The console's Data sources page and Build's Publish tab have a button for it.
* **Client identities** (admin): `GET /api/v1/identities` shows whether pass-through and Windows sign-in are on and the JWT settings and mappings, as in effect, with `has_signing_key` and never a key. The Gateway has no users of its own: people are the identity home's (see "Authentication"); `users` and `windows_accounts` are in the answer, empty. `PUT /api/v1/auth` (`{"allow_pass_through": false, "expected_version": ...}`) switches pass-through in `gateway/auth.yaml`. Writes are checked, recorded, audited and applied like a data source's. The JWT mappings are changed in `gateway/auth.yaml` for now.
* **What it is doing** (admin): `GET /api/v1/sessions` (who is signed in, how, with which data sources; a session is named by the front of its token's hash, which is not a token) and `DELETE /api/v1/sessions/{id}` end one; `GET /api/v1/queries` lists the running statements (user, data source, kind, how long, and the text when `Gateway:LogSql` is on, cut to 500 characters) and `POST /api/v1/queries/{id}/cancel` cancels one, which ends it for its client as `Cancelled`; `GET /api/v1/limits` reports each data source's limits with the slots in use, waiting and refused, the login throttle's settings and who it is holding against, and `DELETE /api/v1/throttle?client=&user=` lets a locked-out client try again. Each of those that changes something is noted in the management audit.
* **The certificate and the failures** (admin): `GET /api/v1/certificate` describes the certificate in use (mode, subject, thumbprint, validity, days left, the names it is good for, whether it is due for renewal; never its key). The Gateway renews its own certificate ([docs/install.md](../docs/install.md#renewing-the-services-certificates)); `cert renew` on the machine renews it at once. `GET /api/v1/failures` lists the last 200 database failures the gateway classified, newest first: the kind, the engine's code and the fixed sentence a client was told, never the driver's text.
* **State database:** a SQL Server or PostgreSQL database, named by the `state:` section of `server.yaml` or by the variables below. A Gateway with no database named, or with SQLite named, does not start and names the setting to change. It is the section every DbData product reads (plan 29b C07): `state: {engine: postgres, connection: "Host=db;Database=dbdatagateway_state;Username=gateway;Password=secret:state-db", namespaces: {default: {schema: dbdatakit-gateway}}, retention: {days: 30}}` (`engine` is `sqlserver` or `postgres`; the password is a secret reference, resolved when the server starts; `registry`, `namespaces` and `retention` are optional). A setting that is not one is refused with the file and line and the nearest setting that is. The gateway's other layers still apply, in the order they always did: the file, then `DBDATAKIT_STATE_GATEWAY_ENGINE` and `DBDATAKIT_STATE_GATEWAY_CONNECTION` (or the install-wide `DBDATAKIT_STATE_ENGINE` and `DBDATAKIT_STATE_CONNECTION`), then the `DBDATAKIT_` and plain `Gateway__State__...` variables, then `--Gateway:State:Engine=` on the command line. The gateway needs a database of its own; a console on the same server uses another. A change needs a restart, and changing the engine starts an empty store. `sudo dbdatakit gateway state init --topology service|group|install` (the shared verb, see `DbDataKit.State.Cli`) writes the `state:` section of `server.yaml` (in the `config` folder of the data directory) and prints or, with `--admin-connection` and `--apply`, runs the schemas and the login's rights for a group or install database. `sudo dbdatakit gateway state show` prints the engine, the connection (the password masked), **where each value came from** (a flag, an environment variable, the file, or the default; `--json` has it as `sources`), where each module's tables are, each module's version in the registry and what is pending, and creates nothing; `sudo dbdatakit gateway state test` connects and checks the registry, the rights, the engine version and a schema clash, and stops at the first failure with one sentence naming the fix (exit codes 10 to 18, one per kind); `sudo dbdatakit gateway state grants [--login <role>]` prints the `GRANT` statements for the login the gateway runs as (`dbdatakit_gateway_<group>` when none is named) (`--migrate` for the one that upgrades the database). To change the engine and keep the state (the group's sessions, published definitions, notifications), use the console's **Servers > State** Move wizard (the console's [README](../DbDataKit/README.md), "State databases and moving a server's state"): it puts the gateway into maintenance and the gateway runs the move in its own process, so it need not be stopped. In a group, stop the other instances first: the wizard moves only the instance it runs on, and the others would keep writing to the old database. The command line needs every instance stopped, and the host service runs a command only in a running container, so it runs on a Gateway run from a checkout: `dbdatakit-gateway state move --to-engine <engine> --to-connection <string>` (it exports, imports into the empty target, verifies and then writes the `state:` section of `server.yaml`), or in steps `dbdatakit-gateway state export --to <directory> [--include-secrets-check] [--repo <data directory>]`, set the new engine, and `dbdatakit-gateway state import --from <directory>` against the empty new database. `sudo dbdatakit gateway state verify --snapshot <directory>` checks a snapshot against its manifest, reading the folder inside the container; with `--db` it compares the database with the snapshot, which is exact only while no instance writes (`--other-engine`/`--other-connection` compare two databases, the connection with secret references only). The group's secrets stay encrypted in the snapshot; the key (`dbdatakit:gateway:state:session-key`) is in each instance's secret store and is not part of it.
* **A group of instances** (plan 20 O02): instances that share a SQL Server or PostgreSQL state are one group. A client's session is in the state, so any instance serves it (only the hash of its token is kept, and a pass-through session's database user name and password are encrypted with the group's key); the management audit is there too, one for the group ([docs/configuration.md](../docs/configuration.md#where-each-dbdatakit-service-keeps-its-audit)). The key is the secret `dbdatakit:gateway:state:session-key` in each instance's store. The console that manages the group makes it and hands it to each instance when the instance joins with a token for the group (`docs/install.md`, "Joining the console"), so no key is copied by hand; a Gateway that never joins a console makes its own at its first start. An instance with another key refuses to start and names the secret. A joining instance sends the key it holds and the group's check value, and a join whose key does not match the console's copy fails, naming the group; `sudo dbdatakit console group-key take` repairs a console copy that is lost or wrong by taking the key from an instance that holds it. When every copy is lost, `sudo dbdatakit gateway group-key show` says whether this instance and the group hold a key, and `sudo dbdatakit gateway group-key reset --yes` removes what the lost key protected (clients' secrets, sessions, the identity home's signing keys, the mask key) and the group's check value, so the next join gives the group a new key ([docs/configuration.md](../docs/configuration.md#the-group-keys)).
* **Rolling upgrade of a group** (plan 29b U02, plan 24): every instance writes its software version and the versions of its state modules into its row of the group's state (`serving_instance`), so `sudo dbdatakit gateway state show` and `GET /api/v1/state` list the live instances with their versions. A new release that changes the state's tables migrates the state when its first instance starts, and **refuses to migrate while a live instance runs a version that cannot work with the new tables**, naming that instance (id, host, process, software and module version): the start fails and the old instances go on. The order: if the release notes say the previous version is compatible (the `serving` module declares it; the release that added these columns is), start the new instances one at a time while the old ones run, then stop the old ones; otherwise stop the old instances first (the group is down for the migration), or stop the one the refusal names and start again. An instance whose heartbeat lapsed (30 seconds) never blocks; an old instance that starts after the state was migrated finds the newer module version and refuses to start, naming itself (upgrade it).
* **Formats and generations in the instance row** (plan 24a UC01 and UC05): the same row (`serving_instance`) says which format of each kind of published definition the instance reads (`definition_formats`: `data-source`, `entity-model` and `semantic-model`, each 1 to 2) and the compatibility generation of its binary (`generation`, plan 24 section 2). A publish through the management API of a definition in a format that a live instance of the group does not read (a semantic model whose catalog has a `cache` or `checks` section, a data source with `schema: connection/2`, a model with `schemaVersion: 2`) is refused with `409` naming that instance, its host and software version; an instance that is handed a format it does not read keeps serving what it served and says why in its log. `state show` and `GET /api/v1/state` list each instance's `generation` and mark one more than one generation behind the group's newest (`outside_n_minus_1`).
* **One server to its clients** (plan 20 O04): a group is one server to the console and to Build. Its instance id is in the state, and the first instance to run against the state gives the group its id (the one in its `server.yaml`); an instance whose own `server.yaml` names another id serves as the group and logs it. Each instance holds a suite certificate of its own for the group's id, so the console reaches any of them. On the listeners people reach (Flight SQL and the web), with `tls.mode: selfSigned`, the group presents one certificate: the first instance's, kept in the state encrypted with the group's key; when the console renews it, the instance that makes the next one puts it in the state beside the current one, and after the switch every instance takes it at its next check (every 5 minutes). A certificate from a file or the certificate store is the operator's to give every instance.
* **The `store` module** (plan 20 O08a): list `store` in `modules:` and master data is read and written here (under `/-/store` on the public listener; `store: { listen }` gives it a listener of its own, https with the Gateway's certificate), through the models published to the group (from a store project of the Workspace), straight to the model's tables, so it goes on with that server stopped. The paths: `GET /api/v1/models`, `GET /api/v1/models/<m>/entities/<e>/row?key.<attribute>=<value>` (with `as_of=<time>` the version that held then, `history=true` every version), `.../rows?limit=&offset=`, `POST .../changes` (`{"changes": [...], "description"}`: written at once through every rule, version check and audit row, a refusal a 422 naming each rule broken), and the change requests (`GET .../requests[?state=]`, `.../requests/<id>`, `POST .../requests/<id>/approve|reject`), kept in the group's state so any instance takes, lists and decides them. The callers are the identity home's people and service accounts: a personal access token (`Authorization: Bearer ddk_...`, or as the password of Basic) or an access token the home issued (checked against its signing keys when this instance holds their key). The home's roles on this group's server id decide: viewer reads, author writes, and approving a change request is an author's, or an administrator's when the model asks for its owner; a service account is an agent, whose writes wait for a person unless the model says `approval: {agents: direct}`. The same paths are on the management API under `/api/v1/store/models/...` (with `.../<m>/schema` and `.../<m>/instances`, the default copy only), for the console's screens through its relay (plan 33 SC24): the caller is the person the console's token names, with the roles that token carries on this server, and the rules are the module's (`GatewayStoreManagement`).
* **Apps** (plan 26, AP26): the console, as a person with the publisher role, publishes apps with `PUT /api/v1/apps/<name>` (`{"manifest": "<app.yaml>", "files": {"<path>": "<base64>"}, "note": "..."}`, the same strict checks and trusted-app gate as `apps publish`), moves the served version with `POST /api/v1/apps/<name>/rollback`, makes instances with `PUT /api/v1/app-instances/<name>` and lists with `GET /api/v1/apps`; `POST /api/v1/app-approvals` approves exact bytes and needs the approver role. For the console's Apps screen (AP24a) the reads are open to a viewer (or publisher): `GET /api/v1/apps/<name>` (versions, the approval standing for each, and what each version's manifest declares it can reach), `GET /api/v1/app-instances` (the version each runs, pinned or following; its address on the apps host), `GET /api/v1/app-navigation`, `GET /api/v1/app-approvals`, each with `caller` (`can_publish`, `can_approve`, `you`); `DELETE /api/v1/apps/<name>` and `DELETE /api/v1/app-instances/<name>` stop serving one (publisher or admin; the store's refusal is a `409` with its message); `POST /api/v1/app-approvals/<id>/revoke` (`{"by": "<a home user who holds the Approver role>"}`) needs the approver role like approving does. The console's editors (plan 33, UE01 to UE03) add `POST /api/v1/apps/check` (the body of a publish; says what a publish would meet, the version it would be, the content hash and whether an approval stands, and stores nothing), `PUT /api/v1/app-navigation/<name>` (`{"title", "entries": [{"instance", "label", "icon"}], "rename_from"}`: make, reorder or rename a navigation set; the store refuses an unknown or repeated member in its words, `400`) and `DELETE /api/v1/app-navigation/<name>` (`404` when it is not served), all for the publisher or admin. Every change is in the audit (`app remove`, `app instance-remove`, `app approval-revoke`, `app nav-save`, `app nav-remove`). The author recorded is the person the console's token names. A Gateway on another machine is reached through the console, never the command line: the `apps` verbs act on the state of the Gateway whose data directory they are given, and take no `--to` (exit code 2, with their usage).
* **Names for app instances**: an instance answers at the root of a host name bound to it in `gateway/host-bindings.yaml` of the configuration folder (the Host names part of the instance editor on the Apps screen, or `PUT /api/v1/host-bindings`; docs/apps.md, "Host bindings"). A bound name is on the group's host-name list or under a wildcard entry of it (`docs/serving-layer.md`, "Host names"), which gives its certificate. `apps: { addresses: [203.0.113.10] }` lists the addresses a name of the list may resolve to besides this machine's, and `public: { trustedProxies: [10.0.0.0/8] }` the proxies whose forwarded headers the public listener believes (`docs/serving-layer.md`, "Behind a proxy or load balancer").
* **The `mcp` module** (plan 20 O12, `docs/serving-layer.md`, "The mcp module"): list `mcp` in `modules:` and agents reach the group over MCP (streamable HTTP, `POST /-/mcp` on the public listener; `mcp: { listen, approvalMinutes }`, 60 minutes by default, `listen` for a listener of its own, where the endpoint is `/mcp`, https with the Gateway's certificate) with a token of the identity home: for an agent, a token issued to an MCP client the person registered on the console's Agents page (`docs/agent-tools.md`, "MCP clients"). No command line serves MCP: `sudo dbdatakit gateway ui mcp` is refused with a message that says to connect the agent here instead. Each tool is one of the Gateway's operations, under the operation's own tool name. Reads (`semantic_model_list`, `semantic_model_describe`, `semantic_model_query`, `view_list`, `view_validate`, `entity_model_list`, `entity_model_describe`, `entity_row_list`) run at once as the caller. A change (`entity_row_write`, `dashboard_draft`, `report_draft`, `layout_add`, `view_pin`) does not run: it is recorded as an approval request in the group's state (the `agents` module's approval store) and the agent gets `pending approval <id>`. A person who signed in (not with a personal access token) with the approver or admin role (not the requester) lists them with `GET /api/v1/mcp/approvals` and answers with `POST /api/v1/mcp/approvals/<id>/approve` or `/deny`; approving runs the change once, as the requester. The console's Approvals page answers them through its relay as the person signed in there; a call the console makes for an agent is refused. A request nobody answers within `approvalMinutes` expires and never runs. The module is a line named `mcp` on `/health`. <!-- retired-name-ok -->
* **The `feeds` module** (plan 14a SL31, was J28; route R2 of `docs/bi-tools-on-semantic-models.md`): list `feeds` in `modules:` and the public listener answers `GET` or `POST /-/feeds/api/v1/queries/<model>/<name>` (`rest: { listen, defaultLimit, maxRows }`; `listen` gives the module a listener of its own, where the paths have no `/-/feeds` prefix, https with the Gateway's certificate) (a saved query of the model, or the caller's own; the parameters are the query string's names, a name given twice is a list, or `{"parameters": {...}}` in a POST body; a value is typed by the query's definition, a number or a boolean when it reads as one and there is none) and `POST /-/feeds/api/v1/query` (`{model, sql | request, parameters?, limit?}`). The answer is JSON (the REST shape every semantic route has: `status`, `columns`, `rows`, `warnings`, `request_hash`, plus `truncated`), CSV (`?format=csv` or `Accept: text/csv`: RFC 4180 with a header row, what SSRS and Power BI read) or an Arrow IPC stream (`?format=arrow`, `application/vnd.apache.arrow.stream`, the engine's `qis.*` metadata in the schema); `X-Row-Count`, `X-Truncated` and `X-Request-Hash` say what was returned. Paging is `limit` only (at most `maxRows`, `defaultLimit` when absent; an answer longer than the limit is cut and says `truncated`). The caller is the identity home's person behind a personal access token or an access token the home issued for the Gateway (`Authorization: Bearer`), or a user name with a personal access token as the password (`Basic`, a report server's data source); an app's token, a console's token and anything else are refused with 401. The statement runs through the same semantic module as Flight SQL, so the data source groups, the limits and the run record (`GET /api/v1/my/runs`) are the other protocols'; an unsupported request answers 422 with its reason. Every call is audited as `feed.run` (who, the model and query, the outcome and the names of the parameters, never a value). A saved query served as a feed states its own `LIMIT` (the engine refuses a query without one, `limit_missing`; the saved-query form of a request has no clause to add one to); the call's `limit` cuts it shorter. With `feeds` not listed nothing listens. Not built: XML output, conditional requests (ETag) and the apps' narrowed tokens (an app calls the semantic module through the apps host).
* **The `views` module** (plan 32 DBR11b): list `views` in `modules:` and the dashboards and reports published to the group are read and rendered here (`views: { listen, cacheSeconds, maxExportRows, frameOrigins }`, under `/-/views` on the public listener, `listen` for a listener of its own, https with the Gateway's certificate), as the identity home's people: `GET /api/v1/pages` (what the caller may open, each with its `kind`; `?kind=dashboard` or `report` narrows it), `GET .../<name>` (the file as published, the document, its layouts, the registry's version), `POST .../<name>/render` (`{parameters, layout, only, viewport, medium}` gives the rendered widgets), `GET .../<name>/export?format=pdf&layout=&p.name=` (a PDF drawn by the pinned Chromium, as that person; off, with a 501 naming the setting, unless `views: {export: {mode: pinned|system, pageAssets: <folder with print.js and print.css>, ...}}` is set; plan 32 DBR15, `docs/views.md` Serving) and `GET .../<name>/print`, `/health`. The token is a personal access token or an access token the home issued; every widget runs through the serving core **as that person**, so a person whose home groups may not read the data source gets an error entry (`denied`, in words) for each widget that needed it and the others still draw (row-level rules are plan 22's, not built: the access that differs today is the data source's groups). Every call is audited (who, what, version, outcome, the names of the parameters and never a value). The Gateway's one definition follower hands the module each served version, so a publish through any instance is served by all, and a version this instance cannot load keeps the one before and shows as **degraded** in the readiness component `views`. The same routes answer a console on the management API (`/relay/<gateway>/api/v1/pages...` from the console, as the person the console vouches for: a person who signs in through the identity home is that home user), plus `POST /api/v1/views/preview` (the live preview of an unsaved draft, DBR28b: in process, as that person, the viewer role, refusing what a publish would refuse, audited as `page.preview`), `GET /api/v1/views/status` (`{enabled, state, detail, address, pages}`, `enabled: false` when the module is off) and `PUT /api/v1/pages/<name>` (`{text, expected_version?, note?}`; the author, publisher or administrator role) which publish. A document depends on the **semantic models published to the group** (by `dbdatabuild`, or `PUT /api/v1/semantic-models/<name>`; a model set up in `server.yaml` is not a published definition and cannot be depended on), pinned to the version the channel serves when it is published; the registry checks it (the loader, then the engine's validator over each model version, the saved queries and control attributes) and refuses a stale `expected_version` (409), a model it has no version of (`DBD-VIEW-060`) or a field the model lacks, naming it, and stores nothing. `dbdatakit-gateway views publish --file <document> [--name <name>] [--expected <version>]` does the same from the command line on the data directory (with the server stopped or running, and with the module on or off), `views list` shows what is served. An app's narrowed token reaches the module through the apps host in process (`ViewsApi` with a `ViewsAppScope`): not wired yet. **Scheduled delivery** (plan 32 DBR18): the Gateway composes and runs the `views-export` task in process (`GatewaySubscriptions`, every minute; the state modules `delivery` and `runs` joined the Gateway's, install scope), drawing each due subscription as its subscriber through this module and handing the file to the delivery outbox; it claims nothing unless the instance can export (`views.export`) and delivery channels are registered, and a Gateway has no channels of its own yet, so it is idle in a real install (`docs/views.md`, Scheduled and subscribed delivery). **A person's own dashboards and reports** (plan 32 DBR12) are on the same module: `GET /api/v1/my/views` and `/api/v1/my/pages/<name>` (open, save with `expected_version`, delete, render, history, restore, shares, promote), kept in the state module `user_views` (it joins the Gateway's modules; the migration runs at the first start), owned by the home user's id, shared to a person, a home group or everyone, and resolved as whoever opens them (their rows); audited as `page.my.*`. See `docs/views.md`.
* **Master data models** (plan 20 O10): a publishing client (the console deploying a Store project's build, through the shared route `PUT /api/v1/definitions/entity-model/<name>`) publishes models to the group; the per-kind route is `PUT /api/v1/entity-models/<name>` (`{"model": "<model/1 yaml>", "data_source": "<name>", "expected_version": <n>}`): refused unless the model loads, has the call's name, and its data source is one of this server's (for a publishing client, one it made); `GET` lists them (with `served_version`, `failed_version` and `failure` for the instance asked) and reads one, `DELETE` stops serving it. Each is the definition `entity-model/<name>`, which every instance loads, keeping the last version it could; the store module (O08) reads and writes through it.
* **The catalog of a data source** (plan 33 SC20j, D20): `POST /api/v1/data-sources/<name>/schema` answers the tables and views of the data source with their columns (name, type text, nullable, key) read with the Gateway's own login (`{"data_source", "engine", "generated_at", "tables": [{"schema", "name", "kind", "columns": [{"name", "type", "nullable", "key"}]}], "truncated"}`), for a Workspace that holds no login and writes the answer into a draft as `catalog-cache.yaml`. It is the shape only: no row, no login and no address is read or answered, and the system schemas are left out. An administrator reads any data source; a publishing client the ones it made, and one made by hand only when the body says `{"adopt": "<name>"}` (the refusal without it carries `adopt: {data_source, made_by}`; the adoption is recorded as below, kind `schema-read`); another client's data source never. The audit has `data-source schema` (read, refused, failed). A catalog that cannot be read is a 502 naming the type of the failure, never the driver's text.
* **A model on a data source made by hand** (plan 33 SC21f): a publishing client may put an entity model (`PUT /api/v1/entity-models/<name>`) or a semantic model (`PUT /api/v1/semantic-models/<name>`) only on data sources it made itself, unless the request carries `"adopt": "<data source>"` (a semantic model: a name or a list of names) naming a data source that was made by hand or by an administrator. The refusal without it names the data source and says how (`adopt` in the answer: `data_source`, `made_by`), which is what the Workspace's publish form asks the person about. A data source another client made is never taken this way (an administrator hands it over, above). An adoption is recorded when the publish succeeds: in the audit (`data-source adopt`: the client, the person it vouched for and the model) and in the data source's metadata, `adoptions/<name>.json` of the configuration folder, which an administrator's read of the data source (`GET /api/v1/data-sources/<name>`) lists as `adoptions` (client, person, time, model). The data source's file is not changed by it.
* **Slots of a model** (plan 33 SW01, plan 30 PB02): through the shared publish API (`PUT /api/v1/definitions/semantic-model|entity-model/<name>`) a model names the data sources it needs in its manifest (`slots`, each a data source the version uses). A version that names a slot is refused, naming it (`409`, code `unboundslot`), until the channel binds it (`PUT /api/v1/bindings/<channel>/<kind>/<name>`, `{"slots": {"<data source>": "<data source>"}}`: a slot is bound to the data source of the same name). A publishing client binds only the data sources it made; a data source made by hand or by an administrator is bound by an administrator, once, and that binding (who and when are recorded; audit `definition.bind`) takes the place of the per-publish `adopt` above: a publish over it needs no confirmation (audit `data-source use`, and the data source's `adoptions` list it with the kind marked `(slot)`). Nobody binds a data source another client made (an administrator hands it over first: `POST /api/v1/definitions/data-source/<name>/adopt`, `{"client": "<id>"}`, the same call as `POST /api/v1/data-sources/<name>/adopt`). A caller that only publishes lists the names it owns and no others (`GET /api/v1/definitions/<kind>`).
* **The secrets of a data source are slots** (plan 30 PB02, owner decision of 2026-11-16): every secret reference a data source's file names (`connection_string_secret`, a login's `password_secret`, `connection_string_secret` and `token_secret`, and a credential key of `connection_string` whose value is a reference) is a slot of the data source, whoever made it: by hand, through `PUT /api/v1/data-sources/<name>` or through the shared route. The slot is named by the secret: `dbdatakit:gateway:managed-build-1:sales_conn` for `secret:dbdatakit:gateway:managed-build-1:sales_conn`, `env:ERP_PW` and `file:/run/x` as written, and `dpapi:<16 hex digits of the blob's SHA-256>` for an inline DPAPI value. Each channel binds each slot to the secret of the same name (`PUT /api/v1/bindings/<channel>/data-source/<name>`, `{"slots": {"<slot>": "<slot>"}}`; a binding names a secret, never a value, and another name is refused: mapping a slot to a differently named secret is not built), and a version is refused while its channel has no binding for a slot (`409`, code `unboundslot`): a publish through either route, a promotion, a `switch` or an `activate` (a `rollback` is not checked, as for a model). The refusal names the data source, the slot, the channel and how to bind it; the per-kind route's answer also carries `slots` (each with its path in the file and whether the Gateway holds the secret) and `bind` (the call). A slot is never inherited from production: each channel binds its own. Who binds: an administrator any secret, a publishing client only the secrets it stored itself (`PUT /api/v1/secrets/<name>` keeps them under `dbdatakit:gateway:managed-<client>:`, its owner rules unchanged); the Gateway must hold the secret (its store or the group's, a variable of its environment, a file it reads; an inline DPAPI value carries itself and is not checked). The value is still pushed with `PUT /api/v1/secrets/<name>`. There is no migration and no exemption: a data source already served keeps serving (a file made by hand on disk is read as it always was, and removing a binding stops nothing), and its next change through the Gateway is refused until its secrets are bound. The data source's read (`GET /api/v1/data-sources/<name>`) carries `secret_slots` (each slot with its path, production's binding, who bound it and when, and whether the Gateway holds it), and the data source screen's **Secret slots** box shows them and lets an administrator bind and remove them (a refused save shows the slots it named). The Workspace binds the slots of a data source document it publishes when the secret is its own, and says otherwise that an administrator binds it.
* **What its clients publish** (plan 20 O04b): a data source a publishing client (the console) makes through any instance of a group is the group's: kept in the state as a published definition, served by every instance, and written by each one to `group/connections/` of its data directory, which the configuration reads after `connections/` (a hand-made data source of the same name wins, and one made by hand stays the instance's own file and history). The secrets such a client keeps on the group (`PUT /api/v1/secrets`, its read login) are kept in the state too, encrypted with the group's key, so every instance can connect; an operator's secrets stay in each instance's store. `GET /api/v1/data-sources` marks the group's with `"group": true`. **The serving policy is the published definition's too**: the connection file's `extensions.gateway` (`pass_through`, `classifier`, `metadata`, `default`, the limits, `batch_size`, `compression`) is sent with the data source and a republish replaces it whole, no merge, `allow_writes` and `allowed_directories` are not part of a definition (refused). `GET /api/v1/data-sources` and the data source screen show it (`policy: {origin, fields, blocked}`, read-only). **The Publisher role is therefore high-trust**: a client that holds it chooses the serving policy of the data sources it publishes (pass-through login, limits, classifier mode, batch size, compression), everything but those two fields, which a definition cannot carry; give a person the publisher role only when they may be trusted with that. A Gateway-side ceiling per client is a later option, not built. **Who may read it is the published definition's `grants` section** (plan 22a GP03, owner decision of 2026-11-08; `schema: connection/2`, written in a Build project's connection file): `grants: {groups: [finance]}` or `grants: {everyone: true}`. A republish replaces the whole file, so it replaces the grants: groups removed from the list lose access at once, groups added gain it, a publish with no change leaves access as it was, and a publish with no `grants` closes the data source to home users. The Gateway has no grants of its own to add and does not restrict the definition's (it still refuses a caller who is not signed in or not in a granted group); the data source screen and `GET /api/v1/data-sources` show them (`grants: {groups, everyone, source}`) and change nothing: 'Granted by the published definition; change them in the project and publish again'. A publishing client still may not send `extensions.gateway`, and a file that has `grants` and `extensions.gateway.groups` or `everyone` is refused (`grants` is the one place). A Gateway that rejects a publish contradicting its own settings is a possible later feature, not built. With the semantic models (O03), a package a publisher deploys once through one instance is served by all of them, and by one started later with the publisher stopped.
* **Notifications** (viewer): the gateway tells its notification feed (in its state database) when a client is locked out after failed logins (`LoginLockedOut`: the user and the client address), when a statement is refused on a read-only data source (`StatementRefused`: the user, the data source and the rule, never the statement), and when a data source turns a caller away because every slot is in use (`LimitReached`). The same kind about the same subject is told once per ten minutes. `GET /api/v1/notifications?since_id=N` returns what is newer than the id a console holds.
* **The overview** (`GET /api/v1/overview`, viewer: version, instance, uptime, the addresses Flight SQL listens on (`flightsql.listen`, a list), counts of data sources, users, sessions, running queries, clients locked out, failures in the last hour).
* **The local copy** (admin; the console calls these as itself, they are not relayed for a person): `GET /api/v1/config/copy` gives the commit the Gateway holds, the digest of its files as they are, the changes recorded since and the files themselves. `PUT /api/v1/config/copy` (`{"commit", "digest", "basis", "files"}`) replaces the folder with the console's copy of its configuration folder: the Gateway loads the files as it would at start and refuses them (422, naming the file and line) if it could not run from them, refuses a `basis` that is not the digest of its files now (409: a change came in between), then writes them, reloads and audits `config.copy.apply`. `PUT` with `{"problem": "..."}` and no files records why the console holds the Gateway back (a conflict, a secret's value): the read gives it as `problem`, and the Gateway logs it, until the next copy the console sends clears it. In a group the read also lists every gateway's commit (`instances`). `.config-copy.json` and any other name starting with a dot are never part of the copy. A `config` folder with a `.git` folder of an earlier release stops the start, naming it; delete it and start again.
* **The local channel** (`management.localChannel: true`) answers the command line on this machine over a named pipe (Windows; SYSTEM and Administrators) or a Unix socket (the service's account), as an administrator, with messages `{"method":"GET","path":"/api/v1/config"}`.

### Modules

A gateway serves **modules** (plan 20, O01), listed in `server.yaml` as `modules: [flightsql, apps]`. `flightsql` (Arrow Flight SQL, the default), `apps`, `store` and `views` exist so far. The identity home (below) is on in every Gateway that serves https, whether or not `modules` lists `identity`; a name that is not a module is refused, naming `Modules` and the known ones. An instance without `flightsql` opens no Flight port. `apps` (plan 26, AP05) serves the app instances published in the Gateway's state at `https://<host>:<port>/-/apps/<instance>/` (the public listener's port, https only; with a `listen` of its own the module serves `/apps/<instance>/` on that port): the entry document with a base path, the bundle's files, and on every answer the `Content-Security-Policy` of the instance's approved egress, with the `sandbox` directive for a sandboxed app. A person signs in through the identity home (`Apps.Home`: the client registered there with `identity client-add`, redirect URI `<public url>/-/apps/-/callback`; the home defaults to this instance's own) and needs a role on `app:<instance>` for the page at `/-/apps/<instance>/`, which frames the app's bundle (`/-/apps/<instance>/_app/`) with the `sandbox` attribute. The host asks the home again with the person's refresh token once its last answer is `Apps.RolesRefreshSeconds` old (300 by default), so a role taken away at the home stops working here within that time, and a person the home disabled is signed out; if the home cannot be reached the last answer stands and the host tries again after 30 seconds. The bundle itself is not behind the sign-in (the sandboxed frame sends no cookie); it is published code, and data needs a token. An app reads and writes master data through the host (`/-/apps/<instance>/api/v1/data/models/<model>/entities/<entity>/row|rows` and `.../changes`, with the token the shell hands it): the host answers from the models published to the group (plan 20 O08c), in its own process, as the person with the roles the home gave them on the instance and only for the entities the manifest's `models` list (read, or read and write), with every rule of the model; it needs no `store` module listener, and an instance bound to a copy other than `default` is refused until the group serves copies. The path with a store's id is a 410 naming the one to use. Publish an app with `dbdatakit-gateway apps publish --dir <folder>` (the folder holds `app.yaml`, the manifest, and the files the host serves; each run is a new version) and serve it with `apps instance-save --name <instance> --app <app> [--pin <version>] [--setting k=v] [--bind model=storeInstance]` (`instance-list` shows them; the host serves a saved instance at once);. `apps nav-save --name <set> --title <text> --item <instance[=label]>,...` makes a navigation set (`nav-list` shows them): the shell's header shows, in every member instance, a menu of the members the signed-in person holds a role on, and the app's route (`postMessage` `route`) is kept in the address so the back button and a pasted link work; an app whose manifest says `chrome: none` gets no header. An app that declares `storage: {user: true, instance: true, quota_mb: 10}` in its manifest keeps small JSON values (a person's own, and the instance's) in the group's state through the shell's `postMessage` bridge, because a sandboxed document has no browser storage: 256 KB a value, 128 characters a key, the quota for the instance. Later modules (`store`, `rest`, ...) are listed the same way.

### The identity home

Every Gateway that serves https serves its group's **identity home**: who people are and what they may do, for a console that signs people in through it and for the group's apps, so people sign in without reaching the private console. It is the shared
`DbDataKit.Identity` home; a Gateway with `tls.mode: none` does not serve it. `identity:` in `server.yaml` sets where the home listens:

* **Its listener:** the public listener (`public.listen`, every address, a free port of the block unless one is written), or https on `identity.listen` when that is set; HTTP/1.1 and HTTP/2 for browsers, with the gateway's certificate; never the Flight or management port (the
  home's paths are a 404 there). TLS is required (a passkey needs a secure origin).
* **Its address:** the sign-in host of the group's host-name list is the name consoles, apps and browsers reach it at (a balancer's name for a group of gateways); the list's `publicPort`, or the port of
  `identity.listen` or the public listener's, is its port (`docs/serving-layer.md`, "Host names"). It is the token issuer and the origin passkeys are bound to, so it must not change once people have signed in.
  With no sign-in host marked, it is `https://localhost:<port>`.
* **What it serves:** OpenID Connect discovery (`<issuer>/.well-known/openid-configuration`, the issuer being the public address with the home's path, `https://gateway:7820/-/identity`), the provider (`/-/identity/authorize`, `token`, `userinfo`, `jwks`, `end-session`; authorization code with PKCE), the passkey
  sign-in page (`/-/identity/sign-in`), the invitation page (`/-/identity/invite#<code>`) and the sign-in API (`/-/identity/api/v1/...`). A home with a `listen` of its own has no path: its pages and provider are under `/identity` there and its API at `/api/...`.
* **How people arrive:** by invitation. The home writes no first-run invitation: the console that joined the Gateway invites people for it, or an operator runs `identity invite` here. An account holds no
  role until one is assigned at the home, or its invitation carried one (`--server <id>` or `--app <id>` with `--roles`).
* **Administration, at the command line** (the server may be running or not; `--repo` names the data directory): `sudo dbdatakit gateway identity invite --email <address> [(--server <id> | --app <id>) --roles <roles>]`
  (or `--user <id>` for another way in to an existing account), `identity user-list`,
  `identity client-add --name <name> --redirect <uri>` (a console or an app that signs people in through the home; the secret is shown once), `identity client-list`,
  `identity client-redirect-add --client <id> --redirect <uri>` (more return addresses for a client that is registered),
  `identity assign --user <id> (--server <id> [--project <name>] | --app <id>) --roles <roles|none>` and `identity map-group --source entra|windows --group <group> ... --roles <roles|none>`.
* **Personal access tokens and service accounts**: a person makes, lists and revokes their own tokens at the home, signed in (`/api/access-tokens`), and uses the token as the password, with their
  address as the user name, wherever a client can send only a user name and password. A token lasts 90 days unless asked otherwise, at most `identity.accessTokenMaxDays` (365 unless lowered); it is shown
  once and kept only as a hash. For unattended work, `identity service-account-add --name <name>`, then `identity assign --user <its id> ...` and `identity token-create --account <name> --name <name>
  [--days <n> | --no-expiry]` (the account's name is the user name). `identity token-list [--user <id>]` and `identity token-revoke --id <id>` see and revoke anyone's; `identity service-account-list` and
  `identity service-account-remove --name <name>` (its tokens are revoked).
* **A console signs people in through it** once the Gateway joins the console: the console registers itself at the home and offers **Sign in with the identity home**, with nothing set up by hand
  ([How a console signs people in](../Shared/src/DbDataKit.Identity/README.md#how-a-console-signs-people-in)). `GET /api/v1/identity/home` on the management API answers the home's issuer, port and
  certificate fingerprint for the console's `admin` token.
* **State and keys:** its people, roles, clients and signing keys are in the gateway's state database (`state:`), so gateways that share one are the same home. The signing keys are protected with the group's key
  `dbdatakit:gateway:state:session-key`, which the console hands every gateway of the group when it joins, so nothing is copied between gateways by hand. A gateway
  whose key cannot read the signing keys in the state refuses to start and names the secret. A backup of the home is the state database and that secret.
* **Signing in through Entra ID**: register an app for the home in the tenant, with the redirect URI `<issuer>/upstream/entra/callback` (`https://gateway:7820/-/identity/upstream/entra/callback`; a home with a `listen` of
  its own has `<its address>/identity/upstream/entra/callback`), a client secret, and the `groups` claim in its id token; put the secret in a vault, then
  `identity: { entra: { authority: https://login.microsoftonline.com/<tenant id>/v2.0, clientId: <app id>, clientSecret: vault:corp/identity/entra#client-secret } }` (`corp` is a vault connection in `vaults/` of the data
  directory, `docs/vaults.md`; the Gateway reads vault connections from that folder only, so in a group put the file on every instance). `clientSecret` is a `vault:` reference and nothing else: a `secret:`, `env:` or `file:` reference or the secret itself stops the start, naming the file and the setting. The Gateway reads the
  secret when somebody signs in, so a rotated secret is taken up without a restart. When the vault is not reached, or answers 5xx or 429, the Gateway uses the last value it read, for up to 24 hours
  ([When the vault does not answer](../docs/vaults.md#when-the-vault-does-not-answer)). With no such value, or when the vault refuses the read, the sign-in is refused and the Gateway's log says why. The sign-in page offers **Sign in with Microsoft Entra ID**; the person is the home's user found by their Entra id (or, with `trustEmail: true` for a
  tenant whose addresses its administrators set, by their address), and the groups their token carries get what `identity map-group --source entra` maps them to, again at every sign-in. A sign-in the tenant
  refuses, or whose token does not check out, signs nobody in and the page says why.
* **Signing in with Windows**: `identity: { windows: { enabled: true } }` adds **Sign in with Windows** (Negotiate). On a Windows host the account's SID is the credential, its user principal name the
  account key, and its group SIDs and `DOMAIN\group` names what `identity map-group --source windows` matches. On Linux it takes the ticket with one of the Gateway's Kerberos accounts and reads the person's SID and groups from the domain over LDAP: `identity: { windows: { enabled: true, kerberosAccount: web, ldap: [dc1.corp.example.com] } }` (`docs/kerberos.md`, "Windows sign-in on Linux"); the SID is the credential there too.
* **From a console**: with `management:` on too, the console's Gateway screens have an **Identity home** item: **Signing in from outside** (Windows with its Kerberos account and domain controllers, and Entra ID with its tenant, app id and secret reference), people, role assignments, group mappings, groups, consoles and apps, service accounts and tokens, through the management API's `/api/v1/identity/...` (the admin role; a Gateway that serves no https has no home and answers 404). Each call runs one of the identity home's operations, which records each change and each refusal in the Gateway's audit (`group.create`, `attribute-mapping.add`, with what it acted on as the target); the console also offers these operations to agents (`docs/agent-tools.md`, "The identity home's tools"). The card **Signing in from outside** writes `identity.windows` and `identity.entra` of `server.yaml` as the **Server settings** screen writes that file (checked, recorded, taken into the console's configuration repository); the Gateway, every instance of a group, reads them when it starts.
* **In a group** (O02b): any gateway of the group serves the home, whichever one a browser or console reaches. What a sign-in holds between two requests (a passkey ceremony's challenge, an Entra sign-in's
  verifier and nonce) is in the state and used once, as are the ids of the management tokens a console sent, so a balancer needs no sticky sessions. The group's host-name list is a file of the group's configuration folder in the console's configuration repository, which the console sends to every gateway, so every gateway has the same sign-in host; join every gateway to the group from the
  console (`sudo dbdatakit console setup invite gateway --group <group>`), which hands each the group's key `dbdatakit:gateway:state:session-key` and, for the console to see one server, the group's instance id. **Windows sign-in with NTLM**
  takes several requests on one connection: a balancer must keep a connection on one gateway (any layer-4 balancer does), or use Kerberos, which takes one.

### Validation, schema version and the config commands

The configuration is the files above, with the same environment and command line overrides as before. It is read through the shared `DbDataKit.Config` strict binder, so a typo is no longer ignored:

* **Strict at startup.** An unknown key (`Gateway:FlightSql:Listen:Prot`), a value of the wrong type, a number out of range, a
  user that names an undefined data source, `Tls.Mode` `File` without `CertificatePath`, `PassThrough` on DuckDB, an unknown provider, a duplicate or empty user name, a codec the
  compression mode does not support, JWT without `Audience`, ... all stop the service before it listens. Every problem is
  listed once with its key path in environment-variable form, where it came from (file with line and column, `env:NAME`,
  `cli:args`) and, for unknown keys, a "did you mean" suggestion. Secret values are never printed.
  The process exits with **code 2** (the same code as a command line usage error); scripts and service managers can rely on it.
* **Case-insensitive, unchanged keys.** Keys are matched ignoring case, exactly as before, so every existing file and
  override (`DBDATAKIT_Gateway__FlightSql__Listen`, `Gateway__Tls__Mode`, `--Gateway:FlightSql:Listen=https://0.0.0.0:9000`) keeps working, booleans may
  still be written `True`. The example and the starter file are checked by the test suite.
* **Reloads keep the last good configuration.** An edit of a configuration file that is invalid (syntax error, unknown key,
  failed validation) is rejected with an error in the log naming the problems, and the running service keeps using the last
  good configuration; it never crashes on a bad edit. A later valid edit is picked up.
* **Forward compatibility, explicitly.** `allowUnknownKeys: true` (or `--allow-unknown-keys` for `config check`) turns
  unknown keys into warnings, for example while rolling a file back to an older release. The default is strict.
* **`SchemaVersion`** (optional, inside `Gateway`; absent means the version this release reads, 2). A file with any other
  version stops the start naming the file and the version this release reads: `schemaVersion: 1` in `server.yaml` is refused
  with "`SchemaVersion` is 1 in '.../config/server.yaml', and this version of DbDataGateway reads version 2 only", and a newer
  version with an upgrade message. Nothing converts an older file: set `schemaVersion: 2`, and set `classifier` on each
  read-only data source that should keep `warn`.

```
DbDataGateway config check [--file path]        validate a config folder (or the path of its server.yaml; default: the installed one); exit 0 valid, 2 invalid
DbDataGateway config show [--origin] [--file p] effective values; --origin adds file:line, env:NAME, cli:args or "default"
```

Without `--file` both commands read the same sources as the service (the settings files, `DBDATAKIT_` environment variables, command
line options); with `--file` only that file (plus `--Gateway:...` options) is read.
`config show` masks secrets: a secret reference (`env:`, `file:`, `secret:`, `dpapi:`) is shown as the reference,
a literal secret (`SigningKey`, `PasswordHash`, a literal `Password=` in a connection string, a literal certificate password)
as `********` or `***`.

### Data sources

Clients never send connection strings. They name a configured data source with the `x-datasource` call header
(optional when the user has a default or exactly one permitted source).

| Provider | Notes |
|---|---|
| `sqlserver` | Microsoft.Data.SqlClient |
| `duckdb` | DuckDB.NET (handy for local testing) |
| `flightsql` | Another Arrow Flight SQL server, through the shared `DbDataKit.Connections.FlightSql` client; read only. The connection string is `grpc://host:port;user=...;password=...` or `grpc+tls://host:port;token=...` (see below) |
| `postgres` | Npgsql. Takes a `Host=...;Database=...` connection string (`address:` is SQL Server only); can pass the caller's credentials through |
| `odbc` | System.Data.Odbc, with the 64-bit drivers installed beside the Gateway |

Connections are made by the shared `DbDataKit.Connections` providers (SQL Server, DuckDB, ODBC, PostgreSQL, Flight SQL): the data source's
settings become a shared `ConnectionDefinition` (the Gateway-only ones, such as pass-through, metadata mode and
batch size, travel in its `extensions.gateway`), the composer builds the connection string, and failures are classified by
the shared failure model. The configuration keys are unchanged. Statements are read-only unless the data
source sets `"AllowWrites": true` (this only gates statements sent as *updates*; the database account's own
permissions are the real boundary for what a query can do).

What the shared composer does to a configured connection string (behaviour changes with the Connections adoption):

* **TLS for SQL Server** (the `sqlserver` provider and ODBC "ODBC Driver N for SQL Server" / Native Client drivers): a string
  with no `Encrypt` gets `Encrypt=Mandatory` and no `TrustServerCertificate` means certificate validation is on. An explicit
  setting in the string is kept as written (`TrustServerCertificate=True`, `Encrypt=False`, `Encrypt=Strict`). The legacy
  Windows ODBC driver named just `SQL Server` knows none of these keys and is left alone. ODBC PostgreSQL drivers get
  `sslmode=verify-full` unless the string sets `sslmode`.
* **PostgreSQL** (the `postgres` provider, Npgsql): `SSL Mode=VerifyFull` unless the string sets `SSL Mode` (`Require` encrypts without verifying, `Disable` turns
  encryption off; both are named in the startup warning). A source that cannot write sets `default_transaction_read_only=on` on the session, which the
  session itself can turn off, so the statement check below and a read-only database role are the real controls. `?` markers are sent as named
  parameters (`@p1`, `@p2`, ...), which Npgsql binds; a `?` operator of PostgreSQL's `jsonb` is read as a marker, so write such a test with
  `jsonb_exists(...)`. A NULL parameter is sent untyped, so the server takes its type from the statement. A column of an array type arrives as text
  holding its JSON (`[1,2,3]`); types without an Arrow type of their own (`jsonb`, `uuid`) arrive as their text; a `numeric` wider than
  .NET's `decimal` (about 28 digits, or `NaN`) fails the query, so cast it (`::text` or `::numeric(20,4)`). Catalog metadata is read from `pg_catalog`
  and covers the connected database.
* **Flight SQL** (the `flightsql` provider): the connection string is the address and the login of the upstream server in one value: `grpc+tls://host:port` (or `grpc://` and `grpc+tcp://`, without TLS), then `;option=value` parts
  written like an ODBC string (a value in braces may hold `;` and `=`): `token` (a bearer token), or `user` and `password` (the server's handshake), `tls_skip_verify`, `ca_file` (a PEM file of the authority to trust) and
  `header.<name>` (sent with every call; `header.x-datasource=duck` chooses the data source of an upstream Gateway). Write a token or password as a secret reference (`token=env:UPSTREAM_TOKEN`, or the whole string as `connection_string_secret`).
  Defaults: `token_command` and `token_env` (which Build's own logins accept) are **refused** in a data source, because they would run a program or read a variable that the author of the file chose; the read-only classifier uses the **ANSI-only** deny list, because the system behind an upstream server is not known; the source is read only (`allow_writes` is a load error), caller credentials are never passed through, and its metadata comes from `INFORMATION_SCHEMA` queries on the upstream server (a server that does not answer them has no metadata through this Gateway). Microsoft Fabric is not an engine of the Gateway yet.
  `token_command` and `token_env`, which the same grammar has for Build's own logins, are **refused** here: the first would run a program a data source's author chose, the second would read an environment variable they named.
  The data source is read only (`allow_writes` is an error) and takes no pass-through credentials. A statement is checked with the ANSI deny list (the system behind the server is not known), and the upstream server's own login and
  checks are the real control. `?` markers are sent as a prepared statement with bound values (never written into the text); an upstream server that does not implement prepared statements cannot be given parameters.
  Catalog metadata is read with `INFORMATION_SCHEMA` queries on the upstream server, so a server that does not answer them has no metadata through this Gateway; a `decimal(p,s)` column of 28 digits or fewer arrives as a decimal, a wider one as text.
  `grpc://` and `tls_skip_verify=true` are named in the startup warning like the other TLS opt-outs.
* **Timeouts**: a connect timeout in the string is kept (default 15 s); every command now runs with the data source's
  `CommandTimeoutSeconds`, else a `Command Timeout` in the string, else 300 s (before: the driver's default, 30 s for
  SqlClient and ODBC, none for DuckDB).
* **Read-only sources** (no `AllowWrites`) add `ApplicationIntent=ReadOnly` for SQL Server (a routing hint toward a readable secondary,
  not enforcement: use a read-only login) and, for known ODBC drivers, their read-only keyword.
* **ODBC strings** are parsed strictly and checked by the shared policy: `FILEDSN` and `SAVEFILE` are refused, malformed strings fail
  with a configuration error instead of reaching the driver.
* **Pass-through credentials** go through the composer, which removes every integrated-security style key, writes the caller's login
  with the engine's own quoting and refuses control characters and values over 512 characters (answered as `Unauthenticated`).

#### Read-only statement check (`Classifier`)

On a source without `AllowWrites`, the text of every query and every prepared statement is checked with the shared
`DbDataKit.Dialect` classifier (dialect chosen from the provider: SQL Server, DuckDB, or generic ODBC): it must be
exactly one `SELECT` (or `WITH ... SELECT`; DuckDB also `FROM`-first, `DESCRIBE`, `SUMMARIZE`, `SHOW`) and must not use
a deny-listed word outside strings, comments and quoted identifiers (`OPENROWSET`, `xp_*`, `sp_*`, `BULK`, `COPY`,
`ATTACH`, `INSTALL`, `LOAD`, `PRAGMA`, `read_csv` and the other `read_*` functions, ...). Set it per data source:

| `Classifier` | Effect |
|---|---|
| `strict` (default) | The statement is refused with gRPC `PermissionDenied` |
| `warn` | A statement that would be refused is logged as a warning and still runs |
| `off` | No check |

The check is lexical and refuses some harmless SQL (an unquoted column named like a deny-listed word: quote it). It is
defence in depth, not a security boundary; the database login is. Sources with `AllowWrites` are not checked on the
query path. To find what `strict` would refuse before turning it on for a data source, set `classifier: warn` on it and read the log for would-be refusals.

Types map to Arrow as: integers/floats/bool directly (`tinyint` → UInt8), `decimal` → Decimal128 (precision/scale
from the provider, default 38/9 when unknown), `date` → Date32, `datetime/datetime2` → Timestamp(µs),
`datetimeoffset` → Timestamp(µs, UTC), `time` → Time64(µs), strings/GUIDs/anything else → Utf8, `varbinary` → Binary.
ODBC columns of types `System.Data.Odbc` cannot read (e.g. SQL Server `datetimeoffset`/`time` through ODBC) fail
with a message telling you to `CAST` them in the query.

### Semantic queries

A semantic model (a catalog of dimensions, attributes and measures over tables, [`docs/semantic/catalog.md`](../docs/semantic/catalog.md)) is served as a source named `semantic:<model>`, where the model is the catalog's own `name`. In `server.yaml`:

```yaml
semantic:
  level: 5                                  # the engine's adoption level; the highest is the default
  models:
    - catalog: semantic/sales.yaml          # relative to the data directory
      sources: { sqlserver_sales: warehouse }   # each catalog source -> the data source that holds its tables
```

A client sends the statement as it sends SQL, with `x-datasource: semantic:sales_catalog`: the text is a JSON request (it starts with `{`, [`docs/semantic/query.md`](../docs/semantic/query.md)) or semantic SQL (`SELECT customers.region, MEASURE(orders.net_revenue) FROM sales_catalog GROUP BY ALL`, [`docs/semantic/semantic-sql.md`](../docs/semantic/semantic-sql.md)). The answer is an Arrow table of the combined result; the engine's status, request hash, warnings and the steps it left (`remaining`) are in the schema's metadata under `qis.*`.

Every scan the engine plans is run as the signed-in client against the mapped data source, through the same rules as their own SQL: they need access to that data source, its read-only classifier and limits apply, and a failure is classified the same way. `GetTables` on the model source lists its dimensions, attributes, measures and hierarchies. Catalogs are read when the server starts (a catalog that does not load stops the start and names its file). A changed `server.yaml` is applied without a restart: a catalog that loads replaces the model serving, a broken one is logged and the old one keeps serving, and a model taken out of the file stops being served. SQL Server, PostgreSQL and DuckDB sources are supported; a source of kind `ssas` (Analysis Services, DAX) runs on Windows only, and is given its server under the model: `ssas: { ssas_finance: "Data Source=ssas01;Catalog=Finance;Password=env:SSAS_PASSWORD" }` (a secret reference works for the whole string or for the password). **That connection is the server's, not the caller's**: the access rules of the data sources do not apply to it, so whoever may query the model reads what the connecting account can read; give that account only the model's cube. On another system the config is refused at start. A combine (the step that joins the results of several scans) is limited by `semantic: combine:` (`memory_mb` 1024, `timeout_seconds` 60, `max_input_rows` 5,000,000); a request that exceeds one fails with a resource-exhausted error. Only queries are served: ad hoc tables, bindings and value maps are not.

**A table with access rules is closed to pass-through SQL** (plan 22a GP12): when a served semantic model or a published Store model puts row or column rules on a physical table, a statement that names that table (a plain or prepared statement or an update, quoted, schema-qualified or in any case, with comments between its parts) is refused with `PERMISSION_DENIED`, naming the table, the rules and the model, and `GetTables` on the raw data source does not list it; read it through `semantic:<model>` (or the Store), which applies the rules. A data source no model puts rules on is untouched. The check is a conservative text scan, not a parser: a view, synonym or procedure over a ruled table is not found, and a statement that runs text the scan cannot see (`EXEC`, `OPENQUERY`, `DO`) is refused on such a data source. A second published model that reads a ruled table without rules of its own is not refused: its publish answer carries a warning naming the model that holds the rules and the table. See `docs/serving-layer.md`, "Pass-through SQL to a table with rules".

#### Publishing a model

A model can also be published to a running server (plan 19, J13), by an administrator or a publishing client (the console): `PUT /api/v1/semantic-models/<name>` with `{"catalog": "<the catalog's yaml>", "sources": {"<catalog source>": "<data source>"}, "ssas": {"<catalog source>": "secret:..."}, "expected_version": <n>}` (`expected_version` is absent to create). Nothing is written unless the catalog loads and has the name of the call, every source maps to a data source of this server that answers a test query and can read every table the source's facts and joins name and every column its bindings and measures name (an empty `SELECT ... WHERE 1 = 0` on each table, and the refusal names `table.column` when one is missing; an expression is not a column and is left to the engine, plan 14a SL06), and a publishing client's sources are data sources that client made (a model never reaches data its publisher could not) and its Analysis Services connection is a secret reference. The version is a published definition of the group (plan 20 O03), kept in the state: stored and made current in one step, so a failed publish leaves the serving version alone, and every version is kept. Publishing the catalog and mapping the group already serves makes no new version: the answer names the version served and says `"unchanged": true` (the audit says `unchanged`), so a retried publish is safe. The instance the call reached serves it at once; every other instance sharing the state serves it when it next looks (`definitionPollSeconds`, 5 by default), and one started later, even with the publisher stopped, serves it as it starts. Each instance loads a version before it serves it, so one it cannot load leaves the version it served (logged, and in the listing as `failed_version` and `failure` beside `served_version`). `POST .../<name>/rollback` (`{"to_version": n}`, or the version before) makes an earlier one current at once; `GET` lists, reads (with the versions) and `DELETE` stops it being served (its versions are kept). Each instance still needs the data sources a model maps to in its own configuration. A publishing client sees and changes only its own models. **On the command line** (plan 19, J15): `dbdatakit-gateway semantic describe|query|explain|members <model> ... --address URL [--user U]` runs one statement on a model as a person and prints the answer, or with `--format json` one document (`model`, `columns`, `rows`, `row_count`, `truncated`, `notes`); the command asks for the credential, as described below. An agent reaches the same models through the `mcp` module's `semantic_model_*` tools. **Saved queries** (plan 19, J26, J27): a model's catalog may carry `queries` (published with it), and people may keep saved queries of their own on a model in the Gateway's state database (the store, with history and sharing by user, group or everyone, exists; the API that lets a person save, edit and share one comes with the apps). Both are called by selecting from them on the model's source, `SELECT * FROM name(args)`, and run as the caller, so sharing a query shares no data; the model's own names win over a person's. A name set up in `server.yaml` is not replaced by a publish.

A catalog or an entity model may carry the `access` section (format 2, plan 22a GP01 and GP02: rows of a rules table that a Build model builds, joined to the table they filter, and column rules). It is validated at publish like the rest of the definition, each rules table and the columns the rules name are read on the data source (a table or column it cannot read refuses the publish naming it), the version carries the rules and the hash covers them, a rollback returns the old rules with the old version, and an instance that reads only format 1 refuses it. The answer carries `warnings`: the group holds no published Build metadata yet to check that a Build model produces each rules table. **The rules are applied to every read** (plan 22a GP11, GP13: row filter as a join to the rules table, column rules at describe time; `docs/serving-layer.md`, "Access rules"). **Why can or can't a person see something:** `sudo dbdatakit gateway access explain <person or group> --model <name> [--dataset <table>] [--kind person|group] [--row column=value ...]` and `sudo dbdatakit gateway access coverage --model <name> [--dataset <table>]` (both over the running gateway's local channel, `GET /api/v1/access/explain` and `/coverage` on the management API; an administrator asks about anyone, anyone else only about themselves, coverage is an administrator's; `--format json` follows `schemas/output.schema.json`) and the console's **Access rules** screen for the Gateway: the rules, each rules table with its state (fresh, stale, expired) and last refresh, the warning that row rules of a Store model limit reads only, the explain form, the coverage and the key for hash masks (`access mask-key-status`, `access mask-key-rotate`).

#### Reading a model's content, saving queries, a token for the command line

`GET /api/v1/semantic-models/<name>/catalog` answers what a model's catalog says (dimensions with their attributes, types, synonyms and the column each is bound to by source, measures, hierarchies, calendars, segments, the model's saved queries, the published version) to anyone with the viewer role (plan 14a SL12): no data source, connection string or secret is in it, and the management read of the model itself stays the publisher's and the administrator's. The Models screen links each model to its browser page.

A person's own saved queries (plan 14a SL17) are `GET /api/v1/my/queries[?model=]` and `GET|PUT|DELETE /api/v1/my/queries/<model>/<name>`, with `/history`, `POST /restore` (`{"version": n}`) and `GET|PUT /shares` (`{"grantees": ["user:<email or UPN>", "group:<name>", "*"]}`, the whole set), as the person the console's token names; the viewer role is enough and the `views` module must be on (it tells who a person is). A body is `{"sql": ...}` or `{"request": {...}}` with optional `description`, `parameters` and `expected_version` (absent to create); a member the model does not have is a 400 that names it, a stale version is a 409 with `current_version`. A saved query is called like a view (`SELECT * FROM name(args)`) and always runs as its caller, so sharing shows the text and shares no data.

Every statement on a semantic model leaves a record (plan 14a SL23, D21) in the state module `semantic_runs` (kept per group, 30 days, no rows): who asked, the model and the published version, the text and the request that ran, its hash, status, error code, warnings, the plan of an explain, the duration and the row count. `GET /api/v1/my/runs[?model=&limit=]` lists the caller's own, newest first (an administrator may add `all=true`), `GET /api/v1/my/runs/<id>` reads one with its request and plan, `GET /api/v1/my/runs/counts?days=7` counts the statements that ended with each error code, and `POST /api/v1/my/runs/<id>/replay` runs the record's request again as the caller on the model version the record names (it answers the rows and `same_hash`; a version that is gone, pruned or never published here, is a 410 that names it; the body may carry `keep` and `view` as a run does (D38), and then the answer also has `result_id` and `rendered_view`, from the same code as a run's, the view is drawn and never stored in the record, and an administrator replaying another person's record runs and draws with their own access). `POST /api/v1/my/runs` (`{"model": ..., "sql": ...}` or `{"model": ..., "request": {...}}`, optional `parameters`, `explain` and `limit`) is the query explorer's call (plan 14a D36): it runs the statement as the person through the same semantic module as every protocol (so access, limits and the record apply), answers `status`, `columns`, `rows`, `warnings`, `request_hash` and what the engine left (`remaining`), or with `explain` the plan, one row per scan, without reading a source; a refusal is a 400 with the engine's `code`, and a text that states no limit gets the call's (100 to 10,000 rows).

**Lineage** (plan 18, G08 and G11b, `docs/lineage.md`): `GET /api/v1/lineage` (viewer, or the Publisher role of the console or of a service the policy lets read lineage, which Build's apply and the Store's contract step use to ask who reads a column before it goes, plan 21 CH06; a dashboard or report is one `consumer` node for each channel it is published in, with the property `channel`, `name~channel` for the channels other than production, and an app instance is one node under its own name, with `channel` on the node; also `sudo dbdatakit gateway lineage graph|impact|provenance [--repo <path>]` over the local channel, with the local user's every role) is the Gateway's part of the suite's lineage graph in the wire form every server's lineage has: a `serving` node for each data source and for each served semantic model, a `serves` edge from each table that is known to be served (observed when statements read it, derived when a served model names it) to its data source, and for each measure and attribute of a served model a `semantic_member` node with a `binds` edge from the column it reads (a catalog column that is an expression binds its table instead, with the expression as the detail) and a `serves` edge to the model. The tables are dataset nodes under the identity every product gives a table (`LineageIdentity`: engine, normalised server, database, schema, table), so a table Sync writes and Build models read is the same node here; a data source whose connection string cannot be read (a missing secret, no server or database in it) is named by itself and says so in `problems`. The Gateway does not list a data source's tables (that would be a live read of the database on every call): a data source shows the tables something read or modelled (`tables: used or modelled`). **The run summary of a table** (G08) is on its node: `reads`, `last_read`, `reader_count`, and `readers` for an administrator only. It is counted from the text of the statements the serving core runs (`SqlTableReferences`: the name after `FROM` and `JOIN`, a scanner and not a parser, so a statement it cannot follow gives fewer tables and never an invented one), in memory, and written every 15 seconds and when the Gateway stops to the state module `table_reads` (per group, migration 1: data source, schema, table, reader, count, last read; **one row per table and reader, never a record per query**, which belongs to the Gateway's activity) with the 30 days of retention the semantic run records have. The names of the readers are the callers' names as the Gateway knows them, which are not unique across identity providers.

The explorer's matrix and chart are the engine's renderer's, not the browser's (plan 14a D37): `POST /api/v1/my/runs` with `"keep": true` or a `"view"` (a view document of the closed subset, `docs/semantic/presentation.md`; the result is `{ref: ...}` whatever it says) reads the answer once as a dashboard widget's is read and answers, beside the rows, `result_id`, `totals` (the rollup levels and what each rolled up) and each column's `binding`, and for a `view` the `rendered_view` that `ViewRenderer` makes of it (the same code, so the same cells, as a dashboard's matrix or chart: `ViewsModuleTests.Render`). `POST /api/v1/my/runs/<result_id>/render` with `{"view": {...}}` draws that kept result as another view without running anything: only its owner may, it is kept ten minutes (32 at a time on an instance, so another instance or a later call answers 410 `result_gone` and the caller runs the statement again with its `view`). A view the result cannot give (`totals_missing`, `stack_not_additive`, an unknown field) is a 200 whose `rendered_view` has `status: failed` and the engine's `errors`. An explain, a refusal or a result with unsupported steps has none of this. **A column the views cannot read** (an Arrow type other than numbers, decimals, booleans, text, dates and timestamps: a time of day, a binary, a list) does not fail the run (D38): the table is answered as a plain run answers it, with no `result_id` and no `rendered_view`, and `notices: [{"code": "view_unavailable", "column": ..., "type": ..., "message": "matrix and chart are unavailable: column X has type Y, ..."}]` names the column; the cells of such a column are empty in the table.

A person's records and saved queries are keyed by their email or UPN from the identity home (D35), lower case; a caller the home does not know is keyed by their name.

The `semantic` command asks for the credential it runs as. It is never an argument, an environment variable or a setting:

- Without `--user`: it asks for a personal access token or an access token of the identity home, and sends it as the bearer credential of the session. A revoked token is refused at the next statement.
- With `--user U`: it asks for the password of `U` and signs in as that account.
- At a terminal, the prompt hides what is typed. When standard input is piped, the command reads one line of it, so a script gives the credential from a password manager: `pass show gateway-token | dbdatakit-gateway semantic describe sales --address https://gateway.example.com:7821`.

#### Other statements on a model, parameters, and the Models screen

* **Statements on the model source** (all as the caller, all read through the host's own rules): `{"kind":"describe"}` lists the dimensions, attributes, measures and saved queries; `{"kind":"members","attribute":"customers.region","search":"ea","limit":50}` answers the distinct values of an attribute (one `member` column, `qis.truncated` in the metadata) under the caller's own access; `EXPLAIN <semantic SQL>`, or a request of `"kind":"explain"`, answers one row per scan (`source`, `engine`, `text`) and sends nothing to a source. There is no custom Flight action.
* **Parameters** (plan 19, J25): a value in a filter, or a number, a member of a fixed set or a boolean argument of a measure or transform, may be a parameter, one value or a list: `{"param": "regions"}` with `parameters` beside the request, or `?`, `$n`, `$name`, `:name` and `IN :list` in semantic SQL. A client can **prepare** the statement on the model source: the answer to prepare has a field per parameter (typed, lists as Arrow lists, `qis.for` in the metadata naming the attribute the value is for) and the client binds by name or position. The rows and the request hash equal the literal form's, and every bound value is checked before any source is read (`param_missing`, `param_type_mismatch`, `param_unknown_member`, ...; the empty list is refused unless the definition says `empty: matches_none`).
* **Numbers in the answer** are Arrow `double` (a measure of type `number`), whole numbers `int64`, dates and times text. A decimal measure is not kept as a decimal.
* **Which tables are checked at publish:** the tables a catalog's sources name, not their columns; a mapped column that does not exist fails at the first query that reads it.
* **Models screen** (`/models` in the Gateway's screens, rail **Models**; shown by the console at `/servers/<server>/models`): the semantic models this group serves with their versions (who published each, when), what this instance serves against the group's current version, a version that did not load with the reason, serve an earlier version, and retire a model after a second click; and the entity models read-only. It calls `GET /api/v1/semantic-models`, `.../{name}/rollback` and `DELETE`, so a viewer sees the Gateway's refusal in words (these calls are an administrator's or a publisher's). It lists the catalog by name and version; it does not yet show its dimensions and measures, and there is no screen that runs a semantic query (plan 14a).
* **Nothing is served** of the engine's ad hoc features (registered tables, bindings, value maps, clarify sessions) and no run record is kept: the Gateway answers governed queries only, and keeps a saved query's version, never a query's run.

### Compression

`Gateway:Compression` (global) and `DataSources:<name>:Compression` (override):

| Mode | Codec | Where | Notes |
|---|---|---|---|
| `None` | | | |
| `Grpc` | `gzip` | **gRPC compression**: the transport compresses each whole message | Any gRPC client that advertises gzip; weaker ratio |
| `Arrow` | `zstd` / `lz4` | **Arrow data compression**: each column buffer inside the Arrow stream is compressed | Best ratio on columnar data; the client's Arrow reader must support the codec |

Clients can override per call with the `x-compression` header (`none`, `gzip`, `zstd`, `lz4`) unless
`AllowClientOverride` is false. Standard Arrow clients (C++/Python/Java/Go) read Arrow data compression natively (it is part of the Arrow format, so no gRPC negotiation is involved).
The stock .NET Flight client does not, which is why this repo ships `DbDataGateway.Client.GatewayFlightClient`.

> Arrow data compression relies on setting writer/reader options that `Apache.Arrow.Flight` 23.0.0 only exposes
> through non-public members. The gateway verifies they exist at startup and fails fast rather than silently sending
> uncompressed data; tests guard it. If that ever breaks on a package upgrade, use `Grpc` mode until it is fixed.

### Secrets

Configuration values that are secrets can be references instead of literals (shared `DbDataKit.Secrets` library):

| Reference | Resolves to |
|---|---|
| `env:NAME` | the environment variable `NAME` |
| `file:C:\secrets\erp.txt` | the file's contents, trimmed (Docker/Kubernetes secrets, systemd `LoadCredential`) |
| `secret:dbdatakit:gateway:datasource:erp:password` | the **encrypted secret store** of this installation, `<DataDirectory>/secrets/secrets.yaml` (set with `secret set`, below); a name the store does not have falls through to the environment variable `DBDATAKIT_SECRET_DBDATAKIT_GATEWAY_DATASOURCE_ERP_PASSWORD`, then, when `$CREDENTIALS_DIRECTORY` is set, to the file `dbdatakit_gateway_datasource_erp_password` in it |
| `vault:<connection>/<path>[@<version>][#<field>]` | a secret in a vault, read by the Gateway itself through a vault connection in `vaults/` of its data directory ([docs/vaults.md](../docs/vaults.md)); a secret that is not in the store is written this way |
| `dpapi:<base64>` | replaced by `vault:` references. An inline DPAPI blob (machine scope) resolves only in a Gateway process that runs on Windows itself. The host service runs the Gateway in a Linux container, on Windows in the keeper's VM, where a `dpapi:` reference does not resolve |

#### The secret store

`secret:` names live in an encrypted file, `<DataDirectory>/secrets/secrets.yaml`: every value AES-256-GCM, with the secret's name as associated data (a value copied to another name does not decrypt),
outside any git-tracked configuration. The key is separate from the file:

* **In a container the host service started**: wrapped with the key the host derives for the Gateway from its master key, so it opens only in the Gateway's container on a host that holds the same master key ([docs/host-service.md](../docs/host-service.md#the-key-of-each-service)).
* **Windows**: protected by DPAPI (machine scope, product entropy) in `<DataDirectory>\secrets\keys`, the directory restricted to the service account, SYSTEM and Administrators.
* **Linux and macOS**: a file in `<DataDirectory>/secrets/keys` that only its owner can read (mode 0600 in a 0700 directory, owned by the user the gateway runs as). **The gateway refuses to start if that file or directory can be reached by anyone else** (the way ssh refuses a private key), and says which `chmod` fixes it.
* **From outside**: `Gateway:Secrets:KeyFile` (or the environment variable `DBDATAKIT_SECRETS_KEY_FILE`) names a key the platform provides: a Docker or Kubernetes secret, a systemd credential; 32 raw bytes, or base64 or hex text. Images never contain a key.

The first start makes the key. **Back up the key separately from `secrets.yaml`: either one alone is useless.** `secret key-backup <file>` writes the key under a passphrase and `secret key-restore <file>` reads it on another machine; under the host service the key ring is wrapped with the host's key, and the host's `dbdatakit key export` is the backup ([docs/backup-and-recovery.md](../docs/backup-and-recovery.md#the-keys)). To move a server, `secret export` and `secret import` move the values.

```
DbDataGateway secret set dbdatakit:gateway:datasource:erp:password    # the value from a hidden prompt, or piped on stdin; never the command line
DbDataGateway secret list [prefix]                               # names, when each was written, the key it uses; never values
DbDataGateway secret check                                       # every secret reference in the settings resolves? (exit 1 if not)
DbDataGateway secret delete <name>
DbDataGateway secret rotate-key                                  # a new key; every value encrypted again under it; the old key deleted
DbDataGateway secret export backup.yaml                          # to move a server: encrypted under a passphrase (PBKDF2-SHA256, 600,000 rounds)
DbDataGateway secret import backup.yaml [--overwrite]
DbDataGateway secret protect                                     # Windows: an inline dpapi: value for one field
```

No command prints a secret's value. The old per-secret DPAPI files (`secrets\dbdata~gateway~...secret`) are no longer read: set the values again.

Where they work: a data source `ConnectionString` (the whole string, or just the value of a password key:
`Server=SQL01;User Id=gateway_reader;Password=env:ERP_DB_PASSWORD`), `Gateway:Tls:CertificatePassword` and
`Gateway:Auth:Jwt:SigningKey`. References are resolved each time the setting is used, from the current settings, so a rotated
secret (and a reloaded configuration file) takes effect without keeping old values around. A reference that cannot be
resolved fails that data source with a message naming the reference (never a value) and is logged.

Literals still work, but the gateway logs a one-time warning naming the config key (never the value), e.g.
`Config key Gateway:DataSources:erp:ConnectionString (Password) holds a literal secret`. Set
`"RequireReferencedSecrets": true` to turn the warning into a startup failure (and to refuse a literal that appears after a reload).

Every resolved secret is registered with a redactor that scrubs all log output (messages and exception text) and the
text of errors returned to clients; `Password=...`-style fragments are scrubbed even when the value is unknown.

#### Kerberos accounts

An administrator enters a domain account and its password once, on the **Secrets** page's **Kerberos accounts** card or with
`PUT /api/v1/kerberos/accounts/<name>` on the management API. The Gateway signs in to the domain with the password and keeps a keytab of the
account's AES keys under `dbdatakit:gateway:kerberos:<name>:keytab`, in the group's store when the group shares its state. The password is not
kept. Every change and every read of a keytab is a line of the management audit. How it works, what is stored and what each error means:
[docs/kerberos.md](../docs/kerberos.md).

### Authentication

Everything arrives as a Flight call; the gateway denies any call without valid credentials (except the handshake).

1. **The identity home's people** (plan 13a P13; plan 16, "Sign-in decisions" item 2). Gateway has **no users of its own**: a client signs in as a person or service account of the identity home, one of three ways. Failed logins are throttled per user and client address.
   * **A home user name with a personal access token as the password**, in the standard Flight handshake (Basic credentials in, opaque bearer token out). The user name is the person's address, a service account's name or the home's user id; the token is
     `ddk_...`, made by the person at the identity home, or for a service account with `sudo dbdatakit gateway identity token-create --account <name> --name <label>`. A password that has the shape of a token and is not the right one for that user is refused
     for good (it never falls through to pass-through); a password that is no token is the database's, for pass-through.
   * **A home token** as `authorization: Bearer <token>` on every call, with no handshake: a personal access token, or an access token the home issued (checked against the home's signing keys when this instance holds their key, as for the `store` module).
     A revoked token stops working at once.
   * **Windows, resolved by UPN** (`Auth: { windows: true }`, off by default; Windows only for the operating system's check): the user name is the person's UPN (`ada@corp.example`), the password is checked by the operating system, and the account is the
     home user who holds that address as a verified one (an address an administrator entered at the home). A UPN no home user holds is left to pass-through; `DOMAIN\user` and bare names are not resolved. No database login of its own is needed.

   **Which data sources a home user may use is decided by home groups named in the data source files** (owner decision of 2026-11-07; for a data source a client publishes, by the definition's `grants` section, which is the same list under another key: `grants.groups` and `grants.everyone` are `extensions.gateway.groups` and `everyone`, and a file names one place or the other, never both): `extensions.gateway.groups` lists the home groups whose members may use the data source, and the home's groups of the person
   decide (names match ignoring case). `extensions.gateway.everyone: true` opens a data source to every user of the home, deliberately. **A data source that names no group and is not open to everyone is used by no home user** (the safe default; the
   configuration check warns about it, and a refusal says how to open it); a pass-through data source needs neither, the database decides there. Both at once is an error. `extensions.gateway.default: true` (at most one data source) is the one a person gets when
   their client names none, if they may use it; it opens nothing by itself (it replaces the `DefaultDataSource` of the retired users). Groups are made and filled at the home (the console's people screens, or `POST /api/v1/identity/groups` and `.../members` of its admin API).
   A session keeps the groups the person had when they signed in (at most `SessionMaxHours`), and the groups of the files are read again at every use. The log, the session list and the running-query list name the home user (the name the home shows, e.g. `Query by Ada Lovelace on erp`), never the token.

   ```yaml
   # connections/erp.yaml
   extensions:
     gateway:
       groups: [finance-reporting, auditors]   # members of these home groups may use erp
       default: true
   ```

   The Gateway has no users of its own: people are home users, and the data source files name their groups.
2. **Pass-through database credentials** (`"PassThrough": true` on a data source): the username/password the
   client authenticates with are injected into that connection and the database is the authority, so a wrong
   password fails at query time. A home token or a home user name with its token always wins over pass-through. A rejected database
   login (failure kind `Login`) is answered `Unauthenticated` and counts in the login throttle for that user and client
   address like a wrong password at the handshake does; once locked out (`Auth:MaxFailedLogins` within `Auth:LockoutMinutes`)
   the user is refused before any database connection is made, and a pass-through handshake does not reset the count.
3. **JWT bearer / OIDC** (`Gateway:Auth:Jwt`, e.g. Microsoft Entra ID): clients send `authorization: Bearer <jwt>` on
   every call. Validated against the authority's keys (or a shared HMAC key); `Mappings` turn claims (`groups`,
   `roles`, `scp`, ...) into data-source access. Tokens matching no mapping are refused.

Always run with TLS (`SelfSigned`, `File` or `Store`) outside local testing: credentials are sent as Basic auth.

### 32-bit ODBC

A 64-bit process cannot load 32-bit drivers, and the Gateway is a 64-bit process. A data source that still names `Bitness` is refused at
start as an unknown key (`DBP-104`, naming the file and the key), and a connection file whose `extensions.gateway` names `bitness` is
refused with "not a serving policy field". A source behind a 32-bit driver is read through the 32-bit ODBC proxy,
`dbdatakit-proxy-x32`, on the Windows machine that has the driver ([docs/odbc-proxy.md](../docs/odbc-proxy.md)).

## Alerts

A Gateway tells people itself when its link to the console is stale, by the rule and delivery channel the console gives it ([docs/alerts.md](../docs/alerts.md#what-a-runner-and-a-gateway-keep)). The channel's connection is a copy the console hands it (`/api/v1/connection-copies`), whose `vault:` references the Gateway reads itself. Its outbound list must allow the mail server or webhook.

## Run requests to the linked Runner group

A Gateway group linked with a Runner group (`gateway/link.yaml`, written by the console's link) asks it to run a task when a person confirms a view's
`task` action in an app ([docs/apps.md](../docs/apps.md#tasks-an-app-may-start)). The request is written first to the Gateway's outbox, kept in the
group's state with the `scheduling` module's work queue (items of the kind `run-request`), and sent by whichever instance is free. The person waits up
to 10 seconds for the answer; a request the Runner group cannot take now stays in the outbox and is sent again, every instance of the group reading
the same outbox. A request still not taken after an hour expires without being sent, and the audit records it as `run-request.expired`. The call, its retries and what the Runner answers are in
[docs/suite-trust.md](../docs/suite-trust.md#a-gateway-group-asks-its-runner-group-to-run-a-task).

## Where the Gateway connects

A Gateway group has one outbound list: the places the Gateway's own process may connect to. The list is the file `gateway/outbound.yaml` of the Gateway's configuration folder in the console's configuration repository (`servers/<instance id>/gateway/outbound.yaml` in the console's repository), so every instance of the group checks the same list. An administrator edits it in the console, on the Gateway's **Server settings** page (the card **Outbound list**), or an agent calls the Gateway's operations `outbound show`, `outbound check` and `outbound set`.

```yaml
schema: gateway-outbound/1
outbound:
  - https://login.example.com
  - tcp://erp-db.internal:1433
```

- The file is absent: the Gateway connects anywhere.
- The list is empty (`outbound: []`): the Gateway connects only to the destinations it adds itself.
- The list names destinations: the Gateway connects only to them and to the destinations it adds itself. A call to any other address fails before it connects. The Gateway logs a warning and writes an entry to its management audit with the command `outbound.refused`, the host and port as the target, and the operation in the outcome (for example `refused: telemetry.export`).
- An entry that is not valid is refused with a message naming it, and nothing is stored. A file that does not read stops the start and names the file and the line.

A change is used at once by the instance that saved it, and each change is audited as `outbound.set`. Each instance reads the file again every 10 seconds and when its configuration reloads, so it uses a list the console sends within that time. The full form of an entry is in [`DbDataKit.Outbound`](../Shared/src/DbDataKit.Outbound/README.md).

The list is not read from `server.yaml`. A `server.yaml` that still has an `outbound:` line stops the start, and the message says where the list is edited now; move the entries to `gateway/outbound.yaml` and remove the line.

The list covers the join to a console (`console.join`), the telemetry export (`telemetry.export`), the run requests to the linked Runner group (`runner.run-request`) and the connections to the data sources (`data-source.connect`). Each instance adds the console it joined and its telemetry endpoint to its own checks, so they need no entry; the card shows them labelled "added by the service". The linked Runner group's instances are entries of the list itself: when the console links the groups and the Gateway group has a list, it adds the address `gateway/link.yaml` names as `https://host:port`, unless the list already allows it in another form, and takes that entry out when the link moves or ends; an entry the administrator wrote in another form stays. The host's egress sidecar takes the same list, so the requests pass there too. The list stays the one place that says where the Gateway connects, and an administrator sees the Runner group's address on the outbound card. Example: the list `["tcp://erp-db.internal:1433"]` becomes `["tcp://erp-db.internal:1433", "https://runner-a.internal:7443"]` while the group is linked with the Runner group `eu` at `runner-a`.

The data sources are checked against the list at four points:

- **When a data source is created or saved** (`PUT /api/v1/data-sources/<name>`, or a publish). Its address is read from its connection string and stored in `address:`. An address the list leaves out is refused, naming it, and nothing is written, so a client that publishes cannot widen the list. A publishing client gets 403. An administrator gets 409 with the entry that would admit the address (`{"outbound": {"destination": "pg07.internal:5432", "entry": "tcp://pg07.internal:5432"}}`), and the data source screen offers **Add tcp://pg07.internal:5432 to the outbound list and save**, which adds the entry and saves the file again. The refusal is audited as `outbound.refused` with the operation `data-source.write`.
- **When the Gateway starts and when its configuration reloads.** A data source the list leaves out, or whose connection string (with its secrets resolved) names another address than the one stored, is flagged on the Outbound list card, makes the `outbound-data-sources` check of `/health` degraded, and is written to the audit as `outbound.connection.check`.
- **Before a list is saved.** The card shows the data sources the new list would cut off and saves it only when the administrator confirms (`POST /api/v1/outbound/check`, then `PUT /api/v1/outbound` with `"confirm": true`). The data sources are checked again after the save.
- **When a query opens a data source.** A data source the list leaves out, or whose string names another address than the one stored, is refused before it connects (permission denied, naming both addresses), and the refusal is audited as `outbound.refused` with the operation `data-source.connect`.

A DuckDB data source opens a file on the Gateway's machine and is not checked. The check reads the stored address and the connection string; see [`DbDataKit.Outbound`](../Shared/src/DbDataKit.Outbound/README.md#connections-and-data-sources).

Example: the data source `sales` stores `address: { host: pg01.internal, port: 5432 }`, and its connection string is changed by hand to `Host=pg09.internal`. At the next reload `sales` is flagged on the card, and a query on it is refused: its string goes to `pg09.internal:5432` and the data source stores `pg01.internal:5432`.

On a machine whose host service runs the gateway network, the console also gives the host this list, and the host's egress sidecar lets the Gateway's container reach only what it names ([host-service.md](../docs/host-service.md#what-each-service-may-reach)).

## Security

What the gateway enforces and where the responsibility stays with the database (details per feature are in the sections above).

* **Read-only is enforced at the connection where the engine can.** A data source without `AllowWrites` is opened read-only:
  * *DuckDB*: the file is opened `access_mode=READ_ONLY` and the session is sandboxed before the first statement runs:
    `enable_external_access=false` (no `read_csv`/`read_parquet`/`read_text` of any file, no `COPY ... TO`, no `ATTACH`),
    extension install and autoload off (`INSTALL`/`LOAD` fail), then `lock_configuration=true` so no `SET` can undo it.
    This holds with `Classifier: off`; the lexical classifier is a second line, not the control. A source that deliberately serves a folder of
    files lists it in `"AllowedDirectories": ["C:/data/parquet"]` (absolute paths): reads below those directories work, everything else stays blocked.
    An in-memory database (`:memory:`) cannot be opened read-only, so it only gets the session settings. A source with `AllowWrites` is **not** sandboxed
    (it is trusted with the host's files, as before).
  * *SQL Server*: `ApplicationIntent=ReadOnly` is added. It only routes to a readable secondary of an availability group and does nothing on a plain
    instance: **it does not stop writes**. Use a dedicated read login with only `db_datareader` for real enforcement.
  * *ODBC*: known drivers get their read-only keyword and `SQL_ATTR_ACCESS_MODE=SQL_MODE_READ_ONLY` is set after connecting (best effort; many drivers ignore
    it). The database login is the control.
* **TLS to SQL Server and PostgreSQL**: encrypt and verify the certificate unless the connection string says otherwise explicitly (see Data sources). Each source that
  opts out (`TrustServerCertificate=True`, `Encrypt=False`, `SSL Mode=Require` or `Disable`) is named in one startup warning; the setting keeps working.
* **Pass-through credentials** go through the shared composer: every integrated-security style key of the administrator's string (`Trusted_Connection`,
  `Integrated Security`, `Authentication=...`, Kerberos and GSS keywords, client-certificate keys) is removed before the caller's user and password are written with the
  engine's own quoting, control characters and over-long values (512) are refused, and the result is asserted free of integrated keys.
  `x};Driver={evil};UID={` stays one value (tests cover hostile logins for SQL Server and ODBC).
* **Clients never see database error text.** A failed connection or statement is answered with its kind, the engine's error number or SQLSTATE and a fixed
  sentence, for example `The login was rejected. [sqlserver 18456]` or `The statement was not accepted by the server. [duckdb Parser-Error]`:

  | Failure kind | gRPC status |
  |---|---|
  | Login (also counted in the throttle) | `Unauthenticated` |
  | Network, Tls | `Unavailable` |
  | Timeout | `DeadlineExceeded` |
  | Permission | `PermissionDenied` |
  | Syntax, Unsupported | `InvalidArgument` |
  | anything else | `Internal` (with the exception type name) |

  Messages the gateway writes itself (a `?`-marker count mismatch, an ODBC column type to `CAST`, the classifier's refusal) are passed on. Each failure the
  Gateway classifies ends with `(failure <id>)`. The driver's own text is kept, redacted, in the failure's detail, which an administrator of the Gateway
  reads under **Recent failures** on the Activity page or with `failure show` ([docs/error-handling.md](../docs/error-handling.md#who-reads-a-failures-detail)).
  The server log names the kind, the code and the id.
* **Limits (off by default)**: `MaxConcurrentQueries` per data source and `MaxConcurrentQueriesPerUser` cap the queries running at once (a streaming result counts until it
  is read to the end or discarded); a request waits up to `AcquireTimeoutSeconds` (30) and is then refused with `ResourceExhausted`.
  Every command now has a timeout (`CommandTimeoutSeconds`, else 300 s).
* Not covered: row and byte limits, an audit log of failures per client beyond the log lines, and anything the database login allows.

## Clients

C# (`DbDataGateway.Client`, in `DbDataGateway.Core`):

```csharp
using var client = new GatewayFlightClient("https://gateway:7821");
await client.AuthenticateAsync("me", "ddk_...");   // a home user name and its personal access token
var result = await client.QueryAsync("SELECT * FROM sales",
    new QueryOptions { DataSource = "erp", Compression = "zstd" });
await foreach (var batch in result) { /* Apache.Arrow.RecordBatch */ }
```

Other languages use their normal Flight SQL client. With ADBC (Python shown; the same options exist for the other
languages):

```python
import adbc_driver_flightsql.dbapi as fsql
from adbc_driver_flightsql import DatabaseOptions

conn = fsql.connect("grpc+tls://gateway:7821", db_kwargs={
    "username": "me", "password": "...",
    DatabaseOptions.RPC_CALL_HEADER_PREFIX.value + "x-datasource": "erp",
    DatabaseOptions.RPC_CALL_HEADER_PREFIX.value + "x-compression": "zstd",   # optional
})
```

With plain pyarrow Flight: `token = client.authenticate_basic_token(user, pw)` then pass
`FlightCallOptions(headers=[token, (b"x-datasource", b"erp")])` to `get_flight_info` / `do_get`.

ADBC (Python, Go driver) and pyarrow Flight are exercised by `tests/interop/run-interop.ps1` against the published
exe: queries with every compression setting, updates, metadata and wrong-password rejection all pass.

## Not supported yet

* `GetExportedKeys`/`GetImportedKeys`/`GetCrossReference` and `GetXdbcTypeInfo`.
* Catalog metadata comes from the shared `DbDataKit.Metadata` readers, one implementation for every Flight SQL metadata call (catalogs, schemas,
  tables, primary keys, per-table schemas and `GetSqlInfo`). ODBC sources use the driver's catalog functions (`SQLTables`, `SQLColumns`,
  `SQLPrimaryKeys`, `SQLGetInfo`), so text/Excel/Access and other drivers without `INFORMATION_SCHEMA` work; SQL Server sources use the `sys` catalog views and DuckDB its `duckdb_*()` functions, both of which answer exactly what `INFORMATION_SCHEMA`
  did (tests compare recorded responses of a DuckDB file byte for byte, and SQL Server against `INFORMATION_SCHEMA` live). Set a
  data source's `"Metadata"` to `"odbc"` (ODBC sources only) or `"informationschema"` (generic `INFORMATION_SCHEMA` reader) to override the default
  (`"auto"`). Per-table schemas (`include_schema`) take decimal precision/scale and nullability (key columns are NOT NULL) from the catalog, because a zero-row
  query cannot always report them (one catalog read per table). Names are quoted with the driver's own identifier character and fall back to shorter names when
  the driver's catalog is not valid SQL. `GetPrimaryKeys` on an ODBC source asks the driver (`SQLPrimaryKeys`); drivers without keys (text files)
  or without the function report none. Table-name filter patterns are SQL `LIKE` patterns matched by a linear matcher (no regular expressions, so a hostile
  pattern cannot make the server backtrack) with `\` as the escape character for `%` and `_`, as in the ODBC and JDBC catalog functions. Differences from
  the previous implementation: `\` in a pattern is now an escape (it was a literal character); table types are normalised to `TABLE`, `VIEW`, `MATERIALIZED VIEW`,
  `SYSTEM TABLE`, `LOCAL TEMPORARY` and `OTHER` (an ODBC driver's `ALIAS`/`SYNONYM`/`GLOBAL TEMPORARY` used to pass through as written); the DuckDB server version is reported without the leading `v`.
* `AllowWrites` gates statements a client sends as *updates*. A client that runs `INSERT`/`DDL` through the query
  path (ADBC's `cursor.execute` does) is refused by the engine on DuckDB sources (read-only file, see Security); on SQL Server and ODBC
  sources only when the source's `Classifier` is `strict` (and then by a lexical check, not a parser) or the database account cannot write,
  so use read-only database accounts for read-only sources.
* Transactions, `DoPut` bulk ingestion.
* **Microsoft Fabric warehouse** (`engine: fabric`) is not a data source (open, needs a Fabric test tenant; `docs/engine-support.md` lists it as no for the Gateway). The endpoint speaks TDS but accepts only Entra ID, and the Gateway cannot make that login. The default when it is built: reference `Microsoft.Data.SqlClient.Extensions.Azure` from `DbDataGateway.Server`, map `engine: fabric` onto the SQL Server provider with the `fabric` dialect, put the Entra credential in the connection string (`Authentication=Active Directory Service Principal;User Id=...`, with the password as a `vault:` reference the Gateway reads, or managed identity) with no pass-through, and stop refusing `fabric` in Build's publish (`ProxyPublishing.cs`). Done when a Fabric data source answers a query with the read-only classifier applied and its publish is tested, on a tenant. A token source inside the Gateway (`auth: {mode: token}`, the Gateway renewing the token itself) was the other option; not chosen, because the provider already does this.
* Pass-through and Windows-account logon have not been exercised against real accounts.
* **Linux, what was run (plan 33 SC01 to SC03).** `scripts/package.sh linux-x64 <version> <dir>` built `dbdatakit-gateway-v<version>-linux-x64.zip` (framework-dependent, about 60 MB, `libduckdb.so` and `apps-views/` at the root), the zip was unzipped, `./dbdatakit-gateway help` printed the usage, and `./dbdatakit-gateway server run` with a fresh data directory answered `https://127.0.0.1:<port>/health/live` (management API, self-signed). The suites run on Linux in CI (and the Linux unit tests of the Windows-only refusals: `Auth.Windows` and `Ssas` each fail the start with the setting named); the installer tests install a Linux zip of this shape with `install.sh`; the systemd unit has a golden test. **Not run:** ODBC drivers on Linux outside CI's SQL Server driver, Windows sign-in from a real browser on a domain member (the test domain's run uses .NET's Negotiate client), the container (`Dockerfile`) in this environment, `systemd` itself starting the unit, and any Windows-only path from Linux.

## Development

```powershell
dotnet test            # unit + end-to-end tests (DuckDB; SQL Server tests skip when .\SQLEXPRESS is unreachable)
```

Set `DBDATAKIT_TEST_MSSQL_SERVER` to point the SQL Server tests at
another instance (Windows authentication).

Layout: the shared `DbDataKit.*` packages (ODBC catalog, Connections providers, ...; project references into the hub while the adoption pass is offline), `src/DbDataGateway.Core` (Arrow conversion, ADO.NET executor, client),
`src/DbDataGateway.Server` (Kestrel host, Flight SQL server, auth, TLS, service/CLI), `tests/DbDataGateway.Tests`.

## License

MIT; see [LICENSE](LICENSE).
