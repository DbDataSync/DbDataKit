# dbdatakit, the console

> **Changing:** the subject IDENTITY ([planning/IDENTITY.md](../planning/IDENTITY.md)) is moving the suite to a single identity home in the Gateway group; what this page says about the identity home, the console's own users and sign-in describes today and will change.

The one web interface for the DbData servers (plan 13, U07). It signs people in, holds the users, and manages the Workspace, Runner and Gateway servers paired with it.
It is a separate host from the servers: a server runs without it, and it is not needed to run one.

```
dbdatakit-console server run [--repo <console directory>] [--listen https://localhost:7800]
dbdatakit-console user list [--repo <console directory>]
dbdatakit-console user invite [--role admin|viewer] (--email <address> | --user <id>) [--url <address>]
dbdatakit-console user set-email --user <id> --email <address>
dbdatakit-console knowledge check [<folder>] [--repo <console directory>]   # the strict reader, every subject against what exists and the budget of every agent each item reaches, with file and line (plan 27a KN10, KN17)
dbdatakit-console knowledge orphans [--repo <console directory>]   # items whose subjects are all gone
dbdatakit-console knowledge context <agent> [--in-play <subject> ...] [--repo <console directory>]   # what the agent would be given, in order, with each part's tokens against its budget
dbdatakit-console instance add <https address> --code <code> [--name <label>] [--repo <console directory>]
dbdatakit-console instance list [--offline] [--repo <console directory>]
dbdatakit-console instance remove <id or name> [--repo <console directory>]
dbdatakit-console instance rotate-key [--repo <console directory>]
dbdatakit-console group-key take <server id or name> [--from <instance address> --code <code>] [--repo <console directory>]   # the console's copy of a Runner or Gateway group's key, taken from an instance that holds it
dbdatakit-console state grants [--login <database role or user>] [--migrate] [--engine sqlserver|postgres] [--repo <console directory>]
dbdatakit-console state init --topology service|group|install --engine sqlserver|postgres --connection <connection with Password=secret:NAME or env:NAME> [--login <role or user> [--migrate]] [--admin-connection <reference> --apply] [--group <name>] [--settings <file>]   # a database of the console's own, one per group, or one for the install; prints (or with --apply creates) the schemas and the console's rights
dbdatakit-console state show [--offline] [--engine sqlserver|postgres] [--repo <console directory>]   # engine, masked connection, namespaces, versions, pending migrations; creates nothing
dbdatakit-console state test [--engine sqlserver|postgres] [--repo <console directory>]   # connection, registry, rights, engine version, schema clash, pending migrations; stops at the first failure with the fix
dbdatakit-console state export --to <directory> [--include-secrets-check] [--engine sqlserver|postgres] [--repo <console directory>]   # the whole state as a snapshot; stop the console first
dbdatakit-console state import --from <directory> [--migrate-after true|false] [--engine sqlserver|postgres] [--repo <console directory>]   # into an empty state database
dbdatakit-console state verify --snapshot <directory> [--db] [--rehash-payloads] [--engine sqlserver|postgres] [--repo <console directory>]   # the snapshot against itself, or the state against it; also --other-engine ... or --against <settings file>
dbdatakit-console state move --to-engine sqlserver|postgres --to-connection "<connection string with secret references>" [--yes] [--keep-snapshot] [--repo <console directory>]   # export, import, verify, then write settings.yaml; the old database is untouched
dbdatakit-console secret set|list|delete|... [--stdin]   # the console's own secret store (the shared secret verbs): the password of its state login, `dbdatakit:server:state:<name>`
dbdatakit-console service install|uninstall|status|start|stop|restart|check|unit
dbdatakit-console health check [--url <url>] [--repo <console directory>]
```

Where the console keeps its files:

- `--repo` is given: that folder.
- `DBDATAKIT_DATA_SERVER` is set: that folder. When only `DBDATAKIT_DATA` is set, the folder is `server` in it.
- The registered service: `%ProgramData%\DbDataKit\server` on Windows, `/var/lib/dbdatakit/server` on Linux.
- A run from a terminal with none of these: `%LOCALAPPDATA%\dbdatakit-console\server` on Windows, `~/.local/share/dbdatakit-console/server` on
  Linux and `~/Library/Application Support/dbdatakit-console/server` on macOS. The identity home's folder is `identity` beside it.

The folder holds `settings.yaml` and `FIRST-RUN.txt`. The console's volume (`DBDATAKIT_VOLUME_SERVER`, else the same folder) holds its secret store, the
self-signed certificate (`tls.pfx`, readable only by the account that runs the console, with its password in the console's secret store:
[docs/install.md](../docs/install.md#the-servers-own-certificate)), `instances.yaml`, `dataprotection/` and its configuration repository. Users,
sessions, invitations and notifications are in the state database. [docs/configuration.md](../docs/configuration.md#the-console) lists each. The Runner and the Workspace name their folders the same way
(`%LOCALAPPDATA%\dbdatakit-runner\server`, `%LOCALAPPDATA%\dbdatakit-workspace\server`).

## First run

With no user yet, the console writes a **setup link** to `FIRST-RUN.txt` and the log: a whole address (`https://localhost:7800/invite#<code>`, the code in the fragment, which a browser never sends and an access log never records). Open it once and register a passkey: that person is the first administrator. The link works once and ends after 24 hours (the setting `setup.link_lifetime_hours` of `settings.yaml`, 1 to 168). If it ends or is lost, run `dbdatakit-console setup link [--url <address>]` on the machine: it makes a new one (every unused one stops working), rewrites `FIRST-RUN.txt`, prints the link and records in the audit that it was made and by which account. There is no API for it, so nothing remote can ask for one; once the console has a user there is no setup link to make (`dbdatakit-console user invite --email <address>` lets someone else in).
**The single-machine bundle** (plan 23a FQ18): `dbdatakit-console bundle init [--members <product,product>] [--rotate]` makes `bundle.json` and a token file only your account can read; a server on this machine that is given the token (`DBDATAKIT_BUNDLE_TOKEN_FILE`, or `install.sh --bundle-token-file`) is paired by the console when it announces, with no code typed and nobody confirming, and the audit says `pairing.auto`. The token is accepted only from this machine; a server on another machine still waits for a Confirm. `dbdatakit-console bundle show` says whether it is on. The console's docs page *First run and the setup checklist* has the steps.

**The state database** is on SQL Server or PostgreSQL, and you name it before the first start: `--state-engine sqlserver|postgres --state-connection "<connection string>"` on `server run`, or `DBDATAKIT_STATE_SERVER_ENGINE` and `DBDATAKIT_STATE_SERVER_CONNECTION` (or the install-wide `DBDATAKIT_STATE_ENGINE` and `DBDATAKIT_STATE_CONNECTION`, which every service reads when it has none of its own; the commands that open it, such as `user invite`, read the variables too). The password belongs in a reference, not in the string: `Password=secret:dbdatakit:server:state:host`, stored once with `dbdatakit-console secret set dbdatakit:server:state:host` as the account that runs the console. The `state:` section of `settings.yaml` in the console's directory (the section every DbData product reads: `engine`, `connection`, `namespaces`, `retention`; the console writes `listen:` at its first start, and `state init` and `state move` write `state:`) names it when no flag or variable does, setting by setting: the first place that names the engine, and the first that names the connection, wins (flag, then variable, then file). A console with no database named, or with SQLite named, does not start: `server run` exits and names the setting to change, and so do the commands that open the state. A setting in the file that is not one is refused with the file named and the nearest setting that is. `dbdatakit-console state show` says where each value came from (a flag, an environment variable, the file, the default), and `dbdatakit-console state init --topology service|group|install` writes `settings.yaml` with no `--settings`. **To move the state to another engine** (an upgrade, a bigger database), stop the console and run `dbdatakit-console state move --to-engine postgres --to-connection "Host=db;Database=console_state;Username=svc;Password=secret:state-db"`: it exports the state, imports it into the empty target, verifies the copy against the snapshot and the old database, and only then writes the new `state:` section to `settings.yaml` (the old file is kept as `settings.yaml.before-state-move`); the old database is not touched, so going back is putting that file back. Restart the console afterwards. A flag or a `DBDATAKIT_STATE_SERVER_*` variable overrides the file, so remove it for the move to take effect. `state export` and `state import` do the same in two steps (a backup, or an install onto a new machine). The console has to be stopped for all of them: an export of a state a running console uses is refused, naming it. The console needs a database of its own: the Gateway's state database has tables of the same names.

`dbdatakit-console user invite` prints a fresh invitation when that one has expired or scrolled away (it opens the state database directly, so it works when nobody can sign in).

## One account per person

A person is one user however they sign in at the identity home: a passkey of the home, Windows or Entra ID (plan 13a U16). The **email address is the account's key** (for a Windows account, its user principal name, `user@domain`): it is
trimmed and compared without regard to case, and one address is one account. The first sign-in by a way no account has seen joins the account that holds the person's address, so they have the same id (the audit's) and the same roles;
A sign-in that would take an address another account holds is refused with a message. A person who signs in to the console through the home stays the home's user and never becomes one of the console's accounts; the console's own accounts are its break-glass administrators.

What is trusted to say whose an address is: an **administrator's entry** (the invitation is made for an address: `user invite --email`, or the Users page; `user set-email` or the Set button changes it), the **user principal name the domain issued**
(never a `DOMAIN\user` name, which is not an address and is never guessed into one: a Windows account with no UPN signs in by its SID if it already has an account, and is refused as a new one), and the identity home's **verified** id token
(`email_verified`; without it nothing is linked). What a person types when redeeming an invitation is never used (only the first-run invitation, which nobody made, keeps it, for display). An address nobody vouched for, including every
address of an account made before this slice, is shown (marked unverified) and never links; those accounts keep signing in as they did, and an administrator sets their address to link them.

## Servers

**Signing in through the identity home**: the console signs people in through the identity home of the first Gateway that joins it. It sets this up itself when the Gateway joins or is paired: it registers itself at the home as a client, keeps the client's secret in its own secret store and offers **Sign in with the identity home** on its sign-in screen (`/api/identity/sign-in`). People are the same user id here as everywhere, may sign in only if the home gives them a role on `app:console` (`admin` makes them an administrator here), and reach each server with the roles the home holds for them there, never above the ceiling this console was paired with. How it is set up, what the console keeps and what happens when the Gateway is stopped: [How a console signs people in](../Shared/src/DbDataKit.Identity/README.md#how-a-console-signs-people-in).

The console's own accounts are its **break-glass administrators**: they sign in with a passkey of the console, hold the role `admin`, and are the way in when the home cannot be reached. `dbdatakit-console user invite --email <address>` makes one; any other role is refused. Everyone else is invited on the **Users** screen, which makes the invitation at the home.

Inside a session the home stays the authority (plan 13a U17). Each session holds a refresh token (kept in the console's state database, protected with the framework's key ring in `dataprotection/` of the console's volume, never as the home gave it; losing that folder signs these people out). The first request after the **refresh interval** (5 minutes) reads the person's roles at the home again, so a role removed there applies within the interval without a new sign-in, and the console's ceiling for each server lowers them exactly as at sign-in; a person the home no longer gives a role on `app:console`, a disabled person, or a sign-in the home ended is signed out of the console. When the home cannot be asked, the last roles are kept for a **grace** of 10 more minutes, then the person holds **no role on any server** (the servers refuse the call) until the home answers; their sign-in to the console itself stays. Signing out of the console ends the person's session at the home (OpenID Connect RP-Initiated Logout: the sign-out answer carries `redirectTo`, the home's end-session address, and the web app goes there), which also ends their other consoles' sessions at their next refresh. The interval and the grace are not flags yet. The home must register the console's `post_logout_redirect_uri` (`<public address>/`) for the browser to be brought back; without it the home shows its own page.

**The identity home on its own** (plan 13a U15): `dbdatakit-console identity run [--repo <dir>] [--listen https://<name>:<port>] [--public-url https://<name>:<port>] [--state-engine sqlserver|postgres --state-connection <string>]` runs only the home (the OpenID Connect provider and the sign-in with passkeys), with a state and a directory of its own (`DBDATAKIT_DATA_IDENTITY`; default address `https://localhost:7819`), so it can sit behind the firewall. A console never signs people in through a home that runs on its own: it uses the home of the Gateway that joins it. `--public-url` is the issuer: keep it when the home moves. The first administrator redeems the invitation in `FIRST-RUN.txt`. `identity client-add --name <name> --redirect <uri>[,<uri>] [--logout-redirect <uri>] [--public]` registers an app (a confidential client's secret is shown once), `identity client-list` lists them, `identity assign --user <id> (--server <id> [--project <name>] | --app <id>) --roles viewer,operator,author,approver,admin|none` gives a person roles, and `identity map-group --source entra|windows --group <group> (...) --roles ...` maps an external group. **To move the home**, stop it, move its directory (it holds `server.yaml`, whose `state:` section names its database, and `dataprotection/`, the key ring that protects the signing keys; a copy without the ring does not start) and run it again at the same address: every session, refresh token and client, and every token, keeps working. The sign-in page is `/identity/sign-in` and the invitation page `/invite`. **To administer it** (plan 13a U21), pair a console with it like any server: `dbdatakit-console identity pair --max-role viewer,operator,admin [--repo <dir>]` prints a code, which the console's Servers page takes with the home's address; **Open** shows the Identity home screen through the relay: people (invite, disable), role assignments, Entra and Windows group mappings, groups, consoles and apps, service accounts and tokens. The same calls are the home's management API, `/api/v1/identity/...` (`people`, `groups`, `assignments`, `clients`, `group-mappings`, `tokens`, `service-accounts`), every one for the admin role in the console's token. Each call runs one of the home's operations as the person the console names, and the home writes each change and each refusal to `management-audit.log` in its directory; a read is not written there. An agent administers the home through the console's MCP endpoint with the same operations (`docs/agent-tools.md`, "The identity home's tools"). `identity clients` and `identity unpair` list and forget paired consoles. The home's state has the shared verbs under the noun `identity`: `identity state-show|state-test|state-grants|state-init|state-export|state-import|state-verify|state-move` (`--repo` names the home's directory, whose `server.yaml` holds the `state:` section; a move checks that the key ring in `dataprotection/` decrypts the signing keys it carries). The home serves no web app of its own any more: `--web-root` is refused with a message, and the console's Users and invitation screens are no longer copied there.

A server joins the console with a single-use token: `dbdatakit-console setup invite` or the Add a server screen prints the command to run on the server ([docs/install.md](../docs/install.md#pairing)). The console records each joined server in `instances.yaml` in its volume, with its certificate pinned.
`dbdatakit-console instance add` pairs the console with a server (a Gateway, a Runner or a Workspace) using the single-use code that server's administrator made with `<program> server pair`; the server's certificate is pinned and the pairing is recorded in `instances.yaml`
too. `instance list` shows each server with its product, version and whether it answers, `instance remove` forgets one (it keeps listing the console until `server unpair` is run there) and `instance rotate-key` moves every server to a new signing key.
A server started with `DBDATAKIT_ANNOUNCE_URL` (and `DBDATAKIT_ADVERTISE_URL`, `DBDATAKIT_INSTANCE_NAME`) and not yet paired announces itself to the console's private `--announce-listen` port and waits: `instance pending` lists the waiting servers (never their codes),
`instance confirm <id or name>` pairs with one and `instance reject` forgets it. In the web app the Servers page shows the same list above the paired servers, for administrators only: each waiting server with its name, product, advertised address and when it last announced,
and a Confirm and a Reject button. The list refreshes every few seconds, Confirm moves the server into the list below (a failure, such as the server not answering or its code having expired, is shown under that server in the console's own words) and Reject removes it until it announces again (every half minute while it waits).
**Restore** (`/restore`, under Servers, administrators) shows what restoring the console and each server depends on, one tab per area: Bootstrap, Configuration, Keys and certificates, and State. The console builds its own report and reads each server's `GET /api/v1/recovery` through the relay as the signed-in administrator (`GET /api/recovery`); it keeps each server's last report in `recovery/<instance id>.json` of its volume and shows it, marked, while the server does not answer ([docs/configuration.md](../docs/configuration.md#the-consoles-restore-screens)).
In the web app, `/instances` lists them and `/servers/<id>/...` opens a server's own screens, whose calls the console relays at `/relay/<server>/api/...` and `/relay/<server>/hubs/...`. A server of a product the console has no screens for is relayed the same way, with no route table; when nothing answers there, the call ends with `<name> did not answer`, and an administrator removes the server on the Servers page.

**Runners** (plan 28a R19). A `dbdatakit-runner` is paired like any server (`dbdatakit-runner server pair --max-role viewer,operator,admin`, then `instance add` or the Servers page, or it announces itself) and its product is `dbdatakit-runner`. Its screens are at `/servers/<id>`: **Tasks** (the group's instances, each live or gone, with host, version, labels marked as set by an administrator or reported by the machine, and the capabilities that matter for routing: memory and cpu limits enforced or only watched, network; then every task with package, channel, version, next due, last run, running, queued, paused, and the reason when it waits, such as a required label no runner has; run now, pause and resume for an administrator), **Runs** (filtered by package, channel and outcome, with a run's detail) and **Packages** (what each channel serves, a package's versions and history; a staged version with how far each runner is in preparing it; activation, which lists the progress the dry run would lose and needs it confirmed, or goes ahead anyway with a reason; roll back, serve another version, retire). The Monitoring page lists a runner's tasks (a failed last run, a task that waits, a hold) and a runner that is gone, with the other servers' rows. A signed-in administrator holds the runner's operator and admin roles there (what the pairing's ceiling allows); a viewer reads. The runner decides and audits every act, naming the person; the console's relay passes a runner's calls route by route, from the table `ServerProducts.RunnerRoutes` (method, route, the role the runner asks): the reads (the outbound list among them) and `HEAD artifacts/{sha}` for a viewer; run, pause, resume and who schedules a task for an operator; the package life cycle, the upload of a file and the publish of a package, the bindings, `require_signatures`, an instance's labels, the publisher keys the runner trusts and its group's outbound list for an administrator (plan 33 UE06 to UE11). The call is made as the signed-in person: the token carries their roles, the relay refuses at once, naming the role, when they do not hold the route's, and the runner checks again. Any other call (a product's report of decisions, a webhook, any other write, `HEAD` on another path) is not relayed, whoever signed in.

## Connections across servers

**Lineage** (plan 18, G09): `GET /api/lineage` joins the design graphs of the paired runners and Gateways by identity (a table one writes and another reads is one node), with what each server said or why it gave none; `?node=<id>&direction=downstream|upstream&depth=<n>` is the impact or provenance of one node across all of them, and `?refresh=true` asks the servers again instead of using what was kept for 30 seconds.

**Data quality** (plan 23a, FQ17): `GET /api/quality` joins the results of the checks the paired servers evaluate, by dataset identity: every dataset with its checks, the latest result and the block of each, and what each server said. No server of the suite keeps check results today (the Build, Sync and Store servers that did were deleted, plan 33 SC23), so the list is empty; the page `/quality` keeps the card of where the alerts of failed checks go. The console holds no results and decides no block.

The Connections page (`/connections`, under **Settings** in the navigation) lists the data sources of every Gateway the console manages, each asked of its server through the relay (a server that does not answer, or whose list it refuses, is named above the list and the others still show).
A data source is a `connection/1` file, so a data source on one Gateway can be **copied to another**: *Copy to...* on a row, choose the Gateway and the name it will have there (the same name when it is another Gateway).

The console makes the copy as the person signed in: it reads the file from the first Gateway (`GET /api/v1/data-sources/<name>`), changes only what belongs to that server, and creates the file on the second
(`PUT` with no version, so a name the target already has is a conflict and the file there is never overwritten). The target reads it with its own strict loader, and what it refuses comes back on the page with the line of each fault, and nothing is written.
What changes in the file, and what the page tells the person:

- `name` is the new name; `managed_by` is dropped (it names a client of the source's server); `extensions.<product>` of another product is dropped (the target does not read it), and `extensions.gateway` is kept. The rest of the file, its comments and its layout, stay as they were.
- **A password is never copied.** It is a reference in the file (`password_secret`), and every reference is kept as written. The page names the references the target must hold; a Gateway takes its secrets from its own store, so store each one there first (its Secrets screen).
- What the target does not support is its refusal, in its words: the Gateway serves `sqlserver`, `odbc`, `duckdb`, `postgres` and `flightsql` and refuses another engine.
- What a person may do is each server's decision from the token (the roles the console grants that person there, never above the server's ceiling): a Gateway takes a copy from an administrator only.

## The console's own state, and no runner of its own

The console keeps **its own state** in its own process (plan 35 I1, `docs/architecture.md` "Isolation by trust"): the shared `StateHousekeeping` runs the retention rules of its state hourly and, when a folder is set, writes a verified snapshot of it, each run recorded in the console's run history as `state-retention` or `state-backup` (`Shared/src/DbDataKit.State.Engines/README.md`, "Housekeeping"). The settings are the `housekeeping:` part of the `state:` section of `settings.yaml`:

```yaml
state:
  housekeeping:
    retention_every_minutes: 60   # how often the retention rules run (an hour by default)
    backup_directory: backups     # relative to the console's directory; unset: no snapshot
    backup_every_hours: 24
    backup_keep: 7                # the newest seven stay
```

A snapshot is the one `state export` writes, checked against its own manifest; a failed one prunes nothing and leaves no half-written folder; restore is `dbdatakit-console state restore --from <folder>` into an empty database (on SQL Server the export reads committed rows table by table).

**The console runs no package** (plan 35 I2): packages, evaluation runs and every other task run on a DbDataRunner server paired with the console (`dbdatakit-full` installs one). The embedded runner the console once had is gone: a `settings.yaml` that still has its `runner:` section stops the console with a message naming the file and where each setting went, and the console's old `runner` noun answers with the same sentence (exit 2). The Bindings page lists the slots of every paired Runner that answers, and Compare picks a paired Runner or Gateway.

**Releases** (plan 21 CH02) are the console's: ordered promotions of runner packages and Gateway definitions between paired groups with one approval, made, approved, started and resumed on the Releases screen or `api/releases` as the signed-in person (the approval needs the administrator role on every item's server). `dbdatakit-console release list` and `dbdatakit-console release show <id>` read them.

## What is served

`/api/auth`, `/api/invites` and `/api/users` are the shared sign-in controllers of `DbDataKit.Web`, `/health` and `/version` answer without signing in, and everything else under `/api` is closed
to anyone who is not an administrator unless an endpoint says otherwise. The web app is the build of `@dbdatakit/console` in `wwwroot` beside the program; without it the console serves the API and says the app is not installed.

## State databases and moving a server's state (plan 29b, C06)

**Connections** lists, below the data sources of the Gateways, the console's **state databases**: connections of kind `state` (engine `postgres` or `sqlserver`; a SQLite connection is refused, and a `state-connections.json` that lists one stops the list with the file and the entry named). A connection holds the connection string with its password as a secret reference; the password is typed once and kept in the console's secret store as `dbdatakit:server:state:<name>` (a server needs the same secret under the same name to resolve it: `dbdatakit-gateway secret set dbdatakit:server:state:<name> --stdin`, likewise `dbdatakit-runner` and `dbdatakit-workspace`). **Test** runs the checks of `state test` through the shared library (connect, registry readable or empty, the rights to create the tables, engine version, features) and answers with one sentence naming the fix; the list shows which paired servers use each database and the module versions found there. The API is `GET /api/state-connections`, `PUT|DELETE /api/state-connections/<name>`, `POST /api/state-connections/<name>/test` (administrators).

**Servers > State** is the STATE panel of a paired Gateway, Runner or Workspace server (and, read-only, of this console at `/state/console`): the engine, the connection as the server shows it, each module's version against the binary, the migrations pending, where each setting came from, the other instances, and the maintenance mode, which an administrator puts on (with a reason) and off through the relay, audited by the server. Under it the **Move wizard**: choose a state connection, **Check** (the server reports its state; the target is reachable and empty, with the rights, the engine version and the features, **checked by the server itself with its own modules** and its own secret store; it is not the server's own database; the server itself can resolve the password reference and write its settings file, else the check names the `secret set` command to run on that server), then the steps with progress: maintenance on, wait for idle, and the move, which the server runs in its own process (`POST /api/v1/state/move`, see `DbDataKit.State.Api`): export, import, verification against the snapshot and the old database, and only then its settings. At the end it shows the restart instruction and the way back; a failure says what was kept (the settings are unchanged). Nothing is restarted from the console. A server too old to have the call is told the command line way (`<program> state move ...`). The console's own state is moved with `dbdatakit-console state move` (it cannot stop itself).

**Servers > Workspace servers** (plan 22a GP31): a paired `dbdatakit-workspace` opens the Workspaces screen: the projects it hosts, the workspaces in each (whose they are), making a workspace (author role), its history, abandoning yours, and making a project (administrator). The relay passes only the six calls this screen makes, each with the role it needs (`ServerProducts.WorkspaceRoutes`); editing, build, preview, commit, merge and publish come with GP35.

## The state and the maintenance mode

For the people signed in to the console: `GET /api/v1/state` (a viewer: the engine, the connection with secrets masked, each module's version in the registry against this binary, the migrations pending, where each setting came from) and `GET`/`POST /api/v1/state/maintenance` (an administrator puts the console into maintenance with `{"enabled": true, "reason": "..."}`: everything but the sign-in, the web app's files, the health endpoints and an administrator's own requests answers 503 with `Retry-After` and the reason, and `idle` says when what was in flight has finished). Every change and every refusal is in the audit as `state.maintenance`. Nothing is persisted: a restart leaves maintenance, which a move of the state needs anyway (`dbdatakit-console state move`). The same endpoints are on a paired server's management API; the shared component is `DbDataKit.State.Api`.

## Configuration history

The console keeps its configuration files in git: its directory is a git repository, and each change the console makes to those files is a
commit naming who made it. The files kept are the connections (`connections/`), the install agent policy (`agent-policy.yml`), the bindings
(`bindings.yml`), the agents' definitions and skills (`agents/`, `skills/`) and each server's part (`servers/`, [The servers' configuration](#the-servers-configuration)). The console writes a `.gitignore` that lets in only these, so the
state database, the certificate, the secret store and the knowledge projects never enter the repository. It also writes a
`.gitattributes` with `* -text`: git stores each file as its bytes and an undo writes the same bytes back, so a file saved with `\n` line endings
keeps them on a Windows machine whose git sets `core.autocrlf`.

- A change made on a screen or through the API is committed in the name of the signed-in person: Ana saves the connection `crm` and the
  history shows `Change the connection 'crm'` by Ana. An agent's change is committed in the name of its person.
- A change the console makes on its own is committed by `the console`. For example, an operator deletes `connections/outside-agents.yml` on the
  machine; at the next call of an MCP client registered through it, the console removes the client and commits the deletion as
  `Remove the connection 'outside-agents': its file was deleted on the machine, and its MCP clients with it`.
- A file changed on the machine by hand is uncommitted until an administrator commits it (`POST /api/config/uncommitted/commit`, in their name)
  or undoes it. `GET /api/config/uncommitted` lists such files. The console opens the repository when it starts, so a file changed while it was
  stopped is listed too.
- `GET /api/config/history` lists the commits, newest first (`?path=connections/crm.yml` narrows them to one file);
  `GET /api/config/commits/<sha>` shows what one changed.
- `POST /api/config/commits/<sha>/revert` undoes a commit with a new commit in the administrator's name and writes the files back. It is refused
  while files are uncommitted, and when a later commit changed the same lines, naming the files; nothing is written then.
- A commit that fails is written to the console's log and does not undo the change: the file on disk is the configuration.

The screen is **History** under Settings (`/config-history`, administrators). It lists the commits newest first, with who made each; a path
narrows the list to one file or folder. Opening a commit shows each file before and after, and **Undo this change** reverts it. Files changed on
the machine are listed at the top with **Commit these changes** and a note for the commit's message; until they are committed, nothing can be
undone.

## The servers' configuration

The console's configuration repository is the source of every server's configuration. Each Gateway and Runner keeps a local copy of its part in
its own data folder, runs from that copy, and keeps running from it while the console is down.

What each server's part is:

- A Gateway: its whole `config` folder (`server.yaml`, `gateway/auth.yaml`, `gateway/host-names.yaml`, `gateway/signatures.yaml`, `connections/`, `adoptions/`). The repository keeps it in
  `servers/<instance id>/`.
- A Runner: the `connections/` folder of its volume and its group's settings, `runner.yaml` ([DbDataRunner/README.md](../DbDataRunner/README.md#the-groups-settings)). The repository keeps them in `servers/<instance id>/connections/` and `servers/<instance id>/runner.yaml`.
- An ODBC proxy: its `sources` folder. The repository keeps it in `servers/<instance id>/sources/`; the logins stay in the proxy's own store
  ([docs/odbc-proxy.md](../docs/odbc-proxy.md#its-sources-in-the-consoles-configuration)).
- A Workspace server: its settings, `workspace.yaml` ([DbDataWorkspace/README.md](../DbDataWorkspace/README.md#the-servers-settings)). The repository keeps it in `servers/<instance id>/workspace.yaml`.

The console treats every server it manages the same way. A server takes part when it serves `GET` and `PUT /api/v1/config/copy` over the
folders it runs from (`LocalConfigCopy` and `ConfigCopyApi` of `Shared/src/DbDataKit.Config.Git`, given those folders as its roots). A server
that answers 404 to the read keeps no copy, and the console leaves it alone.

The server keeps a file `.config-copy.json` beside its files. It records the central commit the files are, their digest, and each file's hash as
it came. A file or folder whose name starts with a dot, such as `.config-copy.json` itself, is never part of the copy.

How a change travels:

- An administrator changes a file of a server's part in the console's repository, and the console commits it. The console then sends the part
  to the server, which checks the files the way it reads them at start, puts them in place and reloads. A part the server cannot run from is
  refused with the file and line, and the server keeps the files it had.
- A server changes its own files, for example when Ana saves the Gateway's server settings or a publisher adds a data source. The server
  writes the file and records the change with its author and message. At the next pass the console commits it into `servers/<instance id>/`
  in Ana's name, with the server's name in front of the message (`Edge gateway: Add data source local`), and sends the part back.
- A file changed by hand on the server's machine is committed in the server's name (`Edge gateway: files changed on its machine`). The first
  pass over a server takes all its files this way (`Edge gateway: its configuration as the console first took it in`).
- The console sends a part only over the files it read, so a change the server makes in between is refused there and taken at the next pass.

Two things stop the console's passes over a server until a person acts. Nothing is taken from the server or sent to it, so neither side loses a
change. Each shows in four places: the Servers card on **History** (in red, with the buttons that end it), the console's log (an error, once),
the server's own read of its copy (`problem` in `GET /api/v1/config/copy`, kept in `.config-copy.json`) and the server's log.

- **A conflict**: a file changed on the server since the commit it holds, and changed differently in the console's repository since that
  commit. Example: Ana commits a new address for `connections/crm.yaml` of `runners-eu`, while Ben edits the same file on the Runner's machine.
  The card says `runners-eu and the console both changed connections/crm.yaml since commit a1b2c3d, which runners-eu holds; the console's
  newest is b2c3d4e` and shows the server in conflict. **Keep the server's version** commits the server's files over the console's and sends the
  part back. **Keep the console's version** takes nothing from the server and puts the console's part in place over its files. The same calls
  are `POST /api/config/servers/<id>/resolve?keep=server` and `?keep=console`. A file both sides changed to the same text is no conflict, and
  a change to different files on each side is taken and sent as usual.
- **A secret's value**: a changed YAML file holds a literal value for a key such as `password`, `certificatePassword` or `signingKey`, or a
  `connection_string` holds one in a credential key such as `Pwd=`. A
  secret's value never enters the repository. The card names the file, line and key, never the value: `runners-eu holds a secret's value in
  connections/billing.yaml at line 5 (password)`. Replace the value with a secret reference (`secret:`, `env:`, `file:` or `dpapi:`), and the
  next pass takes the file. **Keep the console's version** also ends it, putting the console's files over the server's.

A server that replaces a lost one gets the lost server's part with **Take its part** on its row of the Servers card, given the lost server's
instance id (`POST /api/config/servers/<new id>/replace?from=<lost id>`). The console copies `servers/<lost id>/` into the new server's folder in a
commit in the administrator's name and sends it at once. It refuses, naming why, while the lost server is still registered (forget it first, so two
servers never run one part), when the repository holds no part of it, and when the new server has a part of its own. Logins are never in a part:
the new server asks for them again. Example: the proxy `Access proxy` is lost; `Access proxy 2` joins, Ada forgets the old one and takes its part,
and `Access proxy 2` lists the source `sales` with its login missing until she types it.

The console makes a pass over every server 10 seconds after it starts, every minute, after each commit to its repository and after each change
relayed to a server. A pass reads the server's copy (`GET /api/v1/config/copy`) and sends the part (`PUT /api/v1/config/copy`) as the console
itself, with the administrator role; the server's audit records each part it took or refused as `config.copy.apply`.

`GET /api/config/servers` lists every server with the newest commit of its part, the commit it holds and whether it is behind. A server is
behind when the files it holds are not its part as the repository has it now. Example: the Runner `runners-eu` is stopped when Ana commits a
change to `servers/<id>/connections/crm.yaml`; the Servers card on **History** shows it behind and not reachable, holding the earlier commit.
When it is back, the next pass sends the part and it is up to date. `POST /api/config/servers/<id>/send` makes a pass over one server at once
(the **Send now** button). **History** of one server's part is the history narrowed to `servers/<instance id>/`.

A Gateway whose `config` folder holds a `.git` folder, made by an earlier release, does not start. Its startup-failure message names the `.git`
folder: delete it, after copying it elsewhere if you want the old history, and start the Gateway again.

The console sends each part to the address it paired with, which reaches one instance of a Gateway or Runner group. That instance keeps the
part in the group's state database (the group setting `config-copy:part`), and every instance looks there every 10 seconds and puts a newer
part in its own folder. Each instance records where it stands in the group setting `config-copy:instances`, so the instance the console reads
reports all of them. The Servers card shows a group as `2 instances, 1 behind`, and a group is behind while any instance is. A group whose
state holds another part than the console's, for example after its state was restored, is sent its part again.

- A Gateway instance keeps its own listen addresses: when it puts `server.yaml` in place, each listener keeps the group's port on the address
  this instance's own setting names.
- An instance that never held a part takes the group's over the files it started with, since it joined the group.
- An instance whose files changed on its own machine since its last part is in conflict with the group. It keeps its files, takes nothing, and
  reports the files and both commits on the card and in its log. **Keep the console's version** puts the part in place on every instance,
  over their own files. The console cannot take a change made on an instance it does not reach, so make that change in the console's
  repository instead.

## The audit trail

`ConsoleAuditTrail` (one middleware, after authentication) records into the install's `audit` module, service `dbdatakit`, what the console itself does: a sign-in with a passkey or Windows (`signin.*`), an invitation made and the person who redeemed it (`invite.*`), a person's roles or ways of signing in changed (`user.*`), a server paired, confirmed, rejected, linked, joined to its group or forgotten (`server.*`), a join token made or cancelled on the Add a server screen (`join_token.*`; one made with `setup invite` is `server.invite`), any other change made through the console's API (`console.write`: state connections, upgrades, maintenance of the runner), and every write a signed-in person relays to a server (`relay.write`: who, which server, the method, the path, the status). An entry names the person by id (the Audit page shows the name the account has now), the server by id and by the name it had, and the outcome: `ok`, `refused` (401 or 403) or `failed`. Never a body, a query string, a value or a code. Not recorded: reads, a POST that only checks or previews (`check`, `diagnostics`, `validate`, `preview`, `sample`, `store-sample` and `sync-sample` (the Sample tab of a store or sync project), `dry-run`, `test`, `query`, `search`, `lint`, `explain` as the last segment), the first halves of the sign-in ceremonies, a sign-in through the identity home (the home keeps its own), the state's maintenance (the state endpoints write `state.maintenance` themselves), a route that calls one of the console's operations (the operation records the call, below), and what is done by command on the machine (`user invite`: the person is seen when they redeem). A call nobody was signed in for that the policy closed is not recorded either.

An agent's call of one of the console's operations is recorded too, by the operation itself: an MCP client's or the built-in agent's call of `user update`, refused, run or failed, is an entry `user.update` naming the person, how the agent connected (`mcp_client`, `agent`) and its client or model provider, and the account the call changed as its target. The entry records the value of the one input that names the target and nothing else the agent sent, and leaves out the sentence the caller read, which may repeat a value. A person's own click on a screen calls the same operation and is recorded by it in the same shape, refused, run or failed, so a click is one entry. A person's reads are recorded only when the operation reads data: a person browsing the console's users (`user list`, which reads definitions) is not recorded, while their agent's `user list` is. The trail records a console area's routes until that area calls operations, and stops recording them then.

The releases (`release.*`, the release's id as the target, its name for `release.create`) and the connections of outside systems (`connection.*`, the connection's name; a typed secret is in no entry) are operations too. The servers and their join tokens are operations too. The entry of `server.pair` has the address it was given as its target, since the server's id is known only once it is paired; `server.confirm`, `server.reject`, `server.join` and `server.forget` have the server's id or name as it was given, `server.link` the Runner's, `join_token.create` the product (`runner`) and `join_token.cancel` the token's id. A refusal names its target too: the value is read before the role is checked, and nothing else of the input is kept. Example: Vic, a viewer, presses Forget on `runner-1`, and the entry `server.forget`, refused, names `runner-1`. Ana pairs `https://runner.example:7840` and then forgets it on the Servers screen; the audit holds `server.pair` with that address and `server.forget` with the Runner's id, and nothing for the list she looked at between them.

The Knowledge page's checks are operations too: `knowledge check`, `knowledge orphans` and `knowledge context`. They read definitions, so a person's call of them is not recorded and an agent's is, as `knowledge.check` and the others; `knowledge.context` has the agent's name as its target.

Entries are kept until an administrator sets a limit (the `audit` module's retention rule has no default age); a write that cannot be recorded is logged and never fails the call. `GET /api/audit` (an administrator) lists the console's own entries newest first, narrowed by `actor`, `verb` (a prefix such as `relay.`), `targetKind`, `targetId`, `outcome`, `from` and `to`, paged by `beforeId` (the answer's `next`) with `limit` 1 to 500; the screen is `/audit`. The entries the other services wrote to a shared state database are `GET /api/activity/audit`.

## Upgrades

The **Upgrades** screen (`/upgrades`, linked from Servers) shows what the release feed offers per product and each paired server's current and newest version, checks an upgrade of one server (download, checksum, report: nothing changes) and applies it (drain, swap, health, rollback, with progress). The feed is the `upgrade.feed` setting of `settings.yaml` (a mirror folder or address for a site without internet); see `Shared/src/DbDataKit.Upgrade/README.md` for the setting, the server's API and what an install needs.
