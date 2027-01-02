# Release notes: what has changed behaviour since the last beta (2026-11-13)

Each entry says what to do about it. Add to it in the pull request that makes the change, one entry per change, without rewriting other entries; a
release moves the entries into its notes and empties this file.

## A Sync table is in its connection's database

- **Breaking: a replication's endpoints and mappings no longer take `database`.** A `task.yaml` or mapping file that has it is refused, naming the file and the mapping. The database is the one the connection names (`address.database`, the `Database=` of its `connection_string`, or `extensions.sync.database`), and a SQL Server connection a replication uses must name one. A channel that binds a connection to another database now moves every table of that connection. What to do: remove each `database` line. Where a mapping read another database of the same server, add a connection slot of its own for that database, use it for that side, and bind it in each channel. A lineage id with a typed database (`engine://@slot/<database>/schema.table`) is gone with it. A change-tracking or watermark position kept under an Oracle or DuckDB table's database name starts again.

## Sync's provisioning steps carry a risk

- **Changed: each step of a Sync provisioning plan says how risky it is.** The Workspace's Provisioning tab and a mapping's Provisioning card show `safe`, `risky` or `destructive` beside each step, with its reasons. Creating a table or adding a column is `safe`; changing a column's type, renaming one, and every step on a source (change tracking, CDC, a slot, a shadow table or a trigger) is `risky`. The JSON of `dbdatasync provisioning plan --from-cache --json` and of the Workspace's `provisioning-plan` gives each step as `object`, `description`, `text`, `risk`, `reasons` and `scope`, where it gave `title`, `command_text`, `rationale` and `scope`. What to do: a script that reads that JSON reads `description` for `title` and `text` for `command_text`; `reasons` is a list.

## JDBC sources are off by default

- **Changed: a build of Sync leaves out the JDBC driver and its IKVM runtime.** A `driver.yaml` based on `JdbcGenericDriver` does not load, and a run on a connection that uses it fails with "the JDBC driver is not in this build". This holds for local builds, the images and the release. What to do: if you use a JDBC source, build with `-p:SkipJdbc=false` or `DBDATAKIT_TEST_SKIP_JDBC=false`.

## Servers join the console by a command it prints

- **Changed: the console's `settings.yaml` lists the servers it joins at its start under `setup.servers`; `setup.members` is refused.** Each entry keeps its keys (`server`, `folder`, `group`). A console whose settings still say `setup.members` does not start: the message names the file, the line and `'members' is not a setup setting`. What to do: rename `members:` to `servers:` under `setup:` in the console's `settings.yaml`.
- **Changed: a server's folder `servers/<instance id>/` of the console's configuration repository is called its configuration folder on every screen and in every message.** The History page's Servers card offers **Take over its configuration** where it said **Take its part**, the Restore page says "its configuration folder's newest commit", and the group setting that hands the folder to a group's other instances is `config-copy:folder` (it was `config-copy:part`). An instance of a group that holds the old setting takes the folder when the console next sends it, within a minute of the upgrade. What to do: nothing.

- **`dbdatakit setup invite <gateway|runner|workspace>` prints a command to run on the server's machine (`dbdatarunner pair --host ... --token ... --console-thumbprint sha256:...`); the server joins the console at its next start, and the console lists it with the address and certificate it reported.** The token works once and for 15 minutes unless `--minutes` says otherwise; only a verifier made from it is kept in the console's state. The Gateway, the Runner and the Workspace have the new `pair` command and a join step at their start: a refused join stops the start, and its startup-failure file says what the console answered. The console's state gains a table (`join_token` of the `trust` module, under the group `console`), added when the console starts; a console's own state login stays `dbdatakit_console`. Pairing by code (`server pair`, `instance add --code`) still works. What to do: nothing; for a new server, run the printed command instead of exchanging a code. The Gateway joins on its management listener, so its management API must be on (`management.enabled: true`, the default).

- **New: the console's Add a server screen (Servers, Add a server) makes the same command as `setup invite`.** An administrator chooses the server, the role ceiling, a group and how long the command works, and copies the command, which the screen shows once. Below it the screen lists the tokens still waiting, never their values, and Cancel ends one; making and cancelling a token are in the console's audit (`server.invite`, `server.invite.cancel`). The routes are `GET`, `POST /api/join-tokens` and `DELETE /api/join-tokens/<id>`, for administrators only. What to do: nothing.

- **New: `dbdatakit setup single-server` registers, starts and joins every suite service installed beside `dbdatakit` on one machine, and `setup single-server --stop` stops them all.** Run it as an administrator (Windows) or with sudo (Linux). It finds the Gateway, the Runner and the Workspace in the folders next to the console's (`...\gateway\dbdatagateway.exe` beside `...\console\dbdatakit.exe`, or `/opt/dbdatagateway/dbdatagateway` beside `/opt/dbdatakit/dbdatakit`), registers each service as its own `service install` does (on Linux, the system user and the unit `install.sh --system` makes, and the unit enabled), gives its data folder its owner and access list and its program folder an access list only administrators can change, writes each server's join request with a single-use token, and starts it. It prints `registered · started · listening · joined` per service, the startup-failure file of a service that fails, and a summary with the console's address and the first administrator's setup link. A second run leaves what is ready alone. `--skip-folder-permissions-check` puts the switch on each registered command line. Each server's `service install` and `service unit` register exactly what they did before. What to do: nothing; the Scoop package still installs as before.

- **The console trusts its own publisher key in every Runner and Gateway group it manages.** The console makes a publisher key of its own and adds it to the trust store of each group, for every kind the group takes, a few seconds after a server joins and, for groups joined before, after the console starts; a server that does not answer is tried again later. The key is labelled `dbdatakit console <console id>` on the group's Publishers page (the Gateway's `/trust`, the Runner's Publishing card). The shared publish API has a new read, `GET /api/v1/trust`: every kind the group takes with its keys, for a viewer or an administrator. What to do: nothing. A key revoked on the Publishers page stays revoked; a group whose ceiling for the console is lower than administrator refuses the key, and the console's audit says so (`server.trust`).
- **A server that joins with a token for a group gets the group's key from the console; a further Gateway of a group also gets its ports.** The console keeps one key per Gateway or Runner group and hands it in the join's answer, so `dbdatakit:gateway:state:session-key` is no longer copied by hand between the instances of a Gateway group, and a Runner joined by a token holds its group's key at once. A Gateway that starts with a join request waiting makes no key of its own until the join. A further Gateway joined to a group writes the first instance's `public.listen`, `listen` and `management.listen` ports to its `config/server.yaml` and starts again on them; a port held on its machine fails the ports step naming it. A token for a named group is refused for a server whose state is another database than the group's. What to do: nothing for a server joined already. To add an instance to a Gateway group, make a command for the group (`dbdatakit setup invite gateway --group <group>`) and run it on the new machine; its state settings must name the group's database.
- **Command lines stop publishing to a Runner or a Gateway: the console deploys.** `dbdatarunner package pair`, `dbdatasync package publish --to runner` with `--server` or `--code`, and `dbdatagateway apps publish --to` exit with code 2 and say so. `dbdatasync package publish --to runner --out` and `--check`, and `dbdatagateway apps publish --dir` (into the Gateway whose data folder it is given), stay. What to do: publish a sync project or an app from the Workspace in the console. A script that sent a package with these commands can still write it with `--out`; a person deploys it from the console.
- **`dbdatarunner package publish` and the sending options of `dbdatabuild project publish --to runner` are gone: the console deploys.** `dbdatarunner package publish` (with or without `--code`) exits with code 2 and says so, and so does `dbdatabuild project publish` given `--server`, `--code`, `--promote-from`, `--channel`, `--bind`, `--serve`, `--expected-version` or `--client-dir`. `dbdatabuild project publish --to runner --out <folder>` (and `--operations --out`) still writes the package. What to do: publish a Build project from the Workspace in the console. To publish a folder, write it with `project publish --to runner --out` or `dbdatarunner package build --out`, then choose it in "Publish a package from files" on the Runner's Packages screen. Bind a channel's slots on the Packages screen, and move a version between channels with its Switch or Promote action.
- **`dbdatarunner package promote` is gone: the console sends a version from one runner group to another.** `dbdatarunner package promote` (with or without `--code`) exits with code 2 and says that the console deploys. What to do: open the Runner's Packages screen in the console and choose **Promote to another runner** on the channel (or **Promote** on a version), then pick the runner, the channels, the version and the connections of the target channel. A script that promoted between groups now needs a person to do it in the console.
- **The compose files of `dist/compose` join their Gateway at its first start; the quickstart has no `instance pending` or `instance confirm` step.** The console's `settings.yaml` gains a `setup:` section: `setup.members` lists the servers the console joins, each with its server and the folder its join request is written to. At its start the console writes a join request for each listed server that needs one, and the server's container takes it from the shared volume `join` (`dist/compose/take-join-request.sh`) and joins at its start. The compose files no longer set `DBDATAKIT_ANNOUNCE_URL`, `DBDATAKIT_ADVERTISE_URL` or `DBDATAKIT_INSTANCE_NAME`; the console's image has a folder `/join` for the volume. A `setup` section that cannot be used fails the console's start at the join step, naming the file. What to do: start a quickstart made before from nothing (`docker compose -f dist/compose/quickstart.yml down -v`, then `up` again). A compose file of your own joins its servers this way when it mounts a settings file with `setup.members` and the volume `join`, as `dist/compose/gateway.yml` does.

## The console holds no signing key

- **Changed: the suite's signer holds the publisher key, and the signed policy names it; groups have no trust store of keys.** Each version the
  console deploys is signed by the signer (`sign-version` of `signer/1`) with the suite's publisher key, and every Runner and Gateway group takes a
  signature from the publisher keys the policy names (`publishers` of `published-policy/1`). The console no longer adds a key of its own to each
  group: `PUT /api/v1/trust/{kind}/keys` and `POST /api/v1/trust/{kind}/{keyId}/revoke` are gone (404), the group's table of keys
  (`definition_publisher_key`) is dropped by the state's migration, and the console's secret `dbdatakit:server:identity:publisher-key` is no longer
  read. The Publishers page (the Gateway's `/trust`, the Runner's Publishing card) lists the policy's keys, read only. What to do: nothing for a new
  install. A version signed with the console's old key is refused when an instance prepares it again: deploy it again from the console.
- **Changed: the console signs its tokens with a management key the signer signs for an hour.** The console makes the key in memory, asks the
  signer for a `management-key/1` with its own suite certificate every 40 minutes, and each token carries it (`mk`). A server checks it against the
  suite's root and refuses a token without one. The console's secret `dbdatakit:server:identity:signing-key` is no longer read, and the published
  policy no longer carries the console's token key. Monitoring shows the console's `signer` link, whose deadline is the end of the key's hour. What
  to do: upgrade the console and every server together; a server of an earlier release refuses the new tokens, and an earlier console's tokens are
  refused by a new server.
- **New: `dbdatakit signer revoke-console`.** On the signer's machine it revokes the console's own certificate, so a console that lost the key of its
  certificate is issued a new one at its next start. What to do: nothing, unless the console lost its key.

## The console's folder for a run from a terminal is `server`

- **Changed: with no `--repo` and no `DBDATAKIT_DATA_SERVER`, `dbdatakit-console server run` keeps its files in `%LOCALAPPDATA%\dbdatakit-console\server`
  (`~/.local/share/dbdatakit-console/server` on Linux, `~/Library/Application Support/dbdatakit-console/server` on macOS) in place of `...\console`.**
  The folder has the name the Runner and the Workspace use, and the name of the installed service's folder (`%ProgramData%\DbDataKit\server`). The
  identity home's folder stays `...\dbdatakit-console\identity`. A console started this way does not look in the old folder. What to do: move the
  folder `console` to `server` in `dbdatakit-console` before you start the console, or name the old folder with `--repo`.

## A service's keys and working files can live in a volume of their own

- **New: `DBDATAKIT_VOLUME_<SERVICE>` names the folder of a service's working files, apart from its data folder.** The data folder keeps the
  settings file, the join request, `FIRST-RUN.txt`, the startup logs and the state backups; the volume keeps the secret store and its key ring, the
  certificate, the console's list of servers and its configuration in git, the Workspace's projects and git workspaces, the Runner's package cache,
  scratch folders and socket, and the caches. Unset, the volume is the data folder, so an install or a run from a terminal is unchanged.
  The images of `dist/images` set it to `/volume` beside `/data`, and the Gateway's image turns its local admin channel on, with its socket in
  `/volume/run/local`. What to do: a container started from these images before keeps its keys and certificate in `/data`, where the service no longer
  looks; start it from nothing (`docker compose -f dist/compose/quickstart.yml down -v`, then `up` again), or move every file of `/data` but the
  settings, the join request, `FIRST-RUN.txt` and `logs` into a volume mounted on `/volume`.

## A person added to a group is the target of the entry

- **Changed: the identity home records `group.member-add` and `group.member-remove` with the person's id as the target and the group in the details.** They named the group as the target before, so the entries about a person could not be found by the person's id. A server's list of operations (`GET /api/v1/operations`) gains `detail_input`, a list of input properties whose values go into an entry's details; a console of this version reads a list without it as empty. What to do: nothing; to find who changed Bo's groups, search the audit by Bo's id.

## Development mode

- **New: `server run --development` on the console, the Gateway, the Runner and the Workspace.** A request without credentials is the development
  administrator, a person each server makes at its start with every role, so nobody signs in to a development instance; the console's pages show a
  "Development mode" banner, and the Gateway writes the person's personal access token to `development-token` in its data folder. The start refuses
  the flag when a listener is not on a loopback address or the server runs as a Windows service or a systemd unit, and the startup-failure file names
  the flag. `scripts/dev-instance.sh start` uses it. What to do:
  nothing; never add the flag to an installed service.

## The Gateway's HTTP modules share one listener

- **The identity, apps, store, views, feeds and MCP modules answer on one public HTTPS listener, routed by path (`public:` in `server.yaml`, port 8817 by default); a module has a port of its own only when its `port` is set.** Before, each module listened on its own port (identity 8817, apps 8818, store 8819, views 8820, feeds 8821, mcp 8822). Now they have none unless set, and a client set to one of those ports finds nothing. What to do: point the client at the public address with the module's prefix (`https://gateway:8817/feeds/api/v1/query`, `/store/api/v1/models`, `/views/api/v1/...`, `/mcp`; the identity home and the apps host keep the paths they have), or keep the old address by setting the module's `port` (`store: { port: 8819 }`) before you start the new release. A module with `port` set is not under its prefix on the public listener. The compose file `dist/compose/quickstart-apps.yml` sets the identity and apps ports so its addresses stay.

## One `listen` setting for every listener

- **Every service and every listener of the Gateway has one setting, `listen`: an address with its scheme and port (`https://0.0.0.0:7820`), or a list of addresses. `port` and `address` are gone, with no alias.** The console, the Runner and the Workspace already had `listen:`; they now also read a list, in the file and in `--listen` (`--listen "https://127.0.0.1:7841;https://127.0.0.1:9443"`). The Gateway's `listen: { address, port }` (Flight SQL), `management`, `public` and each module's `port` and `address` are replaced by `listen`, `management.listen`, `public.listen` and `<module>.listen` (`rest.listen` for feeds). A file, an environment variable or a command-line setting that still has `port` or `address` stops the Gateway and the message names the file and the setting. What to do: in `server.yaml` write `listen: https://0.0.0.0:8815` for `listen: { address: 0.0.0.0, port: 8815 }`, `management: { listen: https://127.0.0.1:8816 }` for `management: { port: 8816 }`, and the same for each module; in a compose file or a container, `DBDATAKIT_Gateway__Listen=https://0.0.0.0:8815` for `DBDATAKIT_Gateway__Listen__Port=8815`. `https` uses the Gateway's certificate; Flight SQL takes `http` only with `tls.mode: None`.
- **A Gateway's public listener, Flight SQL and management API no longer have fixed ports (8817, 8815, 8816).** A listener with no `listen` takes the first free port of the Gateway's block, 7820 to 7839, at the first start, in the order public, Flight SQL, management, and the Gateway writes it to `config/server.yaml`; a Gateway started with no settings listens on 7820, 7821 and 7822, or the next free ports, and on the same ones after every restart. The public listener now starts in every case. A port you write is never moved: a held port fails the ports step, naming the port and the excluded ranges. What to do: a client set to 8815, 8816 or 8817 is set to the Gateway's pinned address (`config/server.yaml`, or the console's Servers page), or the Gateway is given the old ports in `server.yaml`. The container image and the compose files keep 8815 and 8816, and `quickstart-apps.yml` keeps 8817 and 8818, as `listen` settings.
- **Changed: `dbdatagateway query run` and `dbdatagateway semantic` connect to `https://localhost:7821` when `--address` is not given, the Flight SQL port a Gateway takes at its first start.** Before, they connected to `https://localhost:8815`. The examples in messages, `install.sh`, `install.ps1`, the MSI's checks and the docs name the new ports too (the console's announce port 7801, a Runner at 7840, the Gateway's Flight SQL at 7821 and management at 7822). What to do: for a Gateway that still listens on 8815, give `--address https://localhost:8815`.
- **The Gateway's settings screen edits `rest.listen` (REST feeds own address) in place of `rest.port`.** An empty box means the default and saves nothing; a list of addresses is edited in the text view.

## Every Gateway module is under a path of its own

- **On the public listener every module is under a path, set by the administrator: `/identity`, `/apps`, `/store`, `/views`, `/feeds` and `/mcp` by default (`identity.path`, `apps.path`, `store.path`, `views.path`, `rest.path`, `mcp.path`); `/` answers 404.** The identity home moves under `/identity`: its sign-in page is `/identity/sign-in`, the invitation page `/identity/invite` (the first-run invitation and `identity invite` print this address), its calls `/identity/api/auth/...`, `/identity/api/invites...`, `/identity/api/users...` and `/identity/api/access-tokens`, and its issuer is the listener's address with the path, `https://gateway:7820/identity`, with the discovery document at `<issuer>/.well-known/openid-configuration`. `/invite`, `/api/auth/...` and `/.well-known/openid-configuration` at the root answer 404. The apps host's redirect URIs follow the apps path (`https://gateway:7820/apps/-/callback`). What to do: a console, an app host or a script that stored the old issuer `https://gateway:7820` is set to `https://gateway:7820/identity` (a console's `--identity-home`, `apps.home.authority`, the authority of an OpenID client); an identity client registered at the home keeps its redirect URIs, which are the clients', not the home's; a link to `/invite#...` is `/identity/invite#...`; the Entra app registration's redirect URI is `<issuer>/upstream/entra/callback`. A module with a `listen` of its own has no path, and a home that runs on its own (`dbdatakit identity run`) keeps its issuer and its paths. The Gateway's settings screen has a box per module path; an empty box means the default.

## The Gateway's modules are under /-/ on the public listener

This replaces the entry "Every Gateway module is under a path of its own" above: the per-module `path` settings never shipped in a release.

- **Changed: every module on the Gateway's public listener is at `/-/<module>`: `/-/identity`, `/-/apps`, `/-/store`, `/-/views`, `/-/feeds` and `/-/mcp`.** The old paths (`/identity/...`, `/apps/...`, `/store/...`, `/views/...`, `/feeds/...`, `/mcp`) answer 404. Point clients at the new paths: a script reads `https://gateway:7820/-/store/api/v1/models`, a report server's feed is `https://gateway:7820/-/feeds/api/v1/queries/<model>/<name>`, an agent connects to `https://gateway:7820/-/mcp`. A module with a `listen` of its own still answers at the root of that listener.
- **Changed: the identity home's issuer on the public listener is `https://<sign-in host>:<port>/-/identity`.** Passkeys are tied to the host name, which does not change, so people keep them; tokens the home issued before the upgrade name the old issuer and are refused, so people sign in again. A console reads the new issuer when it next asks the Gateway where its home is; an app host or a client that names the issuer (`apps.home.authority`, an Entra app's redirect URI `<issuer>/upstream/entra/callback`) is set to the new address. The apps host's sign-in return address is `https://<default app host>:<port>/-/apps/-/callback`.
- **Changed: the identity home's sign-in API on the Gateway is at `/-/identity/api/v1/...` (`/-/identity/api/v1/auth/status`, `/-/identity/api/v1/invites/check`, `/-/identity/api/v1/access-tokens`).** `/-/identity/api/auth/...` without the version answers 404. The home's pages call the new paths. The console's own sign-in API stays at the console's `/api/auth/...`.
- **Changed: the public listener's health checks are `/-/health/live` and `/-/health/ready`; `/health/live` there answers 404.** `/-/health/ready` answers `{"ready": true}` with 200 or `{"ready": false}` with 503. Point a balancer's health probe at `/-/health/live`. The management and Flight SQL listeners keep `/health/live`, `/health` and `/health/ready`, and `dbdatakit-gateway health check` asks the Flight SQL listener as before.
- **Removed: the modules' `path` settings (`identity.path`, `apps.path`, `store.path`, `views.path`, `rest.path`, `mcp.path`).** A `server.yaml` that still has one stops the start with an unknown-key error naming the key and the file: remove it. The Gateway's **Server settings** form has one **Base path** box in their place.
- **New: `public.basePath` puts the whole public listener under one path, for a Gateway a proxy serves at a sub-path.** With `public: { basePath: /data }`, the store is at `/data/-/store/api/v1/...`, the health check at `/data/-/health/live`, and the issuer `https://<sign-in host>/data/-/identity`. The Gateway does not take `X-Forwarded-Prefix` as a base path.
- **Changed: an app instance's calls are under its `api/v1`, and its pages have plain names.** For the instance `sales`: the token is `POST /-/apps/sales/api/v1/token`, storage `POST /-/apps/sales/api/v1/storage`, data `/-/apps/sales/api/v1/data/models/...` (and `data/semantic/...`, `data/dashboards/...`), the about page `/-/apps/sales/about`, a custom page `/-/apps/sales/views/<name>` and its rows `/-/apps/sales/api/v1/views/<name>/rows`. The catalog is `GET /-/apps/-/api/v1/catalog`. The old paths (`_token`, `_storage`, `_data/api/v1/...`, `_about`, `_views/<name>`, `_views/<name>/_rows`, `/apps/catalog`) answer 404, and so does any other path under `/-/apps/` that is not an instance's. An app built from the template finds its instance's address from where its document was served (`instanceBase` of `@dbdatakit/view-app`); an app that wrote `/apps/<instance>/_data/api/v1/...` itself is changed to `<its address>/api/v1/data/...` and published again. A portal can no longer mount an instance at `about` or `views`: a manifest that does is refused naming the mount path.
- **Changed: the apps test setup (`DbDataGateway/templates/apps/start-apps-host.sh`) publishes the Gateway's public listener alone, on 7820.** The identity home and the apps host are under `/-/` there, and the apps host's sign-in return address is `https://localhost:7820/-/apps/-/callback`.

## The install is four services

- **The Store server is gone (plan 33 SC23); the install is four services (console, Workspace, Gateway, Runner).** `dbdatastore server`, `service`, `health`, `state` and `secret`
  answer with a sentence that names where each feature went, and the `DbDataStore` service, its MSI, its container image and its place in `dbdatakit-full` are gone. Author a model in a
  store project of the Workspace; deploy and contract its tables from the Deploy tab there (Runner tasks of the model's package, run by `dbdatastore --runner`); write rows on the Rows
  tab against a Gateway's store module and decide change requests on the console's Approvals page. The server's state database and secret store are not read any more: nothing is
  imported. `dbdatastore model put|publish|unpublish`, `storage create` and `gateway add|list|remove` stay, on a folder of models (`--repo`). Unregister the old service
  (`sc delete DbDataStore` or `systemctl disable --now dbdatastore`) before you install this release.
- **The Build server is gone (plan 33 SC23); dbdatabuild is a command line on a project folder and the runtime a Runner starts.** `dbdatabuild server` (with `project`, `proxy`
  and `schedule`), `service`, `health`, `state`, `secret` (with `send --to runner`), `lineage` and `semantic publish|rollback` answer with a sentence that names where each feature went
  (exit code 2), and the `DbDataBuild` service, its MSI, its container image, its compose file, its console screens and its place in `dbdatakit-full` are gone. Author a project in
  a build project of the Workspace and publish it from there to a Runner and a Gateway; its refresh plans run on the Runner from the first activation (`--runner-schedules` is
  accepted and changes nothing; nothing is handed back to a Build scheduler); apply a plan, acknowledge a block or load seeds as the manual Runner tasks `apply_plan`, `ack` and
  `seed` of the operations package; bind the logins on the Runner (the package's `build-login` slots). `semantic describe|query|explain|members` take `--address`; `--gateway` and
  `--server-dir` named the server's pairings and now say so. The server's state database, secret store, projects and pairings are not read any more: nothing is imported.
  Unregister the old service (`sc delete DbDataBuild` or `systemctl disable --now dbdatabuild`) before you install this release.
- **The Sync server is gone (plan 33 SC23); dbdatasync is a command line on a configuration repository and the engine a Runner runs.** `dbdatasync server` (with `pair`),
  `service`, `cert`, `secret` (with `send --to runner`), `config`, `state`, `health`, `gateway`, `update`, `launcher` and `internal` answer with a sentence that names where each
  feature went (exit code 2), and the `DbDataSync` service, its MSI, its launcher and updater, its container image, its compose file, its screens in the console
  (`Shared/web/sync`) and its place in `dbdatakit-full` are gone. Author replications in a sync project of the Workspace (or as the files of a repository) and publish them
  with the Workspace or `dbdatasync package publish --to runner`; run now, pause, bulk loads, verifications, resyncs and the `provision` task are Runner tasks; bind the logins
  on the Runner. The checks stored with a replication (`checks:` of `task.yaml`) are kept and published but not evaluated until the Runner evaluates them. The server's state
  database, secret store, `server.yaml` and pairings are not read any more: nothing is imported. Unregister the old service (`sc delete DbDataSync` or
  `systemctl disable --now dbdatasync`) before you install this release.
  The Runner's own screen sets a connection's run login on a runner package's connections card (*Set the login*), in place of
  `dbdatasync secret send --to runner`; a replication set's Apply (provisioning) runs as its `provision` task on the Runner.
- **Changed: the console, the Runner and the Workspace listen on new default ports, from the suite's range 7800 to 7899.** With no `--listen`, a
  first start takes the default of its service, or the next free port of the service's sub-block, and writes it as the `listen:` line of its settings
  file (`settings.yaml` in the console's folder, `server.yaml` in the Runner's and the Workspace's); later starts use that port. The old and the new
  defaults:

  | Listener | Old default | New default (sub-block) |
  | --- | --- | --- |
  | the console (`dbdatakit server run`) | 8480 | 7800 (7800 to 7819) |
  | the identity home on its own (`dbdatakit identity run`) | 8482 | 7819 (a fixed default, never chosen or written) |
  | the Runner (`dbdatarunner server run`) | 8495 | 7840 (7840 to 7859) |
  | the Workspace (`dbdataworkspace server run`) | 8471 | 7860 (7860 to 7879) |

  What to do: a server started with `--listen` (the container images, the compose files, a service registered with its own address) keeps its
  port. For any other, change what points at the old port: a browser's bookmark, an `instances.yaml` entry or a publisher's paired address (pair
  again on the new address), a firewall rule. To keep an old port, add `listen: https://127.0.0.1:8495` (with the server's own host and port) to the
  server's settings file before you start the new release. `health check` asks the new default address; give `--url` for a server on another port.
  The Gateway's listeners keep 8815 to 8822 for now.
- **Changed: the console's and the Gateway's container images and the compose files of `dist/compose` use the suite's ports.** The old and the new
  ports inside the container:

  | Listener | Old | New |
  | --- | --- | --- |
  | the console (`DbDataKit/Dockerfile`) | 8480 | 7800 |
  | the console's announce port (the compose files' `DBDATAKIT_ANNOUNCE_URL`) | 8481 | 7801 |
  | the Gateway's Flight SQL (`DbDataGateway/Dockerfile`) | 8815 | 7821 |
  | the Gateway's management API (on the container's loopback address unless a compose file widens it) | 8816 | 7822 |
  | the identity home and the apps host of `quickstart-apps.yml` | 8817, 8818 | 7823, 7824 |

  Both images check their health with a bare `health check`; the Gateway's image has a health check now. What to do: in your own compose file or
  `docker run`, change the right-hand number of each `ports:` entry to the new port, and change `DBDATAKIT_ADVERTISE_URL` and the console's
  `--public-url` if you set them. To keep the old address on the host, map it to the new port (`"8480:7800"`) and start the console with
  `--public-url https://localhost:8480`, because a passkey is bound to the address people open.
- **The catalog cache of a draft is `catalog-cache/2`.** `catalog-cache.yaml` now records, per connection, where and when it was read (`read`), its databases
  and schemas (the empty ones too) and foreign and unique keys. A draft's `catalog-cache.yaml` of format 1 is refused by the draft's check, the Catalog tab,
  `dbdatasync provisioning plan --from-cache` and `dbdatabuild project import --from-cache`, naming the file: delete it and refresh the catalog of each
  connection (the Catalog tab), then commit the new file.

## The host service installs with install.sh on Linux

- **New: `install.sh --system` installs the host service, `dbdatakit`, from its release.** It checks the release's zip and `images.json` against
  `SHA256SUMS`, puts the program in `/opt/dbdatakit`, writes `/etc/dbdatakit/host.yaml` with each service's image and the runtime image of the release by its digest
  (`dbdatakit settings init --images`) when the file is not there, and writes the systemd unit `dbdatakit` (`dbdatakit service unit`). The host's
  zip carries its own .NET runtime, so the machine needs Docker or rootful Podman and nothing else. What to do: name the state database in `host.yaml`
  and make each service's login, run `systemctl enable --now --no-block dbdatakit`, then store each login's password with the service's
  `secret set` (docs/host-service.md, "Install it on Linux").
- **Changed: the Gateway's container image listens on its management port, 7822, on the container's addresses.** Before, it listened on the
  container's loopback address, and the host service gave the Gateway's container a variable that widened it. The image still does not expose the
  port. What to do: a `docker run` of the Gateway's image that publishes 7822 with `-p 7822:7822` now reaches the management API on every address of
  the machine; publish it on the loopback address (`-p 127.0.0.1:7822:7822`) or not at all.
- **Removed: the compose files of `dist/compose`.** CI's test of the images now installs the host service with `install.sh` and starts the services
  through it. The apps test (docs/apps-testing.md) starts the console and the Gateway through the host service. What to do: a script that ran a
  compose file of `dist/compose` starts the images with the host service instead (docs/host-service.md).
- **New: the console's Bindings page lists what the host service runs, read only.** Its section "What the host runs" shows each service the host
  runs with its image's digest, its state (`running`, `starting`, `unhealthy`, `stopped`, `refused` or `not started`) and the result of the checks
  the host makes before it starts a service, its host folder's among them, with the reason the host gave when it did not start one. The console asks the host through its endpoint (`GET /api/host/services`, for a
  viewer or an administrator). A console that runs outside the host service says so in that section. What to do: nothing.

## The four services install only through the host service

- **Removed: the MSI of every product, and the single-server Scoop package `dbdatakit-full`.** The console, the Gateway, the Runner and the
  Workspace run in containers under the host service, `dbdatakit`, on Linux (`install.sh --system`) and on Windows (`dbdatakit service install`,
  which runs the suite in the VM keeper's VM). What to do: install the host service (docs/host-service.md). On a Windows machine installed with the
  MSI or `dbdatakit-full`, uninstall it first (Add/Remove Programs, or `scoop uninstall -g dbdatakit-full`).
- **Removed: the Windows zips and the Scoop manifests of the console, the Gateway, the Runner and the Workspace.** Each ships one linux-x64 zip,
  which its image is built from and which `install.sh` installs for running the service as a process. The ODBC proxy keeps its Windows zips and its
  Scoop packages. What to do: nothing, unless a script downloads a `-win-x64.zip` of one of the four; it runs them through the host service instead.
- **Removed: the `service` noun of `dbdatakit-console`, `dbdatakit-gateway`, `dbdatakit-runner` and `dbdatakit-workspace`, and
  `dbdatakit-console setup single-server`.** None of the four registers a Windows service or a systemd unit any more; the host service is the one
  service registered on the machine, and it joins the services to the console by itself. Each command stops with exit code 2 and a message that
  names the host service. What to do: on a machine where one of the four was registered as a service, remove the registration with the release
  you installed it with, or by hand (`sc.exe delete DbDataGateway`, `systemctl disable --now dbdatakit-gateway`), then install the host service.
- **Removed: `install.ps1 -InstallService` and `-AnnounceUrl`, and `install.sh --announce-url`, `--bundle-token-file` and `--sandbox-gvisor`.** Each
  stops the install with a message that names what replaces it: the host service, the ODBC proxy's Scoop package, the console's Add a server
  page, and the host service's sandboxed runs. What to do: drop the option from your scripts.
- **Changed: `pair` of the four services restarts nothing.** It writes the join request and says to start the server with `server run`; the server
  joins at its next start. What to do: nothing.
- **Removed: the Windows CI runs of the console's, the Runner's and the Workspace's suites.** The Gateway's Windows job runs only the tests of its
  32-bit ODBC worker. What to do: nothing.

## The Gateway reads 64-bit ODBC drivers only

- **Removed: the Gateway's 32-bit ODBC worker (`dbdatagateway-worker.exe`) and the data source setting `Bitness`.** The Gateway runs every
  source in its own process, with the 64-bit drivers installed beside it. A Gateway configuration that names `Bitness` (`Gateway:DataSources:<name>:Bitness`)
  or the `Worker` section is refused at start as an unknown key (`DBP-104`), and a connection file whose `extensions.gateway` names `bitness`
  is refused with "not a serving policy field". What to do: remove those keys. Read a source that has only a 32-bit driver through the 32-bit
  ODBC proxy (`dbdatakit-proxy-x32`, docs/odbc-proxy.md) from a Runner task.
- **Removed: the Windows CI runs of the Gateway's, Build's, Sync's and the Store's suites, and the Windows leg of the PDF export job.** Windows
  legs run only for the host service, its front, the VM keeper, the ODBC proxy and the shared libraries they use. What to do: nothing.
- **Removed: `scripts/fetch-chromium.ps1`.** The pinned Chrome for Testing is fetched with `scripts/fetch-chromium.sh`; the PDF export runs in the
  services' Linux containers. What to do: on Windows, use `scripts/fetch-chromium.sh` from Git Bash or WSL.
- **Changed: the workflow Test loop runs on `ubuntu-latest` by default.** What to do: pass `-f os=windows-latest` to loop a test on Windows.

## DbDataBuild is released for Linux only

- **Removed: DbDataBuild's Windows release.** A Build release carries `dbdatabuild-v<version>-linux-x64.zip` only, so it has no `install.ps1` and
  no Scoop manifest (the `install.ps1` and `dbdatabuild.json` of the fixed `dbdatabuild/dist` release keep their last version and are not updated). What to do: on Windows, uninstall the Scoop
  package (`scoop uninstall dbdatabuild`) and install the Linux release in WSL with `install.sh`. The Build runtime package a Runner takes is not
  changed.

## Removed commands, servers and options are answered as unknown

- **A command, option or server that was removed is answered as any unknown one, without a sentence about where its feature went.** `dbdatabuild server`, `service`, `health`, `state`, `secret`, `lineage`, `semantic publish` and `semantic rollback`, `dbdatasync server`, `dbdatastore server`, `service`, `health`, `state` and `secret`, `dbdatakit runner`, `dbdataworkspace publisher`, and `dbdatarunner package pair`, `package publish` and `package promote` say they are not a command or not a verb, with exit code 2. `dbdatasync package publish` refuses `--server` and `--code` as unknown options, `dbdatabuild project publish` refuses its former sending options the same way, and `dbdatagateway apps publish --to` prints its usage. The console refuses an announcement from a Build, Sync or Store server as a product it does not manage, and its Servers page no longer shows a note beside one still listed. What to do: remove such a server from the Servers page, and take the removed commands out of scripts; packages and apps reach a Runner or a Gateway through the console's deploy.

## The Gateway's command line drops `datasource adopt` and the `apps store-*` verbs

- **`dbdatagateway datasource adopt`, `apps store-pair`, `apps store-list` and `apps store-remove` are gone and are answered as unknown commands (exit code 2).** What to do: adopt a data source from the console's Data sources page (the Gateway's `POST /api/v1/data-sources/<name>/adopt`); an app reads the models published to its Gateway's group, so nothing replaces the Store pairing.

## Tasks that change table structure start only from the console

- **A task with `capabilities: [ddl]` runs only on the console's signed approval.** A package task that creates, alters or drops tables can declare the capability `ddl`; it must then have no schedule and no trigger but `manual`. The Runner refuses a run of it from its own screens, `tasks run` and any paired client that does not carry the console's approval (403, audited as `runner.task.run`), and its task page shows no Run now button. The console starts it with `POST api/runner-runs/<server>/<package>/<channel>/<task>` after a person approves the exact statements. A dry run needs no approval. Packages that do not declare `ddl` are unchanged. A Runner older than this release ignores the capability, so upgrade the Runner before relying on it.

## The master key's passphrase asked without echo

- **Changed: `dbdatakit key export` and `dbdatakit key import` ask for the passphrase at a terminal without showing it**, as `secret key-backup` does; an export asks twice and stops when the two differ. A passphrase piped on standard input is still read from its first line. What to do: nothing; scripts that pipe the passphrase work as before.

## The host service knows each service it joins by its instance id

- **Changed: the host service asks the console whether it lists a service by the service's instance id, not by an address that names the service.** A console that lists another machine's Runner at `https://runner:7840` no longer counts as listing this machine's Runner, so this Runner gets its join request; a Runner the console lists under its id is joined wherever its address is now. After the host service itself starts again, a stopped service is started first and joined, with one more start, only if the console does not list its id; a container made again at an upgrade joins again under the id it has. What to do: nothing.
- **New: `server id` on the Gateway, the Runner and the Workspace prints the instance id a console lists the server under** (`dbdatakit-runner server id`), without making one; before the server's first start it exits 1.

## A service's state password made again in one step

- **New: `dbdatakit state reset <service>` gives a service's login in the state container the host starts a new password and stores it in the service's own store.** When the login and the store no longer hold the same password, the service stops at its state step with "password authentication failed" and the host restarts it again and again. The command stops the service, stores the new password from a short-lived container of the service's image that runs nothing of the service (`dbdatakit-<service>-state-reset`, no network), then starts the service again. What to do: nothing; run it when a service keeps failing its state login. On an external server, set the password there and use `dbdatakit state password <service>`, which now also works while the service keeps stopping at its state step: it stores the password through the same short-lived container.

## A Runner's slots bound from its command line

- **New: `dbdatakit-runner package bind <package> <slot>=<connection>... [--channel <name>]` binds a package's connection slots in the Runner's own state.** It is the development path beside `package install`, as the Packages screen binds them: a version that declares a slot installs only once the slot is bound in the channel, a channel other than `prod` that would use the connection `prod` uses is refused, and each bind is audited as `runner.package.bind`. What to do: nothing; to install a package with slots from a terminal, bind its slots first.

## A Runner dry run only for a task that declares one

- **Breaking: `tasks run --dry-run` and `{"dry_run": true}` on `POST /api/v1/tasks/<package>/<channel>/<task>/run` are refused for a task whose manifest does not declare the capability `dry-run`.** Such a task ignored the flag and ran for real: a Sync drain loaded its target, `provision` created tables, a Build refresh loaded its target, a Store `deploy` with `dry_run=false` created tables. The command now exits 1 and the API answers 400, naming the task and saying it would run for real; nothing is queued and the refusal is audited as `runner.task.run`. A `ddl` task's dry run needs no approval only when the task declares `dry-run`; a `ddl` task without it cannot be dry-run, so it starts only on the console's approval. The built-in packages declare it for Build's `apply_plan`, `ack`, `sample_data`, `tests`, `status`, `compare`, `check` and `preflight`, and for Sync's `preflight`. What to do: republish a Build project or a Sync set so its manifest carries the capability; for your own package, add `capabilities: [dry-run]` to a task only when every write its run makes honours `Run.DryRun`. A version published before this release declares nothing, so every dry run of it is refused until it is republished.

## Names

- **Breaking, no migration: every remaining product-prefixed environment variable is renamed to `DBDATAKIT_` (plan 33 SC31a).** No product prefix survives (`DBDATA<PRODUCT>_`, `DBGATEWAY_`, `DBPROXY_`, `DBDATA_`); the old names are **refused, with no alias**: a service or command that finds one set stops and names the new one. Rename them wherever you set them (unit files, `.env` files, compose files, the machine's variables, CI):
  - announcing and pairing: `DBDATAKIT_CONSOLE_URL` is `DBDATAKIT_URL`, `DBDATAKIT_CONSOLE_ANNOUNCE_URL` is `DBDATAKIT_ANNOUNCE_URL`, `DBDATAKIT_CONSOLE_ANNOUNCE_LISTEN` is `DBDATAKIT_ANNOUNCE_LISTEN` (`DBDATAKIT_ADVERTISE_URL` and `DBDATAKIT_INSTANCE_NAME` stay);
  - secrets and keys: `DBDATA_SECRET_<NAME>` is `DBDATAKIT_SECRET_<NAME>` (the rest of the name is the secret's name as before: `DBDATA_SECRET_DBDATA_SYNC_CONNECTION_ORDERS` is `DBDATAKIT_SECRET_DBDATAKIT_SYNC_CONNECTION_ORDERS`, because the secret's name changed too: see the entry on secret names), `DBDATA_SECRETS_KEY_FILE` is `DBDATAKIT_SECRETS_KEY_FILE`, `DBDATA_SIGNING_KEY` is `DBDATAKIT_SIGNING_KEY`, `DBGATEWAY_PASSWORD` is `DBDATAKIT_GATEWAY_PASSWORD`, `DBGATEWAY_WORKER_SECRET` is `DBDATAKIT_GATEWAY_WORKER_SECRET`;
  - connection logins of Build: `DBDATA_BUILD_<CONNECTION>_READ` and `_WRITE` are `DBDATAKIT_BUILD_<CONNECTION>_READ` and `_WRITE` (the same rule, `LoginEnvironment`, serves every product: `DBDATAKIT_<APP>_<CONNECTION>[_READ|_WRITE]`);
  - upgrade: `DBDATA_UPGRADE_CHANNEL`, `_MIRROR` and `_REPO` are `DBDATAKIT_UPGRADE_CHANNEL`, `_MIRROR` and `_REPO`;
  - one service's settings: `DBDATARUNNER_CHANNELS`, `_GROUP`, `_MAX_ARTIFACT_BYTES`, `_ACTIVATION_MAX_WAIT_SECONDS`, `_TASK_ENVIRONMENT` and `_CLIENT_DIR` are `DBDATAKIT_RUNNER_<same>`; `DBDATAGATEWAY_CLIENT_DIR` is `DBDATAKIT_GATEWAY_CLIENT_DIR`; `DBDATASYNC_API_URL`, `_RUNNER_TOKEN` and `_STATE_ENDPOINT` are `DBDATAKIT_SYNC_<same>`; `DBDATABUILD_ACTOR`, `_CHECK_RESULTS`, `_DUCKDB_CLOCK_OVERRIDES`, `_POLYGLOT_PATH` and `_STATEMENT_LOG_DIR` are `DBDATAKIT_BUILD_<same>`;
  - the Gateway's settings: the configuration prefix is `DBDATAKIT_`, so `DBGATEWAY_Gateway__Management__Port` is `DBDATAKIT_Gateway__Management__Port` (the section stays `Gateway`; the old `DBPROXY_Proxy__...` spellings are `DBDATAKIT_Gateway__...`). The other `DBDATAKIT_*` variables of the suite are visible to the Gateway's configuration and ignored, because none is under `Gateway`;
  - what a parent hands a child (not refused, a parent sets them): `DBDATA_CHILD_ENDPOINT` and `_TOKEN` are `DBDATAKIT_CHILD_ENDPOINT` and `_TOKEN`, `DBDATA_PARENT_PID` and `_START` are `DBDATAKIT_PARENT_PID` and `_START`, `DBDATA_BUN` is `DBDATAKIT_BUN`; the `DBDATA_<APP>__A__B` configuration form of the shared `DbDataKit.Config` library is `DBDATAKIT_<APP>__A__B`; a Dockerfile written by `DbDataKit.Hosting.Systemd` sets `DBDATAKIT_DATA` (it set `DBDATA_DATA_DIR`, which nothing read).
  `scripts/check_env_names.py` fails on any product-prefixed name in a tracked file (the variables of tests are in the entry below).
- **Changed: the variables of tests, harnesses and CI are `DBDATAKIT_TEST_<NAME>` (plan 33 SC31b).** `DBDATA_TEST_*`, `DBKIT_TEST_*`, `DBDATASYNC_TEST_*`, `DBDATABUILD_TEST_*`, `DBGATEWAY_TEST_*`, `DBDATA_E2E_*`, `DBDATA_REQUIRE_*`, `DBGATEWAY_REQUIRE_*`, `DBGATEWAY_LIVE_*`, `DBDATA_UPDATE_GOLDEN` and the others of the same kind are now `DBDATAKIT_TEST_<same without the product prefix>` (`DBDATA_TEST_SQLSERVER` is `DBDATAKIT_TEST_SQLSERVER`, `DBKIT_TEST_MSSQL` is `DBDATAKIT_TEST_MSSQL`, `DBGATEWAY_REQUIRE_SQLSERVER` is `DBDATAKIT_TEST_REQUIRE_SQLSERVER`); names that meant the same became one (Sync's `DBDATASYNC_TEST_MSSQL_SERVER` is `DBDATAKIT_TEST_MSSQL`, Gateway's `DBGATEWAY_TEST_SQLSERVER` is `DBDATAKIT_TEST_MSSQL_SERVER`). `testenv/testenv.sh env <suite>` prints the new names; `docs/testing-environment.md` has the whole table to translate a shell profile or a CI secret store. Nothing reads an old test name and nothing refuses one, except that a leftover `DBGATEWAY_` or `DBPROXY_` variable of any kind, `DBGATEWAY_TEST_...` included, in a Gateway's or another service's environment is now refused like the other old Gateway settings.
<!-- secret-names:begin -->
- **Breaking, no migration: secret names are `dbdatakit:<service>:<kind>:<name>[:<part>]` (plan 33 SC31c).** The names of the secrets follow the environment variables (`DBDATAKIT_`): the root `dbdata` is `dbdatakit` and the second segment is the service, `server` (the DbDataKit console), `gateway`, `runner`, `sync`, `build`, `store` or `workspace`. **A store written under the old names is not read, moved or renamed, and there is no alias:** a secret stored as `dbdata:...` is simply not found under its new name, and a reference `secret:dbdata:...` in a file finds nothing. Set each secret again under its new name (`secret set <new name>`, or the screen that stored it) and change each reference you wrote by hand (connection files, `git_credential`, `password_secret`, `connection_string_secret`, `api-key-secret`, a state connection's `Password=secret:...`); remove the old entries with `secret delete <old name>`. The environment variable and the credentials-directory file of a secret follow its name: `DBDATAKIT_SECRET_DBDATA_SYNC_CONNECTION_ORDERS` is `DBDATAKIT_SECRET_DBDATAKIT_SYNC_CONNECTION_ORDERS`, and the file `dbdata_sync_connection_orders` is `dbdatakit_sync_connection_orders`. The Gateway no longer looks for secrets stored as `dbdata:proxy:*` (the check of the rename DbDataProxy to DbDataGateway); the old names of every product are simply not found. `scripts/check_secret_names.py` fails on any tracked file that names a secret `dbdata:...`.

  | Old | New |
  | --- | --- |
  | `dbdata:sync:connection:<name>[:run\|read]` | `dbdatakit:sync:connection:<name>[:run\|read]` |
  | `dbdata:sync:config:<key>` | `dbdatakit:sync:config:<key>` |
  | `dbdata:sync:test:...` | `dbdatakit:sync:test:...` |
  | `dbdata:build:connection:<connection>:read\|write` | `dbdatakit:build:connection:<connection>:read\|write` |
  | `dbdata:build:git:<name>` | `dbdatakit:build:git:<name>` |
  | `dbdata:gateway:ds:...`, `datasource`, `connection`, `identity:...`, `state:session-key`, `managed-<client>:<name>`, `tls:...`, `apps:signing-key` | the same under `dbdatakit:gateway:` |
  | `dbdata:proxy:datasource:...` (a legacy name from before the rename to Gateway) | `dbdatakit:gateway:datasource:...` |
  | `dbdata:workspace:publisher-key:<name>` | `dbdatakit:workspace:publisher-key:<name>` |
  | `dbdata:runner:...` | `dbdatakit:runner:...` |
  | `dbdata:console:state:<name>` (a state connection's password) | `dbdatakit:server:state:<name>` |
  | `dbdata:console:model-provider:<name>:key` | `dbdatakit:server:model-provider:<name>:key` |
  | `dbdata:kit:console:signing-key` and `signing-key-next` (the console's identity) | `dbdatakit:server:identity:signing-key` and `signing-key-next` |
  | `secret list` with no prefix lists `dbdata:` | it lists `dbdatakit:` |
<!-- secret-names:end -->
- **Changed: `kit` is no longer a name of the control service.** The id goes wherever it was still read or written:
  - CI: the suite `kit` is `console`. The pull request's and the promotion run's job `kit` is `console`, so its jobs show as `console / test
    (ubuntu-latest)` where they showed `kit / test (ubuntu-latest)`; `scripts/affected.py` answers under `console`; the artifacts `kit-test-<os>`,
    `kit-servers` and `kit-playwright` are `console-test-<os>`, `console-servers` and `console-playwright`. What to do: a filter, a saved search or a
    script that names the old jobs or artifacts uses the new names.
  - State: the login of a state database is `dbdatakit_console` for the program `dbdatakit` (or a scope with no service), as before; a scope that
    records the service as `kit` is no longer read as the console and gets a login of its own (`dbdatakit_kit`). What to do: nothing for an installed
    console, which records `dbdatakit`.
  - Secrets: `scripts/rename_secret_names.py` no longer rewrites `dbdata:kit:console:signing-key` (the rename is done; the table above has the name),
    and `scripts/check_secret_names.py` no longer looks for `DBDATAKIT_SECRET_DBDATA_KIT_`.
  - `scripts/check_kit_name.py` fails on any tracked text that uses "kit" alone as a name ("Kit's tests", `kit-tests`, `KIT_DIR`, `KitEngines`,
    `Kit\console`), and allows the kits that say which kit they are (DbDataKit, Build's agent kit, Slack's Block Kit). Test names changed with it:
    the Jobs test package is `jobs-tests` (was `kit-tests`), the helper `JobsEngines` (was `KitEngines`).
- **Changed: the Gateway's Windows service is `DbDataGateway`, and the four services have new descriptions.** `dbdatagateway service install` registers `DbDataGateway`, running as `NT SERVICE\DbDataGateway` (it was `dbdatagateway`). Windows compares service names without case and makes the account's SID from the upper-case name, so a Gateway registered by an earlier release is the same service with the same account, and `Start-Service dbdatagateway` still works. An MSI upgrade keeps the registration as it is; `dbdatagateway service install` from an elevated prompt updates its description, and `dbdatakit-full` registers it again under the new spelling on `scoop update`. The console, Gateway, Runner and Workspace services carry the descriptions listed in `docs/install.md`, "Service names, accounts and descriptions"; run each product's `service install` again to update an existing service. `dist.json` gives no service name for these four products any more: the installers read it from the suite's table.
- **Changed: each service's systemd unit carries the same description as its Windows service, and each Windows service's display name is its
  service name (`DbDataGateway`, where an earlier Gateway showed `dbdatagateway`).** `systemctl status dbdatarunner` shows `DbDataKit runner: runs
  published tasks ...`. What to do: run `install.sh --system` of the new release again, which rewrites a unit that differs, and on Windows run each
  product's `service install` again from an elevated prompt.

- **New: `service check`.** In `dbdatakit`, `dbdatagateway`, `dbdatarunner` and `dbdataworkspace`, `service check` checks the service's registration, its account and the permissions of its folders, then prints the startup-failure file of its last start (or that there is none). Its last line is `Check: OK (<n> warning(s)).` or `Check: <n> failure(s).`; it exits with code 1 when a check fails, so a script can run it after `service install`.

- **Changed: a server refuses to start on a data folder another account could change, unless told to skip the check.** At start, the console, the Gateway, the Runner and the Workspace check their data folder: on Linux and macOS it must be owned by the service's account and not writable by every account; on Windows its access list must not let Everyone, Users, Authenticated Users, Anonymous, Guests or Interactive write to it. A folder that fails stops the start at the folder step, and `startup-failure-<program>.txt` names the folder, its owner, what is wrong and the switch. For a test's folder or a checkout, start with `--skip-folder-permissions-check` (also on `service install`, which puts it on the registered command line) or set `startup: { skip_folder_permissions_check: true }` in the server's settings file; the server then warns at every start, `service check` names it, and the console's Bindings page lists it under "Posture choices". A folder `service install` made already passes. Scripts that start a server from a terminal on a shared folder (the CI runner's temporary folder on Windows, for example) give the flag.

## A Workspace project's runs go through the console

- **Changed: the Runs and Provisioning tabs of a Sync or Build project, and the Deploy tab of a Store project, run what the console deployed.** They find the Runner, package, channel and version in the console's record of the newest deploy of a build of the draft, and start runs, read them, test a connection's login and run a Store model's contract through the console as the signed-in person (`POST /api/deploys/<deploy>/runs`, `GET /api/deploys/<deploy>/runs/<run>`, `POST /api/deploys/<deploy>/binding-test`, `POST /api/deploys/<deploy>/contract`). The Deploy tab's dry run stages the model's package through the console's deploy. The person needs the approver role on the Workspace server to start a run, and the Runner's own roles (operator to run, administrator to test a login). The console's audit records `build.run`, `build.binding_test`, `build.contract` and `build.contract.allow_consumer`. A contract step asks every Gateway the console manages who reads what it drops. What to do: publish a build from the Builds tab before you run it; a version the Workspace server published with its own publisher key is not offered on these tabs.
- **Changed: the Catalog tab's refresh from a Gateway goes through the console.** The form offers the Gateways the console manages and the draft's connections; the console asks the Gateway for the data source's tables and columns as the signed-in person (`POST /api/workspace-catalog/<workspace server>/<project>/gateway-read`). The tab shows what changed before **Accept** puts the new cache in the draft as an unsaved edit, as a read from a Runner does; the person saves the draft to keep it. Before, the Workspace server asked the Gateway with its own publisher key and wrote `catalog-cache.yaml` itself, and the console refused that call. A data source made by hand is still read only after the person confirms it. What to do: nothing; the person needs a role on the Gateway that may read the data source's catalog (an administrator reads any; a publisher reads those the console's deploys made).
- **Changed: the Rows tab of a Store project offers the Gateways the console manages that serve the model.** The tab reads the console's list of Gateways and asks each one's store, through the console's relay as the signed-in person, which models it serves; a Gateway paired with the Workspace server under Publisher keys is no longer what it offers. A Gateway that does not answer is named under the pickers with the reason. Rows are read and written through the console's relay as before. What to do: publish the model to a Gateway the console manages (the Builds tab) and deploy its tables (the Deploy tab).
- **Fixed: a task marked `manual: true` runs from a version that is staged and not served.** The Runner refused it as if it had a trigger, so a Sync set's `provision` and a Store model's `deploy` and `contract` could not run before their version was served. A task with a schedule or another trigger is still refused. What to do: nothing.
- **New: a Workspace screen stores a development login's password on a Runner through the console.** `POST /api/workspace-dev-logins/<workspace server>/<project>` (with the Runner, the channel, the project's connection, the user and the password) stores the password in the Runner's secret store as the signed-in person, under `dbdatakit:runner:dev-login:<package>.<channel>.<slot>:password`, for any channel the person picks, `prod` included. The user is not stored as a secret; the answer gives it back as plain text, with the name of the password's secret. The Workspace server is asked only which package the project becomes, and never receives the login. What to do: nothing; the person needs the Runner's admin role to store a secret.
- **Set up for development binds the slot.** `POST /api/workspace-dev-logins/<workspace server>/<project>` takes `draft`, the draft whose connection file is copied. With it, the console stores the password on the Runner as before, puts the draft's connection there as the copy `<package>-<slot>-<channel>` (the user as plain text, the password a reference to `dbdatakit:runner:dev-login:<package>.<channel>.<slot>:password`) and binds the connection's slot of the package in the channel to it, all as the signed-in person. The answer adds `copy`, `file`, `version`, `bound`, `unresolved` and `steps`; a bind the Runner holds for an administrator's confirmation answers 409 with `needsConfirmation`. The channel picker's **Set up for development** sends the draft, so the channel binds the slot without an administrator binding it by hand. A request without `draft` stores the password only, as before. What to do: nothing; the person needs the Runner's admin role, as for storing the login.
- **Changed: deploying a build, and running what it deployed, needs only that you may read the project on the Workspace server.** `POST /api/deploys` and the calls on a deploy (`.../runs`, `.../runs/<run>`, `.../binding-test`, `.../contract`, `.../activate`) no longer ask for the approver role on the Workspace server. The console asks the Workspace server for the project as you, and a person who may not read it is refused in the Workspace server's words ("Workspace does not let you read the project 'orders': This needs the viewer role."). The Runner or Gateway decides the rest from your roles there: publisher to deploy, operator to run, administrator to test a login or activate a version held for its preflight. What to do: give the people who deploy a role on the target. A viewer of a project who holds the publisher role on a Runner can now deploy the project's builds there.
- **New: a draft's connection is tested on a Runner before anything is published.** `POST /api/workspace-catalog/<workspace server>/<project>/binding-test` (with the Runner, the channel, the connection and optionally the login's role) asks the Runner's binding test for the project's package, the channel and the connection's slot, as the signed-in person; no build or version is needed. The answer lists each step (binding, connection, login, connect) as passed, failed or not tried, and never holds a value. The console asks the Workspace server only whether the person may read the project, and audits the test as `build.binding_test`. What to do: nothing; the person needs the admin role on the Runner, as for the test of a deployed version.
- **A draft is read on a Runner before it is ever published.** The channel picker lists every channel the Runner serves, each with the binding it holds for the connection's slot (`GET .../channels`). In a channel that holds no version of the package, the Runner's `discover` and `describe` read any slot the channel binds for it, whatever other channels hold; a channel that holds a version reads only the slots that version declares. So after **Set up for development** binds it, **Refresh**, **Describe columns** and **Test** read the draft's connection with nothing published. The Runner has a new read, `GET /api/v1/metadata/channels?package=<package>` (the viewer role): the channels it serves, the bindings it holds for the package, and whether it holds a version. What to do: nothing; an older Runner lists only the channels that hold a version of the package, and there a build of the draft published to the channel still comes first.
- **Set up for development offers `prod` like any other channel that does not bind the connection's slot.** The picker lists the unbound channels, those other than `prod` first, and shows the warning a read in `prod` shows when `prod` is picked. The console stores the login for `prod` as it does for `dev`, under `dbdatakit:runner:dev-login:<package>.prod.<slot>:password`, and binds the slot in `prod` to the copy `<package>-<slot>-prod`. What to do: nothing; the person needs the Runner's admin role, as for any channel. A package already served in `prod` runs with the login stored this way once the slot is bound to the copy.
- **Fixed: a Sync set's `discover` asks a bound `metadataProvider` script for the connection's database.** The script is asked for the database the connection file names (`address.database`, or `extensions.sync.database`), and for `""` only when the file names none; before, it was always asked for `""`, so a script that hands the name on to SQL Server's catalog failed. A connection with no script is read by its driver in the database the connection opens, as before. What to do: nothing; build and stage the set again so the channel runs the new `discover`.
- **Changed: a Sync project's provisioning plan says who runs a missing table's `CREATE TABLE`.** `dbdatasync provisioning plan --from-cache` keeps the statement whether **Create target table if missing** (`createTargetTableIfMissing`) is on or off, and adds a warning that says which: with it on, the first pass creates the table; with it off, a pass does not, and fails until the person applies the statement or creates the table. The same is said of **Alter target columns if missing or changed** for an `ALTER TABLE`. The Files area's Provisioning tab now plans with the draft's unsaved edits, as the Designer's tabs do, and says how many it included. What to do: nothing.
- **Build and stage offers `prod` like any other channel.** When a read of a connection by the set's own package finds no build of the set in `prod`, the panel offers **Build and stage for prod** with the warning a read in `prod` shows. It stages the build in `prod` through the console's deploy (no `serve`), so the version is not served and no preflight runs; the Runner's roles and bindings decide whether the person may stage there. What to do: nothing; the person needs the Runner's publisher role in `prod`, as for any channel.
- **Fixed: a build staged in `prod` through the console without `serve` stays staged.** The console stages it with a hold, as it does for a version waiting for its preflight; before, the Runner activated it by itself once it had prepared it, so **Build and stage for prod** served the build in `prod` a moment later with no preflight. The Runner's package lists `prod` as `held` with who staged it. What to do: to serve such a version, activate it on the Runner as an administrator, or deploy the build to `prod` with `serve`, which runs its preflight.
- **New: the console takes over what a Workspace server's publisher key published on a Gateway.** An administrator of the Gateway asks `POST /api/deploys/handover` with `{"gateway": "<name>"}` once per Gateway; the console asks the Gateway, as that person, to hand each client whose id starts with `workspace-` to the console (`PUT /api/v1/settings/handovers/<client>` with `{"to": "<console id>"}`, new on the Gateway's shared publish API with `GET /api/v1/settings/handovers` and `DELETE .../<client>`). The Gateway records the hand-over and each definition whose owner changes in its audit (`definition.handover`, `definition.owner`); the console audits `gateway.handover`. Afterwards the console's deploys publish over those data sources, models and views with no adoption, and the Workspace server's key can no longer change them. What to do: run it on each Gateway the Workspace server published to before its publisher keys are removed.

## A sync project's Designer edits a replication

- **New: a replication's page in the Designer of a Workspace sync project.** It has the tabs Overview (the source and target connections and databases, the schedule) and Table Mappings (the source's tables with **Create mappings**, and a mapping's two sides and **Column Mapping**), with **Enabled**, **Save settings** and **Delete** in its chrome. The databases, tables and columns are those of the draft's `catalog-cache.yaml`. Each change is an unsaved edit of the draft's file, the same one Files shows, and keeps the file's comments and the keys the page does not show. What to do: nothing; everything the page does not offer is still edited in Files.
- **New: the Workspace answers a sync draft's authoring questions in its own process.** `GET .../sync/script-slots`, `POST .../sync/capabilities`, `POST .../sync/inferred-columns` and `POST .../sync/bulk-create` (author) answer the script slots, what a connection's driver offers with the key each reader and writer needs, a mapping's inferred target types and natural key, and the files Create mappings makes, from Sync's libraries and the draft's `catalog-cache.yaml`, with no database. A question may carry the person's unsaved edits. What to do: nothing.
- **New: the rest of a table mapping in the Designer.** A mapping's editor has the source filter, **Custom query, not a table**, and the tabs Notes, Column Mapping, Custom Transforms, Bulk Load, Provisioning (the mapping's part of the replication's plan, its number of statements on the tab), Pipeline, Diagnostics and Verify. **Create mappings** asks the Workspace for the files (`sync/bulk-create`) and lists what is inferred for each new mapping; Column Mapping shows each target type nobody set as the inferred one, in grey, and the type is not written into the file. A mapping named in the replication's provisioning plan opens that mapping's Provisioning tab. What to do: nothing; the column pairs of a query source are still written in Files.
- **New: the draft's check warns when an engine's own reader or writer would refuse a mapping for want of a key.** `MsSqlChangeTracking` and `PgLogicalSlot` need the source's primary key in `catalog-cache.yaml`, `MsSqlMerge` and `MsSqlMergeReconcile` the target's. Before, the check said it could not tell. What to do: add the key, or pick a reader or writer that needs none.
- **New: the Designer's live reads of a replication: Test, Set up for development, Describe columns and the newest preflight.** Each endpoint card has **Test**, the Runner's binding test of its connection in a channel picked there, with each step and no row; where a channel other than production does not bind the connection's slot, the picker offers **Set up `<connection>` for development**. A mapping whose source is a query has the card **Query columns** on Column Mapping: **Describe columns** asks the Runner to describe the query, and **Use these columns** writes them into the mapping's `sourceColumns`, so Column Mapping lists them and the Runner reads them. The replication's and each mapping's Provisioning tab show the newest `preflight` run of a channel the draft was published to, with its link and what it found per mapping. Everything is read through the console as the signed-in person. What to do: describe the query of a query source in the Designer before you publish the set; its column pairs no longer need to be written in Files.
- **New: the Tracking card follows the target's driver.** `sync/capabilities` answers `keepsStateTable`: true for SQL Server and PostgreSQL, false for every other driver, a driver the draft carries in `drivers/<folder>/driver.yaml` among them. On a target whose driver keeps no state table (MySQL, MariaDB, Oracle, DuckDB), the Tracking card on a replication's Overview disables **Target** and **Both** and says why; a file that already asks for one of them keeps it shown, with the reason as a warning, and the draft's check refuses it as before. What to do: nothing.
- **Changed: the Designer's provisioning plan includes the draft's unsaved edits.** `POST .../provisioning-plan` takes an optional `unsaved` object (a path of `catalog-cache.yaml`, a file under `config/` or a `drivers/<folder>/driver.yaml`, and its text), the same as the `sync/` routes, and plans the draft with those edits over it; nothing is written. The replication's Provisioning sub-tab and a mapping's Provisioning tab and its number ask with the edits, so a mapping that is not saved yet is planned. A request without `unsaved` plans the saved files as before. **Apply** still runs the version on the Runner: save, build and publish an edit before applying what it adds.

## A Sync set is checked before it is served in production

- **Every Sync package has a manual, read-only task `preflight`, which the console runs on a version staged in `prod` before it serves it.** It reads each mapping of each enabled replication with the run logins the channel binds: the source and target tables and columns, the source filter (a read that returns no row), the logins' privileges on SQL Server and PostgreSQL, the change capture the reader needs, types, keys, and the state table of a replication that keeps its state on the target. It writes nothing. An error (a missing table or column, a filter the database refuses, a login that may not read or write, change tracking or CDC off where the reader needs it) keeps the version staged until the person confirms it; **Re-check** on the Runs tab runs it on the version served. A replication may no longer be named `preflight`, as it may not be named `provision`. What to do: rename a replication named `preflight` before you build the set again; a set deployed to `prod` from now on waits for its preflight before it is served (`docs/authoring-metadata.md`, "A sync project").

## A mapping's rows and a strategy's trial, read on a Runner and kept nowhere

- **New: Preview rows of a mapping and Try of a segmenting strategy in the Sync Designer.** Every Sync package has two more manual, read-only tasks: `preview` reads the first rows of a mapping's source (20, or up to 100) with the run login the channel binds, and `try-strategy` runs a segmenting strategy, saved or as it is being edited, over a mapping and a column as a reload would. The console starts them as the signed-in person (`POST /api/deploys/<deploy>/runs` with `"answer": true`, then `GET /api/deploys/<deploy>/runs/<run>/answer` for a run longer than 10 seconds) and passes the rows or candidates to the screen. The Runner keeps them in memory for that console and that person only, at most 10 minutes, and never in its state, a step, the run's log or the audit (`GET /api/v1/runs/<run>/answer?on_behalf_of=<person>`, the operator role; the runner protocol's new call `Answer`). A replication may no longer be named `preview` or `try-strategy`. What to do: rename a replication with one of those names before you build the set again; publish a build of the draft to a Runner before you preview its rows.
- **Preview rows and Try read the mapping as the draft has it, unsaved edits included.** The Sync Designer sends the mapping's file with the run (the new input `mapping_text` of the set's tasks `preview` and `try-strategy`), and the task reads it with the deployed version's replication, connections and drivers. A filter typed and not yet saved is in the rows. The run's record keeps the mapping's text as an input. A run started without `mapping_text` reads the mapping the version has, as before. What to do: build and publish the set again. On a version built earlier, Preview rows and Try fail with "The input 'mapping_text' is not declared".

## A Sync script is tested on a Runner

- **Changed: Test on the Scripts tab of a Workspace sync project runs the script on a Runner.** It builds the saved draft, stages the build in the Runner and channel chosen beside the button through the console (never `prod`), and runs the replication set's new manual task `script-test` there, which compiles the script and runs it against generated sample input with no connection; the tab shows the cases with a link to the run. The Workspace server no longer runs `dbdatasync script test`: `POST .../script-test` answers 410 with a sentence saying where a script is tested. A set's package has the task `script-test`, and a replication named `script-test` is refused. What to do: have a Runner the console manages with the slots of the set bound in a channel other than `prod` (`dev` with **Set up for development** is enough); the person who tests needs the publisher and operator roles there.
- **Changed: Test of a script stages in `prod` like any other channel.** Picking `prod` beside the button shows a warning that the test replaces the
  version staged in production, not the one it serves; the Runner's roles decide whether the person may stage there. The tab starts on the channel of
  the draft's newest deploy to a Runner, `prod` included. What to do: nothing.

## The Workspace server never calls a Runner or a Gateway

- **Removed: the Workspace server's publisher keys, its targets, and its calls that published, ran, tested and read on Runners and Gateways.** These
  calls answer `410 Gone` with the console's call to use instead: `POST .../builds/<build>/publish`, `.../preview-data`, `.../run`,
  `GET .../builds/<build>/runs/<run>`, `POST .../binding-test`, `.../contract`, `POST .../catalog/refresh`, `GET /api/v1/publish-targets` and
  `GET|PUT|DELETE /api/v1/publisher-keys/<name>` with `POST .../pair`. The console's relay no longer passes them. `dbdataworkspace publisher pair`
  and `publisher list` answer that the console deploys, with exit code 2. The Publisher keys page is gone from the Workspace screens, and a build's
  detail no longer has `publishes`. What to do: deploy, run, test and refresh through the console (`POST /api/deploys`, `/api/deploys/<id>/...`,
  `POST /api/workspace-catalog/<workspace>/<project>/gateway-read`), as the Workspace screens already do.
- **Changed: a Workspace server deletes its publisher keys when it starts.** It deletes each `dbdatakit:workspace:publisher-key:<name>` from its secret
  store and its file `publish-targets.json`, and logs what it deleted. Its state module `workspace` moves to version 2, which drops the table
  `publisher_key`; a Workspace server of an earlier version refuses that database. What to do: before you upgrade, hand what each Workspace key
  published on a Gateway to the console (`POST /api/deploys/handover`). After the upgrade, remove the key's pairing on each Gateway and Runner
  (`server clients`, then `server unpair workspace-<id>`).

## A Sync connection on a driver of Sync's own is read by the set's own package

- **New: a Sync package has the manual, read-only tasks `discover` and `describe`, which read a connection whose driver is Sync's own.** A
  connection on a YAML driver or another driver the set carries, on DuckDB or Flight SQL, or one that binds a `metadataProvider` script, is read by them
  instead of the Runner's built-in package. They answer what the built-in package answers: the connection's tables and columns as `catalog-cache/2`, and
  a query's columns. The console runs them in the newest build of the set that the channel holds (`POST /api/workspace-catalog/<workspace>/<project>/read`
  and `.../describe` with `"reader": "package"`), and answers 409 with `needs_build` when the channel holds none. In the Sync Designer, **Refresh** and
  **Describe columns** then offer **Build and stage for `<channel>`**, which builds the draft and stages the build there through the console. A
  replication may no longer be named `discover` or `describe`. What to do: rename a replication with one of those names before you build the set
  again; build and stage the set in a channel before you read such a connection there.

## Sync's libraries are named DbDataKit.Sync

- **Changed: the namespaces a Sync script and a `driver.csx` use are `DbDataKit.Sync.*`.** `DbDataSync.Scripting.Abstractions` is now `DbDataKit.Sync.Scripting.Abstractions`, and the same for `DbDataSync.Core`, `.Drivers.Abstractions`, `.Drivers.Generic`, `.Drivers.Descriptor` and `.Provisioning`. A script or a `driver.csx` with a `using` of an old name does not compile; the set's check (`dbdatasync package publish --to runner --check`, the Workspace's Check tab), a script's Test and the driver's load name the file, the line and the new name. The package `DbDataSync.Drivers.Abstractions` is no longer built: a compiled driver references `DbDataKit.Sync.Drivers.Abstractions`. What to do: change each such `using` to the new name, or delete it, since the scripts' namespaces are imported for every script.

## Column types: one set of answers for every product

- **Fixed: Sync no longer reads SQL Server's `tinyint` (0 to 255) as a signed 8-bit integer, nor MySQL's unsigned integers as signed ones.** A
  replication into MySQL or DuckDB created a signed `tinyint`, and values from 128 to 255 failed on write; MySQL `int unsigned` and `bigint unsigned`
  became `int` and `bigint`, and values above their signed maximum failed. Sync now writes `tinyint` on SQL Server, `tinyint unsigned` on MySQL and
  `utinyint` on DuckDB, and the next wider signed type on PostgreSQL and Oracle. A target made before shows a type change in its next provisioning
  plan (for example SQL Server `smallint` to `tinyint`); apply it or leave it. DuckDB's `UTINYINT` to `UBIGINT` are written back as the same type
  where the target has unsigned types, where Sync wrote `smallint` to `decimal(20,0)`.
- **Fixed: a decimal with no stated precision (PostgreSQL's `numeric`) is no longer rounded to a whole number.** Sync created `numeric(18,0)` or
  `decimal(18,0)`, so 12.75 arrived as 13; Transfer and the Store created `decimal(18,0)` on SQL Server and `decimal(10,0)` on MySQL. Every product now
  writes PostgreSQL's `numeric` on PostgreSQL and `decimal(38,9)` (`number(38,9)` on Oracle) elsewhere, with a note. A Sync target made before shows a
  type change in its next provisioning plan.
- **Changed: a time or timestamp with no stated precision is `time(6)`, `datetime(6)` or `timestamp(6)` on MySQL in every product**, where Transfer
  and the Store wrote whole seconds (Sync already wrote microseconds).
- **Changed: SQL Server's and MySQL's `binary(n)` stay fixed-length in Transfer and the Store too** (Sync already kept them): a `binary(16)` copied to
  SQL Server or MySQL is created as `binary(16)`, where it was `varbinary(16)`. The catalog shows such a column as `binary(fixed,16)`, and the
  Gateway reads an Arrow fixed-size binary column as one, with no note.
- **Changed, for authors of Sync scripts and `driver.csx` files: a column type is the shared `DbDataKit.Dialect.CanonicalType`; Sync's own
  `CanonicalType` and `CanonicalTypeKind` are gone.** A lifecycle hook, a `driver.csx` provisioner (`ProvisioningColumn.Type`) and a `driver.csx`
  dialect that used them no longer compile until they are changed; the namespace `DbDataKit.Dialect` is imported for every script, so no `using`
  is needed. What to change: `CanonicalTypeKind.X` becomes `CanonicalKind.X` (`CanonicalTypeKind.Unmappable` is `CanonicalKind.Unmappable`);
  `IsUnicode` becomes `Unicode == true`; `IsMax` becomes `Length is null`; `IsFixed` becomes `Fixed == true`; `CanonicalTypeKind.TimestampTz`
  becomes `CanonicalKind.Timestamp` with `TimeZone == true` (written `timestamp(tz)`); a reading's note (`SourceNote`) is no longer on the type.
  A `driver.csx` dialect implements `ReadColumnType` and `WriteColumnType` in place of `ToCanonicalType` and `RenderColumnType`. A hook's
  `IScriptDialect.ToCanonicalType` and `RenderColumnType` keep their names.
- **Changed: a generic Arrow Flight SQL target gets `TIME(6)` and `TIMESTAMP(6)`** for a time or timestamp with no stated precision, where Sync
  wrote `TIME` and `TIMESTAMP`; an Oracle target gets `timestamp(s)` for a time in Transfer and the Store too, where they wrote an interval.
- **Changed: Sync's JDBC driver reads and writes PostgreSQL's types through the same table as the PostgreSQL driver**, so a `bytea` or `time`
  column it refused before is provisioned, and a `varchar` with no length becomes `text`, where it was `varchar(255)`.

## Build's sample queries are in `samples/`

- **A Build project keeps its sample queries in `samples/` (formerly `seeds/`), and the commands that run them are renamed.** `dbdatabuild project sample-data` runs them into `.dbdatabuild/sample-data.duckdb` (formerly `project seed` and `.dbdatabuild/seed.duckdb`); `dbdatabuild connection sample-data` puts them on a sandbox database (formerly `connection seed`); the operations package's manual Runner task is `sample_data` (formerly `seed`). The JSON document of `project sample-data` says `sample_file` and `declared_models_without_a_sample`. A project that still has `seeds/` is read as having no sample queries: `project sample-data` says so, and `project sample` fills its sources from the type-driven generator. What to do: rename the folder `seeds/` to `samples/` (`git mv seeds samples`), and use the new command names in scripts. The format of the queries is the same.

- **New: a source's sample rows can be a table file, and a sample query can read a data file under `samples/files/`.** `samples/<schema>/<table>.yaml` holds `columns`, `rows` (each a list of values) and `hints`; with `hints`, the generator adds rows up to `scale` with unique keys. A source with both a `.sql` and a `.yaml` file is refused, naming the two files. A sample query reads a CSV, JSON, Parquet or other file DuckDB reads by a path relative to the project (`read_csv('samples/files/customers.csv')`); a path outside `samples/` is DuckDB's `Permission Error`, and a file in `samples/` over 10 MB gets a warning. `project sample-data`, `project sample` and `connection sample-data` all read them. What to do: nothing. A `.yaml` file you keep in `samples/` for another reason is now read as a table file: move it under `samples/files/`, where `.sql` and `.yaml` files are data and not queries or tables.

## Build's model tests write their rows as table blocks

- **Breaking: a model test (`tests/models/<name>.yml`) writes each `given` table and `expect` as a table block, `columns` once and each row a list in that order, the block of a table file.** A test file whose rows are mappings of column to value (`- {order_id: 1, amount: 10.00}`) is refused: `project tests run` reports it as an error with DDB-106, naming the file and saying the file is of format 1. A value that does not cast, or a NULL in a NOT NULL column, is now reported with the block and its line (`` `given` of staging.orders, line 12: `one` is not a value of `order_id` (BIGINT).``). The project templates and the agent kit use the new form. What to do: rewrite each table of each test file. For example,

  ```yaml
  given:
    staging.orders:
      - {order_id: 1, amount: 10.00}
  expect:
    - {order_id: 1, amount: 10.00}
  ```

  becomes

  ```yaml
  given:
    staging.orders:
      columns: [order_id, amount]
      rows:
        - [1, 10.00]
  expect:
    columns: [order_id, amount]
    rows:
      - [1, 10.00]
  ```

  `ordered: true` stays in `expect`, and an `expect` with no rows is `{columns: [order_id], rows: []}`.

## A Sync run no longer reads `Diagnostics__DriverDetails`

- **Removed: the setting `Diagnostics:DriverDetails` (environment `Diagnostics__DriverDetails`).** A Sync run on a Runner shows a database's
  failure as its classified message and code (`The login was rejected. [postgres 28P01]`) and keeps the database's own text out of the run's
  record, as it did with the setting off. A mapping preview or a strategy trial, which answer only the person who asked, still add the database's
  own text with secrets scrubbed. Setting the variable changes nothing. What to do: remove it from a Runner's environment if it is there.

## Since the last release before the 2026-11-13 beta

These entries were written before the 2026-11-13 beta and are in no release note: the beta's release carries only the install text. They describe
programs that still exist and matter to a person upgrading from an older release. Entries about the deleted Build, Sync and Store servers and about the
Proxy's name are left out (their deletion and the rename are noted above). Each is as it was written; a later entry above wins where they differ (for
example the variable names of plan 33 SC31a).

### DbDataSync (the command line and the engine a Runner runs)

- **Connections are `connection/1` files, and the old form is refused.** `config/connections/<name>.yaml` is now the shared connection format that the Proxy and Build use: `schema: connection/1`, `name`, `engine`
  (`sqlserver`, `postgres`, `mysql`, `oracle`, `duckdb`, `flightsql`, or a driver id), `address` (host, port, database) or `connection_string`, `auth` (`sql` with `user` and
  `password_secret: secret:dbdatakit:sync:connection:<name>`, `integrated` or `none`), `timeouts`, and Sync's own settings (`segment_order`, `properties`, `scripts`, `hooks`, `test_query`, `connect_timeout_seconds`, `command_timeout_seconds`, and `database` with a `connection_string`)
  under `extensions.sync`, spelled snake_case like the shared keys (a camelCase key such as `testQuery` is refused as an unknown key, with the new spelling suggested). A repository that still has the earlier files (`driverType`, `host`, `authMode`, `schemaVersion`) fails to load its connections, with a message that names every such file and the new form
  (`dbdatasync config check` and the Connections page show it). **Rewrite each file by hand, or delete it and create the connection again**; nothing is converted, and the stored passwords keep their names so none needs setting again.
  A connection name must now start with a letter and be at most 64 characters (it was any letters and digits). The API and the screens are unchanged. See `DbDataSync/docs/configuration.md`, "Connection files". (E01)
- **Every config file needs a `schemaVersion`, and unknown keys are an error.** (Connection files carry `schema: connection/1` instead, see the entry above.) A file without one, or with an older one, is refused with a
  message naming the file. The retired per-stage `parallelism` keys under `reader` and `writer` in a replication's `task.yaml` are refused,
  naming each key: delete them. (A02, A03)
- **Column types for some engines changed.** Oracle `uuid` stays `varchar2(36)`. Oracle `NUMBER(n,0)` up to 18 digits is read as an integer
  type. MySQL's time-zone timestamp is created as `timestamp(s)` (it ends in 2038). Postgres creates `timestamp(6) with time zone`.
  DuckDB's unsigned integers are read as the next wider signed type. (A07)
- **The dotnet tool package is gone.** `dotnet tool install -g DbDataSync` and `dotnet tool update` no longer work for a new release: no `DbDataSync.<version>.nupkg` (and no `.sha512`) is built, attached to a release or pushed anywhere, and `DbDataSync.Cli` is no longer a packable tool. Install the Windows installer (`.msi`), the zip with `install.ps1` / `install.sh`, the Scoop manifest, or the container image instead (`DbDataSync/docs/install.md`, `dist/README.md`), and upgrade the same way. `dbdatasync update` reads those packages from the release, so **it finds no new version from this release on** (it still lists older ones); use the same route you installed with. A machine that was installed as a tool keeps working: install the zip or MSI over `%ProgramFiles%\DbDataSync` / `/opt/dbdatasync` (the installers replace the program files and keep the service registration), or remove the tool (`dotnet tool uninstall`) and install again. `tools/install-local-tool` (the developer's pack-and-install loop) is gone: run the build output, or install a zip built with `dotnet publish`. (Dist)
- **SQL Server and PostgreSQL connections verify the server certificate by default.** The built-in `TrustServerCertificate=true` is gone: SQL Server connections are encrypted (`Encrypt=Mandatory`) and the
  certificate is checked, and PostgreSQL uses `SSL Mode=VerifyFull` (Npgsql's default was `Prefer`, which did not verify). A server with a self-signed certificate needs `TrustServerCertificate=True` in the
  connection string or in the connection's properties; a PostgreSQL server without TLS needs `SSL Mode=Disable` (or `Require`, which encrypts without verifying). `Encrypt`, `SSL Mode` and `Root Certificate` in a
  connection string or in properties are still honoured. A connect timeout in properties still wins. Any other property the shared policy reserves (credentials, host and database keys, `Application Intent`,
  `Multi Subnet Failover`, `Options`, `Search Path`, command timeouts) is now refused with a message naming it; put it in the connection string instead. (A08)
- **Sync commands accept `--format json`.** `server`, `service`, `cert`, `secret`, `library`, `driver`, `config` and `health` print one JSON document (`schema`, `command`, `exit_code`, `ok`, `data`, `messages`, `errors`); an unknown command now exits 2 with "'x' is not a command" (it was 1 with "Unknown command 'x'"). (C07)
- **Database errors show a fixed message and the engine's code, not the driver's text.** A failed connection test, run, preview, provisioning step or reconcile now reports for example
  `The login was rejected. [sqlserver 18456]` or `The server could not be reached. [postgres 08006]`; a run's stored error detail is empty for a driver failure. The driver's own text, with
  secrets scrubbed, is written to the server log. Set `Diagnostics:DriverDetails` to `true` (environment `Diagnostics__DriverDetails=true`) to append it to the response and keep it in the run
  detail again. Sync's own validation messages are unchanged. (A10)
- **MySQL, MariaDB and Oracle connections are verified and encrypted by default.** Like SQL Server and PostgreSQL before them, they are built by the shared composers. MySQL and MariaDB now use `SSL Mode=VerifyFull`
  unless the connection string or `properties` name another `SSL Mode` (`None`, `Preferred`, `Required`, `VerifyCA`); `SSL CA` is the root certificate. An Oracle connection given as a host, port and service name is written as
  `tcps://host:port/service`; put `Encrypt` = `false` in `properties` for a listener that has no TLS. A connection string is still the base and its own data source (an alias, a descriptor, a wallet) is not rewritten.
  Credential, host, port, database and timeout keys in `properties` are refused with a message naming the key (Oracle's `Data Source` included). Failures from these engines now show the shared classified message. (A09)
- **`dbdatasync ui mcp` serves the commands that read to an agent** (Model Context Protocol on standard input and output). Each command that only reads is a tool that returns its `--format json` document; `--allow-writes` also offers the ones that change files. Secrets cannot be set and installed libraries cannot be loaded through it. (C08)
- **MySQL, MariaDB and Oracle table columns are read by the shared catalog readers.** MySQL and MariaDB column types now carry the full engine type (`bigint unsigned`, and MariaDB's `bigint(20) unsigned`; `text` instead of `text(65535)`), so an unsigned column is no longer mistaken for a signed one. Oracle reports the same types as before. (A12)
- **New: whether a reload's segments run one at a time or together is a setting.** `segmentOrder` (`oneAtATime`, the default and what Sync has always done, or `together`) can be set on a connection (the one the mapping writes to), a replication or a table mapping, and a bulk load request may carry it; the most specific wins. Nothing changes until it is set; there is no screen for it yet. (M03)
- **A load into SQL Server or PostgreSQL that used to store a reinterpreted value now fails.** Sync's staging refuses, before writing, a value whose type the
  target would store as something else, with a message naming the table, the column, its type and the value's type (never the value): `Staging into public.invoices: column 'Due' (date) cannot take a value of type System.Int32 from the source ...`.
  The pairs: PostgreSQL `date` from `int` or `ushort` (stored as days since 2000-01-01), `time`, `timestamp` and `timestamptz` from `uint` or `long` (microseconds since 2000-01-01), `text` and
  `character varying` from `byte[]` or a stream (the bytes as characters); SQL Server `tinyint`, `smallint`, `int` and `bigint` from a character (its code point, `'a'` as 97), and SQL Server `varchar` and `nvarchar` from a `DateTime` or `DateOnly` (the client formats the date as text such as `03/17/2024 09:41:22`: lossy, and dependent on the culture of the machine that runs Sync; decided 2026-10-30). **To fix a date sent into a text column,** add a Transform to the mapped source column that formats the date or time as the text you want (for example `yyyy-MM-dd HH:mm:ss`). **To fix the others,** change the mapped source
  column, or its `Transform`, to a type the column takes (a date or timestamp for a date column; `CAST(... AS ...)` or a conversion in the Transform; text for a text column). What is still stored as before:
  anything that is only a question of the value, such as `1.5` into an integer column (rounded on SQL Server, truncated on PostgreSQL), a number out of range, a string that parses as a date or a number, and a
  string too long for its column. Cost: one type comparison per cell, as before; no change in speed. (A14b)
- **Package hashes of scripts are pinned in the configuration repository.** A `.csx` script's `#r "nuget: Id, 1.2.3"` packages are recorded, with their SHA-512, in `scripts/<name>.lock` beside the script (a library's are in `libraries/<id>/library.lock`
  already, and a compiled driver's in `drivers/<id>/driver.lock`; same file format). A configuration repository without lock files keeps working: the first time a script with packages is compiled (validated, saved, tested or run) its lock file is created, and saving the script
  commits it; a lock file created by a run is not committed by Sync, so **commit the new `scripts/*.lock` files** of an existing repository. From then on a package whose bytes differ (another machine, or the feed changed under the same id and version) is refused with a message naming the package, the version
  and the lock file; if the change is expected, delete that package's line from the lock file and validate again. A stored package that matches its pin needs no network. The lock reader is strict: a key other than `schema` and `packages` stops the load,
  naming the file and the key. Deleting a script deletes its lock file. (S12)
- **Changed: a primary key update at the source now reaches a `TriggerAudit` target as a delete of the old key and an insert, and a pass over an old trigger fails until it is replaced (plan 28c CW02a).** Before, `UPDATE orders SET id = 2 WHERE id = 1` on a PostgreSQL, MySQL, MariaDB or Oracle source left the row with id 1 in the target for good (the trigger recorded the new key only) and nothing reported it; SQL Server's trigger already recorded it correctly and is unchanged. The generated triggers now record the old key as a `D` row when an update changes a key column (the audit table's shape is the same: no new column). **A trigger already installed in your database is the old text:** each `TriggerAudit` pass on PostgreSQL, MySQL, MariaDB and Oracle now checks it and **fails naming the table** until you replace it. Open the replication's Provisioning card (or `POST api/replications/{replication}/provisioning/apply`) and apply *Enable source change capture*: it lists the replacement as a step (PostgreSQL replaces the capture function only; MySQL/MariaDB and Oracle drop and create the trigger again) and keeps the shadow table and the stored position. A trigger you wrote yourself is not checked on a descriptor (ODBC/JDBC) driver. `Watermark` still cannot see a key update (see Replication concepts, "A key change"). The read also treats a `D` shadow row whose source row still exists as the update of that row. Nothing in a stored file changes: no format version moves.
- **New: `reconcile.afterEveryPasses` and a "cannot see a key change" note for `Watermark` (plan 28c CW02b).** A `Watermark` (or `ScriptedQuery`) reader reads only rows that exist, so a primary key update at the source (`UPDATE orders SET id = 2 WHERE id = 1`) leaves the row with the old key in a target keyed by the source's key until a reload or a delete-reconcile sweep removes it; nothing is refused and nothing fails, as before. What is new: the reader picker marks these readers "cannot see a key change" and the Pipeline screen warns under the reader stage; and the delete reconciliation of a replication or mapping takes `afterEveryPasses: N` (off when left out, at least 1, no cadence needed) which runs the sweep after every N successful change passes since its last sweep, so the old key is gone within N passes without a hand-run reload. An existing file is unchanged (the key is optional; `schemaVersion` stays 2); a Sync older than this release refuses a `task.yaml` that has the key as an unknown key. The API's reader capabilities carry the new `detectsKeyChanges` flag.

### DbDataBuild (the command line and the runtime a Runner runs)

- **New: a built model can declare `foreign_keys:`, and a semantic model reads them as relationships.** The keys are a claim about the data, never created in a database. A key that does not match its target (`references.table` not a model of the project, a column the target lacks, columns that are not its `grain`) is DDB-618. A semantic file reads a key as a many-to-one relationship named like the key when both models are used and the file writes none between them (roles stay in the semantic file). `connection check` tests each key: rows whose key the target lacks, and a target grain that is not unique (`project tests list --kind semantic` lists them). (J29)
- **A PostgreSQL connection is a `postgres` source of a semantic model, not a `sqlserver` one.** The catalog Build compiles from `semantic/` files is now validated and emitted as PostgreSQL for a PostgreSQL connection (it was validated as SQL Server). (D13)
- **A copy now stops on two values it used to let through.** A copy converts values with the shared converter, and writes them with the shared bulk writers. A `DateTime` that has a time of day, copied into a column the model declares `DATE`, used to lose its time silently; it is now an error that names the column. A string longer than a declared `VARCHAR(n)` is refused at the copy, naming the column, where the destination used to refuse it. Declare the type the origin really holds (`TIMESTAMP`, a longer `VARCHAR`) or cut the value in the read. Nothing else changes: the same rows arrive in the same tables, and the statement log is as before. (B08)
- **Login variables are `DBDATA_BUILD_<CONNECTION>_<READ|WRITE>`.** The old `DBDATABUILD_*` names are not read, and the
  `secret:dbdatakit:build:connection:...` fallback is gone. A connection name with characters other than letters and digits has underscores in
  its variable (`my-dw` is `DBDATA_BUILD_MY_DW_READ`). A connection with no variable set is DDB-501, naming the variable. (B02)
- **Connections are files, `connections/<name>.yaml`, and a `connections:` in `dbdatabuild.yml` is refused.** Each is a `connection/1` document (`schema: connection/1`, `name` equal to the file name, `engine` the driver alone, optional `dialect` and `access: readonly`, and the tool's own settings under `extensions.build`: `version`, `parameters`, `max_parallel`, `tracking`, `title`, ...). A project whose `dbdatabuild.yml` still has `connections:` stops with `DDB-621` naming `dbdatabuild.yml` and every connection in it; nothing is converted. Move each entry: `shop: { engine: readonly postgres, parameters: { store_id: E01 } }` becomes `connections/shop.yaml` with `engine: postgres`, `access: readonly` and `extensions: { build: { parameters: { store_id: E01 } } }` (keywords of the old `engine` other than the driver are `access` and `dialect`). A file that is not right is `DDB-620` naming the file and line; a connection file holds no address, login, TLS or timeout setting, and the login is still `DBDATA_BUILD_<NAME>_<READ|WRITE>`. The five templates are rewritten, so a project made from one before needs the same move. `dbdatabuild project agent-kit` writes `schemas/connection.schema.json`. (E03)
- **The statement log has a new line format, and still holds the values.** `.dbdatabuild/statement-log/*.jsonl` is written by the shared write gate's log: each parameter of a line is `{"name":..., "type":..., "hash":..., "value":...}` where it was `{"Name":..., "Value":...}`. The `value` is still the value in the clear, as before (nothing was changed to hashes; `hash` is an extra, salted per run, that matches equal values within a run). The file is created readable by its owner only on Linux and macOS. The lines for a lock and for the rollback after a failed statement have the kinds `Lock` and `Control`, and the rollback line has no text. Tools that read these files by the old keys need the new ones; retention (`retention.statement_logs_days`) is unchanged. (B06, B07)
- **`connection status` and `connection monitor` decide overdue and slow by exact time** (the shared health rules) where they compared whole seconds, so a run that began 3600.5 seconds ago is now overdue under `expected_every: 1h`. (M09)
- **Build secures its connections the way every product does: encrypted, certificate verified, unless the connection file says otherwise.** A SQL Server or PostgreSQL login string from `DBDATA_BUILD_<NAME>_<READ|WRITE>` used to be taken as written, so `Encrypt=False` or `TrustServerCertificate=True` in it was enough. Now the connection file's `tls:` block is applied over the string, and a file with no `tls:` (or a connection named after its engine with no file) encrypts and verifies. A server with a self-signed certificate needs `tls: { trust_server_certificate: true }` in `connections/<name>.yaml` (and one without encryption `tls: { encrypt: false }`); the keys are `encrypt`, `verify`, `trust_server_certificate` and `ca_file`, and the connection file's schema lists them. Without it Build reports a TLS or certificate failure when it connects. A read login also asks for read-intent and is named `dbdatabuild-read` (write: `dbdatabuild-write`) as before. ODBC, DuckDB and Flight SQL logins are unchanged. (B02)
- **`scripts/test-engines.sh` is gone; the slow conformance engines are profiles of `testenv/`.** Start them with `testenv/testenv.sh up mssql postgres mssql2025 oracle spark bigquery flight flight-tls` (`up all` starts every engine there is) and read the variables with `eval "$(testenv/testenv.sh env dbdatabuild)"`. Ports are fixed: SQL Server 2025 14332, Spark 10000, the BigQuery emulator 9050, Flight SQL 31337 and 31338 (TLS); Oracle is the shared one (user `dbkit`, not `system`). The ODBC driver exports that `test-engines.sh env` printed are now `eval "$(DbDataBuild/scripts/psqlodbc-env.sh)"`. Only developers and CI are affected. (F16)
- **`project compile --format json` and `project show metadata` no longer fail for a mapped model on a read origin** (DDB-900, "Unknown target `duckdb`"). `project import` writes such models (`connections=: [origin]`), so the first import into a project used to break the console's check. (W07)

### DbDataGateway

- **A Gateway now listens on `127.0.0.1:8816` by default (its management API), https with its generated self-signed certificate.** Before, the management API was off unless `management: { enabled: true }`. It is reachable only from the machine until `management.address` says otherwise, and every call needs a token a pairing issued, so a console pairs with a fresh install at `https://localhost:8816` (`dbdatagateway server pair`, then `dbdatakit instance add https://localhost:8816 --code <code>`). **To keep the old behaviour set `management: { enabled: false }`** (`DBDATAKIT_Gateway__Management__Enabled=false`). A configuration with `tls: { mode: none }` that says nothing about management is now refused at start; add `management: { enabled: false }` or use a TLS mode. Another program on the machine that uses port 8816 must move (`management.port`). The compose files no longer set `Management__Enabled` (it is the default) and still set the address to `0.0.0.0` so a console in another container can reach it. (SC40)
- **The Gateway has a linux-x64 zip, and a Linux server refuses the Windows-only settings (plan 33 SC01 to SC03).** The release now carries `dbdatagateway-v<version>-linux-x64.zip` beside the Windows one (one `SHA256SUMS`): framework-dependent, so it needs the .NET 10 runtime (ASP.NET Core), with no 32-bit ODBC worker; `install.sh` installs it and `dbdatagateway service unit` prints the systemd unit (data in `/var/lib/dbdatakit/gateway`). The Scoop manifest, the MSI and `install.ps1` stay Windows. **On Linux a configuration is now refused at start, naming the setting, when it uses `Auth: { windows: true }` (Windows password sign-in), a `Bitness: x86` ODBC source (was a warning) or an Analysis Services source (already refused)**: remove it, or run that Gateway on Windows. (SC01, SC02)

### DbDataGateway, as it was named DbDataProxy before the beta (each entry describes the Gateway today)

- **New: a management API for a console (off unless asked for), and `server pair|clients|unpair`.** `management: { enabled: true }` in `server.yaml` opens an https listener on port 8816 (loopback unless `management.address` says otherwise) that is never the Flight port; a console pairs with a single-use code from `dbdataproxy server pair` and then reads the server's identity, its effective configuration (secrets masked, with where each value came from) and validates a candidate configuration without writing it. `management.localChannel` also answers the command line on this machine. `server.yaml` gains `instanceId` and `pairedClients`, which the pairing verbs write; leave them to the verbs. (P03)
- **Proxy's settings are YAML files, and `appsettings.json` is refused.** The settings are in the `config` folder of the data directory: `server.yaml`, `proxy/auth.yaml`, `proxy/users.yaml` and one `connections/<name>.yaml` per data source (keys in camelCase, except the data sources, which are `connection/1` files with snake_case keys and the proxy's own settings under `extensions.proxy`; `config.example/` beside the executable shows each file). A data source file in the earlier layout (`provider:`, `connectionString:`, no `schema:`) is refused with a message naming it: rewrite it as a `connection/1` file, with the password as `auth.password_secret` (a reference such as `env:ERP_DB_PASSWORD`) instead of in the connection string. An `appsettings.json` in the data directory, its `config` folder or beside the executable stops the server (exit 2) with a message that names it; nothing is converted, so move the `Proxy` section's keys into the new files and delete the old one. Environment variables and the command line override as before. `config check|show --file` takes a config folder or the path of its `server.yaml`. (P01)
- **Parameterised queries work from the Apache .NET Flight SQL client.** A prepared-statement handle was random binary data, which that client turns into a string and back, so the proxy no longer recognised it and answered `NotFound: Unknown or closed prepared statement`. Handles are now 32 hexadecimal characters; clients need no change. (A18)
- **`dbdataproxy ui mcp` serves the commands that read to an agent**, the same way. Secrets and `query run` (which returns rows) are never offered. (C08)
- **New: semantic queries.** A `semantic:` section in `server.yaml` names catalogs (semantic models) and the data source for each of their sources; a client then sends a JSON semantic request or semantic SQL as a statement with `x-datasource: semantic:<model>` and gets the combined result as an Arrow table, with the engine's status, warnings and remaining steps in the schema metadata. The scans run as the signed-in client against the mapped data sources, under the same access, classifier and limits as their SQL. SQL Server, PostgreSQL and DuckDB sources; Analysis Services (DAX) sources run on Windows when the model gives their connection (`ssas:` under the model; the connection is the server's, not the caller's, so the access rules of the data sources do not apply to it). Nothing changes for a server with no `semantic:` section. (J10)
- **New: publish semantic models to a running Proxy.** `PUT /api/v1/semantic-models/<name>` (administrator, or a paired Build server for its own models) validates the catalog and its source mapping, keeps every version, switches atomically and rolls back with `POST .../rollback`; published models survive a restart. Also fixed: a catalog source with several fact tables ran its second and later facts against a data source of the wrong name. (J13)
- **The Proxy serves PostgreSQL (`engine: postgres`).** A data source of `engine: postgres` takes an Npgsql connection string (`Host=...;Database=...`; the `address:` form stays SQL Server only) and answers queries, catalog metadata and parameters like the others, with the read-only classifier (the PostgreSQL deny list: `COPY`, `DO`, `pg_read_file`, `lo_import`, `dblink`, `set_config`, and the rest) and the concurrency limits applied, and a source that cannot write also sets `default_transaction_read_only=on` on its session. It can pass the caller's own database credentials through (`pass_through: true`). TLS is `SSL Mode=VerifyFull` unless the string says otherwise; a string with `SSL Mode=Require` or `Disable` is named in the startup warning like a SQL Server opt-out. Behaviour to know: a `?` is a marker, so PostgreSQL's `jsonb` `?` operator must be written `jsonb_exists(...)`; an array column arrives as its JSON text; a `numeric` wider than .NET's `decimal` fails the query (cast it). Build's publish now accepts PostgreSQL connections, and the console's Build Publish page says so; `fabric` connections are still refused with the 409 that names the engines a Proxy serves (plan 13a, P12, which records why). Nothing to do for an existing install: no setting changes. (P12)
- **The Proxy serves an upstream Flight SQL server (`engine: flightsql`).** The data source's connection string is the Flight SQL login value Build already uses (`grpc+tls://host:port;token=...`, or `;user=...;password=...`, with `header.x-datasource=<name>` to choose a data source of an upstream Proxy), read by the shared `DbDataKit.Connections.FlightSql` client. It is read only (`allow_writes` is refused at load), takes no pass-through credentials, and a statement is checked with the ANSI deny list; the read-only classifier and the concurrency limits apply as for any source. `token_command` and `token_env` are **refused** in a Proxy data source (a program or variable the data source's author named must not run or be read on the Proxy's host); put the token in `token=` as a secret reference. Metadata is read with `INFORMATION_SCHEMA` queries on the upstream server. Build's publish now accepts Flight SQL connections whose login follows that rule and refuses others in a sentence before anything is sent. (P12)
- **New: `dbdataproxy datasource adopt <name> <client id or name>`** hands a data source made by hand, or by another client, to a paired server client (a Build server), the same call as `POST /api/v1/data-sources/{name}/adopt`, over the running proxy's local channel (`management.localChannel: true`); the audit line names the operating-system user. `--format json` works. A new `GET /api/v1/clients` (administrator) lists the paired server clients. The console's Proxy data sources page shows who manages each data source and has a Hand over button, and the Build Publish tab's adopt offer has a button for administrators. (T13)
- **Changed (breaking): Proxy's own users are gone; clients sign in with the identity home, and data source files name the home groups that may use them.** Proxy no longer has users or Windows accounts of its own. A configuration that still lists them (`users:` in `proxy/users.yaml` or `server.yaml`, `Proxy:Users` in the environment or on the command line, a Windows `AuthType` entry) **stops the server** with exit code 2 and a message naming the file and line (or the layer) and the key `Proxy:Users`; an empty `users: []` is accepted. `dbdataproxy secret hash` is removed with them, and `PUT`/`DELETE /api/v1/users/{name}` answer `410 Gone`. To move over: (1) make the people home users (the identity home's people screens or invitations, or `dbdataproxy identity service-account-add --name <name>` for unattended work); (2) a client signs in with its **home user name (the person's address, a service account's name) and a personal access token as the password** (a person makes theirs at the identity home, a service account's with `dbdataproxy identity token-create --account <name> --name <label>`), or sends the token alone as `authorization: Bearer <token>`, or, with `windows: true` in `proxy/auth.yaml`, signs in with their UPN and Windows password (resolved to the home user who holds that address); (3) **name the home groups that may use each data source in its file**, under `extensions.proxy`:

  ```yaml
  extensions:
    proxy:
      groups: [finance-reporting, auditors]   # members of these home groups may use this data source
      # everyone: true                         # or: every user of the identity home may use it
      # default: true                          # the source a person gets when their client names none (one at most)
  ```

  **A data source that names no group and is not `everyone` is used by no home user**: after the move nobody reaches it until you name a group, and the configuration check warns about each such source (a pass-through data source needs neither: the database decides there, with the caller's own credentials, unchanged). `groups` takes the place of the retired `Users[].DataSources`, and `default: true` the place of `DefaultDataSource`. A refused person is told which data source and why. The log, the session list and the running-query list name the home user (`Query by Ada Lovelace on erp`), never the token. A failed password that has the shape of a token (`ddk_...`) is refused, not tried as a database login. A data source a Build server publishes to the Proxy names no group either, so open it with its file in `connections/`. (P13)

### dbdatakit (the console) and the suite

- **New: the `dbdatakit` console.** One web interface for the DbData servers, a separate program from them: `dbdatakit server run` serves it over https (a self-signed certificate it makes in its directory; `--listen https://localhost:8480` by default), the first administrator redeems the invitation in `FIRST-RUN.txt` by making a passkey, and `dbdatakit user list|invite` manage who can sign in. `dbdatakit instance add <address> --code <code>` pairs it with a server (the code is made on the server with `server pair`); `instance list|remove|rotate-key` manage the pairings, and the Servers page shows each server's state. Calls to a server go through the console's `/relay/<server>/api/...`, which signs a short-lived token naming the person. Nothing is on unless you start it. (U07, U12, U08)
- **Staging loads go through the shared bulk writers; nothing to do.** SQL Server's `SqlBulkCopy` staging and PostgreSQL's binary `COPY` staging now run in `DbDataKit.Transfer.SqlServer` and `DbDataKit.Transfer.Postgres`.
  The staging tables, their names, their columns, the error text for a value `COPY` cannot write, and the speed (measured within noise of before, see `DbDataSync/architecture/benchmarks/staging-baseline.md`) are unchanged; no file, log
  or wire format changes. One difference: SQL Server `date` and `time` values that a source delivers as `DateOnly` and `TimeOnly` are converted to `DateTime` and `TimeSpan` by the shared writer before `SqlBulkCopy` sees them. (A14, A15)
- **A staged value of a type the target column never takes now fails with one message.** On the SQL Server and PostgreSQL bulk staging paths, a value whose type the target engine refuses for every column of that kind (a `Guid` into an `int`
  column, a `DateTimeOffset` into `varbinary`) fails before it is written, with `Staging into <table>: column '<name>' (<declared type>) cannot take a value of type <type> from the source ...`, naming the table, the column and the type, never the value.
  Before, the same run failed with the provider's own message. What is stored and what is refused is unchanged for every value measured (the 1,900-cell tables in `DbDataSync/architecture/staging-value-types.md`); a run that failed still fails, a run that
  succeeded still succeeds; only the text and the exception type (`StagingValueException`) differ. (A14a)
- **Sync scripts are `.csx` files.** A script `config/scripts/<name>.cs` with an `entryType` in its manifest is no longer read: Sync stops with a message naming the file. Rename the code to `<name>.csx`, remove `entryType:` from `<name>.yaml`, and end the script with an expression that is the implementation, **with no semicolon after it**: `new MyTransform()`. A script may now `#r "nuget: Id, 1.2.3"` packages and `#load` other scripts of `config/scripts/`. (S07)
- Servers can announce themselves to a console (`DBDATAKIT_CONSOLE_ANNOUNCE_URL`, `DBDATAKIT_ADVERTISE_URL`) and wait to be confirmed (`dbdatakit instance pending|confirm|reject`); the console takes announcements on a private plain-http port (`--announce-listen`, `DBDATAKIT_CONSOLE_ANNOUNCE_LISTEN`) that must not be published. `dist/compose/build.yml` runs a console with a Build server this way. The Servers page of the web app lists the waiting servers (name, address, when each last announced) with a Confirm and a Reject button each, for administrators; Confirm pairs with the certificate the server presents, so confirm only a server you recognise.
- The console's and the Proxy's state database can live on SQL Server or PostgreSQL: `--state-engine` and `--state-connection` (or `DBDATAKIT_CONSOLE_STATE_ENGINE` and `_CONNECTION`) for the console, `state:` in `server.yaml` for the Proxy. SQLite stays the default. Give each its own database; the password is a secret reference.
- **A console with an identity home refreshes roles inside a session and ends the home's session at sign-out.** The home's OpenID provider now issues refresh tokens (scope `offline_access`) and has an end-session endpoint (`end_session_endpoint` in discovery). A console signed in through a home asks it for the person's roles again every 5 minutes (a removed role applies without a new sign-in; the console's ceiling still lowers them), keeps the last roles for 10 more minutes when the home does not answer and then grants no role on any server, and signing out of the console sends the browser to the home to end their session there (which ends their other consoles' sessions at their next refresh). Register the console's `<public address>/` as a post-logout redirect address of its client at the home so the browser comes back. Local users are kept and unaffected. Two new state tables are added by append (`RefreshTokens`, `OidcClientLogout` at the home; `FederatedSessions` at the console); nothing to migrate. (U17)
- **The identity home maps Entra and Windows groups to roles (component only).** `HomeDirectory.MapExternalGroup` gives everyone whose last sign-in through a source (`entra`, `windows`) carried a group the roles you map it to on a server, a Build project of it or an app, added to what they hold otherwise; a removed mapping removes the role. Groups are compared ignoring case. **Nothing to do yet:** no host performs the Entra sign-in or administers mappings (serving layer, O06), so no install has mappings. The home's schema gains `GroupMappings` and `ExternalMemberships` (a new schema entry, appended; created at the next start). An unmapped group gives nothing. A person removed from an Entra group keeps the role until their next sign-in through Entra (open question D24). `OpenIdClient` now also accepts RS256 id tokens. (U18)
- **One account per person across every way of signing in; a new account needs an email address.** The address is the account's key (a Windows account's is its user principal name, `user@domain`), compared without regard to case: a local passkey user, a Windows account and a person who signs in through the identity home with the same address are one user (the same roles, and the same user id in a server's audit). A sign-in that would take an address another account already holds is refused with a message. **What changes for you:** (1) an invitation for a new user must say whose it is: `dbdatakit user invite --email <address>` (or `--user <id>` to give an existing user another way in), `dbdatasync invite --email <address>`, `POST /api/invites` with `email`, and the Users page asks for it; before this an invitation made without one now fails with a message naming `--email`, and the person's own entry at redemption is no longer used (only the first-run invitation, which nobody made, keeps what is typed, for display). (2) **Existing users keep signing in and keep their roles**, but their addresses were typed by whoever redeemed the invitation and nobody checked them, so none is matched on: the Users page marks them "unverified", and `dbdatakit user set-email --user <id> --email <address>` (or the Set button) sets the address an administrator vouches for; until then such an account is not joined to a Windows account or the home, and the same person signing in that way gets a second account. (3) A Windows account whose domain gives no user principal name cannot be a new account (a `DOMAIN\user` name is never turned into an address); one that already has an account signs in by its SID as before. (4) A person the identity home knows, whose verified address a local or Windows account holds, becomes that account **under the home's user id** (their passkeys, Windows accounts and sessions move with it), and then holds what the home gives them on every way in. The state database gets two new columns (`Users.EmailKey`, `Invites.Email`) and a unique index when the product starts; older databases are upgraded in place, nothing is rewritten. (U16)
- **New: the identity home can run on its own, `dbdatakit identity run`.** It serves the OpenID Connect provider and the shared sign-in (passkeys, invitations, users) with a state and a directory of its own (`--repo` or `DBDATAKIT_IDENTITY_DIR`; `--state-engine sqlite|mssql|postgres` with `--state-connection`; default address `https://localhost:8490`; `--public-url` is the issuer every console and app knows it by and must not change when the home moves). The first administrator redeems the invitation in `FIRST-RUN.txt` (the console's web app, installed as `wwwroot`, serves the invitation and Users screens). Register each console with `identity client-add --name <name> --redirect <console address>/api/identity/callback --logout-redirect <console address>/` (the secret is shown once: give it to the console as the variable `--identity-secret-env` names), give people roles with `identity assign --user <id> (--server <id> [--project <name>] | --app <id>) --roles <list|none>` and external groups with `identity map-group`. **To move a home, stop it and move its directory (and keep its address)**: the signing keys are protected by the key ring in `dataprotection/` of that directory, so a copy without it will not start (the message is a cryptographic error). The sign-in page needs a browser with passkeys; it is not covered by a Playwright run yet. Not yet: running it as a Windows service or a systemd unit, the serving layer forwarding its public endpoints, screens for its administration. (U15)
- **A global Scoop install sets the products' data folders, and betas and snapshots have Scoop manifests.** After `scoop install -g` the manifests set machine variables: `DBDATAKIT_CONSOLE_DIR=%ProgramData%\DbDataKit\console` for the console (so `dbdatakit instance` and `user` commands find the folder `server run` serves, instead of a per-user one) and `DbDataSync__App__RepoRoot=%ProgramData%\DbDataSync` for Sync (its default); uninstalling removes them only while they still hold that value. A per-user install sets nothing. Open a new terminal after installing. The newest beta and snapshot of each product have fixed manifest URLs, `.../releases/download/<product>/dist-beta/<product>.json` and `.../dist-snapshot/<product>.json`; a snapshot (`<CalVer>-snapshot.g<sha>`) can be cut from any branch. (L10)
- **Breaking, no migration: one data root, a folder per service, and new variable names (plan 33 SC31).** Every service keeps its folder under one root, named for it: Windows `%ProgramData%\DbDataKit\<service>`, Linux `/var/lib/dbdatakit/<service>`, with `<service>` one of `server` (the DbDataKit console), `gateway`, `runner`, `sync`, `build`, `store`, `workspace`, `identity`. **The old Windows service folders are not read, moved or renamed**: `DbDataKit\console` is now `DbDataKit\server`, `DbDataRunner\server` is `DbDataKit\runner`, `DbDataStore\server` is `DbDataKit\store`, `DbDataWorkspace\server` is `DbDataKit\workspace`, `DbDataSync` is `DbDataKit\sync` and `DbDataGateway` is `DbDataKit\gateway` (Build had no default; it is `DbDataKit\build`). A Linux unit's folder is `/var/lib/dbdatakit/<service>` instead of `/var/lib/<program>`. Move the old folder by hand (stop the service, move it, start it) or set the service's variable to the old place; nothing does it for you, and an existing service registration keeps passing its old `--repo` until you run `service install` again. **New variables:** `DBDATAKIT_DATA` (the root), `DBDATAKIT_DATA_<SERVICE>` (one folder, which wins), `DBDATAKIT_STATE_ENGINE` and `DBDATAKIT_STATE_CONNECTION` (the state database of the whole install) and `DBDATAKIT_STATE_<SERVICE>_ENGINE` and `_CONNECTION` (one service's, which wins); `--repo` and the state flags still beat all of them. **Old variables are refused, with no alias:** a service or command that finds one set stops and names the new one. They are `DBDATAKIT_CONSOLE_DIR`, `DBDATAKIT_IDENTITY_DIR`, `DBDATARUNNER_SERVER_DIR`, `DBDATASTORE_SERVER_DIR`, `DBDATAWORKSPACE_SERVER_DIR`, `DBDATABUILD_SERVER_DIR`, `DbDataSync__App__RepoRoot` (now `DBDATAKIT_DATA_SYNC`), `DBGATEWAY_Gateway__DataDirectory` (now `DBDATAKIT_DATA_GATEWAY`; `--Gateway:DataDirectory` still works), and `DBDATA<PRODUCT>_STATE_ENGINE` and `_CONNECTION` for the runner, store, workspace and build, `DBDATAKIT_CONSOLE_STATE_*` and `DBDATAKIT_IDENTITY_STATE_*`, `DBGATEWAY_Gateway__State__Engine` and `__Connection` (now `DBDATAKIT_STATE_<SERVICE>_ENGINE` and `_CONNECTION`). Container images keep their `/data` (Sync `/var/lib/dbdatasync`) volumes; only the variable's name in the image changed. A global Scoop install of any product now sets the one machine variable `DBDATAKIT_DATA=%ProgramData%\DbDataKit` (and the old per-product variables are no longer set); **uninstalling a product does not remove it**, because the other products read it too. (SC31)
- **Changed: Sync reads a replication file of the previous format (plan 33 SC50).** A `task.yaml` that says `schemaVersion: 1` loads again (format 2 only adds the optional `checks:` section) and every save of it, from a screen, the API or the checks tab, writes `schemaVersion: 2`; a file of 3 is still refused as newer and one of 0 as invalid. Table-mapping and script files are unchanged (1).
- **Breaking, no migration: the Windows service of the console is named `DbDataKit` (plan 33 SC32).** `DbDataKitConsole` is gone: the service name and the display name are `DbDataKit` (the account is `NT SERVICE\DbDataKit`), the MSI registers that service, and the console protects its secrets with a new DPAPI entropy. A machine that has the old service **uninstalls it by hand before installing this release** (`sc.exe delete DbDataKitConsole`, or `dbdatakit service uninstall` with the old build) and sets its secrets again; nothing is moved or converted. The console's CI workflow is `DbDataKit CI` (`dbdatakit-ci.yml`) and the libraries' own is `Shared CI` (`shared-ci.yml`). A new check, `scripts/check_product_name.py`, keeps `DbDataConsole` and `DbDataKitConsole` out of the repository.
- **Changed: what is published and saved is in the current format (plan 33 SC50a).** Build's publish of a data source to a Gateway is always `schema: connection/2` (it was `connection/1` unless the connection had `grants`), the connection files in a package Build publishes to a runner are written as `connection/2`, Sync's package for a runner carries `task.yaml` as `schemaVersion: 2` and its connection files as `connection/2`, the Store publishes a model as `schemaVersion: 2` (and its data source as `connection/2`), and a model saved in the Store and a connection saved in Sync are written in the current format; the files in the project or repository are not changed by a publish. A Gateway that reads only format 1 of a data source or a model refuses these: upgrade the Gateway before the tools that publish to it.
- **Changed: a .NET package's task runs with the machine's culture data.** The task host (`dbdatakit-taskhost`) no longer runs in invariant globalization mode, so a package can open SQL Server (Microsoft.Data.SqlClient refuses to open a connection in that mode). A job that formats numbers or dates without naming a culture now uses the culture of the runner's service account: name `CultureInfo.InvariantCulture` where the output is read by a program. A Linux runner already needs ICU (`libicu`) for the server itself; nothing else is to be installed.
- **New: the Runner's built-in package `dbdatakit-metadata`.** Its tasks `discover` and `describe` read the shape of a database (schemas, tables, columns, keys; a query's columns) through a project package's slot, with the login the channel binds to it, for a person a console names (`POST /api/v1/metadata/<channel>/<task>`). The runner adds the package to a channel the first time a read is asked there; it appears on the Packages page beside the published packages. Its files are in `builtin/dbdatakit-metadata/` beside the program.
- **New: the console reads a connection's shape for a Workspace project from a Runner channel.** `POST /api/workspace-catalog/<workspace>/<project>/read` (with the Runner, the channel, the connection and optionally one schema or table) starts the Runner's `discover` as the signed-in person, waits up to 10 seconds and answers the connection as a `catalog-cache/2` file; after 10 seconds it answers the run, and `GET .../read/<run>` follows it. `GET .../channels` lists the channels of the project's package on that Runner and which bind the connection's slot. The Workspace answers a new call, `GET /api/v1/projects/<project>` (the project and the package it becomes on a Runner), which the console asks as the person. What to do: nothing; a person needs the operator role on the Runner to start a read.
- **New: Refresh from a Runner on the Workspace's tab Catalog.** A `build` or `sync` draft reads a connection, or one of its cached tables, in a channel of a paired Runner that binds the connection's slot; the channel picker offers the channel the cache was last read in, else the first one that is not `prod`, and warns before a read of `prod`. The difference (tables and columns added, removed, retyped) is shown before anything is replaced, and the accepted cache is an unsaved edit of the draft until it is saved. What to do: nothing; the Gateway refresh stays beside it.
- **New: Set up for development, Test, Describe columns and the newest-check card on the Workspace's screens.** The channel picker of **Refresh from a Runner** offers **Set up `<connection>` for development** where a channel other than `prod` does not bind the connection's slot: the login goes to the console, which stores it on the Runner, and the line says what an administrator binds until the channel binds the slot. **Test** on the tab **Catalog** runs the Runner's binding test of the draft's connection in the picked channel and shows each step. The console describes a query's columns through the Runner's built-in `describe` (`POST /api/workspace-catalog/<workspace>/<project>/describe`, and `GET .../describe/<run>` to follow it); `@dbdatakit/workspace` exports **Describe columns** (`QueryDescribe`) for a kind's Designer to place. The Runs tab shows, per Runner and channel the draft was published to, the newest `preflight` run with its findings and link, read through `GET /api/deploys/<id>/runs?task=preflight` (new: the newest run of a task in a deploy's channel).

## The sandbox launcher on Linux

- **New: the sandbox launcher, `dbdatakit-sandbox`, ships in `sandbox/` beside the Runner and the Workspace, and the Linux install sets it up.** With `--system`, where Docker or rootful Podman answers, `install.sh` copies it to `/opt/dbdatakit-sandbox`, adds the product's account to `/etc/dbdatakit-sandbox/sandbox.yaml`, makes `/var/lib/dbdatakit-sandbox` and starts the service `dbdatakit-sandbox`. `--sandbox-gvisor` also installs gVisor's pinned release and registers it with Docker as the runtime `runsc`, which restarts Docker. No run of author code goes through the launcher yet. What to do: nothing; on a machine without Docker or Podman the install says so and sets nothing up. `docs/sandbox.md` describes the launcher.
- **New: the Runner and the Workspace read the section `sandbox:` of `server.yaml` when they start (`missing: refuse|allow`, `socket`, `root`).** A value the section does not take stops the start and names the file. What to do: nothing; the section changes nothing until runs of author code go through the launcher.
- **The Workspace builds apps in a container of the sandbox launcher, and refuses to build when no launcher answers, unless `sandbox.missing` is `allow`.** With the launcher, Bun runs with no network and sees only the build's own files and the package store, which the Workspace shares once in the launcher's `shared` folder (`apps/package-store/<digest>`). Without a launcher, a build is refused with "This Workspace has no container platform for its sandbox (neither Docker nor Podman answers). To run author code without a sandbox, set `sandbox.missing: allow`." At `allow`, Bun runs as before in a network namespace, and the build and the Builds tab say Unsandboxed (allowed). A build's `result.json` gains `sandbox` (`sandboxed` or `unsandboxed-allowed`) and `bun` (the program's path, how it was found, its SHA-256 and the version `bun.pin` records), the build's first note names the same Bun, and `GET /api/v1/app-build` gains `sandbox` (`missing`, `socket`, `launcher`). The `apps:` section takes `buildMemoryMb` (default 1024), `buildCpus` (default 1) and `buildProcesses` (default 256) for the container; a `buildTimeoutSeconds` over the launcher's ceiling is lowered to the ceiling, and the build's notes say so. The launcher answers a new question, `{"limits":true}`, with its ceilings. `docs/apps.md`, "Where the Bun that builds an app comes from", says where Bun comes from and how to check which one a build used. What to do: on a Linux Workspace machine, install Docker or Podman and run the install again with `--system`, so the launcher is set up; on a machine without them (Windows, macOS, or Linux by choice), set `sandbox.missing: allow` in the Workspace's `server.yaml` to keep building as before.
- **Fixed: on Windows, `service install` of the console, the Gateway, the Runner and the Workspace, `dbdatakit setup single-server` and `dbdatakit-sandbox install` register the service's source in the Application event log (`dbdatakit`, `dbdatagateway`, `dbdatarunner`, `dbdataworkspace`, `dbdatakit-sandbox`), and `service uninstall` removes it.** A service's account cannot create the source itself, so until now what a service wrote to the event log was lost. What to do: run `service install` (or `dbdatakit-sandbox install`) once more as an administrator on a machine installed before; it changes nothing else.
- **Fixed: under gVisor, a task the Runner runs in the sandbox reaches the Runner.** `install-gvisor.sh` registers the runtime `runsc` with `--host-uds=open`, so a run can connect to the Runner's socket in its own folder. A run still cannot reach a socket of the host outside its mounts, and cannot make one the host sees (`docs/sandbox.md`, "gVisor"). What to do: on a machine where gVisor was registered before, run `sudo bash /opt/dbdatakit-runner/sandbox/install-gvisor.sh` again; it restarts Docker.
- **New: the host service runs sandboxed runs on gVisor where Docker has the runtime `runsc`.** The host asks Docker at its start; every run's container and every share's container then runs on `runsc`, with gVisor's process allowance (256) added to its limit, and `limits` answers 256 processes in place of 512. Where `runsc` is not registered, the runs use `runc` as before and the host's journal holds one warning at its start that says how to install gVisor (`docs/host-service.md`, "gVisor"). What to do: nothing; to run the runs on gVisor, install it with `install-gvisor.sh`.
- **New: on Windows, installed with Scoop, the host in the keeper's VM runs its sandboxed runs on gVisor with no step of its own.** The host's Scoop package downloads gVisor's own archive (`gvisor.tar.bz2`, about 85 MB) from gVisor's address and puts it beside the program, and Scoop checks it against the sha512 in `gvisor.pin`; the suite's release does not carry gVisor. `dbdatakit service install` and `dbdatakit upgrade --release` take the archive beside the program, `--gvisor <archive>` names another, and `dbdatakit vm create` takes `--gvisor`. The keeper checks the archive against the pin before it changes anything and puts it on the seed disk; the seed unpacks `runsc` and its helpers onto the VM's data disk, checks them and registers `runsc` with Docker, and a unit registers it again at each boot. `dbdatakit status` gains the line `runs`, which says whether the sandboxed runs run on gVisor. `install-gvisor.sh` takes `--archives <folder>`, which keeps the checked archive and registers nothing (`docs/vm-keeper.md`, "gVisor"). What to do: nothing for a new VM installed with Scoop. A VM made before keeps running its runs on runc; make it again to run them on gVisor. Without the archive, a new VM runs its runs on runc and the host warns at its start.

## Outbound lists of the Runner and the Workspace

- **New: a Runner group has an outbound list, kept in its state.** Without a list it connects anywhere, as before. With a list, the join to a console, the announcement, the telemetry export, the data changes it tells its paired Gateways and a binding test's connection go only to the listed destinations; any other is refused before it connects and written to the Runner's audit as `outbound.refused`. Every instance of the group checks the same list. What to do: nothing, unless you want to limit where the Runner connects; `DbDataRunner/README.md`, "Where the Runner connects", has the list.
- **Breaking: the Workspace's outbound list is kept in its state, and an `outbound:` line in `server.yaml` stops the start.** The message says where the list is edited now. What to do: if the Workspace's `server.yaml` has an `outbound:` line, run `dbdataworkspace outbound set` with the same entries, then remove the line.
- **Changed: the console a server joined, the console it announces itself to and its telemetry endpoint are allowed without an entry, and the join, the announcement and the telemetry export of the Workspace go through its list.** Before, these three connections were not checked. What to do: nothing.
- **New: the list is edited on a screen, with `outbound set`, and by `PUT /api/v1/outbound`.** The card **Outbound list** is on the Runner's Packages page and on the Workspace's page in the console; `dbdatarunner outbound show|set|clear` and `dbdataworkspace outbound show|set|clear` do the same for a scripted install. A change is used at once, and by the other instances of a group within 10 seconds (`outbound_refresh_seconds` in `server.yaml` changes the interval). `GET /api/v1/outbound` shows the list and the destinations the server added itself, labelled "added by the service". A change is audited as `outbound.set`. What to do: nothing.
- **Fixed: through the console, the Runner's Outbound list card and the add and revoke of a publisher key on its Publishing card reach the Runner.** The console refused these calls with 403 for every person, because its relay table for a Runner did not list them. A viewer now reads the outbound list; an administrator checks, saves and clears it, and adds or revokes a key. What to do: nothing.

## The console answers MCP

- **New: the console's MCP endpoint, `https://<console>/mcp` (streamable HTTP, one JSON answer per POST).** An agent signs in with a token of one of your MCP clients (`POST /api/agents/clients`, then `/api/agents/clients/<id>/tokens`) as a bearer token, and every tool is one of the console's operations run as you, with your role: today `user_list`, `user_update`, `user_credential_remove`, `invite_create`, `invite_list` and `approval_status`. A tool that changes something waits in your inbox on the Agents page and runs once when you approve it there; the agent reads what came of it with `approval_status`. The agent data rules of `agent-policy.yml` hold for these calls. What to do: nothing; to connect an agent, register a client, issue it a token and give the agent the address and the token (`docs/agent-tools.md`, "The console's MCP endpoint").
- **Changed: an agent's change to people waits for you every time.** `invite_create` and `user_update` ask on each call, in a conversation with the built-in agent and on `/mcp`, even when the install policy asks once for writes of definitions; `invite_create` carries the trait `outward`, so the console's list of tools says `invite_create  reads-definitions,writes-definitions,outward`. What to do: nothing.
- **Changed: the console's audit records a person's click on the Users screen as the operation does, once.** Changing a person, removing a way in and making an invitation are recorded by the operation, refused, run or failed, with the target (the account's id, or for an invitation the address, or the account's id when it is for an existing account) and no method, path or status; the audit trail no longer records those routes. A person's own list of users or invitations is not recorded; an agent's is. A signed-in viewer who calls these routes is refused by the operation (403, the sentence names the role `admin`) and the refusal is recorded. What to do: a report that filtered the audit on `detail.method` for `user.update`, `user.credential_remove` or `invite.create` reads `detail.caller` instead.
- **Changed: a server's list of operations gives `target_input` as a list of names, in order, and adds `asks_every_time`.** `GET /api/v1/operations` on a Runner, a Gateway or a Workspace says `"target_input": ["id"]` where it said `"target_input": "id"`; a console of this version does not offer an operation whose `target_input` is text. What to do: upgrade the console and its servers together.
- **Changed: `approval_status` gives what an approved step gave once.** The console holds the output in its memory only until the agent's first `approval_status` for that request, or for 24 hours after the step ran if the agent does not ask; after that, `approval_status` says the step ran and gives no output, as it already did after a restart. Example: the agent's first `approval_status` after an approved `invite_create` gives the invitation link, and a second one says only that the step ran. What to do: an agent keeps what the first answer gives.
- **New: an outside agent authors on the Workspace through the console's `/mcp`.** The Workspace's operations are tools named after the Workspace as it was paired (`project_create_on_workspace`, `workspace_create_on_workspace`, `file_read_on_workspace`, `file_write_on_workspace`, `workspace_commit_on_workspace`, `workspace_merge_on_workspace`, `workspace_check_on_workspace`, `build_start_on_workspace`, `build_show_on_workspace` and the others in `docs/agent-tools.md`, "The Workspace's tools"). Each runs as you with your role on the whole Workspace; a change waits in your inbox on the console and runs on the Workspace once you approve it. The Workspace serves them at `GET /api/v1/operations` and `POST /api/v1/operations/<noun>/<verb>` and records each change in its `management-audit.log` as yours. What to do: nothing; an agent cannot publish or preview a build yet.
- **Changed: the console's built-in agent calls operations as the person who talks to it.** Its tools are the operations the console's `/mcp` offers (the console's own and those of the servers it manages), run with your roles, through the agent data rules of the model provider that answered and the install policy's approvals; any signed-in person may start a conversation, and the agent reaches what that person may. The console's own read-only commands (`bundle show`, `knowledge check`, `knowledge orphans`, `knowledge context`, `service status`, `service check`, `service unit`) are no longer an agent's tools, and the console's list of tools (`golden/mcp-tools.txt`) lists only operations. What to do: an agent definition that names one of those commands is reported by `agent check` (`DBD-AGT-020`) and does not start; remove the command from its `tools:`.
- **New: an agent reads one row, its history and its drafts and change requests on a Gateway, and asks a semantic model to explain a query or list an attribute's values.** The Gateway's `mcp` module and the console's `/mcp` offer `entity_row_show`, `entity_row_history`, `entity_draft_list`, `entity_draft_show`, `entity_draft_discard`, `entity_draft_submit`, `change_request_list`, `change_request_show`, `semantic_model_explain` and `semantic_model_members` (on the console with `_on_` and the Gateway's name after them), each as the person, through their row and column rules: a change request or a draft shows the changes of the rows the person can read, with their column rules applied, and says how many it left out (`withheld`). What to do: nothing.
- **New: an agent works on the console's Delivery page through `/mcp`.** `delivery_show`, `delivery_channel_test`, `message_list`, `message_show`, `message_requeue`, `alert_list`, `alert_set` and `subscription_list`, `subscription_create`, `subscription_update`, `subscription_remove`, `subscription_pause`, `subscription_resume`, `subscription_run` and `subscription_runs` run as you. Your own messages and subscriptions and everyone's are separate tools: `message_list_all`, `message_show_any`, `subscription_list_all`, `subscription_create_for` and the `_any` forms of a subscription's changes need `admin`. What to do: nothing (`docs/agent-tools.md`, "The console's delivery").
- **Changed: the console's audit records a click on the Delivery page as the operation does, once.** A change to a channel, a message, an alert or a subscription is recorded with its target (a new subscription by its name, which the page now sends beside the request) and no method, path or status; the audit trail no longer records `/api/delivery`. A person's own list is not recorded; an agent's is. An error answer of the page's routes keeps its `code` (`{error, code}`), and the overview gains `isAdmin`. What to do: a report that filtered the audit on `detail.method` for the Delivery page reads `detail.caller` instead.
- **New: an agent reads and sets a Runner's labels and reads its lineage, and publishes on a Gateway, through `/mcp`.** On a Runner: `label_list`, `label_set` and `lineage_show`, each followed by `_on_<runner>`. On a Gateway: `semantic_model_definitions`, `semantic_model_definition`, `semantic_model_publish`, `semantic_model_rollback`, `semantic_model_remove`, `app_list`, `app_show`, `app_publish`, `app_rollback`, `app_remove`, `app_instance_list`, `app_instance_save`, `app_instance_remove`, `mask_key_show`, `mask_key_rotate` (it asks every time), `data_source_schema`, `data_source_adopt` and `lineage_show`, each followed by `_on_<gateway>`. A change waits in your inbox and runs as you, checked and recorded as the screen's is. What to do: nothing.
- **New: an agent deploys a build to a Runner and runs its tasks through the console's `/mcp`.** `deploy_list`, `deploy_create`, `deploy_handover`, `deploy_binding_test`, `deploy_activate`, `deploy_contract`, `deploy_run_start`, `deploy_run_show`, `deploy_run_newest`, `deploy_run_answer` and `deploy_run_warning` are the operations the Workspace's Builds, Runs, Deploy and Provisioning tabs call, run as you; the Workspace server decides whether you may read the project and the Runner what you may do there. `deploy_activate`, `deploy_handover`, `deploy_contract` and `deploy_run_start` ask you every time; `deploy_create` asks as the policy says for a write of definitions. A deploy to a Gateway and a preview with data are not tools yet: the Builds tab sends them as before (`docs/agent-tools.md`, "The console's deploys"). What to do: nothing.
- **Changed: the console's audit records a call on a deploy as the operation does, once.** Besides the deploy's own entries (`build.deploy`, `build.run` and the others, as before), each call of `/api/deploys` is recorded by its operation (`deploy.create`, `deploy_run.start` and the others) with what it acted on as the target, and no method, path or status; the audit trail no longer records `/api/deploys`. A person's own reads are not recorded; an agent's are. A refusal of these routes keeps the keys it had (`error`, `steps`, `deploy`, `deployed`, `adopt` and the others) and adds `code` and `details`; a run's `failure` no longer has a `kind`. What to do: a report that filtered the audit on `detail.method` for `/api/deploys` reads `detail.caller` instead.

## The agent data rules are a list

- **`data-rules:` in `agent-policy.yml` is a list of rules, each a `match` and `actions`; the earlier mapping is refused.** A file whose `data-rules:` has `channels:`, `model-providers:`, `mcp-clients:` or `cloud-providers:` under it is refused, naming `agent-policy.yml`, and the console reads it as no policy until it is rewritten. Write each rule as an item: `channels: { prod: { reads-data: refuse } }` becomes `- { match: { channel: prod }, actions: { reads-data: refuse } }`, and `model-providers: { cloud-model: { reads-data: { prod: refuse } } }` becomes `- { match: { model-provider: cloud-model, channel: prod }, actions: { reads-data: refuse } }`. A rule applies when every key of its `match` fits the call, and the strictest rule that applies wins, whatever the order.
- **`cloud-providers:` is replaced by `match: { model-location: cloud }`.** `cloud-providers: { reads-data: ask }` becomes `- { match: { model-location: cloud }, actions: { reads-data: ask } }`, which holds for every model provider whose connection is a cloud one, including one added later. `cloud-providers: { fallback: refuse }` becomes `fallback: { cloud: refuse }` at the top of the file. The Agents page writes both forms for its cloud and tenant-only settings.
- **A rule no longer names an MCP client.** `mcp-clients:` and the key `mcp-client` in a `match` are refused, naming the file: an outside agent is matched by the connection it comes through (`model-provider`), and every outside agent by `match: { agent: outside }` (`agent: built-in` is the console's own agent). Example: `mcp-clients: { claude-desktop: { reads-data: { prod: refuse } } }` becomes `- { match: { agent: outside, channel: prod }, actions: { reads-data: refuse } }`.
- **A rule may `ask`.** `actions: { reads-data: ask }` makes an agent's read wait for the person every time, for any match, not only for cloud providers.
- **`GET /api/agents/clients` lists with each client every rule that can hold for a call through it**, each with its `match`, `setting`, `channel` and its place in the list (`item`), in place of the `section` it had.
- **Breaking: an `agent-policy.yml` with an error stops the console at start, and stops agents while it runs.** The console no longer reads such a file as no policy. At start it stops with the file's full path, `does not read, and the console does not start until it is fixed:` and the file's first error. When the file stops reading while the console runs, every agent's call of an operation (through an MCP client or a model provider, whether it reads data or not) is refused with `'<operation>' is refused for <person>'s agent: agent-policy.yml does not read, and no agent's call runs until it is fixed: <first error>. Nothing ran.` A person's own calls are not affected. What to do: before upgrading, open the policy on the Agents page and fix any error it shows; a file with the earlier `data-rules:` mapping is one of them.
- **Breaking: an agent on a model provider whose location cannot be read is stopped.** When the connection file of the model provider a built-in agent runs on does not read, or the install has no provider of that name, the agent's call of an operation is refused, whatever the rules: `'note search' is refused for ana's agent: the location of model provider 'cloud-model' can't be read. Nothing ran.` Before, such a provider was held to every `model-location` rule. What to do: fix the provider's file on the Models tab; the agent's calls run again once it reads.

## Hosted connections on the Runner

- **New: a job's slot typed `IFilesConnection`, `IDatabaseConnection` or `IHttpConnection` opens as a hosted connection.** The Runner opens the connection the channel binds the slot to, with the login it holds, and the job gets a handle; the job's process never receives the address, the login or the key. The Runner refuses a write on a read-only binding (a query must then be a single `SELECT`), a request for a full address, a host that is not on the outbound list and a database whose secret connection string names another host than the one saved with it, each with a `ConnectionApiException` of kind `Permission` and a code (`binding-read-only`, `address-outside-connection`, `outbound-refused`, `outbound-mismatch`). Every call and refusal is in the Runner's audit as `connection.<operation>`. The runner protocol `dbdatakit.runner.v1` gains the calls `OpenConnection`, `CloseHandle`, `ReadData`, `FilesList`, `FilesOpen`, `FilesWrite`, `FilesMove`, `FilesDelete`, `DatabaseQuery`, `DatabaseExecute`, `DatabaseWrite`, `DatabaseCatalog`, `HttpSend` and `HttpPage`; nothing was removed or renumbered. What to do: nothing; a slot typed `ConnectionGrant`, `OutsideHttp` or `object` works as before. To move a job to hosted connections, type its slots as the connection API (`docs/integrations.md`, "Hosted connections").
- **New: the `connections:` section of the Runner's `server.yaml`.** `audit: refusals` keeps only the opening of each hosted connection, every refusal and every failure in the audit, and leaves the calls that succeed to the trace and the log; `audit: all`, the default, keeps every call as before. `max_connections` (16) and `max_data_handles` (64) set how many connections and how many files or query results one run may hold open at once. A value the section does not take stops the start, naming the file and the line. What to do: nothing; to shrink the audit of jobs that make many calls, set `connections: { audit: refusals }` (`DbDataRunner/README.md`, "Hosted connections").
- **A query on a read-only hosted database connection is also parsed with polyglot-sql.** After the check of its words, the Runner refuses a statement when any part of it writes: a common table expression that deletes, `SELECT ... INTO`, a row lock (`FOR UPDATE`, `FOR SHARE`) or a call that advances a sequence (`next value for`, Oracle's `seq.nextval`), and a statement polyglot-sql cannot parse, such as PostgreSQL's `table orders`. The Runner's package now carries the library (`runtimes/<platform>/native/`), and on Windows it needs the Microsoft Visual C++ 2015-2022 Redistributable (x64): `install.ps1` warns when it is missing and the Scoop manifest suggests `extras/vcredist2022`. What to do: on Windows, install the Redistributable if the warning appears; a job that reads with `table <name>` on a read-only slot writes `select * from <name>`.
- **New: a Flight SQL server and an ODBC data source open as database connections (`engine: flightsql`, `engine: odbc`), on the Runner as hosted connections too.** A query on either writes its parameters as `@name`; the connector sends `?` markers with the values in order. A Flight SQL connection hands over the server's own Arrow batches, reads its catalog with Flight SQL's metadata calls, and only reads: a statement or a write fails with `Unsupported` and the code `engine-read-only`. An ODBC connection writes batched `INSERT` statements and reads its catalog with the driver's catalog functions on a second connection. The Runner checks the host and port of the connection string against its outbound list; while the list limits it, an ODBC string that names a DSN is refused with `outbound-unknown`, since its server is in the driver manager's settings. What to do: nothing; to use an ODBC connection on a Runner with an outbound list, write `Driver=...;Server=...` instead of `DSN=...`.

## MCP clients connect through an external model connection

- **New: an external model connection.** A connection file of kind `model-provider` with `model_provider: { provider: external, locality: cloud }` (or `local`) is what outside agents connect through. It has no `endpoint`, `sign_in` or `models`. An administrator adds one on the Models tab of the Agents page with the kind `external`. What to do: to let outside agents connect, add one, such as `connections/outside-agents.yml`.
- **Breaking: an MCP client is registered through an external model connection, and the clients registered before are refused.** `POST /api/agents/clients` takes `connection`, the name of an external model connection, and is refused when there is none: "The client was not registered: there is no external model connection for an outside agent to connect through. Ask an administrator to add one." When the console's state is upgraded, every MCP client registered before this version is kept with its tokens and listed with no connection, and every call with one of those tokens is refused as an unknown token's is (401, the same message). Nothing removes those clients. A token made before clients existed, which belongs to no client, is kept as it was. What to do: add an external model connection, remove each client that has no connection, register it again through the connection and give its agent a new token.
- **Changed: the agent data rules on `model-provider` and `model-location` hold for outside agents.** An outside agent's call is matched through the external connection its client was registered through: `match: { model-location: cloud }` now refuses the reads of an outside agent whose connection has `locality: cloud`, as it does for the built-in agent on a cloud provider. What to do: to keep such a rule for the built-in agent only, write `match: { agent: built-in, model-location: cloud }`.
- **New: removing an external model connection removes the clients registered through it and revokes their tokens.** The next call of one of their tokens is refused, and a step one of them asked for that waits in the inbox does not run.
- **Changed: `GET /api/agents/clients` gives each client's `connection`, and lists the rules on its connection's name or locality with it; `GET /api/agents/whoami` gives `modelConnection`.** `GET /api/agents/clients/connections` lists the external model connections a person may register a client through.
- **Changed: "Connect an outside agent" on the Agents page registers the token's client through the external model connection.** `POST /api/agents/tokens` takes `connection` for a client that does not exist yet.

## Rows pasted from a spreadsheet

- **New: a table file opens in a grid in the Workspace.** `samples/<schema>/<table>.yaml` and `seeds/<schema>/<table>.yaml` open in Files as a grid, with **YAML** one click away. A person types in the cells or pastes a range copied from Excel; each cell is checked against its column's type (from the build model that declares the table, or the file's typed `columns`), and **Save** writes the rows one per line, keeping the hints and the columns as they were. What to do: nothing.
- **New: Paste rows in a Store entity's grid.** A range copied from a spreadsheet and pasted into the Rows grid, or after clicking **Paste rows**, shows in an editable grid with each cell checked, and **Add N rows** sends the rows as one write of inserts. What to do: nothing.
- **Changed: the Store's forms check a date, a time, a date and time and a GUID as they are typed.** A value such as `2024-02-30` in a date attribute, or `abc` in a GUID attribute, is marked against its field and is not sent; a date and time is written `YYYY-MM-DD HH:MM[:SS]`. The Store still checks every rule. What to do: nothing; an app that fills a form's fields from code gives these values in those shapes.
- **New for app authors: `@dbdatakit/data-grid`.** `@dbdatakit/store-ui` draws its grid with it and brings it into an app's package store. What to do: nothing.
- **Breaking for app authors: `@dbdatakit/store-ui` no longer exports `GridView`, `inputKind`, `parseInput`, `formatCell` or the type `InputKind`.** They are `@dbdatakit/data-grid`'s. What to do: import `GridView`, `inputKind` and `parseCell` from `@dbdatakit/data-grid`, and `formatValue` in place of `formatCell`. Give `GridView` the columns `entity.attributes.map(columnOf)`, the rows `gridRowsOf(entity, rows)` and `prefix="sui"` (`columnOf` and `gridRowsOf` are `@dbdatakit/store-ui`'s), and give `inputKind` and `parseCell` `columnOf(attribute)`.
- **Changed: saving a Store row no longer turns a boolean that is NULL into false.** The form sends a boolean only when the person sets its checkbox. What to do: nothing.

## The Workspace carries its own Bun and checks every Bun against the pin

- **New: the Workspace's release package carries the pinned Bun (1.3.14) in `bun/` beside the program, with a copy of `bun.pin`.** The install puts it in the Workspace's own folder, so app builds need no `scripts/fetch-bun.sh` from a checkout. The package is about 35 MB larger. What to do: nothing on a new install; on an upgrade, remove an `apps.bun` you set only to reach a Bun fetched by hand, so builds use the one the package carries.
- **Breaking: a Workspace build refuses any Bun whose SHA-256 is not the pinned program's, wherever the Bun was found (`apps.bun`, `DBDATAKIT_BUN`, the program's `bun/` folder, `.bun/` or the `PATH`).** The refusal names the program's path, how it was found and its hash, on the workspace page and in the build's answer. A Workspace that built with a `bun` on the `PATH` (any version other than the pinned 1.3.14) stops building after the upgrade. What to do: upgrade to this release, whose package brings the pinned Bun, and remove `apps.bun` and `DBDATAKIT_BUN` if they name another program; or, to keep building with that program, add its SHA-256 (`sha256sum <program>`) to the new setting `apps.allowedBunSha256` in the Workspace's `server.yaml`. A build with an allowed program says so on the Builds tab and in its `result.json` (`bun.allowed_by`).

## The job library is `DbDataKit.Jobs`

- **Breaking: the packages and namespaces `DbDataKit.Runner.Kit`, `.Kit.Http`, `.Kit.Landing`, `.Kit.Formats`, `.Kit.Changes`, `.Kit.Outbound`,
  `.Kit.Testing` and `.Kit.Analyzers` are now `DbDataKit.Jobs`, `DbDataKit.Jobs.Http`, `DbDataKit.Jobs.Landing`, `DbDataKit.Jobs.Formats`,
  `DbDataKit.Jobs.Changes`, `DbDataKit.Jobs.Outbound`, `DbDataKit.Jobs.Testing` and `DbDataKit.Jobs.Analyzers`; the types keep their names.** A
  csx integration whose source still names the old namespace fails `dbdatarunner package build` with the finding `DBD-INT-RENAMED`, naming the file,
  the line and the new name. What to do: replace `DbDataKit.Runner.Kit` with `DbDataKit.Jobs` in `using` lines, qualified names and package
  references, then build and publish the package again. The manifest key `built_against.kit` of `package/1` keeps its name.
- **Breaking: the services a running job calls on the Runner are interfaces of the new package `DbDataKit.Jobs.Api`, in the namespace
  `DbDataKit.Jobs.Api`.** The package references only the .NET framework, the logging abstractions and the connection APIs, so a library a job
  calls can take the interfaces without referencing `DbDataKit.Jobs`. What moved and what changed:
  - `IRun` holds the run's calls as well as its id, log, lineage and dry run: `Step`, `ForEachAsync`, `Count`, `Status`, `AnswerAsync`,
    `RejectAsync` and `SaveProgressAsync`. The job's members of the same names call it.
  - The job's members return interfaces: `Files` is an `IFileLedger`, `Inbox<T>()` an `IInbox<T>`, `Work` an `IWorkQueue`, `Tracking` an
    `IRemoteTrackingCopy` and `Quality` an `IQualityResults`. `Step(...)` returns an `IStepCall<TOut>` or an `IStreamStepCall`.
  - A streaming step's result is an `IPayload`; the class `PayloadRef` is gone. A `[State]` member that keeps a payload is typed `IPayload`.
  - `ValueStep`, `StreamStep`, `Unit<T>`, `Counter`, `UnitOptions`, `OnFailure`, the work queue's records, `TaskFailureKind` and the exceptions
    a job sees (`TaskFailureException`, `UnitFailedException`, `ProgressConflictException`, `WorkNotOwnedException`) are in `DbDataKit.Jobs.Api`.
    `TaskFailureException.ToFailure()` is gone, and `UnitFailedException` takes its message from its caller.
  - `IRemoteTrackingCopy`, `IQualityResults` and their records (`TrackingStream`, `TrackingRow`, `TrackingPosition`, `TrackingDivergence`,
    `TrackingCopyState`, `CheckResultRecord`, `CheckStatusRow`, `CheckOutcome`) moved from `DbDataKit.State` to `DbDataKit.Jobs.Api`, and
    `TaskFailureKind` from `DbDataKit.Runner.Abstractions`; `DbDataKit.State` and `DbDataKit.Runner.Abstractions` reference the new package.
  - `Step.Value`, `Step.Stream`, `Unit.Of`, `RunnerJob`, `Progress`, `Slots` and the attributes stay in `DbDataKit.Jobs`.

  What to do: add `using DbDataKit.Jobs.Api;` to each job file and to each file that names a moved type, change `PayloadRef` to `IPayload`, and
  build and publish the package again; a package built against the previous `DbDataKit.Jobs` does not load. A csx integration gets the namespace
  without a `using`.

## The sandbox launcher on Windows

- **New: the sandbox launcher runs on Windows 11 and Windows Server 2025 over wslc, for development and test installs.** `install.ps1
  -InstallService` of the Runner or the Workspace sets up the service `DbDataSandbox` under `NT SERVICE\DbDataSandbox` when wslc is installed, and
  the Runner and the Workspace reach it on the pipe `\\.\pipe\dbdatakit-sandbox`. The install changes no machine-wide wslc policy and does not
  start the service. No runtime image for wslc is published yet. What to do: for a development install on Windows, list a runtime image whose
  `USER` is an unprivileged account under `runtimes` in `%ProgramData%\DbDataKit\sandbox\sandbox.yaml`, or put it as `images\dotnet.tar` in that
  folder, then `sc.exe start DbDataSandbox` (docs/sandbox.md, "Windows (wslc)"). Production runs on Linux.
- **A Runner on Windows runs a task written for hosted connections in the launcher's wslc container, as a Runner on Linux does.** Before, it
  treated the sandbox as missing and `sandbox.missing` decided. The launcher carries the task's connections to the Runner through a relay program
  in the container, `relay\dbdatakit-sandbox-relay.dll` beside the launcher's program; the container still has no network. A request to the
  launcher takes a new field, `relay`, which a launcher on Linux refuses; the launcher's settings file takes a new section `relay:` (`program`,
  `start_seconds`); the accounts under `serve` may now read the launcher's `shared` folder. Without the launcher, the refusal on Windows names the
  service `DbDataSandbox` on wslc in place of Docker and Podman. What to do: on a Windows development Runner, set up the launcher's service
  (above); its runtime image needs `dotnet`, as our runtime image has. Until then, `sandbox.missing` decides as before.
- **Changed: the relay's framing is version 2, and one relay carries connections opened from either end.** The launcher and its relay program
  number the connections they open apart (the launcher odd, the relay even), and `dbdatakit-sandbox-relay` takes an optional second socket that the
  launcher's connections go to; a run's relay is still started with one socket. The relay's Ready frame names the version, and a launcher refuses
  a relay of another release: the run fails before its command starts, saying which version each end speaks. What to do: install the launcher
  and its `relay` folder from the same release (docs/sandbox.md, "The relay's framing").

## The Gateway's agent tools are its operations

- **New: the console's `/mcp` offers a Gateway's operations to agents.** An agent connected to the console reads semantic models, dashboards and master data on a Gateway the console manages, and drafts dashboards and reports there, as the person who connected it: `semantic_model_query_on_<gateway>`, `entity_row_list_on_<gateway>` and the others listed in `docs/agent-tools.md` ("The Gateway's tools"). A change waits in the person's inbox on the console. The Gateway serves them at `GET /api/v1/operations` and `POST /api/v1/operations/<noun>/<verb>` on its management API. What to do: nothing.
- **Changed: every tool of the Gateway's `mcp` module needs a role on the Gateway.** The semantic tools (`list_semantic_models`, `describe_semantic_model`, `query_semantic`) and `views_validate` need the viewer role, and `write_entity_changes` needs the author role; an administrator without the author role is refused it. Before, a person of the identity home could query through the module with no role when their groups reached the data source. What to do: give the people and service accounts whose agents use the module the viewer role on the Gateway (and the author role to those that write master data).
- **Changed: a tool of the `mcp` module refuses an argument its input schema does not list.** Example: `read_entity_rows` with `{"model": "sales", "entity": "territory", "offset": 10}` is refused, since the tool takes `model`, `entity` and `limit`. What to do: call each tool with the arguments `tools/list` gives for it.
- **Changed: the tools of the Gateway's `mcp` module are named after their operations.** Each tool has the name of the operation it runs, the
  name the console offers it under with `_on_<gateway>` after it. The earlier names are gone: a call of one is answered `There is no tool
  'query_semantic'.`, and an approval request made with an earlier name before the upgrade does not run when it is approved. The names that changed:
  `list_semantic_models` is now `semantic_model_list`, `describe_semantic_model` is `semantic_model_describe`, `query_semantic` is
  `semantic_model_query`, `list_views` is `view_list`, `views_validate` is `view_validate`, `list_entity_models` is `entity_model_list`,
  `describe_entity_model` is `entity_model_describe`, `read_entity_rows` is `entity_row_list` and `write_entity_changes` is `entity_row_write`.
  `dashboard_draft`, `report_draft`, `layout_add`, `view_pin` and `approval_status` keep their names. What to do: change the tool names in an agent's
  instructions or scripts, and ask the agent again for a change it was waiting on.

## Roles in a project count for every operation

- **Changed: an operation checks the role in the project its input names.** A person who is a viewer on the Workspace and an author in the project `sales` may now write files in `sales` through an agent on the console's `/mcp`, and is refused in `orders`. The Workspace's screens make the same check: a project's drafts, a draft's files, its commit and its check run the Workspace's operations, and a refusal there answers 403 with the operation's sentence (`'file write' needs 'author' on project 'orders', and bo holds viewer there. Nothing ran.`). What to do: nothing; give people roles in a project where a role on the whole Workspace was given only so their agents could work there.
- **Changed: `admin` holds every other role: `operator`, `author`, `approver` and `viewer`.** Every check of a role counts it: the operations, the management routes of the Workspace, the Runner and the Gateway, and the console's relay. An administrator of the Workspace may write files, commit and merge on its screens and through an agent, and an administrator of a Gateway may write master data (`entity_row_write_on_<gateway>`, the `mcp` module's `write_entity_changes`), which needed the author role beside it before. A console joined with the role ceiling `admin` may now give the people it signs in `author` and `approver` too. `publisher` stays apart: `admin` does not include it. What to do: lower the ceiling of a console that should not let its people author or merge (`--max-role viewer,operator`), and give `admin` only to people who may do everything on that server.
- **Changed: a server's list of operations names needs.** Each line of `GET /api/v1/operations` has `needs` (`[{"role":"author","kind":"project","input":"project"}]`) in place of `role`. A console of this version refuses a line without `needs`, so a console and its servers are upgraded together. What to do: upgrade the console and its servers together.
- **Changed: the audit of an operation names the project as its target.** A `file.write` in the Workspace's `management-audit.log` has the project as its target and the file's path in its details (`path 'models/regions.yaml'`), where the target was the path before; the console's audit has the same details. A write, a commit or an abandon of another person's draft through `POST /api/v1/operations/<noun>/<verb>` answers 403 where it answered 422. What to do: read the path from the details in a script that read it from the target.

## A server's record of an agent's call names its MCP client

- **New: the Workspace's and the Gateway's audit entries of a call the console relays for an outside agent name the agent's MCP client.** The console sends the client's name with the call (the header `X-DbData-Mcp-Client`), and the server adds `MCP client '<name>'` to the details of its entry; the call is still recorded and decided as the person's own. A person's own call names no client. What to do: nothing; a report that reads the servers' audit can find an agent's calls by the client in `detail`.

## The identity home's administration is its operations

- **New: the console's `/mcp` offers an identity home's administration to agents.** An agent connected to the console lists, invites, disables and enables people, makes groups and fills them, gives roles to people and groups, maps Entra and Windows groups to roles and attribute values, registers app clients, and makes and revokes tokens and service accounts on an identity home the console is paired with, as the person who connected it: `role_assignment_set_on_<home>`, `group_create_on_<home>` and the others listed in `docs/agent-tools.md` ("The identity home's tools"). `dbdatakit identity run` serves them at `GET /api/v1/operations` and `POST /api/v1/operations/<noun>/<verb>`, and so does a Gateway with its `identity` module on. Every one needs `admin` on the server that hosts the home. A change to who may sign in and what they may do waits in the person's inbox every time. What to do: nothing.
- **Changed: the identity home records every change made on its screens, and every refusal.** `dbdatakit identity run` writes an entry to `management-audit.log` in its directory for each change and each refusal, where it wrote none before. A Gateway that serves a home names the entries after the operations (`attribute-mapping.add`, `group.create`, `role-assignment.set`) where it wrote `identity attribute-mappings add`; the target is what the call acted on (the attribute, a group's name, the person or group given roles, an id), the outcome is `ok` or the kind of refusal with its sentence, and an attribute mapping's group and value are no longer in the entry. A call refused for its role is now recorded. A read is still not recorded. What to do: a report that read `identity <kind> <verb>` entries from a Gateway's audit reads the operations' names instead.
- **Changed: a call of the identity home's admin API refused for its role answers with the operation's sentence.** Example: `'group create' needs the role 'admin', and grace holds viewer here. Nothing ran.` (403), where it answered `Administering the identity home needs the admin role.` Every refusal also carries `kind` beside `error`. A field of the body the call does not take is left out of the call. What to do: nothing.

## An MCP client names its connection

- **Changed: `POST /api/agents/clients` and `POST /api/agents/tokens` require `connection`.** A registration that names no external model connection is refused with 400 naming the field, even when the install has only one; before, the only one was used. What to do: send `"connection": "<name>"` in a script that registers clients or makes tokens.
- **New: the Agents page has a tab MCP clients and a card Agent data rules.** People register clients through a connection they pick, issue and revoke tokens and remove clients there; administrators edit the agent data rules on the policy tab and the rule of a client's connection on its card.

## The console's servers are operations

- **New: an agent manages the console's servers through `/mcp`.** The tools `server_list`, `server_pending_list`, `server_confirm`, `server_reject`, `server_pair`, `server_link`, `server_join`, `server_forget`, `join_token_list`, `join_token_create` and `join_token_cancel` run as the person, need `admin` on the console, and a change asks the person first. The Servers screens call the same operations.
- **Changed: the audit entry of pairing, confirming, rejecting or forgetting a server is written by its operation.** The verbs stay `server.pair`, `server.confirm`, `server.reject` and `server.forget`; the entry of `server.pair` names the address given as its target, and the entry of `server.forget` no longer carries the server's name in its details. `server.link` and `server.join` are recorded too. A join token made or cancelled on the Add a server screen is one entry, `join_token.create` (the product as its target) or `join_token.cancel` (the token's id), in place of `server.invite` and `server.invite.cancel`; cancelling a token that no longer waits is an entry too. A token made with `setup invite` is still `server.invite`. What to do: read the target of `server.pair` as an address in a report that read it as an id, and look for `join_token.*` in a report that read the screen's `server.invite` entries.

## A Runner's work and a Gateway's data sources through the console's `/mcp`

- **New: an agent publishes packages to a Runner, runs its tasks and reads its runs through the console's `/mcp`.** The tools are the Runner's operations, named after the Runner as it was paired: `package_list`, `package_show`, `package_publish`, `channel_list`, `task_list`, `task_run`, `task_pause`, `task_resume`, `run_list`, `run_show` and `run_cancel`, each with `_on_<runner>` after it (`docs/agent-tools.md`, "The Runner's tools"). Each runs as you with your role on the Runner: reading needs `viewer`, starting, pausing and cancelling need `operator`, and publishing needs `admin`. A change waits in your inbox on the console. `package_publish` takes files of up to 4 MiB in all with their content, and larger files by their SHA-256 once they are uploaded. `task_run` refuses a task that changes table structure. The Runner serves the operations at `GET /api/v1/operations` and `POST /api/v1/operations/<noun>/<verb>` and records each call in its `management-audit.log` as yours. What to do: nothing.
- **New: an administrator's agent lists, reads, writes and removes a Gateway's data sources through the console's `/mcp`.** The tools are `data_source_list`, `data_source_show`, `data_source_write` and `data_source_remove`, with `_on_<gateway>` after them, and each needs `admin` on the Gateway. They run the code of the Data sources screen, so a file that would make the configuration invalid is refused with its reasons, and a change is committed in your name. The Gateway's `mcp` module does not offer them. What to do: nothing.

## The console's configuration is kept in git

- **New: the console's directory is a git repository of its configuration files.** Each change of a connection, the install agent policy, the bindings or an agent's definition is a commit naming who made it; `GET /api/config/history`, `GET /api/config/uncommitted` and `POST /api/config/commits/<sha>/revert` show and undo them, and the screen History under Settings does the same. The console's own removal of a connection whose file was deleted on the machine is a commit by `the console`. What to do: nothing; a console directory that is inside another git repository keeps its own repository.

## A semantic ad hoc table writes its rows as a table block

- **Breaking: a `table` registration of the semantic engine writes `columns` with a type each and every row as a list in that order, the block of a table file.** A document with a `descriptor` and `schema.fields`, or with rows written as objects of column to value, is refused with `table_old_shape`, naming the table; a saved run record replayed with such a document fails the same way, naming the record's file. A value that is not of its column's type, a row with too few or too many values, a NULL in a `nullable: false` column and two rows with the same key are `table_rows_invalid` at the row (`$.rows[1]`). The registration's descriptor is built from the columns and now profiles every column, and the extractor's tables come out in the new shape with their `provenance`. What to do: rewrite each table document you keep. For example,

  ```json
  {"kind": "table", "name": "adhoc.user_territories",
   "descriptor": {"descriptor_version": "1.0", "name": "user_territories",
                  "schema": {"fields": [{"name": "territory", "type": "string"}, {"name": "region_label", "type": "string"}]}},
   "rows": [{"territory": "Pacific", "region_label": "WST-01"}]}
  ```

  becomes

  ```json
  {"kind": "table", "name": "adhoc.user_territories",
   "columns": [{"name": "territory", "type": "string"}, {"name": "region_label", "type": "string"}],
   "rows": [["Pacific", "WST-01"]]}
  ```

  A column's type is `string`, `integer`, `number`, `boolean`, `date` or `datetime`; `key: true` marks a key column. `docs/semantic/combine.md` lists the values each type takes.

## The built-in agent stops while the agent policy does not read

- **Breaking: while `agent-policy.yml` does not read, the console's built-in agent does not run.** A new chat and the next message of a chat in progress are refused (409) with `agent-policy.yml does not read, and no agent's call runs until it is fixed: <first error>`, and no model is called; an evaluation run records each of its cases as not run, with the same words. Before, the chat ran as if the install had no policy: its limits did not hold, and a tenant-only install could fall back to a cloud provider. A person's own work in the console is not affected. What to do: fix the file on the Agents page; the chat goes on with its next message once the file reads.

## Author code on the Runner runs in the sandbox, or only when an administrator allows its version

- **Changed: a task of an integration runs in a container of the sandbox launcher when it declares the capability `hosted-connections`, and otherwise only when an administrator allows its version.** A sandboxed task has no network and no login, sees only its run folder and its package, and reaches its slots as hosted connections. Every version published before this release is not written for hosted connections, so its runs are refused with a message that names the version and the Runner's Packages screen, until an administrator allows that version. The Packages screen lists the waiting versions of each package, and **Allow unsandboxed** on a version allows it after a confirmation; the run's page then says "Unsandboxed (allowed)" with who allowed it and when, and each run is in the audit as `runner.run.unsandboxed`. Code the suite ships (Sync, Build, data models, the built-in packages) runs as before and is labelled "Provided by the suite". What to do: on each Runner, open Packages and allow the waiting versions you trust, or rebuild an integration whose tasks reach outside systems only through slots typed `IFilesConnection`, `IDatabaseConnection` or `IHttpConnection` with `[HostedConnections]` on its job classes (or `capabilities: [hosted-connections]` in `package.yaml`). Install Docker or rootful Podman and the launcher (`install.sh --system`), or set `sandbox.missing: allow` in the `sandbox:` section of the Runner's `server.yaml`, before you publish such a version: with neither, its runs fail naming the setting. A sandboxed task runs at most the launcher's `limits.timeout_seconds` (600 seconds by default).
- **Changed: a "sandbox run" is now a trial run.** `dbdatarunner package require-trial-run` replaces `package require-sandbox-run`, which still works and prints a warning naming the new verb. The API route is `PUT /api/v1/settings/require_trial_run`, and `GET /api/v1/settings` answers `require_trial_run`; the old route is gone, and a requirement set under the old name still applies. What to do: change scripts that call the old verb or route.

## `ui mcp` is removed

- **Breaking: `ui mcp` is gone from every program: `dbdatasync`, `dbdatagateway` and `dbdatabuild`.** It is an unknown command now, as any other, and with it go `--allow-writes`, `--ask`, `--refuse-data` and `--report-to` of `ui mcp`, Build's `--allow-apply` and `--no-show`, and `dbdatabuild project agent-kit --mcp`. What to do: connect an agent to the console's MCP endpoint (`https://<console>/mcp`) with a token of your MCP client, made on the Agents page, or to the Gateway's `mcp` module; remove a `dbdatabuild` or `dbdatagateway ui mcp` entry from a host's configuration, such as a project's `.mcp.json`.
- **Breaking: the console no longer takes an outside agent's record.** `POST /api/agents/outside/ask`, `GET /api/agents/outside/ask/{id}` and `POST /api/agents/outside/events` are gone, and an agent's token no longer signs in as a user name and password (HTTP Basic). A token signs in only as a bearer token of its MCP client, on `/mcp` and `/api/agents/whoami`. A token made before MCP clients existed belongs to no client and signs in nowhere: make a new one.
- **Changed: the Gateway's and the Workspace's lists of tools (`mcp-tools.txt` in their tests) list operations only.** The checked-in `schemas/mcp-tools.json` of Sync and the Gateway, the tools `ui mcp` offered, are removed.
- **Breaking: no command opens Build's web page, and the Claude Desktop bundle (`.mcpb`) of `dbdatabuild` is gone.** The page was opened through `ui mcp`. To make a deploy plan and answer its questions, run `dbdatabuild connection deploy` on a terminal and answer in `dbdatabuild ui terminal`.

## Sample data of store projects, pasted rows that update, guarded seed loads

- **Changed: rows pasted into a Store entity's grid update the rows whose key exists.** A pasted row whose key the entity holds updates that row
  on the version read when it was pasted, and the others are inserted, in one write. The button says how many rows are added and how many are
  updated before anything is sent. An empty cell clears the value of a row that is updated. A row someone changed since is refused, naming its key,
  and nothing is written. What to do: nothing; a paste that relied on being refused for an existing key now updates it.
- **New: the Sample tab of a store project.** The tab runs the draft's `samples/<model>/<entity>.sql` or `.yaml`, generates rows for an entity
  with neither, and shows each entity's rows; the same seed shows the same rows. A store project's table files are typed by the entity they hold.
  The Workspace server makes the rows in its own process and now ships the DuckDB engine beside it. What to do: nothing.
- **Changed: a seed load is refused when it would delete more than half of a table's rows.** The load names the seed's file, the table and the
  counts, and changes nothing; confirming that seed loads it. `seeds/delete-guards.yaml` sets a seed's guard (`ref.status: {mode: none}`, or
  `mode: ratio` with `maxRatio`). What to do: set `mode: none` for a seed that is meant to shrink its table freely.

## The Workspace runs Build's engine in its own process

- **Changed: the Workspace server checks, compiles, samples, imports into and packages a build project with Build's engine in its own process, and
  no longer starts `dbdatabuild`.** Its package now carries the polyglot library the engine parses SQL with, beside the DuckDB engine. Each call of
  the engine has a time limit, 120 seconds unless `build_time_limit_seconds` in `server.yaml` sets another (5 to 3600); a call that runs longer is
  answered "Build took too long" with exit code 124, and the draft does not change. What to do: nothing; a machine that has `dbdatabuild` installed
  only for the Workspace no longer needs it there.

## The Workspace runs Sync's packaging in its own process

- **Changed: the Workspace server checks and packages a sync project, lists its scripts and plans its provisioning with Sync's own code in its own
  process, and no longer starts `dbdatasync`.** The script list and the provisioning plan read the draft in place, not a copy of it. The setting
  `SyncExecutable` of the Workspace's settings is gone. What to do: nothing; a machine that has `dbdatasync` installed only for the Workspace no longer
  needs it there.

## A sync draft's libraries and drivers on the Libraries tab

- **New: the Libraries tab of a sync project** lists, installs and removes the draft's libraries and drivers, and validates a library against one of
  the draft's connections. Any author of the project installs into any draft of it, and the files are written into the draft at once. The Workspace
  server's routes are `sync/libraries`, `sync/drivers` and `sync/lineage` of a draft, and the console relays them.
- **New: a library's validation runs on a Runner**, as the replication set's manual task `library-validate`, with the run login the channel binds.
  It creates a scratch table, writes three rows through the connection's driver and drops the table. What to do: a run login that validates needs the
  right to create and drop a table in `dbo` (SQL Server) or `public` (PostgreSQL).
- **Changed: `dbdatasync driver install` refuses a driver id that is already installed before it installs the driver's library.** It used to install
  the library and then refuse. What to do: nothing.

## A Seeds tab for build and store projects

- **New: the Seeds tab of a build or store draft.** It lists each seed with its table, its row count, its key, its delete guard and its first rows
  in the grid, run in the Workspace server as a deploy runs them; a seed a deploy would refuse shows its message. **Add seed** writes a new seed for
  a table of the model that has none and opens it in Files. The Workspace's management API has the call `POST .../{id}/seeds` (viewer), and the
  console relays it. What to do: nothing.
- **New: a store model's dry run shows its seeds.** The Deploy tab and the Seeds tab list, after **Dry run**, the rows each seed would insert,
  update and delete in the channel, and **Deploy** is offered when only a seed would change rows. What to do: nothing.

## Build's docs in the console

- **New: the console serves Build's docs, and a `DDB-` code in the Workspace links to its section.** Docs lists DbDataBuild beside the other
  products, with its reference pages: the diagnostic codes, the support matrix and the dialects. In a build project, each `DDB-` code that a check,
  a compile, an import or a lineage reports is a link that opens its section of the diagnostic codes in a new tab
  (`/docs/build/reference/diagnostics#ddb-301`). What to do: nothing.

## The MCP clients tab is the one place to connect an outside agent

- **Removed: the form "Connect an outside agent" on the Approvals tab of the Agents page.** A person registers an MCP client on the tab **MCP
  clients**, issues it a token there, and copies the two lines the tab shows under the new token: the console's endpoint `https://<console>/mcp`
  and `Authorization: Bearer <token>`. Tokens made with the old form keep working, and they are listed on the MCP clients tab under the client of
  the token's name. What to do: nothing; to make a token, open the tab MCP clients.
- **Removed: `GET /api/agents/tokens` and `POST /api/agents/tokens`.** A token is made only for a registered MCP client: `POST
  /api/agents/clients` registers the client through its external model connection, and `POST /api/agents/clients/<id>/tokens` issues its token.
  `GET /api/agents/clients` lists each client with its tokens. `DELETE /api/agents/tokens/<id>` still revokes a token. What to do: in a script
  that posted a name to `/api/agents/tokens`, register the client once and issue its tokens through the client's id.

## An HTTP connection lists the hosts it reaches

- **New: an HTTP connection reaches the hosts its `hosts:` section lists, besides its endpoint's.** `hosts.extra` lists hosts and wildcards (`files.vendor-cdn.net`, `*.blob.core.windows.net`), `hosts.deny` carves hosts out of a wildcard, and `hosts.sign_in` lists the hosts that also get the sign-in; the endpoint's host always gets it. A hosted connection's request may now name a full address on a listed host, and a `Link` header's next page on a listed host is followed. The keys are additive in `connection/2`: a file from before loads as it did. What to do: list the hosts an API sends your jobs to (`docs/integrations.md`, "Which hosts an HTTP connection may reach").
- **Breaking: a request to a host the connection does not list is refused, and the sign-in goes only to the endpoint's host and the marked hosts.** This holds for hosted connections and for `OutsideHttp.Open` in a task that runs Unsandboxed (allowed): a full address on another host used to go out with the connection's sign-in through `OutsideHttp`, and is now refused with `address-outside-connection` (`host-denied` for a denied host, `host-scheme` for an `http` address on another host). What to do: add the host to `hosts.extra`, and to `hosts.sign_in` when it needs the login.
- **New: an open connection (`hosts.extra: ["*"]`) opens on a Runner only when its administrator sets `connections.allow_any_host: true` in `server.yaml`.** Any other Runner refuses it with `any-host-not-allowed`, naming the setting. The console saves such a connection with the warning `DBD-CONN-018` and its Connections screen labels it "Reaches any host".

## Flight SQL's listener is `flightsql.listen`

- **The Gateway's Flight SQL address moves from the top-level `listen` to `flightsql: { listen: ... }`, like every other listener of the Gateway (`public.listen`, `management.listen`, `<module>.listen`).** A `server.yaml`, an environment variable (`DBDATAKIT_Gateway__Listen`) or a flag (`--Gateway:Listen=`) that still sets the top-level `listen` stops the Gateway, and the message names `flightsql.listen` and where the old setting was written. A further Gateway joining a group whose first instance runs an earlier release does not take that instance's Flight SQL port. What to do: in `config/server.yaml` write `flightsql: { listen: https://0.0.0.0:7821 }` for `listen: https://0.0.0.0:7821` (the pinned port the first start wrote, too); in a compose file or a container, `DBDATAKIT_Gateway__FlightSql__Listen` for `DBDATAKIT_Gateway__Listen`; on the command line, `--Gateway:FlightSql:Listen=` for `--Gateway:Listen=`. The container image sets the new variable.
- **Changed: the Gateway management API's overview (`GET /api/v1/overview`) gives Flight SQL's addresses as `flightsql: { listen: [...] }`, a list, in place of the field `listen`, a text of addresses joined by commas.** The field `listen` is gone, with no alias. The console's Gateway overview reads the new field. What to do: a script that read `listen` from the overview reads `flightsql.listen` and joins the addresses itself.

## The PostgreSQL wire listener is reserved

- **`pgwire` is a reserved module of the Gateway: a `server.yaml` whose `modules` lists it stops the Gateway at start, and the message names `modules` and says the protocol is not built.** Before, the name was refused as not a module of the server. Its listener, `pgwire.listen`, has no fixed port (5432 included): once the protocol is built it takes a free port of the Gateway's block, 7820 to 7839, like the other listeners. What to do: nothing; leave `pgwire` out of `modules`.

## A refused call's audit entry names what it was about

- **Changed: an operation's audit entry names its target when the call was refused.** The console, the Workspace, the Runner, the Gateway and the identity home read the value of the input that names what a call acts on before they decide, and record that value and nothing else of the input, so a refusal for a role, an input that does not fit, an agent data rule or the person's answer is recorded with the same target as a call that ran. Example: Vic, a viewer, presses Forget on `runner-1`; the console's audit holds `server.forget`, refused, naming `runner-1`, where it named nothing before. What to do: nothing; a search of the audit by target now finds refusals too.

## Sample source tables of a sync project

- **New: the Sample tab of a sync project.** The tab fills the source tables of one replication, typed by the draft's `catalog-cache.yaml`, from
  `samples/<schema>/<table>.sql` or `.yaml`, generates rows for a table with neither, and shows each table's rows; the same seed shows the same rows.
  The Workspace server makes them in its own process (`POST .../sync-sample`), and the console relays the call for a viewer of the project
  and, as for a store project's Sample tab, writes no `relay.write` entry for it in its audit. What to do: refresh the catalog of a replication's source connection before you sample it.

## A sample load asks before it replaces rows

- **Changed: `dbdatabuild connection sample-data --apply --replace` stops at sample tables that hold rows unless `--confirm-replace` names them.**
  It counts the rows of each sample table that exists before it changes anything, lists the tables that hold rows with their counts, and exits with
  findings. The operations package's task `sample_data` takes the same confirmation as its input `confirm_replace` (comma separated). What to do: add
  `--confirm-replace raw.customers` (one per table) to a script that replaces sample tables holding rows, after checking those rows may be lost;
  republish a build project so its `sample_data` task offers the input.

## The console's audit leaves out a store project's Sample tab

- **Changed: a run of a store project's Sample tab, relayed by the console to the Workspace (`POST .../store-sample`), writes no `relay.write` entry in the console's audit.** It changes nothing in the draft, like the other checks and previews the audit leaves out; commits and merges are recorded as before. What to do: nothing.

## An agent data rule on `reads-data` no longer stops a Runner's run

- **Changed: the Runner's `task run`, `task pause`, `task resume` and `run cancel` carry the trait `writes-data` only, no longer `reads-data`.** They give the caller none of the task's rows, so an agent data rule `actions: { reads-data: refuse }` no longer refuses them, and an agent's call waits for the person's approval as any change does. The Runner's list of operations (`GET /api/v1/operations`) and the console's MCP tools say `writes-data` for the four. What to do: nothing. To keep agents from starting runs, give the person a role below `operator` on the Runner.

## The knowledge checks are an agent's tools again

- **New: `knowledge check`, `knowledge orphans` and `knowledge context` are operations of the console.** The Knowledge page's Check tab and its context preview call them as the signed-in person, and an agent calls the same tools (`knowledge_check`, `knowledge_orphans`, `knowledge_context`) through `/mcp` or in the console's chat, as its person. Each needs `viewer`. An agent definition that names `command: knowledge check` passes `agent check` again. An agent's call is in the console's audit (`knowledge.check`, `knowledge.orphans`, `knowledge.context`); a person's is not, since they read definitions, and the context preview is no longer recorded as `console.write`. `bundle show` and the `service` verbs stay out of the agents' tools. What to do: nothing. The `dbdatakit knowledge` command line is unchanged.

## An evaluation case says what each tool returns

- **Changed: an agent's evaluation cases are in format `evaluation/2`, and their `fixtures` answer the agent's tools.** `fixtures` maps a tool's name to what it returns: a text, or a mapping or a list given back as JSON. During an evaluation the console answers each tool call from the case's fixture, so nothing runs on the console or its servers and a run gives the same result whoever starts it. A call of a tool the case gives no fixture for fails the case, naming the tool. A case in format 1 is refused with its file named. What to do: in each `agents/<name>/tests/evaluation/*.yml`, move the texts under `fixtures` into `task`, add a fixture for each tool the agent should call, and write `evaluation: 2`.

## The console lists its servers' operations when it starts

- **Changed: the console asks each paired server for its operations when it starts, and a server again as soon as it is paired or joins.** `agent check` and the Agents page used to know a server's operations only after an agent's call had asked for them, so after a restart a definition that names `file write on workspace` failed its check until someone talked to an agent. A server that does not answer is asked again a few times, up to five minutes after. What to do: nothing.

## An evaluation run's memories are its own

- **Changed: during an evaluation, an agent that keeps memories starts each case with none and forgets what it wrote when the case ends.** The memory tools work within the run as the person `evaluation` and do not ask anyone; before, they wrote to the console's memories, so one case could read what an earlier one remembered, and `memory_remember` waited for an approval nobody gave. What to do: nothing. A case that expects the agent to remember something from another case must give it in its `task`.

## How the console and the Gateway answer about operations

- **Changed: `dbdatakit knowledge check` and `dbdatakit knowledge context` count the console's own operations in an agent's fixed part.** They used to count no tool, so an agent that names `user update` could pass on the command line and be over its budget on the Knowledge page. The operations of the servers the console manages are still left out on the command line, and a line in the output says so (`budget_note` with `--json`). What to do: nothing; an agent near its budget may now fail the command-line check.
- **New: `change-request list` says whether you may decide the change requests it lists.** Its answer has `can_decide` beside `decision_needs`, on the Gateway's `mcp` module and on the console's `/mcp`. Example: Bo, an author, lists the change requests of a model only an administrator decides and gets `can_decide: false`. What to do: nothing.
- **Changed: a paired server that has not answered since the console started is asked for its operations every five minutes until it answers.** The console used to stop after five more tries, so a server that came back later was listed only when an agent's call needed it. What to do: nothing.

## A failure carries its problems, each on its line

- **Changed: an operation that fails with problems in what it was given answers them beside its sentence, through every way it is called.** A web
  route answers 422 with `{"error": "...", "diagnostics": [{"code", "severity", "file", "line", "column", "message", "fix"}]}`, and `code` when the
  failure has one (a server's `/api/v1/operations/<noun>/<verb>` gives `code` now too); an MCP tool, the built-in agent's tool and the command line
  give the sentence, then each problem on a line of its own; the console passes a server's failure on with its problems. What to do: a script that
  read the problems from the sentence reads `diagnostics` instead.
- **Changed: saving a connection file with errors on the console (`PUT /api/outside-connections/<name>`, the tool `connection_write`) fails.** It
  answers 422 with `error` and `diagnostics`, the console's audit records `connection.write` as `failed`, and the answer to a save that worked no
  longer has `saved`. What to do: a script that checked `saved: false` checks the status (422) or `diagnostics` instead.
- **Changed: the Gateway's `data-source write` (the tool `data_source_write_on_<gateway>`) and its publishing operations fail with the
  validator's problems as diagnostics, each with its line, instead of adding their messages to the sentence.** The Gateway's audit records the
  call as `failed`. What to do: nothing, unless a script read the problems from the sentence; it reads `diagnostics` instead.

## The Gateway's names and certificates are one list for the group

- **Changed: the names a Gateway group answers for are its host-name list, kept in the group's state.** Each entry is a name (`data.example.com`) or a
  wildcard (`*.apps.example.com`) with, optionally, the secrets of its certificate; two names can be marked as the sign-in host (the identity home's
  address) and the default app host (where links to apps point), and `publicPort` sets the port of those addresses. The public, Flight SQL and module
  listeners serve each name its certificate; the management listener keeps the Gateway's own, so a paired console keeps trusting it. Edit the list on
  the console's Gateway Server settings screen (Host names) or with `PUT /api/v1/host-names` (`docs/serving-layer.md`, "Host names").
- **Removed: `tls.hostnames`, `apps.domain`, `identity.publicUrl` and `apps.publicUrl` in `server.yaml`.** A Gateway whose `server.yaml` (or
  environment, as `DBDATAKIT_Gateway__Identity__PublicUrl` and the like) still has one does not start, and the message names the file, the setting and
  the list. What to do: remove the setting, put its names on the list and mark them. Keep the name of `identity.publicUrl` as the sign-in host: passkeys
  are tied to it. `apps.domain: apps.example.com` becomes the entry `*.apps.example.com`. Until a sign-in host is marked, the identity home's issuer is
  `https://localhost:<port>/identity`, which every client signed in through the old address refuses.
- **New: the console's Gateway overview lists every listener with its addresses**, and the public listener with the host-name list
  (`GET /api/v1/overview` gives `public`, `flightsql`, `management` and each module with a `listen` of its own).

## The programs are named `dbdatakit-<service>`

- **Renamed: the console's program `dbdatakit` is now `dbdatakit-console`, and `dbdatagateway`, `dbdatarunner` and `dbdataworkspace` are now `dbdatakit-gateway`, `dbdatakit-runner` and `dbdatakit-workspace`.** The files are renamed with them: `dbdatakit-gateway.exe` and `dbdatakit-gateway.dll` replace `dbdatagateway.exe` and `dbdatagateway.dll`, and the same for the other three. No file or alias is left under an old name, so a script that types one fails with "command not found". `dbdatakit` on its own is kept for the host service's program. The releases are renamed too (the next entry). These names stay: the Windows services (`DbDataGateway`), the `DBDATAKIT_DATA_*` variables, the state logins and the product a server reports when it joins the console (`dbdatagateway`). What to do:
  - A command's JSON document (`--format json`) names the new program in its `schema`: `dbdatakit-gateway.output/1` in place of `dbdatagateway.output/1`, and the same for the other three. A script that compares the field reads the new value.
  - Type the new names in scripts, shortcuts and compose files (`dbdatakit-runner server pair --max-role admin`, `dotnet /app/dbdatakit-console.dll health check`).
  - On Linux the systemd unit, the system user, the logs folder and the startup-failure file are named as the program: `dbdatakit-gateway.service` runs as `dbdatakit-gateway` and writes to `/var/log/dbdatakit/dbdatakit-gateway/`; on Windows the logs subfolder and the failure file are named the same way (`C:\ProgramData\DbDataKit\logs\startup-failure-dbdatakit-gateway.txt`).
  - An install made by an earlier release is not carried over: uninstall it and install this release.
- **Renamed: the releases, packages, images and install folders carry the programs' names.** The Gateway, for example:
  - The release tag is `dbdatakit-gateway/v<version>` in place of `dbdatagateway/v<version>`, and the fixed releases are `dbdatakit-gateway/dist`, `dbdatakit-gateway/dist-beta` and `dbdatakit-gateway/dist-snapshot`.
  - The zips and the MSI are `dbdatakit-gateway-v<version>-win-x64.zip`, `dbdatakit-gateway-v<version>-linux-x64.zip` and `dbdatakit-gateway-v<version>-win-x64.msi`; the PDF export component is `dbdatakit-gateway-export-v<version>-<rid>.zip`; the Scoop manifest is `dbdatakit-gateway.json`.
  - The image is `ghcr.io/<owner>/dbdatakit-gateway` (and `:<version>-export`).
  - `install.sh --system` installs in `/opt/dbdatakit-gateway`; the MSI and `install.ps1` install in `%ProgramFiles%\dbdatakit-gateway` (`%LOCALAPPDATA%\Programs\dbdatakit-gateway` for one user).

  The console is `dbdatakit-console` in each of these (`dbdatakit-console/v<version>`, `/opt/dbdatakit-console`, `ghcr.io/<owner>/dbdatakit-console`), the Runner `dbdatakit-runner` and the Workspace `dbdatakit-workspace`. The servers' upgrade from the console reads the new tags. The Scoop package `dbdatakit-full`, the Windows services and the data folders (`%ProgramData%\DbDataKit`, `/var/lib/dbdatakit`) keep their names. What to do:
  - Install this release from the new names: `https://github.com/<owner>/DbDataKit/releases/download/dbdatakit-gateway/dist/install.sh`, `scoop install .../dbdatakit-gateway/dist/dbdatakit-gateway.json`, or `docker pull ghcr.io/<owner>/dbdatakit-gateway`. The fixed releases and images under the old names are not updated any more, and a server of an earlier release finds no upgrade from the console.
  - An install made by an earlier release stays in its old folder (`/opt/dbdatagateway`, `%ProgramFiles%\DbDataGateway`): uninstall it and install this release. A script, a mirror folder (`<mirror>/dbdatakit-gateway/v<version>/`) or a firewall rule that names an old tag, zip or folder needs the new one.
- **Renamed: the servers' product ids are the programs' names.** A server reports `dbdatakit-gateway`, `dbdatakit-runner`, `dbdatakit-workspace` or
  `dbdatakit-console` on `/version`, when it joins the console and when it announces itself, in place of `dbdatagateway`, `dbdatarunner`,
  `dbdataworkspace` and `dbdatakit`. Nothing reads the old ids any more:
  - The console's list of servers (`instances.yaml`) and every state database written by an earlier release key their rows by the old ids, and this
    release does not read them. Set the console and the servers up again on new state databases and join each server again
    (`dbdatakit-console setup invite <gateway|runner|workspace>`).
  - The default data and client folders for a run from a terminal are named as the programs: `%LOCALAPPDATA%\dbdatakit-runner\server`,
    `%LOCALAPPDATA%\dbdatakit-workspace\server`, `%LOCALAPPDATA%\dbdatakit-console\console` (and `\identity`), and the client folders
    `%LOCALAPPDATA%\dbdatakit-gateway\client` and `%LOCALAPPDATA%\dbdatakit-runner\client` (`~/.local/share/...` on Linux). Move a folder you want to
    keep, or name it with `--repo`.
  - The Gateway's local admin channel is named `dbdatakit-gateway`; a script that reaches it by its socket or pipe name uses the new name.
  - A script that compares the `product` of `/version` or of `dbdatakit-console instance list --format json` reads the new values.
  - For the repository's tests: the test environment's Gateway profile is `testenv/testenv.sh env dbdatakit-gateway`.

## The Gateway's trusted proxies are the public listener's

- **Changed: the proxies whose forwarded headers a Gateway believes are listed in `public.trustedProxies` of `server.yaml`, and every module on the
  public listener uses them.** From a listed address, the listener takes the host name from `X-Forwarded-Host`, the scheme from `X-Forwarded-Proto`
  and the client's address from `X-Forwarded-For` before it routes the request, so a name bound to an app is found behind a balancer and every
  module sees the browser's address. From any other address it removes those headers (`docs/serving-layer.md`, "Behind a proxy or load balancer").
- **Removed: `apps.trustedProxies` in `server.yaml`.** A Gateway whose `server.yaml` (or environment, as `DBDATAKIT_Gateway__Apps__TrustedProxies__0`)
  still has it does not start, and the message names the file and the setting. What to do: move the list to `public`, as
  `public: { trustedProxies: [10.0.0.0/8] }`.

## A service's state is on SQL Server or PostgreSQL

- **Changed: the console, its identity home, the Gateway, the Runner and the Workspace server keep their state on SQL Server or PostgreSQL only, and no longer start on SQLite.** A service whose settings name SQLite, or name no engine at all (which meant a SQLite `state.db` before), stops at start with a message that names the setting: the `state:` section of its settings file, `DBDATAKIT_STATE_<SERVICE>_ENGINE` and `DBDATAKIT_STATE_<SERVICE>_CONNECTION`, or the `--state-engine` flag. Its `state` commands are refused the same way, except `state init`. `state move --to-sqlite`, the move API's `sqlite_path` and SQLite state connections in the console are gone, and a `state-connections.json` that lists a SQLite entry is refused with the entry named. A Gateway or a Runner no longer runs alone on a file: every instance is in a group on its database. What to do: create an empty database and name it before the first start, for example `dbdatakit-runner state init --topology service --engine postgres --connection "Host=db;Database=runner;Username=runner;Password=secret:state-db"`. A state kept in SQLite cannot be moved: `state move` cannot read it, so the service starts again with an empty state on the new database (pair its servers and invite its people again). The quickstart (`dist/compose/quickstart.yml`) starts a PostgreSQL for the console and the Gateway. SQLite stays for state one program keeps for itself: `dbdatasync`'s run state, `RunSimulator` and `dbdatabuild connection refresh --check-results`.

## The service images are built on one base image, and the compose quickstart is gone

- **Removed: the Docker Compose quickstart (`docker compose -f dist/compose/quickstart.yml up`) is no longer a way to install or try the suite.** `docs/quickstart.md` now starts from the single-server install. The files under `dist/compose` stay only as CI's test of the images and of the join, until the container install comes with the host service. What to do: install the services with the single-server install, or keep running the compose files from a checkout for testing, knowing they change without notice.
- **Changed: the console's and the Gateway's images are built on one base image (`dist/images/Dockerfile.base`), which holds the programs of the four services, DuckDB, the polyglot-sql library, Bun, the ODBC driver manager with the PostgreSQL and MariaDB drivers, and Kerberos.** The programs are in `/opt/dbdatakit/<service>` and on the image's path, so `docker exec <container> dbdatakit-console instance list` replaces `dotnet /app/dbdatakit-console.dll instance list`. The console's image runs as user 10101 and the Gateway's as 10102 (the console's ran as 1654, the Gateway's as root): a data volume written by an earlier image needs `chown -R 10101:10101` (the console's) or `chown -R 10102:10102` (the Gateway's) before the new image can open it. No file in the images keeps a setuid or setgid bit, and the licences of the native parts are in `/usr/share/licenses/dbdatakit`. The images are built from the repository with `docker build -f dist/images/Dockerfile.base -t dbdatakit-base:dev .`, then `Dockerfile.console` and `Dockerfile.gateway`; the release still publishes the images built from `DbDataKit/Dockerfile` and `DbDataGateway/Dockerfile` until it moves to these.
- **Changed: in the compose files a one-off service hands a server its join request.** The server's own container runs as its image's user, and the console writes the request readable by its own user only, so the service `gateway-join` (the Gateway's image, run as root) moves the request from the shared volume `join` into the Gateway's data volume, owned by the Gateway's user, before the Gateway starts. `take-join-request.sh` takes the server's `user:group` in place of the command it used to run, and the Gateway's entry point is the image's own.
- **Added: images for the Runner and the Workspace, on the same base image.** `dist/images/Dockerfile.runner` runs `dbdatakit-runner` as user 10103 on port 7840 and `dist/images/Dockerfile.workspace` runs `dbdatakit-workspace` as user 10104 on port 7860, each with its data in `/data` and a `health check` health check. Build them after the base image with `docker build -f dist/images/Dockerfile.runner -t dbdatakit-runner:dev dist/images` (and the same for `Dockerfile.workspace`). No sandbox launcher answers inside these containers: a task written for hosted connections, or an app build, is refused unless `sandbox: { missing: allow }` in `/data/server.yaml` lets it run unsandboxed. The release does not publish these images yet.
- **Changed: the compose test `dist/compose/gateway.yml` is now `dist/compose/services.yml`, and it starts the Runner and the Workspace too.** The console joins all three servers at its first start (`console-settings-services.yaml`), a one-off service per server hands each its join request, and `dist/compose/check.sh --build-refresh <the Build runtime package>` then runs a Build refresh as a task of the Runner's container. What to do: a script that ran `dist/compose/gateway.yml` runs `dist/compose/services.yml` and builds the Runner's and the Workspace's images first.
- **Changed: the runtime image of sandboxed runs moved from `DbDataSandbox/runtime-image` to `dist/images/Dockerfile.runtime`.** It is the same .NET runtime image, pinned by the same digest, running as the account 65534 with no entry point, and it now has no file with a setuid or setgid bit; `tar` is in it, and none of the services' programs. Build it with `docker build -f dist/images/Dockerfile.runtime -t dbdatakit-runtime:dev dist/images` (`wslc build` takes the same file as `Dockerfile` in a folder of its own). The release does not publish it yet, so the Windows install still names no runtime.

## The host service runs the services' containers on Linux

- **New: the program `dbdatakit` is the host service. `dbdatakit serve` starts the services that `/etc/dbdatakit/host.yaml` names from their
  images on Docker or rootful Podman, and starts a container again when it stops.** Each container runs as its image's account, with every
  capability dropped, a read-only root, `no-new-privileges`, its host folder `/etc/dbdatakit/<service>` at `/data` and its own volume at `/volume`,
  and shares a network only with the services it calls. `dbdatakit check` checks the settings and the platform; `dbdatakit status` shows each
  container. It does not yet join the services, give them their state, or install itself as a systemd unit, so an install still sets up each service
  as before. What to do: nothing; to try it, write `host.yaml` with images pinned by digest (`docs/host-service.md`) and run `sudo dbdatakit serve`.
- **New: the host service joins the Gateway, the Runner and the Workspace it starts to the console on the same machine, with nothing typed.** Before
  it starts one of them, the host runs `dbdatakit-console setup invite <service>` in the console's container and writes the join request it gets
  into the service's host folder, owned by the service's account. `dbdatakit-console setup invite --format json` gives the request's text as
  `request`. The Gateway's container gets `DBDATAKIT_Gateway__Management__Listen=https://0.0.0.0:7822` from the host, so the console reaches its
  management API over their network. What to do: before the first start, name each service's state database in the `state:` section of its
  settings file in its host folder (`docs/install.md`, "The services in containers on Linux").
- **New: the host service gives each service container its own key, through an endpoint of its own.** The host keeps a master key in
  `/etc/dbdatakit/host-keys` and derives a key for each service from it. Each container gets the host's `relay` folder read-only at `/host/relay`
  and the variable `DBDATAKIT_HOST_ENDPOINT`; the host starts a relay in the container that serves the socket `/tmp/dbdatakit-host/host.sock`, and a
  service asks for its key there and keeps it in memory only. A service's secret store in a host container wraps its keys with that key (key
  protection kind 4). `dbdatakit key export <file>` and `dbdatakit key import <file>` move the master key to another machine, sealed under a
  passphrase read from standard input. What to do: a container the host started before keeps its key ring in a file of kind 1, which the service now
  refuses ("written by key protection kind 1, but this host uses the host service's key"): remove `/volume/secrets` in that service's volume and set
  its secrets again. Before you retire the machine, export the master key; the services' volumes do not open on another machine without it.
- **Changed: the suite release publishes the images of `dist/images` and releases the host service.** The release pushes
  `ghcr.io/<owner>/dbdatakit-console`, `-gateway`, `-runner` and `-workspace`, the runtime image of sandboxed runs `ghcr.io/<owner>/dbdatakit-runtime`,
  and the Gateway's export variant `dbdatakit-gateway:<version>-export`, now built on the Gateway's image of `dist/images` and run as its user, 10102
  (it ran as root). `DbDataKit/Dockerfile` and `DbDataGateway/Dockerfile` are deleted. The host service is released as `dbdatakit/v<version>`: its
  zip `dbdatakit-v<version>-linux-x64.zip` and `images.json`, which names every image of the release by its digest (format `release-images/1`). The
  Runner's and the Workspace's packages from a suite release name the released runtime image under `dotnet` in the sandbox launcher's runtimes file,
  on Linux in place of Microsoft's .NET runtime image and on Windows where no runtime was named. What to do: copy the images of `images.json` into
  `/etc/dbdatakit/host.yaml`; a volume the export image wrote as root needs `chown -R 10102:10102` before the new image can open it. On Windows the
  sandbox launcher's install writes the runtime `dotnet` from the release in place of one listed by hand under that name.
- **New: the host service gives the services their state database.** The `state:` section of `/etc/dbdatakit/host.yaml` names the engine
  (`postgres` or `mssql`) and a connection to the server and the database, with no login and no password; the host refuses a connection that names
  either. A service the host starts with no state named asks the host for it at its first start and writes its own `state:` section, with its login
  `dbdatakit_<service>[_<group>]`, its own schemas and registry, and `Password=secret:dbdatakit:server:state:host`. It waits up to 3 minutes for that
  secret in its own store. The console and the Runner have the `secret` verbs for it (`dbdatakit-console secret set`, `dbdatakit-runner secret set`),
  and the Runner now also reads a `secret:` reference in its state connection from its own store. What to do: to use it, make each service's login
  and let it create its schemas (`state grants` prints the statements), add `state:` to `host.yaml`, and store each login's password with
  `docker exec -i dbdatakit-<service> dbdatakit-<service> secret set dbdatakit:server:state:host --stdin` (`docs/host-service.md`, "The state
  database"). A service whose settings file already names its state keeps it.
- **New: the host service runs the sandboxed runs of the Runner and the Workspace it starts.** A Runner or a Workspace in a host container asks the
  host through its endpoint for each run of author code (a task written for hosted connections, an app build), in place of the sandbox launcher. The
  host starts the run from the image that the new line `runtime:` of `/etc/dbdatakit/host.yaml` names, with no network, the account 65534 and a fresh
  volume of its own; it copies the run's files in and out with `tar` in the run's container and carries the run's connections to the service. Shared
  files are volumes the host fills once. The runtime image now has `/work` owned by 65534, which each run needs. What to do: add `runtime:` with the
  image `runtime` of the release's `images.json` to `host.yaml` and restart the host service; without it, the Runner and the Workspace in host
  containers do what `sandbox.missing` says (`docs/host-service.md`, "Sandboxed runs").
- **New: the host service starts the state database itself, or gives each login's password to its service.** With `state: { engine: postgres,
  image: postgres@sha256:<digest> }` in `/etc/dbdatakit/host.yaml`, the host starts the PostgreSQL container `dbdatakit-state` with the volume
  `dbdatakit-state`, makes the database `dbdatakit`, and makes each service's login with a password of its own. It stores each password in the
  service's own store through the service's `secret set --stdin` in its container; nobody types a password and the host keeps no copy. For an
  external server, `dbdatakit state grants` prints the statements that make each login, and `dbdatakit state password <service>` stores a login's
  password, read from standard input, in its service's store. What to do: nothing for an existing `state.connection`; use `dbdatakit state password`
  in place of `docker exec ... secret set`. To let the host start the database, name its image as `state.image` in place of `state.connection`.

- **Changed: the host API is at version 2, and the host answers versions 1 and 2.** Version 2 adds the calls `health` (a container's own service's
  image, state and health check; every service's for the console's container) and `logs` (the last lines of a container's own output). An image asks
  in version 2 and, against a host that speaks version 1 only, asks again in version 1. A container is refused another's output, and no call starts,
  stops or upgrades a container. What to do: nothing; images and the host of this release and of the one before work together
  (`docs/host-service.md`, "Versions of the host API").
- **Changed: `dbdatakit` asks the console for every command that is not its own.** `sudo dbdatakit instance list` runs `dbdatakit-console instance
  list` in the console's container and prints its answer, without control characters; what is piped in reaches the console's standard input. A word
  that was refused with "is not a command" before now reaches the console, which answers it. What to do: run the console's commands as
  `sudo dbdatakit <command>` in place of `docker exec dbdatakit-console dbdatakit-console <command>` (`docs/host-service.md`, "Other commands through
  the console").

## The state names SQL Server `sqlserver`, the name a connection uses

- **Changed: a state database on SQL Server is `engine: sqlserver`, in place of `mssql`.** The engine names are the same everywhere: a connection's
  `engine`, a SQL dialect, a Build target, a Gateway data source's provider and a state database all say `sqlserver`, `postgres`, `duckdb`,
  `odbc` or `flightsql`. A connection still takes the aliases (`mssql` and `sql-server` for `sqlserver`; `postgresql`, `pgsql` and `pg` for
  `postgres`). The state settings take only the names: the `state:` section of a service's settings file, `DBDATAKIT_STATE_<SERVICE>_ENGINE`
  and `DBDATAKIT_STATE_ENGINE`, `--engine`, `--to-engine` and `--other-engine` of the `state` commands, `state.engine` of the host's
  `host.yaml` and the console's state connections (`state-connections.json`). An alias there stops the service, the host or the command with a
  message that names the file and the name to write, such as
  `/srv/runner/server.yaml: state.engine: The state engine 'mssql' is not a name the state takes: write 'sqlserver'.` The state API and
  `state show` say `sqlserver` where they said `MsSql`, `postgres` for `Postgres` and `sqlite` for `Sqlite`, and so does the `engine` of a new
  state snapshot's manifest. What to do: in each settings file, `host.yaml` and environment variable that says `mssql` (or `postgresql`,
  `sql-server`), write `sqlserver` (or `postgres`), and replace `"engine": "mssql"` with `"engine": "sqlserver"` in the console's
  `state-connections.json`. `DBDATAKIT_TEST_STATE_ENGINE`
  of a test run takes `sqlserver` (it still takes `mssql`).

## The host service upgrades the services to a release, with a way back

- **New: `dbdatakit upgrade --images <images.json>` moves the services of a machine to the images of a release; `dbdatakit upgrade rollback` goes
  back, and `dbdatakit upgrade finish` keeps the upgrade.** The upgrade checks the release's `images.json` against its `SHA256SUMS`, pulls each
  image and checks its digest, stops every service, keeps a way back (a copy of the state database on PostgreSQL, a database snapshot on SQL Server,
  a copy of each host folder and the images the services ran, in `/etc/dbdatakit/rollback`), then writes the release's images into `host.yaml`. It
  runs with the host service stopped: `serve` now holds `/etc/dbdatakit/host.lock`, and a second `serve` on the same folder stops at its start. On an
  external state server, `--admin <login>` names an administrator's login, whose password is the first line of standard input. `install.sh --system`
  now keeps the release's `images.json` and `SHA256SUMS` in `/opt/dbdatakit/release`, and a second install that finds other images in `host.yaml`
  names the upgrade command. What to do: after installing a new release's program, stop the host service, run `sudo dbdatakit upgrade --images
  /opt/dbdatakit/release/images.json` and start the host service; once the services work on their new images, run `sudo dbdatakit upgrade finish`
  (docs/host-service.md, "Upgrade to a release").

## The host service's install starts the suite on its own state database

- **Changed: `install.sh --system` for the host service starts the suite on a PostgreSQL container the host runs, unless it is given
  `--state-database none`.** The release's `images.json` (now `release-images/2`) names `state`, PostgreSQL's image pinned by its digest. A first
  install writes `host.yaml` with `state: { engine: postgres, image: ... }` (`dbdatakit settings init --state-database postgres`, the default), then
  enables and starts the unit `dbdatakit`; the host makes each service's login and its password, so nobody types one. `--state-database none` writes
  `host.yaml` without a `state:` section and leaves the unit stopped, as the install did before. `--state-database sqlserver` is refused: the host
  does not start a SQL Server container. An `images.json` of `release-images/1` is refused naming the file. What to do: to keep the state on your
  own database server, install with `--state-database none` and follow docs/host-service.md, "Your own database server". A machine installed
  before keeps its `host.yaml` at the next install.

## Every image of a release comes from one registry

A release now copies the PostgreSQL image of the state container to `ghcr.io/<owner>/dbdatakit-state`, with the same tags as the suite's images,
and its `images.json` names that copy by its digest instead of `docker.io/library/postgres`. A machine that installs or upgrades the suite pulls
every image from `ghcr.io`, so Docker Hub's limits on anonymous pulls never stop an install, and a registry mirror or a list of allowed hosts needs
only `ghcr.io`. `dist/release_images.py` refuses an `images.json` whose images are not all under the console's registry and owner. A `host.yaml`
written from an earlier release keeps its `docker.io` state image, which still works, since an upgrade leaves the state container's image as it is;
a new install writes the copy (docs/releases.md, "The images of a release").

## The apps test starts with one script

`sudo DbDataGateway/templates/apps/start-apps-host.sh` starts the console and a Gateway with its identity home and apps host through the host
service, on a state container the host starts, and publishes the sample apps; `--stop` removes everything it made. It replaces the setup typed by
hand in docs/apps-testing.md, which turned on the apps host before its client at the identity home existed, so the Gateway did not start. The
console's `images` job runs it and checks that the apps host serves the sample code app.

## A second install leaves the running program alone

`install.sh` now puts each file of a package beside the installed one and renames it into place, instead of writing into the installed file. A
program that runs from the old files, such as the host service under its unit, keeps running through a second install; before, the install wrote
into the files under it and it could crash. The new files take effect at the program's next start.

## The password of a server's own certificate is in its secret store

- **Changed: the console, the Workspace, the Runner and the Gateway keep the password of their self-signed certificate in their own secret store
  (`dbdatakit:server:tls:pfx-password`; the Gateway's public certificate under `dbdatakit:server:tls:public-pfx-password`), never in a file.** At
  its first start after the upgrade, a service that finds the old file (`tls-pfx-password` beside `tls.pfx`, or the Gateway's
  `dbdatagateway-selfsigned.pfx.pwd` and `dbdatagateway-public-selfsigned.pfx.pwd`) moves the password into the store, deletes the file and logs
  it; the certificate stays the same. A Gateway's PFX written with an empty password by an early version is no longer re-encrypted: the Gateway
  makes a new certificate. What to do: nothing, unless a Gateway still had an empty-password PFX; then pair its consoles again. A backup of a
  service's volume needs its `secrets/` folder and the store's key to open the certificate.
- **The secrets API of a Runner and the secrets overview of a Runner and a Gateway leave out the secrets a service keeps for itself: its state
  login's password (`dbdatakit:server:state:...`) and its certificate's password (`dbdatakit:server:tls:...`).** A `PUT` or `DELETE` of such a name
  on a Runner answers 409, is recorded as refused in the audit, and names the command that changes it: `dbdatakit state reset <service>` on the host
  or `<program> secret set <name> --stdin` for the state password, `<program> cert renew` for the certificate. What to do: nothing; a script that set
  a Runner's state password through its API uses one of those commands.

## The host makes the logins on an external state server

- **New: `dbdatakit state logins [<service>] --admin <login>` makes each service's login on the external state server that `host.yaml` names, through an administrator's login of that server, and stores each login's new password in its service's own store.** The administrator's password is the first line of standard input, or is typed without echo at a terminal, and the host keeps it only in memory while the command runs. A login whose password the running service holds already is kept. `dbdatakit state reset <service> --admin <login>` now also works on an external server: it gives the login a new password and stores it in one step. `state grants` and `state password` stay, for administrators who make the logins themselves. `upgrade --admin` and `upgrade rollback|finish --admin` now ask for the password without echo at a terminal. What to do: nothing; after `install.sh --system --state-database none`, run `dbdatakit state logins --admin <login>` once the host service has started the services, in place of `state grants` and one `state password` per service.

## The console upgrades the machine through the host service

- **New: an administrator upgrades the machine from the console's Bindings page, in the section "What the host runs", by a release's version; the same section shows the way back of the last upgrade and offers its rollback and its finish.** The console sends the host service only the version. The host fetches the release's `images.json` and `SHA256SUMS` itself from the address `releases` in `host.yaml` names (by default the suite's GitHub releases; an https mirror or a `file://` folder of the same layout), refuses a file whose hash the list does not hold, checks each image's digest while the services run, then stops the services, keeps the way back and starts the new images, as `dbdatakit upgrade` does. The host API gains the call `upgrade` in version 2, which only the console's container may make; the console's audit records `host.upgrade`, `host.rollback` and `host.finish`. On a state database on an external server the host refuses the console's request, since its way back needs an administrator's login: run `dbdatakit upgrade --admin <login>` on the machine there. What to do: nothing; a machine that fetches releases from elsewhere than GitHub names the address as `releases` in `host.yaml`.

## A service installed on its own is named its state database before its install

- **Changed: before `scoop install -g dbdatakit-full`, the MSI, `install.sh --system` or `setup single-server`, name each service's state database, and store its login's password in the service's own secret store.** On Windows, set the machine variables `DBDATAKIT_STATE_<SERVICE>_ENGINE` and `DBDATAKIT_STATE_<SERVICE>_CONNECTION`; on Linux, write the same two variables to `/etc/<program>/state.env`, read by the unit through a drop-in. The connection names the password as `secret:dbdatakit:server:state:host`; store it with `<program> secret set dbdatakit:server:state:host`, run as the account that owns the service's folder (the service's user on Linux). Run `setup single-server` on Linux with the console's file read first: it makes each server's join token by running the console's own `setup invite` as the console's user. See docs/install.md, "The state database of a service installed on its own".
- **Changed: a command run against a service's folder by an account that does not own its secret key ring (`sudo dbdatakit-console setup link` on Linux) stops with exit code 1 and a message that names the key folder, its owner and the account to run the command as.** It used to end with an unhandled `KeyPermissionException`. Run the command as the service's user: `sudo -u dbdatakit-console dbdatakit-console setup link`.

## The ODBC proxy runs as a Windows service

- **New: `dbdatakit-proxy-x64` and `dbdatakit-proxy-x32`, the ODBC proxy as two Windows services (`DbDataOdbcProxy64`, `DbDataOdbcProxy32`), installed with `scoop install -g` from the manifest each program's release publishes (`.../releases/download/dbdatakit-proxy-x64/dist/dbdatakit-proxy-x64.json`), from an elevated prompt, or with the release's `install.ps1 -InstallService`.** Each program is released under its own tag by `dbdataodbcproxy-release.yml`, which the suite release calls. The install registers and starts the service, and adds an inbound firewall rule for the program on the domain and private networks. The console's Add a server screen and `dbdatakit-console setup invite proxy-x64` (or `proxy-x32`) make the command that joins it. The proxy serves no source yet. What to do: nothing; install it on a Windows machine whose ODBC drivers the suite should read through (docs/odbc-proxy.md, "The proxy as a Windows service").
- **The ODBC proxy keeps its certificate's password in its own encrypted secret store** (`secrets\` in its data folder, the key protected with DPAPI for the machine), like the other servers, and lists it nowhere. What to do: nothing.
- **The spare ports of the suite are now 7890 to 7899.** The ODBC proxy's programs take 7880 to 7884 and 7885 to 7889, which were spare. What to do: a program of your own that listens on one of 7880 to 7889 on a machine where the proxy runs moves to another port.
- **Changed: `install.ps1` installs a product whose only Windows zip is win-x86.** It downloads that zip, installs it under `Program Files (x86)` on a 64-bit machine and runs on 32-bit Windows. What to do: nothing; the other products' `install.ps1` behaves as before.

## The host service can route every service through an egress sidecar

- **New: `network: gateway` in `/etc/dbdatakit/host.yaml` puts each service on networks with no way out of their own; the egress sidecar
  `dbdatakit-egress`, a container the host starts, is the one way out.** Each service's `outbound` list in `host.yaml` names what it may reach
  (`https://api.example.com`, `tcp://*.db.example.com:5432`, `tcp://10.20.0.15:1433`, `tcp://host.internal:1433` for a port of the machine itself).
  The sidecar answers a service only the names on its list and forwards its connections only to the addresses and ports on it; the sidecar also
  publishes the services' ports. It needs Docker 28 or later; on Podman `dbdatakit check` and `serve` stop with the reason. `network: relay`, the
  default, is how the host ran before. What to do: nothing, unless you want the machine to limit what each service reaches; docs/host-service.md,
  "The gateway network", has the settings.
- **Changed: a release's `images.json` is `release-images/3` and lists the egress image (`egress`).** The host refuses a `release-images/2` file,
  naming it. `dbdatakit settings init` writes `egress:` into a new `host.yaml`, and an upgrade rewrites that line like the services' images; a file
  without the line keeps having none. What to do: upgrade the host service with a release made from this version or later.
- **New: `network: gateway` runs on rootful Podman 5 or later.** The host makes Podman's networks through its own API; with an older Podman `check`
  and `serve` stop naming its version. On Ubuntu, and other systems where Podman uses AppArmor, a process in a service's container cannot send a
  signal to another process in the same container, with either `network` setting. What to do: on such a machine use Docker to run tasks, since a
  Runner there cannot end a task's process when the task is cancelled or goes over its memory limit, and a service cannot end a child process it
  started; `docs/host-service.md`, "The gateway network on Podman" and "What the platform needs".
- **New: on rootful Podman with AppArmor (Ubuntu), the host starts every service, state, vault, egress and run container under its own AppArmor profile, `dbdatakit-container`.** The
  processes of a container can then signal each other, so a Runner ends a task's process when the task is cancelled or goes over its memory limit,
  and the egress sidecar runs under the profile in place of `apparmor=unconfined`. `install.sh` writes `/etc/apparmor.d/dbdatakit-container` and
  loads it with `apparmor_parser -r`; `dbdatakit container apparmor` prints it; `dbdatakit check` starts a short container under it and says what
  went wrong. What to do: run `install.sh --system` of this release again on such a machine (it keeps `host.yaml` and loads the profile), then
  `dbdatakit upgrade --images`; `docs/host-service.md`, "What the platform needs". This replaces the advice above to use Docker on such a machine.
- **Fixed: the machine's `dbdatakit` command ran `docker` whenever Docker's command was installed, so on a machine running the host on Podman
  with Docker stopped every command failed with `Cannot connect to the Docker daemon`.** It now uses Podman when Podman's command is installed and
  Docker does not answer, else Docker. What to do:
  run `install.sh --system` of this release again, which writes the command anew.

## The host service installs and runs only releases the suite's release workflow signed

- **Changed: every release of the host service carries an attestation, `release.sigstore.json`, which the suite's release workflow signs with Sigstore; `install.sh --system`, `dbdatakit upgrade`, an upgrade from the console and `dbdatakit serve` refuse a release or an image it does not name.** The attestation names the release's zip, `images.json`, `SHA256SUMS` and every image of `images.json` by its digest, and must be signed by `https://github.com/DbDataSync/DbDataKit/.github/workflows/suite-release.yml` run on `refs/heads/main` or on a tag `refs/tags/dbdatakit/v*`, with the signing certificate's commit equal to the `commit` of the release's `images.json`. `dbdatakit serve` pulls an image only when an attestation in `/opt/dbdatakit/release` or `/etc/dbdatakit/releases/` names its digest; an image the machine holds already starts without the check, and `dbdatakit status` and the console's Bindings page show it as an "unreleased <service> build". `dbdatakit status`, the console's Bindings page and the upgrade history show the commit each release was built from, with a link to it on GitHub. A test machine can trust a branch's release by its commit: `trusted_release_commits: [<commit>]` in `host.yaml`, or `install.sh --system --trust-release-commit <commit>`. `suite-release.yml` has no `sha` input any more: to release an older commit, push the tag `dbdatakit/v<version>` at that commit and run the workflow from it (`gh workflow run suite-release.yml --ref dbdatakit/v<version>`). A rollback record (`/etc/dbdatakit/rollback/rollback.json`) written before this change has no `commit`, and the host refuses to read it: finish or roll back an upgrade in progress before you upgrade the host. The new command `dbdatakit release check [<folder>]` prints what a release's attestation names. A release built before this change, a dry run, a snapshot of another branch whose commit the machine does not list and a fork's release have no attestation the host trusts. What to do: install `openssl` on the machine before `install.sh --system`. A mirror or an offline folder named as `releases` in `host.yaml` also holds each release's `release.sigstore.json`. To run an image no release attests, pull it on the machine yourself (`docker pull <image>`) before the host starts it. See docs/host-service.md, "Signed releases".

## The host service can seal its master key to the machine's TPM

- **New: `master_key: tpm` in `/etc/dbdatakit/host.yaml` keeps the host's master key sealed to the machine's TPM 2.0 with `systemd-creds`
  (systemd 250 or later), so a copy of the disk does not open the services' volumes elsewhere.** The host, `dbdatakit check` and `dbdatakit key
  import` stop on a machine whose TPM `systemd-creds has-tpm2` does not find, naming the line. Changing the line writes the same key again under
  the new protection at the host's next start; `dbdatakit key export` opens a sealed key and seals it under the passphrase as before. On Windows
  the line stops the host. What to do: nothing; `master_key: file`, the default, is how the host kept its key before (docs/host-service.md, "The
  master key sealed to the TPM").

## A Gateway group's identity home needs no key copied by hand

- **Changed: the Gateway's identity home protects its signing keys with the group's key `dbdatakit:gateway:state:session-key`, which the console
  hands every instance when it joins; the secret `dbdatakit:gateway:identity:signing-keys` is no longer made or copied.** The first start of an
  instance that holds that secret protects the signing keys in the state with the group's key and removes the secret. Until then, an instance that
  does not hold it refuses to start and names it. A state move checks the signing keys against the group's key. What to do: start the Gateway that
  made the identity home first after the upgrade; the other instances of its group then start with nothing copied.

## An upgrade moves the state container to the release's PostgreSQL image

- **Changed: `dbdatakit upgrade` and an upgrade from the console move the state container the host starts to the release's PostgreSQL image (`state` in `images.json`) when it has the same major version.** After the way back is kept, the upgrade writes the image into the `image:` line of `host.yaml`'s `state` section and starts the state container again on it, on the same volume; the upgrade prints `state  <old> -> <new>`, and a rollback starts the container on its old image again. A release whose PostgreSQL image is another major version (read from the image's `PG_MAJOR`) leaves the state container as it is and says that moving it takes a dump and a restore; the console shows the same message under the upgrade's outcome. The way back's record (`/etc/dbdatakit/rollback/rollback.json`) gains the state container's image before and after. What to do: nothing. See docs/host-service.md, "The state container's image".

## A draft's Secrets tab

- **New: the Secrets tab of a Workspace draft lists every secret reference its connections name, where the project's deploys bound it on a Runner, and whether that Runner holds it.** The references are read from the draft's files; each Runner is asked through the console for its secrets overview, which needs the administrator role on that Runner. A `Secret` parameter in the sync Designer offers the draft's references as choices. What to do: nothing; open the tab to find a missing secret before a run fails on it.

## A test message never reaches production's connection

- **Changed: the console refuses a message of a delivery channel (a webhook, an email) in a release channel other than `prod` when that release channel's entry in `bindings.yml` names the connection `prod` uses, unless an administrator confirmed that choice.** The check is made when a message is taken and at each try, so a file edited by hand or committed to the console's configuration repository is held to it; the console reads a changed `bindings.yml` before the next message without a restart. A `*` entry that `prod` falls to as well is the same case. A refused send answers `not_bound` with the channel, the release channel and the connection; a message already in the outbox is parked with the same words. What to do: bind the release channel to a sandbox connection of its own, or confirm the choice on the Bindings page (saving the binding there asks for it).

## A connection to a file server or an object store is made in a form

- **New: the console's Connections page shows a form for the kinds `sftp`, `scp`, `ftps`, `smb`, `s3`, `azure-blob` and `smtp`, above the file's
  text.** Each field (the host, the port, the folder, the user, the sign-in method, the pinned host keys) writes its key into the same
  `connections/<name>.yml` the text editor shows, so either can be used. Choosing the sign-in method names the secrets that method needs and takes
  out the others. A private key is pasted whole into the screen and kept in the console's secret store. What to do: nothing; docs/integrations.md,
  "The form of a connection", shows an SFTP connection made with it.
- **Changed: Test of a file server says which folder it listed** ("Signed in to files.example.com:22 and listed the folder /upload: 3 entries.")
  in place of "listed the root". What to do: nothing.

## Kerberos accounts on the Runner and the Gateway

- **New: the Runner and the Gateway keep Kerberos accounts.** An administrator enters a domain account, its domain and its password once, on the
  Runner's Packages page or the Gateway's Secrets page (card **Kerberos accounts**), or with `PUT /api/v1/kerberos/accounts/<name>`. The service signs
  in to the domain with the password, which proves it, and keeps a keytab of the account's AES-256 and AES-128 keys in its secret store
  (`dbdatakit:<service>:kerberos:<name>:keytab`, beside the description `...:account` in the format `kerberos-account/1`). The password is not kept.
  An account with only `arcfour-hmac` keys is refused with what to change in Active Directory. **Check** signs in with the stored key and says whether the
  domain still takes it. Each change and each read of a keytab is audited (`kerberos.account.set`, `kerberos.account.delete`,
  `kerberos.keytab.read`). A keytab is written to a file only on memory-backed storage, such as `/dev/shm`. What to do: nothing; no connection signs
  in with an account yet. docs/kerberos.md describes the accounts.
- **Changed: a Gateway group's shared secret store also keeps the Gateway's Kerberos accounts** (`dbdatakit:gateway:kerberos:...`), so every
  instance of the group signs in as an account entered once. What to do: nothing.

## The host's master key rotates, and a group key lost everywhere can be reset

- **New: `dbdatakit key rotate` replaces the host's master key.** It writes each service's key ring again under the new key, one service at a
  time, and deletes the old key when every service is done. A rotation that stops halfway leaves every key ring readable, and the same command
  finishes it. `dbdatakit status` shows when the key was last rotated or that a rotation has not finished. What to do: export the key again after a
  rotation (`dbdatakit key export <file>`); an earlier export no longer opens the key rings. docs/host-service.md, "Rotating the master key".
- **New: the secret verb `rewrap-keys`** writes every key of a service's key ring again under the ring's current protection. The host runs it in
  each service's container during a rotation. What to do: nothing.
- **Fixed: a service's state login and the password in its store stay the same through `dbdatakit key rotate`.** The host service's watch
  started a service the rotation had stopped and gave its login a new password, and the rotation stopped the service again before the password
  reached its store, so the service could not open its state until `dbdatakit state reset <service>`. Now `key rotate` and the `state` commands
  hold the lock file `/etc/dbdatakit/<service>.lock` while they work on a service, and the watch leaves that service alone until they finish. The
  host also writes `dbdatakit:server:state:host-changing` into the store before it changes a login's password and deletes it once the login and the
  store agree; a change cut short leaves it there, and the host makes the change again at the service's next start. What to do: nothing. A service
  that cannot open its state after an earlier rotation still needs `dbdatakit state reset <service>` once. docs/host-service.md, "Commands that stop
  a service".
- **Changed: a join fails when the console's copy of a group's key and the group disagree.** A joining Runner or Gateway instance sends the key it
  holds and its group's check value. The console refuses the join, before the token is spent, when its copy does not open the group's state or the
  instance holds another key, and its copy stays as it is. The instance also checks the key it is handed and keeps nothing on a mismatch. A join no
  longer replaces the console's copy. What to do: when a join is refused this way, take the key from an instance that holds it (below), then run
  the join command again.
- **New: `dbdatakit-console group-key take <server> [--from <instance address> --code <code>]`**, the Take the group's key button on the Servers
  page, and the agent tool `group_key_take`. The instance sends the key it holds, only when it opens the group's state, and the console keeps it in
  place of its copy. Each take is audited as `server.group.key.take`, never with the key. docs/configuration.md, "The group keys".
- **New: `group-key show` and `group-key reset --yes` on the Runner and the Gateway.** `show` says whether the instance and the group hold a key.
  `reset --yes` is the way back when the key is lost on every instance and in the console: it removes what the lost key protected (on a Runner, the
  logins sent to the group; on a Gateway, also the sessions, the identity home's signing keys and the mask key) and the group's check value, so the
  next join gives the group a new key. What to do: send the logins and secrets again after a reset. docs/configuration.md, "The group keys".

## The console renews every server's management certificate without breaking the link

- **The console renews the self-signed management certificate of every server that joined it, and its own, and a renewal keeps every link.**
  Inside the 30 days before a certificate ends, on a weekday between 09:00 and 16:00 of the console's clock (at any hour inside the last 7 days),
  the console asks the server for its next certificate, lists it, tells the server to serve it and checks the new one answers. `instances.yaml`
  lists each server's certificates under `certificates:` in place of the one `fingerprint:`, and a server keeps a list of the console's certificates.
  A server that has joined a console no longer renews its own certificate; one that has not joined renews it at its start and while it runs. The
  Servers page shows each server's certificate end, last renewal, listed fingerprints and a warning when it is due and not renewed. The
  console refuses an `instances.yaml` entry that has the one `fingerprint:`, naming the file and the server, and a server refuses a joined console it
  kept with one thumbprint, naming the setting `joined-console:<id>`. What to do: after the upgrade, remove the console's `instances.yaml`
  entries that have `fingerprint:` and join each of those servers again with a new command from the Add a server screen.
- **The Gateway's self-signed certificate lasts 365 days, like every other service's, and the Gateway's renew call and button are gone.** `POST
  /api/v1/certificate/renew` answers 404 and the TLS page has no Renew button; the console renews a joined Gateway. `tls.selfSignedValidityDays` is
  removed, and a `server.yaml` that still sets it stops the Gateway at start with the unknown-key error naming it. What to do: remove
  `tls.selfSignedValidityDays` from the Gateway's `server.yaml`. `dbdatakit-gateway cert renew` still renews a Gateway that has not joined a console.

## Every service keeps its management audit in its state

- **Changed: the Runner and the Workspace write their management audit to their state database**, in the `audit` module, as the
  console and the Gateway already did. `management-audit.log` is no longer written or read, by these or by the Gateway: an earlier file is ignored, and its entries are not
  in the new audit. The Workspace's state database gains the `audit` module when it starts. What to do: keep or delete the
  old `management-audit.log` as you need; `state backup` now covers the audit of every service. docs/configuration.md, "Where each DbDataKit service keeps its audit".

## The Gateway reads no file of an earlier version

- **Changed: the Gateway no longer reads the semantic models an older version kept in `semantic-models/` of its data directory.** The published
  models are in the group's state. A `semantic-models/` folder left in the data directory is ignored. What to do: publish a model again if it is
  only in that folder, then delete the folder.
- **Changed: the Gateway no longer looks for an `appsettings.json` and stops for it.** Its settings are the `config` folder of its data directory,
  the environment and the command line; a JSON settings file beside the executable or in the data directory is not read. What to do: delete an
  old `appsettings.json` if one is left.

## The console's Restore page

- **New: the console's Restore page** (`/restore`, under Servers, for administrators) shows what restoring the console and each server depends
  on, one tab per area: Bootstrap, Configuration, Keys and certificates, and State. Each key and certificate shows what is lost with it, how it
  rotates and when it expires or was last rotated. A server that does not answer is shown with its last report. docs/configuration.md, "The
  console's restore screens".
- **New: the commit each copy of the central configuration holds** is on the Restore page's Configuration tab: a Gateway's `config` folder and
  a Runner's `connections/` show the commit they hold, marked when it is behind the newest commit of the server's part or held back by a
  conflict or a secret's value, and the Overview names such a server. The console's repository shows its newest commit.
- **New: `GET /api/v1/recovery`** on the Gateway, the Runner and the Workspace gives an administrator's token the server's report of its folders,
  keys, certificates, configuration and state. It names files, folders and secrets, never a value.
- **New: the host API's call `config`** gives a service container the host's report of the machine and of its own service, and the console's
  container that of every service. A host of an earlier release refuses the call, and the console shows the service's report without the machine.
- **Changed: the Restore page's list of files says each one's real backup.** A new kind, **Copy of the volume**, marks the console's
  `instances.yaml`, `state-connections.json`, `knowledge/`, `install-knowledge/` and `knowledge-subjects.json`, which no git history keeps. Each key
  names its own backup: `dbdatakit key export` holds the host's master key only, so the machine key, `host-keys/suite/`, the OpenBao node's files and
  the signer's keys are kept only by a copy of their folder. A lost issuing or policy key means a new root, and every server and machine joins
  again; `replace-keys` replaces a stolen one. What to do: copy `/etc/dbdatakit/host-keys/` and `/etc/dbdatakit/signer` (while the signer is
  stopped) and the console's volume (while the console is stopped) into your backups. docs/backup-and-recovery.md, "Every file and folder and its
  backup".

## The Gateway reads schema version 2 only, and names the files it ignores

- **Changed: a Gateway `server.yaml` with `schemaVersion: 1` stops the start**, naming the file and saying the Gateway reads version 2. A file
  with no `schemaVersion` is version 2. A read-only data source without its own `classifier` is `strict`: a statement that is not one plain
  `SELECT`, or that uses a deny-listed word, is refused. What to do: set `schemaVersion: 2`, and set `classifier: warn` on a data source that
  should only log what it would refuse.
- **New: the Gateway's start logs each file of an earlier release it ignores**: a `semantic-models` folder in its data directory, and an
  `appsettings*.json` in the data directory, its `config` folder or beside the executable, each with its path. What to do: delete the file.
- **Removed: the configuration migration engine of `DbDataKit.Config`** (`MigrationEngine`, `IConfigMigration`, the codes `DBD-112` and
  `DBD-113`, and the test helpers `GoldenMigration` and `FuzzHelper.ForMigrations`). Nothing used it. A format that changes its shape raises
  its version and refuses the older one, naming the file.

## A certificate's password is read only from the secret store

- **Changed: the services no longer move a password file of an earlier release into their secret store.** The console, the Runner and the Workspace
  no longer read `tls-pfx-password`, and the Gateway no longer reads `dbdatagateway-selfsigned.pfx.pwd`; the Gateway logs a `.pfx.pwd` file in its
  data directory as ignored at its start. A certificate whose password is only in such a file cannot be opened, so the service makes a new one.
  What to do: delete those files. A server whose certificate was made again joins its console again with a new command from the Add a server
  screen.

## The console signs people in through the Gateway's identity home

- **Changed: the console signs people in through the identity home of the first Gateway that joins it, with nothing set up by hand.** When a
  Gateway joins or is paired, the console registers itself at the Gateway's home and keeps the client's secret in its own secret store. Its sign-in
  screen then offers **Sign in with the identity home**. The flags `--identity-home`, `--identity-client`, `--identity-secret-env`,
  `--identity-app` and `--identity-home-cert` of `dbdatakit-console server run` are gone, and `server run` with one of them stops with `Unexpected:` and its usage. What
  to do: remove the flags; join the Gateway to the console (`setup invite`, or the host service does it). A console does not sign people in through
  a home that runs on its own (`dbdatakit-console identity run`).
- **Changed: the console's own accounts are break-glass administrators only.** They sign in with a passkey of the console and hold the role `admin`,
  so an administrator can sign in when the Gateway is stopped. `dbdatakit-console user invite --role viewer` (or any role but `admin`), an invitation
  for another role on the Users screen, and a change of an account's role to another role are refused with a message. What to do: invite everyone else on the
  **Users** screen, which makes the invitation at the identity home.
- **Changed: the Users screen edits the people of the identity home.** It lists the home's people with their role on the console, invites a person at
  the home with a role on the console, and enables or disables them. The console's break-glass administrators are listed below them. A person who
  signs in through the home is never an account of the console.
- **Changed: the identity home is on in every Gateway that serves https; `identity.enabled` is refused.** A `server.yaml` with `identity: { enabled:
  ... }` stops the start with a message naming the file and the setting. Listing `identity` in `modules` changes nothing. A Gateway with `tls.mode:
  none` does not serve the home. What to do: remove `enabled` from the `identity:` section.
- **Changed: the Gateway's container publishes its public listener on 7820.** The image sets `DBDATAKIT_Gateway__Public__Listen=https://0.0.0.0:7820`
  and exposes 7820 and 7821, and the host service publishes both when the Gateway's `publish` line is missing, so people reach the identity home at
  `https://<machine>:7820/identity`. What to do: open 7820 in the machine's firewall for the people who sign in, or name the ports you want under
  `publish` in the host's settings.

## The console keeps every server's configuration

- **Changed: the console's configuration repository holds each Gateway's and Runner's configuration, and each server runs from a local copy of its
  part.** The repository gains a folder `servers/<instance id>/`: a Gateway's whole `config` folder, and a Runner's `connections/` folder. About 10
  seconds after the console starts, then every minute and after each change, the console takes what each server changed and sends it its part
  (`GET` and `PUT /api/v1/config/copy` on the server, called by the console as itself). The server checks the part, writes it, reloads and keeps
  `.config-copy.json` beside the files. When the console is down, the server starts and runs from the files it holds. **History** in the console
  has a **Servers** card that shows the commit each server holds, which servers are behind, and **Send now**; `GET /api/config/servers` and
  `POST /api/config/servers/<id>/send` are the same for administrators. What to do: nothing. The first pass after the upgrade commits each server's
  files in its name ("its configuration as the console first took it in").
- **Changed: the Gateway no longer commits to its `config` folder.** A change made through the Gateway's management API is recorded in
  `.config-copy.json` with the person who made it, and the console commits it into its repository in that person's name. The Gateway's
  **Configuration history** screen and `GET /api/v1/config/history` are gone, and a `config` folder that holds a `.git` folder of an earlier release
  stops the Gateway's start with a message naming it. The answer of `PUT /api/v1/config/server.yaml` has `recorded` (the id of the recorded change) in place of `commit`. What to do:
  delete `config/.git` in the Gateway's data folder before starting the new release (copy it elsewhere first to keep the old history), and read
  the Gateway's history in the console's **History**, under `servers/<instance id>/`. A script that read `commit` from the answer reads `recorded`.
- **New: a conflict or a secret's value in a server's configuration stops its updates until a person acts.** When a file changed on a server and,
  differently, in the console's repository since the commit the server holds, or a changed file holds a literal `password`, `certificatePassword`
  or `signingKey`, the console takes nothing from that server and sends it nothing. The Servers card on **History** shows it in red with the files
  and commits (never a secret's value), and the console's log, the server's log and the server's `GET /api/v1/config/copy` (`problem`) say the
  same. **Keep the server's version** and **Keep the console's version** (`POST /api/config/servers/<id>/resolve?keep=server|console`) end a
  conflict; a secret's value ends when it becomes a reference. What to do: nothing until a server shows one.
- **New: every instance of a Gateway or Runner group receives its configuration.** The instance the console reaches keeps the part in the group's
  state, and every other instance takes it within 10 seconds; a Gateway instance keeps its own listen addresses. The Servers card shows a group's
  instances and how many are behind. What to do: nothing.

## A Runner group's settings are in runner.yaml

- **Changed: a Runner group's channels, outbound list, `require_signatures` and `require_trial_run` are in `runner.yaml` of its part of the
  console's configuration** (`servers/<instance id>/runner.yaml`, beside `connections/`). The Runner reads them from its copy, so it applies them
  while the console is down, and a change made on the Runner's screens or command line is committed by the console in the name of the person who
  made it. The settings are no longer read from the group's state: the Runner removes each one an earlier release kept there when it starts, and
  logs its value. The flag `--channels` and the variable `DBDATAKIT_RUNNER_CHANNELS` stop the start, naming `runner.yaml`. What to do: unset
  `DBDATAKIT_RUNNER_CHANNELS`, and set the group's channels, its outbound list and the two requirements again in `runner.yaml` or on the Runner's
  screens. A channel change applies at the Runner's next start.

## One vocabulary of roles, given by the identity home

- **Changed: a console account has no role, and a person's roles come from the identity home alone.** The `role` column of an account and of an
  invitation is gone from the state (the identity module's migration 9 removes it). A console's own account is a break-glass administrator: `admin`
  on the console and on every server it manages, within the console's ceiling for that server. A person who signs in through the home holds on the
  console what the home gives them in the app `console`, and on a server what the home gives them on that server, whether by an assignment to them,
  to one of their groups, or a mapping of their Windows or Entra group. A viewer of the console holds nothing on a server until the home gives them a
  role there. `dbdatakit-console user invite --role` is gone (an unknown flag, exit 2); `user list` and the Users screen show no role for an account.
  A person who was a viewer of the console no longer holds viewer on every server: they lose it until the home assigns them a role on the server.
  What to do: give each person who signs in through the home a role on every server they use (Users screen, or the home's role assignments).
- **Changed: the console's Windows sign-in, its admin and viewer groups and its network trust are gone.** A console whose configuration has a
  setting under `DbDataKit:Auth:Windows` (`AdminGroup`, `ViewerGroup`, ...) or `DbDataKit:Auth:Network` stops at start with a message naming the
  setting. `/api/auth/windows` answers 404. What to do: remove those settings; sign in with Windows at the identity home (its Windows sign-in) and map
  the Windows groups to roles there (`identity map-group --source windows`, or the Identity home screen's group mappings).
- **Changed: `/api/auth/status` names the role in lower case (`admin`, `viewer`), and `null` when the person holds none here.** What to do: a script
  that compared it with `Admin` or `Viewer` compares with the lower-case names.
- **Changed: an invitation at the identity home that names roles says where they hold.** `identity invite --roles` needs `--app <id>` or
  `--server <id>`, and the home's `POST /api/v1/identity/people` refuses `role` without `app` or `server`, naming them. An invitation with no role
  invites a person who holds nothing until a role is assigned. The Gateway's home writes no first-run invitation: people come to it by an invitation
  from a console's Users screen or from the Identity home screen. What to do: invite with `--app console` (or the server) beside `--roles`.
- **Changed: the Gateway's `server run` refuses a flag it does not take.** Before, an unknown flag went into the Gateway's settings unread; now
  `server run --bogus` stops with `Unexpected: --bogus.` and its usage, exit 2. Settings on the command line keep their form, `--Gateway:<key>=<value>`.
  What to do: remove a misspelt or old flag from the service's command line.

## The ODBC proxy's sources are kept in the console's configuration

- **New: the console keeps each ODBC proxy's sources, without their logins, in its configuration repository** (`servers/<instance id>/sources/`),
  with the history of each change in the name of the person who made it. The proxy keeps a copy and serves from it while the console is down. A
  source changed in the repository is sent to the proxy, which checks it first. What to do: nothing; the console takes each proxy's sources at its
  first pass after the upgrade.
- **New: a server that replaces a lost one takes the lost server's part.** On **History**, the Servers card's **Take its part**
  (`POST /api/config/servers/<new id>/replace?from=<lost id>`) gives the new server the lost one's configuration once the lost one is forgotten. A
  new ODBC proxy then lists the lost one's sources, and only their logins are typed again.
- **Changed: a password written out in a `connection_string` of a server's configuration holds the server back,** as a literal `password` does:
  the console takes nothing from it until the value is a secret reference or an administrator keeps the console's version.

## A Runner's group is the group: line of its server.yaml

- **New: a Runner's entry in `host.yaml` takes `group:`** (`services.runner.group: eu`; default `main`). Before it starts the Runner, the host
  writes the group as the line `group:` of the Runner's `server.yaml`, makes the Runner's state login for it (`dbdatakit_runner_eu`) and asks the
  console for a join token for that group. A Runner whose `server.yaml` names another group, or names a state database and no group, is not
  started; its status names the file, the setting and the two ways out. What to do: nothing for a Runner in `main`.
- **Changed: a Runner reads its group from the line `group:` of its `server.yaml`.** The flag `--group` and the variable
  `DBDATAKIT_RUNNER_GROUP` stop the start and the local verbs, naming the line. What to do: for a Runner started by hand
  in another group than `main`, write `group: <name>` into its `server.yaml` and unset the variable.

## The Workspace server's settings are in workspace.yaml

- **Changed: the Workspace server's outbound list is the line `outbound:` of `workspace.yaml`,** in the server's part of the console's
  configuration (`servers/<instance id>/workspace.yaml` of the console's repository, and a copy in the server's volume). The server reads it
  from its copy, so its list holds while the console is down, and a change on the Workspace's page or with `outbound set` is recorded in the
  person's name for the console to take. A list kept in the server's state is removed at the start, and the server logs its value. What to do:
  set the list again on the Workspace's page, with `dbdatakit-workspace outbound set`, or in the console's repository.

## A Gateway group's host-name list and signature settings are files of its configuration

- **Changed: the host-name list is `gateway/host-names.yaml` of the Gateway's configuration folder** (`servers/<instance id>/gateway/host-names.yaml`
  in the console's repository). The Host names card and `PUT /api/v1/host-names` write the file in the person's name, and the console sends it to
  the group's other instances. A list kept in the group's state is removed at the start, and the Gateway logs it. What to do: set the list again.
- **Changed: the signature settings are `gateway/signatures.yaml`** (`required` and `optional` lists of kinds, `test_group`). The Publishers page and
  `PUT /api/v1/settings/signatures/{kind}` and `PUT /api/v1/settings/group` write it. Settings kept in the state are removed at the start and logged.
  What to do: set them again on the Publishers page.
## A Runner's bindings are bindings.yaml of its part of the central configuration

- **Breaking: the bindings of a Runner's package slots are `bindings.yaml` of its part** (`servers/<instance id>/bindings.yaml` of the console's
  repository, and a copy in the Runner's volume), and the state's `definition_binding` table is dropped at the upgrade. A Gateway's bindings are
  `gateway/bindings.yaml` of its part. What to do: bind each package's slots again on the console's Bindings page, on the Runner's Packages page,
  or with `PUT /api/v1/bindings/<channel>/integration/<package>`. A version that needs a slot with no binding is refused at activation, naming the
  slot and the channel.
- **Changed: the confirmation that a non-production channel uses production's connection is a field of that channel's binding**
  (`production_confirmed` in `bindings.yaml`), not a posture choice in the Runner's state. The bind refuses (409) until it is confirmed, and a run
  is refused when its channel's binding in the copy has no confirmation. `package allow-production-binding` writes the same field, for a slot bound
  in the channel. What to do: confirm each such binding again; the refusal names the scope to confirm.
- **Breaking: a version not written for hosted connections is allowed to run without the sandbox per channel.** `PUT /api/v1/run-without-sandbox`
  with the package, the channel and the version allows it, written into the channel's binding (`run_without_sandbox`); version 4 allowed in `test`
  still waits in `prod`. `PUT /api/v1/posture-choices` refuses the setting `unsandboxed` and names the new route, and the earlier allowances in the
  state are not read. The Packages page has **Allow unsandboxed in <channel>** for each channel that serves the version without an allowance. What
  to do: allow each such version again in each channel it runs in.
- **Changed: the definitions module of the state is at version 8 and is not compatible with version 7:** an instance of the previous release
  stops reading bindings once the table is dropped. What to do: upgrade every instance of a group together.

## The console gives the host each service's outbound list

- **Breaking: a service's `outbound:` line in `host.yaml` stops the host.** The message names the file and the line and says where the list is
  kept now: the service's own outbound list (the Runner's `runner.yaml`, the Workspace's `workspace.yaml`). What to do: remove the line; set the
  list on the service's page if it is not set there already.
- **New: the console gives its host each service's outbound list with the host API call `outbound`,** after each change, and the egress sidecar
  applies it at once. Only the console's container may make the call. The host keeps the lists in `egress-lists.json` beside `host.yaml`, so a
  restarted host applies them while the console is down. A service with no list in that file reaches nothing through the sidecar. What to do:
  nothing on a machine that runs the console; on a machine without one, the sidecar keeps the lists it was last given.

## MCP clients sign in with tokens of the identity home

- **Breaking: an MCP client's token is an access token of the identity home (`ddk_...`), and the console's `ddka_` tokens are refused.** The
  console asks the home to make each token for the client's owner and keeps only its id; the same token signs the person in at the Gateway that
  holds the home. A call with a `ddka_` token gets 401, with a message that says to issue the client a new token. The console's `agent_token` table
  is dropped at the upgrade. What to do: on the Agents page, tab MCP clients, issue each client a new token and put it in the agent's configuration.
- **Changed: the console asks the home who an MCP client's token signs in as, and keeps the answer for a minute.** A token revoked at the home, or a
  person disabled there, is refused at the console within a minute. While the home cannot be reached, a token the console has no answer for is
  refused and no token can be issued.
- **Changed: one of the console's own administrators is issued no MCP client token.** The home does not know those accounts, and the request
  answers 403 saying so. What to do: sign in through the identity home to use an MCP client.
- **New: an administrator may register an MCP client for a service account of the home** (`serviceAccount` in `POST /api/agents/clients`, or the
  field on the MCP clients tab). Its tokens sign in as the account, with the roles the home gives it in the console's app.
- **New: the home's admin API makes an access token for a person or a service account** (`POST /api/v1/identity/tokens`, the operation
  `access-token create`, an agent's tool `access_token_create_on_<home>`), and answers who a token signs in as (`POST /api/v1/identity/tokens/verify`).
- **Changed: a development Gateway gives the development administrator every role in the console's app as well,** so the development MCP forwarder's
  token (`.dev/console-token`) signs in at a development console.

## Connections and the state login sign in with a Kerberos account

- **New: an `integrated` login of a SQL Server or PostgreSQL connection names the Kerberos account it signs in as (`kerberos_account: etl`), and so
  does the `integrated` sign-in of an `http` or `report-catalog` connection.** The service gets the account's ticket from the keytab it keeps
  (`docs/kerberos.md`, "Connections that sign in with an account"). `sign_in.method: integrated` is now accepted for `http` connections too. What to
  do: nothing; to use an account, make it on the Runner's or the Gateway's Kerberos accounts card and name it in the connection.
- **New: a process signs in to the domain as one Kerberos account, and a connection that names a second account is refused, naming both.** On the
  Runner, a task whose connections name two accounts fails before it starts. What to do: bind the connections of one task (or one Gateway) to the same
  account.
- **New: a Runner task whose connections name a Kerberos account gets that account's ticket cache (`KRB5CCNAME`, `KRB5_CONFIG` and
  `DBDATAKIT_KERBEROS_ACCOUNT`), renewed every hour, and never its keytab.** The Runner no longer passes its own `KRB5_KTNAME` or
  `KRB5_CLIENT_KTNAME` to a task. What to do: a task that relied on the Runner's own keytab names an account in its connections instead.
- **New: a service's state login can sign in with a Kerberos account (`Kerberos Account=<name>` in the state connection).** The account is kept in the
  service's own store, made by `<program> secret kerberos <name> --account <sAMAccountName> --domain <dns name> --stdin` with the password on
  standard input. What to do: nothing, unless you want the state login to use the domain.

## The identity home runs only in the Gateway

- **Breaking: `dbdatakit-console identity` is gone.** The identity home no longer runs on its own: `identity run`, its `state-*` verbs and its
  pairing verbs (`identity pair`, `identity clients`, `identity unpair`) are answered as an unknown noun (exit 2). The install's identity home is
  the identity module of its Gateway; administer it on the Gateway's Identity home screen in the console, or with `dbdatakit-gateway identity ...`.
- **Breaking: the variables of that home stop a service.** `DBDATAKIT_DATA_IDENTITY`, `DBDATAKIT_STATE_IDENTITY_ENGINE` and
  `DBDATAKIT_STATE_IDENTITY_CONNECTION` (and the earlier `DBDATAKIT_IDENTITY_DIR` and `DBDATAKIT_IDENTITY_STATE_*`) are refused at start with a
  message naming the variable. What to do: unset them.
- **Breaking: a Gateway whose secret store holds `dbdatakit:gateway:identity:signing-keys` refuses to start, naming it.** The Gateway's home
  protects its signing keys with the group's key only. What to do: `dbdatakit-gateway secret delete dbdatakit:gateway:identity:signing-keys`.
  Signing keys that do not open with the group's key also stop the start, naming the group's key.
- **Removed: the console's screens for a server of the product `dbdatakit-identity`.** A console that still lists such a server says it has no
  screens for it; forget it on the Servers page.

## Windows sign-in at the identity home on Linux

- **New: on Linux, people sign in at the identity home with Windows.** The Gateway takes their Kerberos tickets with one of its Kerberos accounts and
  reads their SID and groups from the domain over LDAP (`docs/kerberos.md`, "Windows sign-in on Linux"). A group is matched by its SID or by
  `DOMAIN\name`, as on Windows. What to do: make a Kerberos account whose service names include `HTTP/<the home's host>`, register that SPN on the
  domain account, set its `msDS-SupportedEncryptionTypes` to 24, and name the account in `identity.windows.kerberosAccount`.
- **Changed: on Linux, `identity.windows.enabled: true` without `identity.windows.kerberosAccount` is refused, naming the setting.** Before, it relied
  on a keytab in `KRB5_KTNAME` and used the Kerberos name as the credential; that path never ran and is gone. On Windows, `kerberosAccount` and
  `ldap` are refused. What to do: on Linux, name the account; on Windows, remove both settings.
- **Changed: the home's Windows sign-in on Linux refuses NTLM and tickets encrypted with arcfour-hmac**, and the page says what to change. A Negotiate token
  the home cannot accept now shows the sign-in page with the reason, where it gave an error page before (on Windows too).
- **New: the Windows sign-in on Linux signs the Gateway's process in as its account**, so a data source that names another Kerberos account is
  refused, naming both. What to do: bind those data sources to the same account, or give them a password login.

## Security choices live in the files they loosen, and the Runner's tasks get the group's limits

- **Breaking: the console's confirmations of production's connection in another release channel are written into `bindings.yml`.** A delivery
  release entry that uses the connection `prod` uses carries `production_confirmed` (`by`, `at`, `note`):
  `test: { connection: pager-main, production_confirmed: { by: ana, at: "2026-12-19T09:00:00Z" } }`. The Bindings page writes it when you confirm.
  The console no longer keeps them in its state (the table `bindings.posture_choice` is dropped). What to do: confirm those channels again on the
  Bindings page.
- **Breaking: a console whose folder holds `bindings-posture.json` does not start.** The message names the file and the confirmations it holds. What
  to do: confirm the channels again on the Bindings page (or write `production_confirmed` into `bindings.yml`), then delete the file.
- **Removed: the Runner's posture choices.** `GET` and `PUT /api/v1/posture-choices`, the Security posture card of the Runner's Packages page, the
  agent tools `posture_list`, `posture_choose` and `posture_revoke`, and the table `runner.posture_choice` (dropped at the next start) are gone.
  The settings `run_in_process`, `privileged_account`, `recompile_on_instance` and `per_package_account` have no replacement setting: a task runs in
  a new container of the sandbox launcher under its fixed account, or in a process of its own only where an administrator allowed its version in
  that channel; a task reaches a system with the login of the connection its slot is bound to, and a Kerberos account gives it a ticket only; the
  Runner runs only the published files of a version. What to do: nothing.
- **New: the group's `runner.yaml` sets the default and the ceiling of the tasks' time, memory and CPU, and a package's own ceiling** (`limits:`
  with `default`, `ceiling` and `packages.<package>`). A task gets the lower of its manifest's ask and its ceiling; the run's log names the setting
  to raise when an ask is lowered. With no `limits:` section, the ceiling is the default of one hour and 2048 MiB. This replaces the posture choice
  `longer_limits`. What to do: if a package asks for more than one hour or 2048 MiB, raise `limits.ceiling` or add a `limits.packages.<package>`
  entry, on the Publishing card of the Runner's Packages page or in the console's repository.
- **Breaking: `runner.yaml` is `schema: runner/2`.** A file that says `runner/1` is refused, naming the file, when the Runner starts and when the
  console sends it. What to do: change the first line to `schema: runner/2`.
- **New: Take back in `<channel>` on a version of the Runner's Packages page** takes back the allowance to run it without the sandbox in that channel.
- **Changed: settings an earlier release kept in a state database are no longer removed at the start.** The Runner (`outbound-list`,
  `require_signatures`, `require_trial_run`, `require_sandbox_run`), the Gateway (the host-name list, the signature settings) and the Workspace
  (`outbound-list`) do not read them and leave them where they are, without a log line. What to do: set each of them in its file, as before.
- **New: the agent tool `setting_set` sets the tasks' limits** (`setting: limits`, with `default`, `ceiling` and a list of `packages`), and
  `setting_show` shows them.
- **Breaking: the console's alert rules are `alerts.yml` in its configuration repository** (`alerts: 1`, then under `rules:` each kind with
  `enabled`, `channel`, `recipients`, `cooldown_minutes` and `release_channel`; a kind with no entry is off). The Alerts tab of the Delivery page
  writes the kind's entry, keeps the file's comments and commits the change in your name. A file that does not read stops every alert pass with its
  problem, shown on the Alerts tab. The table `delivery.alert_rule` is dropped at the next start with the rules it held. What to do: turn your alerts
  on again on the Delivery page.
- **Breaking: the minimum evaluation score of an agent before a promotion is `evaluation.minimums` of `agent-policy.yml`**
  (`evaluation: { minimums: { reporter: { prod: 0.8 } } }`). The agent's evaluation panel writes it and commits it in your name; lowering or removing
  one is recorded as a loosening of the policy. The table `agents.evaluation_minimum` is dropped at the next start. What to do: set the minimums again
  on each agent's evaluation panel.
- **Changed: the console commits the agent definitions and the agent policy it saves**, in the name of the person who saved them; before, they stayed
  uncommitted until an administrator committed them by hand. What to do: nothing.
- **Breaking: the labels an administrator gives a Runner are kept in the group's `runner.yaml`, by machine** (`labels: { build-01: [gpu, site:oslo] }`).
  Every runner on the machine has them; the Tasks page, `PUT /api/v1/instances/<id>/labels` and the agent tool `label_set` write the section for the
  instance's machine, and `label add|remove` take `--host <machine>` beside `--instance`. A label of a kind the runner reports about itself
  (`network:`, `os:`, `memory_limit:`, `cpu_limit:`, `odbc:`) is refused. The labels set before stay on the instances that are running and are gone
  at their next heartbeat. What to do: give your machines their labels again.

## A machine's services join a console on another machine with `dbdatakit join`

- **New: `sudo dbdatakit join --console <address> --token <token> --console-thumbprint sha256:<hex>` joins the services of a machine's host service to a console on another machine.** The console makes one single-use token for the machine with `dbdatakit setup invite host <service>[:<group>]...` or on the Add a server screen ("A machine's services"); the token names each service the machine may join, with a Gateway's or a Runner's group and a role ceiling. The command takes the token as its argument, or with `--token -` asks for it without echo or reads the first line piped in; it writes the console's address, thumbprint and the machine's name as the `console:` section of `host.yaml`, and restarts the host service, which then joins each service at its start, a service added to `services:` later included. A token used twice, past its time, made for one server, or missing a service the settings name is refused, naming why. `dbdatakit host list` and `dbdatakit host forget <id or machine>` list and forget the machines on the console. See docs/host-service.md, "Joining a console on another machine". What to do: nothing on a machine whose host runs the console; on a machine that ran a Gateway, a Runner or a Workspace with no console, run the new command once.
- **Changed: `pair` refuses in a container the host service started, naming `dbdatakit join`.** The host joins the services it starts; `pair` still joins a server installed as a Windows service of its own. What to do: run `dbdatakit join` on the machine in place of `pair` inside a container.
- **New: `host.yaml` takes `prefix`, the start of the names of the host's containers, volumes and networks (default `dbdatakit`).** With a `console:` section, each service also publishes the port the console calls it at (the Gateway 7822, the Runner 7840, the Workspace 7860), and a `publish` line that leaves it out stops the host, naming the line. What to do: nothing.
- **Changed: the console's join-token API (`POST /api/join-tokens`, the agent tool `join_token_create`) takes `services` for the product `host`, and `GET /api/join-tokens/choices` answers `machine`.** A machine's token comes back in `token`, and inside the command. What to do: nothing for a client that makes tokens for one server.
- **Changed: `pair --token -` asks for the token without echo when it runs at a terminal, and reads the first line piped in otherwise; `--token <token>` works as before.** The console still prints the command with the token in it, on the Add a server screen, in `setup invite`, its JSON and the API. What to do: nothing; give `--token -` to keep a token out of the shell history.
- **Changed (breaking): a command that takes a password, a passphrase or a secret value asks for it without echo at a terminal, and reads it from standard input when it is piped; `--stdin`, `--passphrase-stdin` and `--password-stdin` are gone.** This covers `secret set`, `secret protect`, `secret kerberos` and the passphrase of `secret export`, `import`, `key-backup` and `key-restore` in every program, `service install` with a `DOMAIN\user` account, and the host's `state password` (asked twice), `state logins --admin`, `state reset --admin` and `upgrade --admin`. `sudo dbdatakit secret set <name>` at a terminal is asked by the host and the answer is piped into the console's container. The Gateway's `service install` refuses `--password` and `--password-secret env:|file:`, and its `query run` refuses `--password` and asks for the password or token. Each removed option is refused with a message that names it. What to do: drop `--stdin`, `--passphrase-stdin` and `--password-stdin` from scripts, which keep piping the value; type the value when a command asks. See docs/install-hardening.md, "Passwords and secrets on the command line".

## `ui mcp` says how to connect an agent, and the semantic commands ask for their credential

- **Changed: `ui mcp` is refused with the way to connect an agent.** `dbdatakit-gateway ui mcp`, `dbdatabuild ui mcp` and `dbdatasync ui mcp` answer, with exit code 2, that no command line serves MCP and that the agent connects to the Gateway's MCP endpoint, `https://<gateway>/mcp`, with an access token of the identity home issued to an MCP client registered on the console's Agents page. What to do: remove a `ui mcp` entry from an agent's configuration, such as a project's `.mcp.json`, register an MCP client on the console's Agents page, issue it a token, and add the endpoint with `Authorization: Bearer <token>`. An administrator's or an author's agent connects to the console's endpoint, `https://<console>/mcp`, the same way.
- **Breaking: the semantic commands no longer read `DBDATAKIT_GATEWAY_PASSWORD` or `DBDATAKIT_GATEWAY_TOKEN`.** `dbdatakit-gateway semantic describe|query|explain|members` asks for the password with `--user`, and for a personal access token or an access token of the identity home without it; `dbdatabuild semantic describe|query|explain|members` asks for the token. At a terminal the prompt hides what is typed; piped standard input is read as the credential. While either variable is set, the command is refused with a message that names it, and nothing is sent. `DBGATEWAY_PASSWORD` is refused with no replacement. What to do: unset both variables; type the credential when asked, or pipe it from a password manager (`pass show gateway-token | dbdatakit-gateway semantic describe sales --address https://gateway.example.com:7821`). An agent asks a model through the Gateway's MCP tools (`semantic_model_query` and the others) instead.

## The host service can run in a VM of its own: `dbdatakit vm`

- **New: `dbdatakit vm create|start|stop|status|upgrade|rollback|run` keeps the host service in a VM on Linux with KVM and QEMU.** The VM boots Flatcar Container Linux or Fedora CoreOS from the vendor's published image, pinned by version and SHA-256, under a qcow2 overlay; a data disk of its own holds Docker's files, `/etc/dbdatakit` and the program, and a seed disk carries the host's release, its settings and the images to load. `dbdatakit vm upgrade` boots the next pinned release of the system with the same data disk, and `dbdatakit vm rollback` goes back. `dbdatakit vm run -- <words>` runs `dbdatakit <words>` in the VM over vsock. See docs/vm-keeper.md. What to do: nothing; a Linux machine with Docker or Podman keeps running the host service directly.
- **Changed: the host's program runs without the ICU library.** Its text is the invariant culture's on every machine. What to do: nothing.
- **New: on Windows, `dbdatakit vm` keeps the host service in a VM on Hyper-V.** The keeper boots Fedora CoreOS's Hyper-V image under a differencing VHDX with Secure Boot on, gives the VM a virtual TPM, an internal switch named `dbdatakit` behind Windows NAT (`10.78.70.0/24`) and the Ignition configuration in its key-value pairs, and reaches the host inside over a Hyper-V socket. Hyper-V starts the VM again when Windows boots. `dbdatakit vm status` prints the VM's address and its serial console's pipe. Run it as an administrator on a machine with the Hyper-V role. With `master_key: tpm` the host seals its master key to the VM's TPM: export it with `dbdatakit key export` before moving the VM to another machine. See docs/vm-keeper.md, "Hyper-V on Windows". What to do: nothing; the Windows services and wslc are unchanged.
- **Fixed: `dbdatakit channel listen` stops at SIGTERM.** It waited in a vsock accept that a close does not end, so a VM's shutdown waited for systemd to kill it, and the keeper's upgrade, rollback and stop could run past their grace. What to do: nothing.
- **Breaking: the VM keeper boots only Fedora CoreOS.** Flatcar Container Linux's pins are gone and `--os flatcar` is refused, because Flatcar's kernel has no Hyper-V sockets and the keeper runs one system on Linux and Windows. What to do: make a VM of Flatcar again with `dbdatakit vm create --os fedora-coreos`, after exporting its master key (`dbdatakit vm run --folder <dir> -- key export <file>`).
- **Fixed: `master_key: tpm` works under the host's systemd unit.** The unit gave the host a private `/dev` without the TPM, so `systemd-creds` failed with `Failed to open specified TCTI device file /dev/tpmrm0` and the host stopped. The unit now binds `/dev/tpmrm0` into that `/dev` and allows it, and no other device. What to do: on a machine with `master_key: tpm`, write the unit again (`sudo dbdatakit service unit > /etc/systemd/system/dbdatakit.service`, or rerun `install.sh --system`), then `sudo systemctl daemon-reload && sudo systemctl restart dbdatakit`.
- **Fixed: the services start on a machine that enforces SELinux.** The host mounts each service's host folder with `Z` and the relay folder with `z`, so on Fedora, Fedora CoreOS or Red Hat Enterprise Linux a service can write `/data`; elsewhere the platform ignores them. The host makes each service's container again at its first start after the upgrade, since the container's mount options changed. What to do: nothing.
- **Changed: under Hyper-V the keeper's channel runs over TCP on the keeper's network.** `dbdatakit vm run` and the Windows service reach the host in the VM at its address on port 7870, and the guest takes connections from `10.78.70.1` alone; Hyper-V sockets are no longer used, since Hyper-V nested in a VM did not turn the VM off after its guest shut down once they had been opened. What to do: a VM on Hyper-V made by an earlier release listens on a Hyper-V socket only, and its commands time out with this release: export its master key (`dbdatakit vm run -- key export <file>`) with the earlier release, then make the VM again with `dbdatakit vm create` and import the key.
- **Changed: `dbdatakit vm stop` turns a VM off only once its guest has shut down.** A guest that still runs after two minutes is left running and the command fails, naming `--force`, which turns it off as pulling its power would. `vm upgrade`, `vm rollback` and the Windows service never force it. What to do: add `--force` to a script that relied on the turn-off.

## The host service's Windows front

- **New: the services check the host's front header first.** Every service's listeners, and the Gateway's public listener, take the client's address from the header `X-DbDataKit-Front` when its signature checks with the service's key, and remove it otherwise; a client's own copy of the header never reaches a service's code. What to do: nothing. A reverse proxy of your own that sets a header of that name has it removed.
- **New: `host.yaml` takes a `front:` section, the names the host's front answers on in Windows with their certificates of the machine's store.** A name that is not a DNS name, a name given twice, or a certificate that is neither a thumbprint nor a subject (`CN=...`) stops the host naming the line. The host does not start the front yet. What to do: nothing.
- **Changed: a Gateway in a container of the host service with Windows sign-in on and no `identity.windows.kerberosAccount` takes the sign-in from the host's Windows front.** Before, it refused to start. A Windows sign-in that does not come through the front is refused with a page that says so. What to do: on Linux, name a Kerberos account as before (`docs/kerberos.md`, "Windows sign-in on Linux").

## The host service on Windows, in the VM keeper's VM

- **New: on Windows the host service runs the suite in the VM keeper's VM.** `host.yaml` (by default `C:\ProgramData\DbDataKit\host.yaml`) takes `platform: vm`, with only `folders`, `watch_seconds` and `front`; any other setting is the host in the VM's and stops the host naming its line. `dbdatakit service install` makes the VM from the options of `dbdatakit vm create` and registers the Windows service DbDataKit, which starts the VM with Windows, serves the front on the machine's addresses and shuts the VM down when it stops. What to do: nothing on Linux. On Windows, see `docs/host-service.md`, "On Windows, in the VM keeper's VM".
- **New: `dbdatakit logs <service> [--lines <n>]` prints the last lines of a service's output** (`state` for the state container). What to do: nothing.
- **New: `dbdatakit front show` prints the front's plan, which the host on Windows reads from the host in its VM** (format `host-front-plan`): each service, its ports and the keys of the front's header, never the service's own key. What to do: run the same release of the host on Windows and in the VM; another plan version stops the front naming both.
- **Changed: the front's firewall rules are made when the host starts the front, and `dbdatakit service uninstall` deletes them.** What to do: nothing.
- **New: `dbdatakit config show [<service>] [--json]` prints the host's report of the machine and its services**, the one the console's Restore page shows on its Bootstrap tab, read from `host.yaml` on the machine. What to do: nothing.
- **Changed: under systemd the host writes each entry to the journal with its level as the priority**, so `journalctl -u dbdatakit -p warning` lists the containers that stopped and were started again. The lines no longer start with `info:` or `warn:`. What to do: a filter of your own that matched those words matches the priority instead.
- **New: on Windows the service writes the host in the VM's journal into the Application event log**, each entry at its level, under the category `DbDataKit.Host.Vm`. What to do: nothing.
- **Fixed: the host's Windows service starts after Windows restarts.** It stopped for good at boot, when Hyper-V's management service had not answered yet. The service now depends on `vmms`, the keeper waits up to three minutes for Hyper-V, a host that fails to start ends the service with an error so Windows restarts it after 5, 15 and 60 seconds, and a VM that Windows started itself counts as started. What to do: run `dbdatakit service install` again on a machine that has the service, which keeps the VM and its data and registers the dependency.
- **Fixed: a Gateway in a container of the host service accepts `identity.windows.enabled: true` with no `kerberosAccount`.** The configuration check refused it on Linux, although the host's Windows front signs people in there. What to do: nothing; set `identity.windows.enabled: true` and restart the Gateway (`docs/host-service.md`, "Turn it on").

- **New: on Windows, `dbdatakit upgrade --release <zip> --release-file <file>... --load-images <archive>...` moves the host in the VM keeper's VM to a new release from its files on the machine, and `dbdatakit upgrade rollback` moves it back.** Run both with the service `DbDataKit` stopped. The VM starts on a new seed disk, whose seed service installs the program, loads the images and upgrades the services with a way back before the host starts; the VM needs no access to the releases address or a registry. `dbdatakit upgrade` was refused on Windows before. `dbdatakit status` on Windows names the host's release in its `vm` line. What to do: nothing for a new VM. A VM made by an earlier keeper is refused the upgrade with the steps to make it again (export the master key, move the VM's folder aside, `dbdatakit service install`, import the key).
- **Changed: the seed disk of the VM keeper carries a random id and an action after its version, and the guest applies each seed once, recording what it did in `/var/lib/dbdatakit/seed/`.** `dbdatakit seed show` in the VM prints it. `vm.json` gains `seed_script`. What to do: nothing; make a VM again to upgrade its host with `upgrade --release`.
- **New: a console on Windows behind the front names the front's certificate in its join commands.** The host on Windows tells the host in the VM the thumbprint of the certificate it serves for each name (`dbdatakit front served`, kept in `front-certificates.json`, format `host-front-certificates`); `config show` lists them as `front certificates`, and the host API's `config` answer has `machine.front`. `setup invite host` and the Add a server screen name the thumbprint of the front's certificate for the address given, and the console accepts a join pinned to it. What to do: make the join command again for a machine that failed to join a console on Windows on a thumbprint that did not match.
- **New: `DbDataHost/scripts/package.sh <version> [outdir] --release-trust <file>` builds a test package of the host whose program checks releases against another trust (release-trust/1) in place of `dist/release-trust.json`.** The suite's releases are built without it. What to do: nothing.
- **Changed: `dbdatakit vm create`, and `service install` and `upgrade --release` on Windows, check the host's release zip before the keeper writes anything, as `install.sh` does.** `--release-file` gives the release's `SHA256SUMS` and `release.sigstore.json`; the attestation must name the zip and every file given, and `SHA256SUMS` must list each with its hash. What to do: add `--release-file SHA256SUMS --release-file release.sigstore.json` (from the release's assets) to these commands.
- **Changed: a server's `pair` command made by a console on Windows behind the front names the front's certificate for the address given**, as the machine's join command does, and the console accepts a `pair` join pinned to it. What to do: make the command again for a server that failed to join a console on Windows on a thumbprint that did not match.
- **Changed: `dbdatakit vm run` exits with 1 and says `The channel closed during the command` when the connection to the VM fails while the command runs**, in place of an unhandled error. What to do: nothing.
- **New: the host service has a Windows release, installed with Scoop.** Each suite release carries `dbdatakit-v<version>-win-x64.zip` and a Scoop manifest: `scoop install -g https://github.com/DbDataSync/DbDataKit/releases/download/dbdatakit/dist/dbdatakit.json` from an elevated prompt puts `dbdatakit.exe` on the path with the release's Linux zip, `SHA256SUMS`, `release.sigstore.json` and `images.json` beside it. What to do: on a Windows machine, install it that way in place of building the program from the source; the package registers no service, and `dbdatakit service install` does.
- **Changed: `dbdatakit service install` on Windows takes the release beside the program when it is given no `--release`.** The release files beside the program go with it. What to do: nothing; `--release` and `--release-file` name a release of your own as before. A folder with more than one release zip beside the program is refused.
- **New: `scoop update -g dbdatakit` and `scoop uninstall -g dbdatakit` look after the Windows service.** Stop the service before an update (`Stop-Service DbDataKit`), since Scoop refuses to replace a program that runs; the update starts it again from the new version. An uninstall stops and removes the service and keeps the VM and its data. What to do: stop the service before `scoop update -g dbdatakit`.
- **New: `DbDataHost/scripts/package.sh <version> [outdir] --rid win-x64` packs the Windows program.** What to do: nothing.
- **New: `--trust-release-commit <commit>` on `dbdatakit service install`, `vm create` and `upgrade --release` on Windows, and `dbdatakit settings trust <commit>...` in the VM.** A snapshot of a branch installs on Windows as it does on Linux: the program accepts the release signed at that commit, and the host in the VM lists the commit in `trusted_release_commits`. What to do: nothing; give the option to install a snapshot of a branch.

## The host service's own image

- **New: each suite release pushes `dbdatakit-host`, the host service's image, and `images.json` names it as `host`.** One `docker run` of it with `container install` creates the host's own container from `host.yaml` (docs/host-service.md, "The host in its own image"). Installs and the keeper's VM still run the host from its zip under its unit. What to do: nothing.
- **New: `dbdatakit container install`, `container wrapper`, `container handover`, `container health` and `container platform`, and `journal --since <time>` and `--no-follow`.** The `container` commands run the host from its image; `journal` takes the two options on every Linux machine. What to do: nothing.
- **New: `host.yaml` takes an optional `channel` section (`listen: vsock`, or `listen: tcp` with `from`)**, which has the host in its own container listen on the keeper's channel in the keeper's VM. What to do: nothing; a file without it loads as before.
- **Changed: a host that starts again while the services run serves each service's endpoint before it asks the service for its instance id.** Before, the question waited a minute for the endpoint and failed, and the host joined the Gateway and the Runner again and restarted them; a restart of the host took over two minutes. What to do: nothing.
- **Changed: the host service runs only in its own container, on every Linux machine and in the keeper's VM.** `install.sh --system` on Linux pulls the release's host image (`images.json` names it as `host`, under the attestation), writes `/usr/local/bin/dbdatakit`, the machine's command that runs the host's commands in its container, and starts the host's container with the platform's restart policy (`unless-stopped` on Docker, `always` on rootful Podman, where the install enables `podman-restart.service`). It writes no systemd unit and no program in `/opt/dbdatakit`, and keeps the release's files in `/etc/dbdatakit/releases/<version>`. The install needs Docker or rootful Podman. A release's `images.json` without `host` is refused. `--systemd-dir`, `dbdatakit service unit` and `dbdatakit channel` are gone (plain unknown commands); `dbdatakit release check` takes the release's folder; `dbdatakit status` prints the host's image. What to do: on a machine installed before, stop and disable `dbdatakit.service`, remove `/etc/systemd/system/dbdatakit.service` and `/opt/dbdatakit`, then run the install again; the services, `host.yaml` and the state are kept.
- **Changed: every upgrade moves the host image too, by a handover, and the way back returns it.** `dbdatakit upgrade --images`, an upgrade from the console and `dbdatakit upgrade --release` on Windows stop the services, keep the way back, write the release's images into `host.yaml` and hand over to the release's host image, which starts the services; `upgrade rollback` hands back to the host image of before. The host no longer needs to be stopped for `dbdatakit upgrade` or `upgrade rollback`. What to do: run the install of a release, then the `dbdatakit upgrade` line it prints.
- **Changed: the keeper's VM runs the host from its image; its seed carries images and settings only.** Ignition writes no `dbdatakit.service` and no `dbdatakit-channel.service`; the host in its container serves the keeper's channel. `vm create`, `service install` and `upgrade --release` on Windows need `--release-file images.json` naming the host image, and `--load-images` carries that image unless the VM can pull it. The host applies a newer seed's release at its start, and the rollback runs in one boot. The seed's record moved to `/etc/dbdatakit/seed`. What to do: make a VM made by an earlier keeper again (export the master key, move the VM's folder aside, make the VM, import the key); an upgrade of such a VM is refused, naming its seed script's generation.

## Removed commands, options, settings and names answer as unknown ones

Each item below used to get a message of its own naming what replaced it. It now gets the answer any unknown command, option, setting, route or name gets. What to do, for each: use what the earlier message named, listed here.

- **Changed: `service` (`install`, `uninstall`, `start`, `stop`, `unit`) of `dbdatakit-console`, `dbdatakit-gateway`, `dbdatakit-runner` and `dbdatakit-workspace` is an unknown command.** What to do: install the services with the host service (`dbdatakit`, `docs/install.md`).
- **Changed: `dbdatakit-console setup single-server` is an unknown command.** What to do: install with the host service (`docs/install.md`).
- **Changed: `ui mcp` of `dbdatakit-gateway`, `dbdatabuild` and `dbdatasync` is an unknown command (`'ui' is not a command`).** What to do: connect an agent to the console's or the Gateway's MCP endpoint with its client's token (`docs/agent-tools.md`).
- **Changed: `dist/install.ps1 -InstallService` and `-AnnounceUrl` are unknown parameters, and `dist/install.sh --announce-url`, `--bundle-token-file` and `--sandbox-gvisor` unknown options.** What to do: leave them out; the host service installs and joins the services.
- **Changed: a server that announces itself as `dbdataproxy` is answered as a product the console does not manage, and the Gateway no longer looks for DbDataProxy's settings, data folder, `config/proxy` folder or `extensions.proxy` at its start.** What to do: upgrade such a server to `dbdatakit-gateway`; move DbDataProxy's data folder to the Gateway's and rename the `Proxy` settings section `Gateway`.
- **Changed: a `runner:` section in the console's `settings.yaml`, from the Runner the console once ran inside itself, no longer stops the start: the console ignores it, as it ignores any section it does not read.** What to do: remove the section; the retention and backup settings are `state.housekeeping`.
- **Changed: the Gateway's `server.yaml` keys of earlier releases (the old key of the `state` section, `users`, `windows_accounts`, the retired listeners, a top-level `listen`, the retired host settings and `identity.enabled`) are unknown keys, and `gateway/users.yaml` is not read.** What to do: remove them; people sign in through the identity home, and the identity home is on in every Gateway that serves https.
- **Changed: the Gateway no longer looks for the signing-key secret of earlier releases, refuses a configuration folder holding a `.git` folder, or warns about files an earlier release left in it.** What to do: nothing.
- **Changed: the Gateway's management calls under `/api/v1/users/` answer 404, as any call it does not have.** What to do: manage people in the identity home.
- **Changed: the Workspace's routes that sent a build, ran its tasks, tested a sync script, read a Gateway's catalog or kept publisher keys answer 404, as any route it does not have, and the console relays no `.../script-test` call.** What to do: use the console's calls for them; a sync script is tested on a Runner.
- **Changed: an environment variable of an earlier release (a product-prefixed name such as `DBGATEWAY_...`, `DbDataSync__...` or `DBDATAKIT_GATEWAY_TOKEN`) no longer stops a program's start.** It is not read either. What to do: set the suite's `DBDATAKIT_...` names (`docs/install.md`).
- **Changed: a console MCP token of the earlier kind (`ddka_...`) gets the answer any token that is not a client's token gets.** What to do: give the agent a token the identity home issued to its MCP client.
- **Changed: `dbdatakit-runner server run --group` and `--channels`, and `--group` of `outbound`, `group-key`, `label` and `lineage`, are unknown options.** What to do: set `group` and `channels` in the Runner's `server.yaml` and `runner.yaml`.
- **Changed: `dbdatakit-runner package require-sandbox-run` is an unknown verb.** What to do: run `package require-trial-run`.
- **Changed: `DBDATAKIT_GATEWAY_PASSWORD` and `DBDATAKIT_GATEWAY_TOKEN` no longer stop the semantic commands; they are not read.** What to do: give the access token as the semantic commands' README says.
- **Changed: `dbdatabuild project publish --runner-schedules` and the semantic commands' `--gateway`, `--flight-port` and `--server-dir` are unknown options.** What to do: leave `--runner-schedules` out (the Runner always schedules the plans); give the Gateway with `--address`.
- **Changed: Sync's settings of earlier releases (`Auth:Passkeys`, `Windows`, `Network`, `App:AlternateUrls` in `server.yaml`) and the settings file or the per-user folder an earlier release used are no longer checked at the start.** What to do: remove those settings; a folder from before is named with `--repo` or `DBDATAKIT_DATA_SYNC`.
- **Changed: in `agent-policy.yml`, a `data-rules` mapping is refused as not being a list, and `mcp-client` in a rule's `match` is an unknown key.** What to do: write `data-rules` as a list of rules, and match an outside agent with `model-provider` or `agent: outside`.
- **Changed: `services.<name>.outbound` in the host service's `host.yaml` is refused as a setting the host does not have.** What to do: set the list in the service's own `runner.yaml` or `workspace.yaml`, on its page in the console.
- **Changed: the Sync engine's message when it is started without `--runner` names the Runner only.** What to do: nothing.

## Secrets in a vault

- **New: a connection's secret can be read from a vault: `vault:<connection>/<path>[@<version>][#<field>]` ([docs/vaults.md](vaults.md)).** The vault is a connection of kind `openbao`, `hashicorp-vault` or `azure-key-vault`, kept on the console's Connections page (a form for each kind; the console itself reads no value from a vault and does not sign in to one) or, on a Runner, a Gateway or a model folder of the Store, in the `vaults/` folder of its directory. A Runner also reads the vault connections the console sends it; the console sends a vault connection before a connection that reads from it. A value read is kept in the reading service's memory for the connection's `vault.cache` time (`5m` by default, `off` for none) and never written to disk. No vault connection keeps a secret: a service signs in to OpenBao and HashiCorp Vault with its own suite certificate (and reaches an OpenBao node only when the node's certificate is a vault node's of the connection's `zone`), and to Azure Key Vault with the managed identity of the Azure machine it runs on; a vault token, AppRole or client secret is refused. A Gateway and a Runner keep the last value of each secret in their own store for 24 hours, so they run through an outage of the vault, and report each vault link in Monitoring; a service whose trust policy is past its staleness ceiling reads no secret. What to do: nothing; to use a vault, add a vault connection and write its references where the secrets were.
- **New: the host service runs a zone's OpenBao node ([docs/host-service.md](host-service.md#the-vault-node)).** A `vault:` section in the settings file names the release's OpenBao image, the zone, the node's name, its address and the zone's other nodes. The node's container publishes ports 8200 and 8201, keeps its Raft files in its volume, and gets its seal key and certificate from the host through standard input into an in-memory folder, so it unseals itself after a restart with no person and no key on a disk. A release's `images.json` names the image as `vault` (`ghcr.io/<owner>/dbdatakit-vault`, OpenBao's own image under the Mozilla Public License 2.0). What to do: nothing; a machine without the section runs no node.
- **New: each zone of the trust policy names its vault ([docs/vaults.md](vaults.md#a-zones-vault)).** A zone's `vault:` section names its `provider` (`openbao`, the default, or your own `hashicorp-vault` or `azure-key-vault`) and, for OpenBao, the machines of its `nodes`, with one, three or five voters. A zone without it has one OpenBao node on the console's machine. The Trust policy screen lists each zone with its vault and nodes, and an agent reads the same with `zone_list`. A new node or another provider counts as widening the policy. On the gateway network, the Runner's outbound list given to the host names port 8200 of its zone's nodes. What to do: a policy whose zones name no `vault:` and that has two or more zones is refused when it is next saved, since two zones cannot both keep their node on the console's machine; give each zone but one its `vault:` section.

## A Runner task reads a source through the ODBC proxy

- **New: a database connection of engine `odbc` takes an `odbc_proxy:` section** (`address`, `certificate`, `source`), and a Runner task reads it through the ODBC proxy as it reads any database, with the proxy's address checked against the outbound list. The connection is read-only (`access: readonly` is required), and its own `address`, `connection_string`, `auth`, `read_login` and `write_login` are refused beside the section, naming the connection and the key. What to do: nothing for a connection without the section. A Runner host that does not give its connector runtime a certificate and credential for the proxy refuses the connection with the code `odbc-proxy-no-credential`.
- **Changed: Sync, Build, the Store and the Gateway refuse a connection that has `odbc_proxy:`**, naming the file and the section. They read their sources with their own drivers, and do not read from or write to a proxy source. What to do: keep such a connection where a Runner reads it.

## A Gateway's Analysis Services source can be read through the ODBC proxy

- **New: a source of the ODBC proxy whose engine is `ssas` is an Analysis Services (Tabular) database the proxy reads with ADOMD.NET, and a model's Analysis Services connection that reads `proxy=https://host:port;certificate=sha256:...;source=name` is read through it.** The proxy runs DAX, MDX and DMV queries and answers an XMLA or TMSL command with the rule `not-a-query`; it refuses a source whose account may process or change the database with the rule `read-only`. What to do: nothing for a model with an ADOMD.NET connection string. A Gateway host that gives its loader no certificate and credential for the proxy cannot read such a connection.

## The console refuses a section of `settings.yaml` it does not read

- **Changed: a section of the console's `settings.yaml` that the console does not read stops its start at the folder step, naming the file, the line and the section** (`settings.yaml, line 4: 'sesion' is not a section of the console's settings. Did you mean 'session'? The sections are listen, state, setup, session, delivery, quality, upgrade, telemetry, startup.`). A `runner:` section left from the Runner the console once ran inside itself is refused the same way, where the entry above says it is ignored. What to do: remove the section or correct its name (`docs/configuration.md`, "The console's settings file"); the retention and backup settings of the console's own state are `state.housekeeping`.

## The suite's own certificate authority

- **Changed: a join pins the suite's root, at the console's listener for trusted suite peers.** The console makes the suite's authority at its first start (a root, an issuing key and a policy key) and issues every server and machine that joins a certificate of its own (`dbdatakit:<kind>:<group>:<instance>`, 30 days, renewed at two thirds of its life). The join commands name the console's new listener for peers, port 7802 (`--peers-listen`), and `--suite-root sha256:...` in place of `--console-thumbprint`; `join-request.yaml` is `join-request/2`, with `suite_root:` in place of `console_thumbprint:`, and a `join-request/1` file is refused naming both schemas. `host.yaml`'s `console:` section names `suite_root:`; a section that still has `thumbprint:` stops the host, naming the line. The host publishes the console's 7800 and 7802 by default, and the Windows front passes 7802 through unopened. The console no longer names the front's certificate in its join commands: `dbdatakit front served`, `front-certificates.json` and the `front certificates` line of `config show` are gone, and `front served` answers as an unknown word of `front`. What to do: make the join command again for a server or machine that has not joined yet; open port 7802 to the console wherever servers on other machines reach it; then export the root with `dbdatakit-console trust export-root <file>` and keep the file and its passphrase off the console's machine.
- **New: `trust-policy.yaml` in the console's configuration repository (`trust-policy/1`) says what each trusted suite peer may do on another**, and the console publishes it to every peer, signed, as `published-policy/1`, every hour and at once when it changes, with the revocation list and the list of issued certificates. A peer whose copy is older than `stale_days` (7 by default, at most 30) refuses secret reads, source reads and calls from peers until it has a newer one. Forgetting an instance or a machine revokes its certificates. `dbdatakit-console trust status`, `trust export-root`, `trust replace-keys` and `trust confirm-restore` manage the authority. See docs/suite-trust.md. What to do: nothing until you write rules; the calls between peers still use their own schemes until they move to the suite's certificates.
- **Changed: the signer holds the suite's keys and issues and signs by its own rules; the console asks it.** The signer runs in the console's process and keeps its keys in the console's secret store under the same names, and its records in `signer/signer-records.json` in the console's volume (`signer-records/1`). It issues a server's or a machine's certificate only for a join token the console recorded with it when it made the token, with the join signed by that token over the suite's root, and marks the token spent. It renews only a certificate it issued and did not revoke, and signs a policy only from a `trust-policy.yaml` that reads. At its first start with the signer, the console hands it the certificates it issued and the policy's number, once. `trust status` says where the signer runs. What to do: nothing; a join token made before the upgrade is refused by the signer, so make the join command again for a server or machine that has not joined yet.
- **New: link health.** Each trusted suite peer records the links it depends on (the console's policy and renewal so far): the last success, the last failure and its reason, and the deadline after which it stops doing something. Each server answers `GET /api/v1/links`, and the console's Monitoring lists a link that has failed for an hour as a warning and one within a day of its deadline as an error; the viewer role sees the reason class without the failure's text. What to do: nothing.

## Calls between the suite's services use their suite certificates

- **Changed: every call between trusted suite peers presents the caller's suite certificate, and the trust policy decides it; the pairing codes, the trust lists, the announcements and the bundle are gone.** The console calls each server with its suite certificate and its token for the person; a Runner, a Gateway, the Workspace and a host call each other and the console with their own certificate and no token, in the areas the server names, under a `call` rule of `trust-policy.yaml`. A refused certificate is answered 401, a call the policy does not allow 403 naming the rule. These are answered as unknown commands (exit code 2): `server pair|clients|unpair` of the Gateway, the Runner and the Workspace; the console's `instance add|pending|confirm|reject|rotate-key` and `bundle init|show`; the Runner's `gateway add|list|remove`; `dbdatastore gateway add|list|remove` and `model publish|unpublish`; `group-key take --code`; the console's agent tools `server_pending_list`, `server_confirm`, `server_reject` and `server_pair` are gone. `instances.yaml` lists each server by its `kind` and `group`, the console's per-server trust list and its rollover are gone, and the host no longer signs its requests to the console: it calls with its suite certificate. `bundle/1` is removed. What to do: join each server with the command the console prints (Servers, Add a server) if it was paired by a code; link each Runner group with the Gateway groups it tells about changed data (the Link action on the Servers page, or the tool `server_link`), which writes the Runner group's `gateways` and the policy's `call` rule (`areas: [data, lineage]`); take the removed commands out of scripts.
- **Changed: the ODBC proxy's protocol is version 2: the caller's suite certificate is its credential, and the policy's `read_source` rules decide which source it reads.** The signed grant and the header `x-odbc-proxy-grant` are gone; a caller with no certificate is refused with the rule `no-certificate`, and one the policy does not let read the source with `not-allowed`, naming the source and the caller's group. A Runner task's connection reads its proxy with the Runner's certificate (a Runner that has not joined refuses it with the code `odbc-proxy-no-certificate`), and a Gateway's Analysis Services executor with the Gateway's. The `odbc_proxy:` section of a connection names the proxy's `group:` in place of `certificate:`, and a model's proxy connection reads `proxy=https://host:port;group=<group>;source=<name>`; a file or connection that still names a certificate is refused, saying to name the group. A proxy whose join token names no group joins the group `windows`. What to do: replace `certificate:` with `group: windows` (or the proxy's group) in each `odbc_proxy:` section and model connection, and write a `read_source` rule for each Runner or Gateway group that reads a source (`docs/odbc-proxy.md`, "Who may read a source").
- **Changed: a Runner tells the Gateways its `runner.yaml` lists under `gateways` (`gateway/<group> https://<address>`) about changed data, and reads their lineage, with its suite certificate.** The Runner's pairing file is gone. What to do: link the Runner group with its Gateway groups on the console (above).
- **Changed: a Gateway's data source or definitions can be handed to any client id the console's tokens name, and `GET /api/v1/settings/handovers` also answers `owners`, the current owners of its definitions; `GET /api/v1/clients` is gone.** A Gateway that holds no console key from the policy answers 404 for a client. The console's hand-over reads its list of Workspace owners from `owners`. What to do: nothing.
- **Changed: a server renews the certificate of its people-facing listener itself; the console's certificate routes for it (renew, next, switch) are gone.** `GET /api/v1/certificate` answers `mode: suite` with the certificate's suite name (`peer`) on a server that holds a suite certificate. What to do: nothing.

## A Workspace builds apps only with the pinned Bun its image carries

- **Breaking: the Workspace's setting `apps.allowedBunSha256` is gone, and a `server.yaml` that still has it stops the Workspace's start.** The message names the file, the line and the setting, for example `server.yaml, line 3: apps.allowedBunSha256 is no longer a setting: a build runs only the pinned Bun that the Workspace's image carries beside the program, so no other Bun can be allowed. Delete the line.` An app build runs only the Bun that `bun.pin` names, which the Workspace's image carries in `bun/` beside the program. What to do: delete `allowedBunSha256` from the `apps:` section of the Workspace's `server.yaml` before upgrading.
- **Breaking: no app build uses a `bun` found on the `PATH`.** The Workspace and `dbdatakit-gateway apps build` find Bun in `apps.bun` or `--bun`, in `DBDATAKIT_BUN`, in `bun/` beside the program, or in `.bun/<platform>/` of a checkout, where `scripts/fetch-bun.sh` puts it. What to do: in a checkout, run `scripts/fetch-bun.sh` once; elsewhere, name the Bun with `--bun` or `DBDATAKIT_BUN`.
- **Changed: a build's record no longer has `bun.found_by`, `bun.pinned` or `bun.allowed_by`, and `GET /api/v1/app-build` no longer answers `bun.pinned` or `bun.allowed_by_setting`.** The first note of a build no longer ends with how the Bun was found. The Builds tab drops its line about an allowed Bun. What to do: nothing, unless a script reads those fields.

## The runtime packages carry programs of their own

- **Breaking: each runtime package carries a program of its own, started with no arguments: `dbdatabuild-runtime`, `dbdatasync-runtime` and `dbdatastore-runtime`.** The Runner names the task in the program's environment, as it does for its task host. `dbdatabuild --runner-task` and `dbdatastore --runner` are gone, and the Build runtime package no longer carries the `dbdatabuild` command line. A runtime package published before this release starts its program with `--runner-task` or `--runner`, and the Runner refuses to install it, saying to publish it again. What to do: publish the three runtime packages again from this release (`scripts/publish-runtime.sh` of each product) and install them on each Runner; a script that ran `files/bin/dbdatabuild` from the Build runtime package publishes the command line separately (`DbDataBuild/scripts/publish.sh`).

## The Workspace builds integrations in its own process

- **Changed: the Workspace checks and builds an integration project in its own process, with no `dbdatakit-runner`, no `dotnet` and no .NET SDK, and runs none of the integration's code.** A compiled project is built from its `.csproj` and `.cs` files without MSBuild; a project file that needs MSBuild (a `Target`, an `Import`, a `Condition`, a project reference, a `Directory.Build.props`, and the others in `docs/integrations.md`, "A compiled project") is refused with `DBD-INT-PROJECT`, naming the element and its line. What to do: move such settings into the project file, or build the package where the .NET SDK is and publish it from the Runner's Packages screen.
- **Changed: a Workspace build of an integration no longer runs its tests.** The build's result and the integration panel say that the tests run only in the Workspace's sandbox, which is not built yet; the panel's **Run the tests** button is now **Build the package**. What to do: nothing.
- **Changed: every NuGet restore of the Workspace goes through its outbound list, as the operation `nuget.restore`.** This covers an integration's packages and a Sync draft's libraries and drivers (install, sync and the build's restore), which before connected to nuget.org outside the list. On a Workspace with an outbound list, a package source that is not listed is refused before anything connects and audited. What to do: add `https://api.nuget.org` to the Workspace's outbound list if it has one and its projects restore packages.
- **Removed: the Workspace's settings `RunnerExecutable` and `DotnetExecutable`.** What to do: nothing; they were set only by tests.
- **Changed: `dbdatakit-runner package build` and `package test` answer a compiled project by saying the Workspace builds it, whether or not the .NET SDK is installed.** A package with native libraries is refused at build (`DBD-INT-NATIVE`) in a csx and a compiled project alike. What to do: build a project that needs native libraries or MSBuild with `dotnet publish` where the .NET SDK is, and publish its package folder from the Runner's Packages screen.

## A connection names its ODBC proxy by the name the console lists it under

- **Breaking: the `odbc_proxy:` section of a connection names the joined proxy and the source (`proxy: winsrv01`, `source: sales`); `address`, `group` and `certificate` are refused.** A Runner finds the proxy's address, group and instance in the trust policy the console publishes, which now lists every joined proxy, and takes only that proxy's suite certificate. A file that still has `address`, `group` or `certificate` in the section is refused, naming the file and the key. A name that no joined proxy has, or that two have, is refused with the code `odbc-proxy-unknown`, naming the joined proxies. What to do: in each `odbc_proxy:` section, replace `address:` and `group:` with `proxy:` and the name on the console's Servers page (`docs/odbc-proxy.md`, "Reading through the proxy"). A Gateway's model connection still names the proxy's address and group.
- **Changed: the 32-bit ODBC proxy joins the console under the machine's name with `-x32` (`winsrv01-x32`), and the proxy's join tells the console its Flight listener.** The console keeps the listener's address in `instances.yaml` (`flight:`) and publishes it with the policy (`proxies` in `published-policy/1`). What to do: join each ODBC proxy again with a new command from the console's Add a server page, so the console learns its Flight listener; a proxy joined before is not in the list, and a connection that names it is refused. After moving a proxy's Flight listener, join it again.

## The state library has only the module form

- **Breaking, for code that builds on the shared libraries: `StateSchema`, `IdentitySchema`, `NotificationSchema`, `OneTimeSchema`, `OneTimeValues`, the older `NotificationStore`, and the Scheduling `WorkQueueStore`, `WorkQueueSchema`, `RunLockStore`, `JobStateStore` and `JobPauseStore` are gone, with the `StateOpener.Open` overload that took a `StateSchema` and the refusals `SnapshotRefusal.Unsupported` and `SnapshotImportRefusal.Unsupported`.** Every service already opened its state from modules, so nothing changes for a service or its database: a database the older structure made is still refused when it is opened, naming the database. What to do: in code of your own, open the state with modules (`StateOpener.Open(settings, path, modules)`) and use the module stores: `IdentityOneTimeValues`, `NotificationFeedStore`, `ModuleWorkQueueStore`, `ModuleRunLockStore`, `ModuleJobStateStore` and `ModuleJobPauseStore`.

## An integration's tests run on the Workspace, in its sandbox

- **New: Run the tests on a Workspace integration project.** The integration panel's **Run the tests**, the route `POST /api/v1/projects/{project}/workspaces/{workspace}/tests` and the agent tool `test_run_on_workspace` run the draft's tests in a container of the sandbox launcher, with no network and no file of the server, and answer with each test's outcome and how the tests ran. A test binds the job's slots to connection fakes with `TestConnections` (a `FakeFileShare`, a DuckDB database or recorded HTTP), through the same checks as on a Runner. When no sandbox answers, `sandbox.missing: refuse` runs nothing and names the setting, and `allow` runs the tests as a child process of the server, labelled Unsandboxed (allowed), with `integration.test.unsandboxed` in the management audit. A build still runs none of the tests; its result's `tests` line now says so. What to do: install the sandbox launcher beside the Workspace (`docs/sandbox.md`), or set `sandbox.missing: allow` to run the tests without it.

## A Sync script's Test runs in the Workspace's sandbox

- **Changed: Test on the Scripts tab of a Workspace sync project runs the script in the Workspace's sandbox, not on a Runner.** The Workspace
  fetches the script's packages through its outbound list, and the test host compiles the script and runs it against generated input in a
  container of the sandbox launcher, with no network and no connection. No build, stage or Runner is involved, so the Runner and channel fields are
  gone from the tab. The same test is the route `POST /api/v1/projects/{project}/workspaces/{id}/scripts/{name}/test` (body `{"rows": 3}`) and the
  agent tool `script_test_on_workspace`, for an author in the project. When no sandbox answers, `sandbox.missing: refuse` runs nothing and names
  the setting, and `allow` runs it as a child process of the server, labelled Unsandboxed (allowed), with `sync.script.test.unsandboxed` in the
  management audit. What to do: install the sandbox launcher beside the Workspace (`docs/sandbox.md`), or set `sandbox.missing: allow`.
- **Removed: the replication set's Runner task `script-test`.** A package built from now on has no such task, and a replication may now be named
  `script-test`. The Sync runtime of this release has no job for it, so a version built earlier lists a task that no longer runs: build and publish the set again to drop it.
- **Changed, for those who build from source: Sync's scripting library is `Shared/src/DbDataKit.Sync.Scripting`** (it was
  `DbDataSync/src/DbDataSync.Scripting`), with its tests in `Shared/tests/DbDataKit.Sync.Scripting.Tests`; its namespace is
  `DbDataKit.Sync.Scripting`. `BuiltInDriverLibraries` moved to `DbDataKit.Sync.Packaging`.

## A failure names an id, and an administrator reads its detail

- **New: every failure a service tells a person about ends with `(failure <id>)`, and an administrator of that service reads the failure's detail by the id.** The detail holds the exception chain with its stacks, the engine's own message and code, and what failed, redacted. On the console, an administrator sees **Show the detail** under every error that names an id, on a failed run on a Runner's Runs page, and on each line of **Recent failures** on a Gateway's Activity page; anyone else sees the id to give an administrator. Each service has the operation `failure show` (`GET /api/v1/failures/{id}`, the MCP tool `failure_show`), for administrators only. The Runner keeps a run's failure details in its state database with the run (its `runs` module moves to version 5 at the Runner's start); the Gateway, the console and the Workspace keep the newest 1,000 in memory. A Sync set's and a Build project's preflight findings name the id. What to do: nothing. To read why a run failed, open the run as an administrator of the Runner, or ask `failure show` with the id the run names ([docs/error-handling.md](error-handling.md#who-reads-a-failures-detail)).
- **Changed: a task's failure that is not a database's, the network's or a file's keeps its own words for everyone.** A run that fails with an author's exception shows `InvalidOperationException: the input has no rows (failure <id>)`; a refusal the task wrote shows its own message. A driver's, the network's or a file's failure shows the classified words, such as `The statement was not accepted by the server. [db 42703] (failure <id>)`. What to do: nothing; a script that matched a run's exact failure text matches the words before ` (failure `.
- **Removed: the Gateway's setting `LogDriverErrors`, and the driver's text in the Gateway's log.** The Gateway's log line for a failed query names the kind, the code and the failure's id; the driver's text is in the failure's detail. A `server.yaml` that still sets `LogDriverErrors` fails the Gateway's start naming the key. What to do: delete the key; read a failure's driver text with `failure show` or on the Activity page.
- **Removed: the `includeRawFailures` argument of the connection providers and `ConnectionFailure.Raw`.** A provider keeps the driver's exception as the failure's inner exception; the service that catches it keeps the detail. What to do: code that built a provider with `includeRawFailures` drops the argument and reads the detail of the failure by its id.

## Integrations compile with C# 14

- **Changed: the Workspace's integration build, `dbdatakit-runner package build` and Sync's scripts compile with Roslyn 5.13 and C# 14, the language of .NET 10 (they used Roslyn 4.14 and C# 13).** A job can use C# 14's extension blocks and the `field` keyword. The `DbDataKit.Jobs` package's analyzer (`DBKR001`, `DBKR002`) is built for the compiler of the .NET 10 SDK, so an editor or a `dotnet build` with an SDK older than .NET 10 skips it with the warning CS9057. What to do: nothing; build a project that references `DbDataKit.Jobs` with the .NET 10 SDK.

## Integrations carry native libraries

- **New: an integration whose NuGet packages bring native libraries builds in the Workspace and with `dbdatakit-runner package build`, for one platform.** The build takes each package's native files for the platform of the Runners (the Workspace's machine's, or the one `runner_platform` names in the Workspace's `server.yaml`) and puts them in `files/bin/` beside the assemblies, where the task host finds them. It refused such packages before (`DBD-INT-NATIVE`); it now refuses only two packages that bring a native of one name, a native named like an assembly, and natives for a platform no Runner runs on. What to do: nothing. An integration you built with `dotnet publish` because of a native library can now be built in the Workspace.
- **Changed: `package/1` takes `platform:` on any package, not only a runtime package.** The build writes `platform: linux-x64` (or `win-x64`) into the `package.yaml` of a package that carries native libraries, and a Runner of another platform fails the version at staging: "'orders' 4 is built for win-x64; this Runner is linux-x64. Build it on a Workspace set to linux-x64." A package that names a runtime (`launch.runtime`) still has no `platform:`. What to do: nothing; a package without native libraries is unchanged.
- **New: an integration's tests load its packages' native libraries.** **Run tests** builds the test run's package for the platform the tests run on (`linux-x64` in the sandbox, the Workspace's machine otherwise), not for the Runners' platform, and the test host loads the native files beside the package's assemblies. A test that called a package's native library failed before when the Runners' platform was another. What to do: nothing.
- **Changed: a Workspace on an arm64 machine makes a Sync project's package for its own platform, `linux-arm64`, and says that the platform is not one a driver-libraries part is built for.** It made the package for `linux-x64` before. What to do: on such a Workspace, set `runner_platform: linux-x64` (the Runners' platform) in its `server.yaml` and restart it.
- **New: an integration project can name the dependencies it downloads beside its NuGet packages in `downloaded-dependencies.yaml`.** Each downloaded dependency is an archive (a `.zip` or `.tar.gz` file) from an https address with its SHA-256, or a file of the project; the build checks the hash, keeps the archive once in its cache, unpacks it, and copies the files of its `source_path` into the package's `target_path` (`bin/` beside the assemblies unless it says otherwise; docs/integrations.md, "Downloaded dependencies"). An archive whose hash differs, an entry that leaves its folder and an archive over 1 GiB fail the build with a finding at the dependency's line. The Workspace's integration panel edits the file as a form or as YAML. What to do: on a Workspace with an outbound list, add the hosts the archives come from to the Workspace's outbound list; the Workspace downloads them as the operation `dependency.download`.
- **Changed: a task launched as an assembly starts with the folder of its launch assembly (`bin/` for an integration) first in `LD_LIBRARY_PATH` (`PATH` on Windows), in the sandbox and outside it, and so does the Workspace's test host.** A native library of the package finds the libraries it needs among the package's files before the system's. A package that carries its own copy of a system library now uses that copy for the whole task. What to do: nothing, unless a package carries a system library it should not use; remove that file from the package.
- **New: a downloaded dependency may be a `.tar`, `.tar.xz`, `.tar.zst` or `.deb` file, besides a `.zip` or `.tar.gz` file.** The build tells the kind by the file's first bytes, not its name. Of a `.deb` (a Debian package) it unpacks only the package's files, its `data.tar`; it runs none of the package's scripts and reads none of its dependencies, so a project names each package a library needs. Every kind is unpacked with the same checks and limits (docs/integrations.md, "Downloaded dependencies"). The updater reads the same kinds for a release's archive. What to do: nothing; a dependency from an address still needs its `sha256`.
- **Changed: the updater takes a release archive whose link names a file of the archive, and writes the link as a copy of that file; each file keeps the permission bits the archive gives it.** A program keeps its execute bit. The set-user and set-group bits and write for the group and others are dropped, and the owner can always read and write a file. A link to a file outside the archive, to a folder or to a file the archive lacks is still refused as `UnsafeArchive`. What to do: nothing.
- **Changed: `dbdata-update manifest create` tells each artifact's kind by its first bytes, and knows the names of every archive the updater unpacks.** A tar file with no compression or compressed with gzip, xz or zstd is a `tarball` whatever its name, a zip file is a `zip`, and a file whose bytes are no archive gets the kind of its name: `.tar`, `.tar.gz`, `.tgz`, `.tar.xz`, `.txz`, `.tar.zst` and `.tzst` are `tarball`, `.deb` is `deb`, `.zip` is `zip`. A `.nupkg` and an `.mcpb` file keep their own kinds, and an `ar` file is `deb` only when it is named `.deb`. The updater still installs from a `service-zip`, `zip` or `tarball` artifact. What to do: nothing; a release whose archives are `.tar.xz` or `.tar.zst` files can now be installed by the updater.
- **Changed: the Gateway's install of the export component, the package cache of scripts and Sync libraries, and the DuckDB engine's install unpack their archives with the checks a downloaded dependency gets.** A link in the archive becomes a copy of the file it names, and a link that leaves the archive and a device are refused: in the whole archive for the export component, and only in the entries they take for the package cache (a package's packaging files are skipped) and the DuckDB engine (its one library). An archive stops at a size limit counted as it unpacks: 4 GiB for the export component, 2 GiB for a NuGet package, 1 GiB for the DuckDB engine's archive. A file of the export component keeps the permission bits its zip file gives it, less write for the group and others. A refused archive is reported as before: `export install` says nothing was installed, a package fails its resolve with a message naming the entry, and the engine's install names the archive. What to do: nothing.
- **Changed: a downloaded dependency with a `source_path` unpacks and checks only the entries in that folder.** An entry elsewhere in the archive is counted towards the limit of entries and not written, so a Debian package whose documentation links to a file of another package (Ubuntu's `libfontconfig1` links its changelog to `fontconfig-config`'s) no longer stops the build. A link in the `source_path` to a file outside it now stops the build, because that file is not unpacked. A dependency without a `source_path` is unpacked and checked whole, as before. What to do: nothing; take a dependency's packages from the distribution and release of the Runners' image, Ubuntu 24.04 (`docs/integrations.md`, "Downloaded dependencies").

## The signer runs in a container of its own on the console's machine

- **Breaking: on the console's machine, the host service runs the suite's signer in its own container, `dbdatakit-signer`, which makes a new root and new keys; existing installs are set up again, and their servers and machines join again.** The host makes the container from the image it runs itself, with no network, no volume and no published port, and with the host folder `/etc/dbdatakit/signer` as its one folder; it starts it before the console and lists it in `dbdatakit status` (`dbdatakit logs signer` shows its output). The console reaches the signer only through its host: the host API gains the call `signer`, which only the console's container may make, and the signer's container may ask for its key only. The keys of a signer that ran in the console's process never move: a console whose host runs the signer stops at its start while its secret store holds such keys or its volume holds `signer/signer-records.json`, with a message that names them. The console no longer reads the certificates and the policy's number it kept in its state before it had a signer (the tables of its state module `suite_trust`). The root's export, the keys' replacement and the confirmation of a restore are the host's commands on that machine: `dbdatakit signer export-root <file>`, `replace-keys <file>`, `confirm-restore`, `forget-root <digest>` and `status`. `dbdatakit key rotate` also writes the signer's key ring again. The signer's commands that name a file refuse one outside the folders the host's container mounts from the machine (`/etc/dbdatakit` and the settings file's folder), since the container would keep it: write the export there and move it. A console with no host service, or under a host started by hand from its program, keeps the signer in its own process. What to do: set each install up again on its machines: stop the host service, remove the containers and volumes whose names start with `dbdatakit-` and the folder `/etc/dbdatakit`, install the release, export the root with `sudo dbdatakit signer export-root <file>` on the console's machine, and join each server and each machine again with a new command from the Add a server screen. `dbdatakit-console trust export-root` answers that the signer runs apart and names that command.
- **New: the host keeps a sealed copy of the signer's records each day, and `dbdatakit signer restore <file>` puts one back.** `host.yaml` takes an optional `signer` section with `backup_directory`, an absolute folder of the machine: on the machine that runs the signer, the host writes `signer-records-<date>.sealed` there once a day, sealed under a key derived from its master key, keeps the newest 14, and seals them again when the master key is rotated. The host's container mounts that folder; a folder added after the container was made is mounted once `dbdatakit container handover --image <the host image it runs>` makes it again. `dbdatakit status` shows the copies, and warns when no folder is named or the container does not mount it. What to do: on the console's machine, add `signer: {backup_directory: <folder>}` to `/etc/dbdatakit/host.yaml`, best a folder on another disk, then make the host's container again, and keep an export of the master key (`dbdatakit key export`) with the copies' backups.

## A Gateway's model names its ODBC proxy by the name the console lists it under

- **Breaking: a model's Analysis Services connection that reads through an ODBC proxy names the joined proxy and the source (`proxy=winsrv01;source=budget`); the proxy's address, `group` and `certificate` are refused.** The Gateway finds the proxy in the list of joined proxies the console publishes with the trust policy, as a Runner does, and takes only that proxy's suite certificate. A connection in the earlier form (`proxy=https://winsrv01:7881;group=windows;source=budget`) is refused when the model loads, naming the model, the source and the key; one kept as a secret is refused when a query first reads it. A Gateway on Linux now accepts a proxy connection in its configuration; before, every Analysis Services connection was refused there. What to do: in each model's `Ssas` connection that starts with `proxy=`, replace the address and `group=` with the name on the console's Servers page (`docs/odbc-proxy.md`, "Analysis Services through the proxy").
- **New: a source's failure read through the ODBC proxy names the id of the detail the proxy keeps, and the proxy.** A run or a query that fails through the proxy says, for example, `The request or statement was not accepted. [42S22/207] (failure 7f3a2c... of the ODBC proxy 'winsrv01')`. An administrator of the proxy reads the driver's text with the proxy's operation `failure show` (on the console, `failure_show_on_<proxy>`, or `GET /relay/<proxy>/api/v1/failures/<id>`). The proxy sends the id in the trailer `x-failure-id`. What to do: nothing.

## The console keeps database connections

- **New: the console's Connections page keeps database connections, with a form per engine (SQL Server, PostgreSQL, MySQL, MariaDB, Oracle, and an ODBC source read through an ODBC proxy).** A Runner's channel binding fills a project's slot with one of them, and the console puts it on the Runner as its connection copy. The form offers the Kerberos accounts the joined Runners and Gateways hold for an `integrated` login, and the joined ODBC proxies and their sources for an `odbc` connection. Before, the console refused a database connection with "a database connection is kept by the server that uses it". What to do: nothing; a database connection a Runner keeps in its own `connections/` folder still works ([docs/integrations.md](integrations.md#a-database-connection)).
- **New: Test of a database connection runs on a Runner, through the Runner's new operation `connection test` (the tool `connection_test_on_<runner>`, `POST /api/v1/operations/connection/test`).** The Runner opens the connection with the login it holds and says how far it got (`connection`, `login`, `connect`); for SQL Server it lists the databases the login can open, and the form offers them to pick from. The console's `connection test` takes the Runner in `server` (`POST /api/outside-connections/<name>/test?server=<runner>`). What to do: nothing.

## Every service logs a failure the same way, with the whole exception

- **Changed: the Gateway's log holds a failed query's whole exception, the driver's text included.** Every service now writes a failure to its log as one entry: the event `5000 Failure`, the text `<what failed> failed (failure <id>)`, the exception with its inner exceptions and stacks, and the fields `FailureId`, `FailureWhere`, `FailureWords`, `FailureKind`, `FailureCode` and `FailureEngineCode`. Secrets are still replaced by `***`. A client is still told only the words and the id. What to do: if a person who is not an administrator reads the Gateway's log, give them a copy filtered on the fields instead; `LogDriverErrors` stays removed.
- **Changed: a failure in a background loop of the console, the Gateway, the Runner, the Workspace, the host service or the sandbox launcher has an id and is logged with its whole exception.** Before, some loops logged only the exception's message. What to do: nothing; search the log by `FailureId`.
- **Changed: a relayed request the console could not deliver, and a failed source test of the ODBC proxy, name a failure id.** For example `orders-runner did not answer. (failure 7f3a2c...)`. An administrator of the console reads the detail with `failure show`. What to do: nothing.
- **New for developers: a `catch` away from an edge fails the build.** The analyzer `DbDataKit.Failures.Analyzers` refuses a `catch` that only logs, swallows the exception, returns a default or answers a person, outside a method marked `[FailureEdge]` (docs/error-handling.md, "Exceptions are handled at the edges"). What to do: rethrow, wrap with the caught exception inside, mark a recovery with a `// recovery:` or `// retry:` comment, or move the handling to the edge.

## The console no longer copies a connection between servers

- **Removed: Copy to… on the Connections page, and the console's `POST /api/connections/copy`.** The console no longer copies a Gateway's data source to another Gateway, or to the same Gateway under another name; a call to the route answers 404. A console connection reaches a Runner only when a package's slot is bound to it. What to do: to give a Runner a connection, bind the package's slot to it on the Bindings page, which hands the Runner its copy ([docs/channel-bindings.md](channel-bindings.md#the-runner-what-it-keeps-and-how-the-console-hands-it-a-connection)); to make a second data source on a Gateway, write its file on that Gateway's Data sources screen.

## The Runner schedules every task it serves

- **Breaking: a task's owner is gone; the runner schedules every task it serves.** The owners `old` and `observe`, kept while the Build and
  Sync servers still scheduled tasks, are removed with their calls: `PUT /api/v1/tasks/<package>/<channel>/<task>/owner`, and `GET` and `POST
  .../decisions`. `GET .../schedule` and a task's row in `GET /api/v1/status` no longer have `owner`, `owner_set_by`, `owner_set_at` or `reason`. The
  task's details on the Runner's screens show where its schedule stands and no longer offer a move. The runner module's eighth migration drops the
  tables `task_owner` and `task_decision`, and an instance of the version before does not work with a database it migrated. What to do: nothing for a
  task that was never moved. A task recorded as `old` or `observe` is scheduled by the runner from this version on; pause it on the Runner's screens if
  another scheduler still runs it.

## A server's own certificate is renewed by the server alone

- **Removed: the console-driven renewal of a server's certificate (`ManagementCertificate.Stage` and `Switch`).** The suite certificates that the
  signer issues replaced it, and no service called them; each service renews its own self-signed certificate. What to do: nothing.

## The host learns its vault node from the trust policy

- **Changed: `host.yaml`'s `vault:` section takes only `image`.** The host runs a zone's OpenBao node when the trust policy places one on its machine, and takes the zone, the node's name, its peers and whether it votes from the policy's zones. A file that still names `zone`, `node`, `address`, `peers` or `voter` under `vault:` stops the host, naming the line. What to do: remove those lines and name the machine under the zone's `vault: nodes` in `trust-policy.yaml` ([docs/vaults.md](vaults.md#a-zones-vault)).
- **New: the host of the console's machine joins its own console.** It holds a suite certificate and the policy, fetched every 10 minutes, as a host on another machine does ([docs/host-service.md](host-service.md#the-host-of-the-consoles-machine)). What to do: keep 7802 in `services.console.publish`.
- **New: a machine's token may name no service** (`dbdatakit-console setup invite host` with nothing after `host`), for a machine that only holds a zone's vault node; its `host.yaml` names `vault:` and no service. What to do: nothing.

## A vault node's certificate from the signer

- **New: the host asks the console for its vault node's certificate** (`POST /api/v1/trust/vault` on the console's listener for peers, with the
  host's suite certificate). The signer issues `dbdatakit:vault:<zone>:<machine>` only for a node the policy it signed last places on the machine
  the host's certificate names, and the host renews it two thirds of the way through its life and gives it to the running node with no restart.
- **New: a policy that no longer places a node on a machine revokes that node's certificate**, and forgetting a machine's host revokes its node's.
- **New: the host's report of the machine (the host API's call `config`) names the host's suite name** (`machine.host`), by which the console
  knows the host of its own machine.
- **New: the repository check `check_conflict_markers.py`** fails on a merge's conflict marker committed into a tracked file.

## A large native library is stored and sent once

- **Changed: a file that several builds, versions or packages carry takes its disk space once and is sent once.** The Workspace keeps the files of each build's `artifact/` as hard links to `builds/.objects/` in its folder. A deploy of a Runner package reads from the Workspace server only the files the Runner does not hold, and its answer gains `fetched`, the number of files it read. Each Runner removes from its artifact cache, every ten minutes, the files that no active, staged or previous version names. What to do: nothing. Builds made before keep their own copies.

## A package manifest says `built_against.jobs`

- **Changed: in a package manifest (`package/1`), the version of `DbDataKit.Jobs` a package was built against is `built_against.jobs`, in place of
  `built_against.kit`.** `built_against: { dotnet: "10.0", jobs: "1", protocol: dbdatakit.runner.v1 }`. A manifest that still says `kit:` is refused
  when it is read, naming the file: "manifest.yaml: `built_against.kit` is now `built_against.jobs`; build the project again in the Workspace." The
  Workspace, the runtime packages of Build, Sync and the Store, and the integration templates write the new key. What to do: build each integration
  project again in the Workspace and deploy it; a package written by hand changes `kit:` to `jobs:`.

## The polyglot-sql library is fetched at the root of the repository

- **Changed, for people who build from source: `polyglot.pin`, `scripts/fetch-polyglot.sh` and the folder `.polyglot/<rid>/` are at the root of
  the repository, in place of `DbDataBuild/scripts/polyglot.pin`, `DbDataBuild/scripts/fetch-native.sh` and `DbDataBuild/native/`.** Build, the
  Runner and the Workspace all load the library through `DbDataKit.Sql.Polyglot`. What to do: run `scripts/fetch-polyglot.sh` from the root, and
  delete an old `DbDataBuild/native/` folder.

## A sandboxed task over the sandbox's time limit is refused, not cut short

- **Changed: the sandbox launcher's default ceiling of a run's time limit, `limits.timeout_seconds`, is 3600 seconds (one hour, the Runner's
  default time limit of a task), in place of 600.** A sandboxed task whose `timeout` is over the ceiling is no longer lowered to it: the Runner
  refuses it before it starts, and the run's message names the task, the launcher or the host service, the machine, and the setting to raise.
  The memory, CPU and process limits are still lowered to their ceilings with a note in the run's log. The launcher's answer to `{"limits":true}`
  and the host service's to `limits` carry a new field, `machine`. What to do: a launcher whose `sandbox.yaml` sets `limits.timeout_seconds`
  keeps that value; one left at the default now allows an hour. A task that needs longer raises the setting in `sandbox.yaml`, or lowers its own
  `timeout`; under the host service the ceiling is one hour and cannot be raised.

## The console links each Gateway group with a Runner group

- **New: a Gateway group and a Runner group are linked when they join, with no setting.** Once the console has taken in the files of a new group's first server, a new Gateway group is linked with the Runner group that joined first, and a new Runner group is linked with every Gateway group that has no Runner group yet; when the trust policy names zones, only groups of a common zone are linked. A link writes each group's address into the other's settings (`gateways` in the Runner group's `runner.yaml`, and the new file `gateway/link.yaml`, format `gateway-link/1`, in the Gateway group's folder) and a trust policy rule for each direction: `{ caller: runner/<group>, call: gateway/<group>, areas: [data, lineage] }` and `{ caller: gateway/<group>, call: runner/<group>, areas: [runs] }`. A Gateway group is linked with one Runner group: linking it on the Servers page with another Runner group moves it. Forgetting a server removes its group's links. What to do: nothing for a new install. For an install whose groups joined before, link each Gateway group with its Runner group on the Servers page (or with the tool `server_link`), including a pair linked before, so the Gateway group's side and the rule for its calls are written too.
- **New: the console lists the links, removes one, and warns of a group with no partner.** The Servers page has a card of the links, with what is wrong with each (a side that does not name the other, or no rule in the trust policy) and an Unlink button; the routes are `GET /api/instances/links` (a viewer) and `POST /api/instances/unlink` (an administrator), and the tools `server_link_list` and `server_unlink`. Monitoring shows a warning for each Runner or Gateway group with no partner and each link that is not whole. What to do: nothing.
- **Changed: the console's answer to a link names the rules it added and the group it moved.** `POST /api/instances/link` and `server_link` answer `address`, `runnerAddress`, `rules` (a list, empty when the policy already allowed the link) and `replaced`, in place of `rule`. What to do: a script that read `rule` reads `rules`.
- **Changed: the console reads a Runner's runs and quality checks as itself when nobody is signed in.** The quality alert watcher used to read the checks as the signed-in person, so with nobody signed in it read nothing; it now reads them with the console's own token, which holds the viewer role and is sent only for the run history and the quality checks. The Runner's audit names the console as the reader. What to do: nothing.
- **New: the console calls a group at any of its instances that answers.** The console keeps each instance's address (`addresses` in `instances.yaml`, after `url`) and calls the group first where it answered last, then at each other instance, while one cannot be connected to. The Servers page and `server_list` show each instance of a group with its address, whether it answers and which one the console calls; `server_forget_instance` (and **Forget instance** on the Servers page, `DELETE /api/instances/<id>/instances?url=`) removes an address an instance no longer runs at. The host service sends the service's address when it asks for a join token, so an instance the console lists at another address (a further instance of a group, or one whose machine moved) gets a token and joins from its new address. What to do: nothing. An instance of a group that joined before from another address is not listed: restart its host service, or join it again with a token, to add its address.

## A running service's own commands go through its local channel

- **Breaking: `secret set`, `secret list`, `secret delete` and `secret check` of the console, the Runner and the Workspace call the running service on its local channel, a socket in the service's volume, and the console's `user invite` runs the operation `invite create` there.** With the service stopped, the command fails, says that nothing answered on the service's channel and names `--recovery`, which opens the store or the state directly. `--recovery` is refused while the service runs. The other `secret` verbs (`rotate-key`, `export`, `import`, `key-backup`, `key-restore`, `rewrap-keys`, `protect`, `kerberos`) open the store's files, so they now need `--recovery` and a stopped service. What to do: a script that ran these commands on a stopped service adds `--recovery`; one that ran them beside a running service needs no change. An invitation made by `user invite` is now recorded in the audit as `invite.create`. ([docs/host-service.md](host-service.md#a-services-own-commands))
- **New: `dbdatakit <service> <command>` runs the service's own program in its container.** `sudo dbdatakit runner secret set dbdatakit:server:state:host` asks the value without echo and stores it in the running Runner's store; on Windows the same command reaches the Runner in the keeper's VM. A command whose first word names no service is the console's, as before.

## A zone's seal key from the signer and the cluster's hosts

- **New: the host of an OpenBao cluster's first node asks the console for the zone's seal key** (`POST /api/v1/trust/vault/seal`, with the host's
  suite certificate and a request signed with its key). The signer makes it, seals it for a key the host made for the request, and records only that
  it gave it (`signer-records`' new list `seals`; the signer protocol's new call `seal`).
- **New: the other hosts of the cluster get the seal key from a host that keeps it.** Their requests wait at the console; each host that keeps the key
  checks them against the suite's root and the policy it holds and answers with the key sealed for the requesting host
  (`POST /api/v1/trust/vault/seal/waiting`, `.../seal/given`). The console carries only sealed keys. docs/vaults.md, "The seal key".

## An HTTP connection's host lists are address patterns, and redirects are checked

- **Changed: every entry of an HTTP connection's `hosts.extra`, `hosts.deny` and `hosts.sign_in` is a full address pattern** with a scheme, a
  host that may be a wildcard, an optional port and an optional path: `https://files.vendor-cdn.net/exports/*`, `https://*.blob.core.windows.net`.
  A bare host name is refused when the file is loaded, naming the entry and the form to write. An entry covers its own scheme only, and with no
  port the scheme's default port only; the rule that another host uses `https` unless the endpoint is `http` is gone. `*` alone in `extra` covers
  any `https` address. What to do: in each connection with a `hosts:` section, write `https://` before every entry (`files.vendor-cdn.net` becomes
  `https://files.vendor-cdn.net`), and narrow it with a path where the API's links stay under one.
- **New: an API's redirects are followed, each one checked against the lists first.** A redirect off the lists is refused with the code the
  request would get, and the sign-in goes only where the lists give it. Before, a redirect was handed to the job as the response.

## A Runner records each open HTTP connection it hands an unsandboxed task

- **New: when a task that runs Unsandboxed (allowed) asks for the grant of a slot whose HTTP connection is open (`hosts.extra: ["*"]`), the run's
  log gets a line and the Runner's audit a row `runner.run.open_connection`** naming the package, the version, the channel, the task, the slot, the
  connection and whether `connections.allow_any_host` is on. The task still opens the connection in its own process whatever the setting. What to
  do: nothing; search the audit for `runner.run.open_connection` to see which allowed versions reach any host.

## A Runner removes the shared folder of a package version no channel serves

- **New: the sandbox launcher takes `{"unshare":"<path>"}` from the account that shared the folder, and the host service the call `unshare`
  (host API 2).** Either refuses while a run reads the folder. The Runner asks for the folder of each package version that is no longer active,
  staged or previous in any channel, every ten minutes, and writes `runner.package.unshare` to the audit for each folder removed. What to do:
  nothing for folders shared from this release on. A folder shared by a launcher of an earlier release has no record of its account, so the
  launcher refuses its removal: delete old version folders under `/var/lib/dbdatakit-sandbox/shared/runner/packages` by hand once, after the
  upgrade, while no run is going.

## Outbound lists of the console and the Gateway

- **New: the console has an outbound list, `outbound.yml` of its configuration repository.** Without the file the console connects anywhere, as before. With a list, the console's calls to its servers, to the identity home, to model providers, to the delivery channels' mail servers and webhooks, and its telemetry export go only to the listed destinations and to those it adds itself (every server it manages and the identity home); any other is refused before it connects and written to the console's audit as `outbound.refused`. A delivery message to an address off the list fails at once and is not tried again. An administrator edits the list on the Trust policy page (card **Outbound list**) or with the operations `outbound show|check|set`. What to do: nothing, unless you want to limit where the console connects; `DbDataKit/README.md`, "Where the console connects", has the list.
- **New: a Gateway group has an outbound list, `gateway/outbound.yaml` of its configuration.** Without the file the Gateway connects anywhere, as before. With a list, the join to a console and the telemetry export go only to the listed destinations and to those the Gateway adds itself; any other is refused before it connects and written to the Gateway's management audit as `outbound.refused`. An administrator edits the list on the Gateway's Server settings page (card **Outbound list**), through `GET`, `PUT /api/v1/outbound` and `POST /api/v1/outbound/check`, or with the Gateway's operations `outbound show|check|set`; a change is audited as `outbound.set`. What to do: nothing; `DbDataGateway/README.md`, "Where the Gateway connects", has the list.
- **Breaking: an `outbound:` line in the console's `settings.yaml` or the Gateway's `server.yaml` stops the start.** The message says where the list is edited now. What to do: move the entries to `outbound.yml` (the console) or `gateway/outbound.yaml` (the Gateway), then remove the line.
- **New: on the gateway network the console gives the host its own list and the Gateway's.** The host's egress sidecar then lets the console's and the Gateway's containers reach only what their lists name, as it does for the Runner and the Workspace. A console or a Gateway with no list reaches nothing outside the machine's containers through the sidecar. What to do: on a machine whose host service runs the gateway network, give the console and the Gateway a list with every outside destination they need.

## Data sources and connections against the outbound lists

- **New: a Gateway's data sources are checked against its outbound list.** A data source written or published on an address the list leaves out is refused naming it (an administrator is offered, on the data source screen, to add the address to the list and save). At the start, after a reload and after a list change, a data source off the list, or whose connection string names another address than the one stored, is flagged on the Outbound list card, in `/health` (`outbound-data-sources`) and in the audit (`outbound.connection.check`), and a query on it is refused before it connects (`outbound.refused`, operation `data-source.connect`). A list that cuts off a data source is saved only when confirmed. What to do: before giving a Gateway a list, list the address of each data source (the card names those it would cut off).
- **Changed: a connection saved from a connection string stores the string's host and port in `address:`.** The console's Connections page, the Gateway's data sources and a publish write it; the file then has both `address:` and the string. A connection file may now have `address` beside `connection_string` or `connection_string_secret`, and there the address needs a `host`. A file written before loads as it did. What to do: save a connection again to have its address written, so the services can check it against their lists.
- **Changed: the Runner compares each connection's secret string with its stored address at the start and after a list change.** A secret that names another host or port is flagged on the card, in the Runner's problems and in the audit, whatever the list says. What to do: when one is flagged, save the connection again so its address is read from the string, or correct the secret.

## A Runner or Workspace keeps the settings file the console sends

- **Fixed: the console no longer removes `runner.yaml`, `bindings.yaml` or `workspace.yaml` from a group's folder after sending it.** A server's copy of its part of the console's configuration did not read these files, because each one is a single file and not a folder. Once the console sent one, the server reported it as deleted on its machine, and the console committed the deletion. A Runner group therefore lost the `gateways` setting that links it with a Gateway group, and Monitoring warned that the link was missing the Runner's side. What to do: if Monitoring warns about such a link, link the two groups again on the Servers page.

## Each service keeps its log in `logs.db`, and `log search` searches it

- **New: the console, the Gateway, the Runner, the Workspace service and the ODBC proxy keep their log in `logs.db`, a SQLite file beside their
  state file (in the ODBC proxy's data folder), apart from the state database.** It holds every log entry at the service's level and the detail
  of every failure, redacted, for 14 days. The `logs:` section of `settings.yaml` (the console) or `server.yaml` (the others) sets `keep_days`
  and `level`. What to do: nothing; add a `logs:` section to keep the log longer or at another level
  (`docs/error-handling.md`, "The log a service keeps").
- **New: the operation `log search` on each of those services** (`POST /api/v1/operations/log/search`, the MCP tool `log_search`, and
  `log_search_on_<server>` through the console), for an administrator of the service. It filters by time, level, logger, failure id and text,
  sorts, and counts by level, logger or hour.
- **Changed: `failure show` reads a failure's detail from `logs.db`, so a detail is kept across restarts for the days the log keeps.** The newest
  1,000 details are no longer kept in memory. A `logs.db` of another version stops the service's start with a message that names the file. What
  to do: delete the file to start a new log.

## A Runner tells any instance of a linked Gateway group

- **Changed: a Runner tells a linked Gateway group of changed data at any instance of the group that answers.** The console writes the address of
  each instance of the Gateway group into the Runner group's `gateways`, and writes it again when an instance joins or is forgotten; the Runner
  sends each notice to the instance that answered its last one, and on to the next while one cannot be connected to. What to do: nothing; a
  `runner.yaml` that names one address per group reads as before.
- **Changed: the console keeps a linked Runner group's limited outbound list in step with the Gateway group's instances.** Linking the groups, an
  instance joining and an instance being forgotten add or take out its `https://host:port` entry; unlinking takes the group's entries out. A group
  with no list is left without one. What to do: nothing; an entry you wrote in another form (`tcp://`, a wildcard) is kept and not repeated.

## Connections given by an engine alias are checked at the engine's port

- **Changed: a connection whose engine is given by an alias (`mssql`, `postgresql`) or is `fabric` has its usual port on the outbound list.** A
  connection with a host and no port, of those engines, was left out of the check of the outbound list; it is now checked at the engine's usual
  port. What to do: if such a connection is now flagged, add its address to the service's outbound list.

## The host of a zone's first OpenBao node sets the cluster up

- **New: the host of a zone's first node initialises the zone's OpenBao cluster with no person** (`sys/init` over the node's API), keeps the
  recovery key in its key folder wrapped under its master key (`vault-recovery.json`, format `host-vault-keys`), turns on the certificate sign-in of
  the zone's nodes (role `dbdatakit-nodes`) with the root token, revokes the root token, and tells the signer through the console
  (`POST /api/v1/trust/vault/seal/set-up`, the signer protocol's call `seal-set-up`). The signer then makes no second seal key for the zone.
  docs/vaults.md, "Setting up the cluster".
- **Changed: each vault node's listener allows `sys/generate-root` without a token**, so the host finishes a set-up stopped half way with the
  recovery key.

## The health and snapshots of a zone's OpenBao cluster

- **New: `host.yaml`'s `vault:` section takes `backup_directory`, a folder of the machine where the host keeps a snapshot of its zone's cluster each
  day** (`vault-<zone>-<date>.snap`, the newest 14). A snapshot is encrypted under the cluster's keys and opens only in a cluster unsealed with the
  zone's seal key. What to do: name a folder on the host of the zone's first node, best on another disk, and make the host's container again
  (`dbdatakit container handover --image <the host image it runs>`) so it mounts it. docs/vaults.md, "Snapshots of the cluster".
- **New: the host records its node's Raft health and the age of its newest snapshot as the links `raft` and `snapshot`**, signed in as its node
  every 10 minutes. `dbdatakit status` prints both; the host of the console's machine gives its links to the console in the host API's call
  `health` (`links`), and the console adds them to its `GET /api/v1/links`, so Monitoring shows them. What to do: nothing. docs/vaults.md, "The
  cluster's health in Monitoring".
- **Changed: `LinkBook.Describe` in `DbDataKit.Monitoring` is the one shape of a link as `GET /api/v1/links` answers it**, used by every service and
  by the host. What to do: nothing.
- **Fixed: a vault node runs on a machine whose name is longer than 64 characters**, such as a cloud machine's full DNS name. A suite certificate's
  instance may now have up to 253 characters, the length of a DNS name; a group still has at most 64. What to do: nothing.
- **Changed: the host tries a failed set-up of its zone's cluster again after a minute, not 10 minutes, and looks at the cluster as soon as the
  set-up finishes**, so a new cluster is ready and has its first snapshot a minute or two after its node starts. What to do: nothing.
  docs/vaults.md, "Setting up the cluster".
- **Fixed: the host's sign-in as its vault node presents the issuing certificate beside the node's own**, so OpenBao, which trusts the suite's root
  only, takes a certificate the signer issued. What to do: nothing.
- **Fixed: a host could wait for good writing a file into its restarted vault node, and start none of its services**. Each file is now
  written by reading exactly its length, and a write that has not ended after 30 seconds is tried again at the host's next look. What to do:
  nothing. docs/host-service.md, "The vault node".
- **New: the CI jobs `host-image` and `vm` run the zone `main`'s node from the release's OpenBao image**, and check that `dbdatakit status` says its
  cluster is healthy and lists a snapshot. What to do: nothing.

## A node's sign-in to its OpenBao cluster reads no secret and changes no rule

- **Changed: the policy `dbdatakit-nodes` grants only the cluster's health, its snapshot and the end of the sign-in**
  (`sys/storage/raft/autopilot/state` and `sys/storage/raft/snapshot` read, `auth/token/revoke-self` update), without OpenBao's `default` policy.
  A machine that holds a node's certificate was root on its zone's cluster; it is now refused every secret, policy, certificate role, mount,
  restore and removal of a node. A cluster set up by an earlier build keeps the old policy: set it up again. docs/vaults.md, "What a node may do
  when it signs in".
- **New: the role and policy `dbdatakit-reconciler`**, written at set-up, grant the cluster's ACL policies and certificate roles to a certificate
  of the kind `reconciler` of the zone, which the signer does not issue yet.
- **Fixed: a host that was asked for its status before it joined its own console never saw its trust policy**, so it never started the vault node
  the policy placed on its machine. A trust folder now reads its policy again whenever the file changes.
- **Fixed: `dbdatakit key rotate` wraps the vault node's keys again under the new master key** (`vault-seal.json`, `vault-node.json`,
  `vault-recovery.json` in the host's key folder). A rotation used to delete the only key that opened them, so the node could not start and a zone
  of one node lost its seal key and its recovery key. Every key the host wraps under its master key is now in one list the rotation goes through.
  docs/host-service.md, "Rotating the master key".

## A zone's OpenBao rules are written from the signed policy

- **New: the certificate kind `reconciler`**, which the signer issues to the host of each machine that holds a node of a zone
  (`dbdatakit:reconciler:<zone>:<machine>`), through the console's new route on its listener for peers, `POST /api/v1/trust/vault/reconciler`.
  The host asks for it with its own certificate, keeps it in `host-keys/vault-reconciler.json` wrapped under its master key, and renews it as it
  renews the node's. It is revoked with the node or the host. What to do: nothing. docs/vaults.md, "What a node may do when it signs in".
- **New: the host writes each zone's OpenBao rules from the trust policy's `read_secrets` rules.** Every 10 minutes it fetches the zone's part of the
  policy (`reconciler/<zone>`) with the reconciler's certificate and writes, for each group that reads secrets, an ACL policy and a certificate role
  named `dbdatakit-read-<kind>-<group>` that read only that group's paths in the engine `secret`. It removes each `dbdatakit-read-` policy and role
  the policy no longer names. A group with no rule signs in nowhere. What to do: write the rules that read secrets in the trust policy; a rule or
  role written by hand under that prefix is removed at the next pass. docs/vaults.md, "The zone's rules".
- **New: the host writes the policy's revocation list into the cluster's certificate sign-in** (`auth/cert/crls/dbdatakit`) at each pass, before
  any rule. OpenBao then refuses a revoked certificate at every role. Before this change, a revoked Runner kept reading its group's secrets, and a
  revoked reconciler kept writing the cluster's rules, until the certificate ended, up to 30 days later. The policy `dbdatakit-reconciler` grants
  `create` and `update` on that one path. The reconciler's part of the policy now also lists the revoked certificates of the groups that read the
  zone's secrets. What to do: set up again a cluster set up by an earlier build (below); until then each pass fails with `403` and the link
  `vault-rules` says so. docs/vaults.md, "The zone's rules".
- **Changed: the host refuses a zone's part of the policy whose number is lower than the policy it holds**, so a console restored from an older
  backup cannot take back a revocation or a rule in the cluster. The pass fails naming both numbers. What to do: nothing.
- **New: the host records each pass of its reconciler as the link `vault-rules`**, to its node's address. `dbdatakit status` prints it with the
  host's other links, and the host of the console's machine gives it to the console, so Monitoring shows it. What to do: nothing. docs/vaults.md,
  "The cluster's health in Monitoring".
- **Changed: the set-up mounts the key-value engine `secret` (version 2), in which the zone's secrets are kept.** What to do: a cluster set up by an
  earlier build has neither the engine nor the reconciler's new grant; set it up again. Stop the host on each machine of the zone, remove each
  node's volume (`dbdatakit-vault` with the default prefix) and, on the first node's machine, `host-keys/vault-recovery.json`, then start the hosts:
  the first node's host initialises and sets up a new cluster. The old cluster's secrets are gone: write them again.
- **Fixed: a service's sign-in to OpenBao presents the issuing certificate beside its own suite certificate**, so OpenBao, whose roles trust only
  the suite's root, takes the certificate. What to do: nothing.
- **Changed: a refused sign-in to a vault says why in another way.** It reads "... (at auth/cert; HTTP 400): no role of the vault takes this
  service's certificate (in a suite-run zone: no rule lets its group read a secret there, or the certificate was revoked)." The message is the same
  for an `openbao` and a `hashicorp-vault` connection. What to do: a script that matched the old wording matches the new. docs/vaults.md, "When
  a read fails".

## A view's task action starts a task on the linked Runner group

- **New: a dashboard or report of an app starts a task on the Gateway group's linked Runner group when a person confirms its `task` link.** The app's
  manifest lists the tasks its views may start under `runner` (`runner: [billing/resend-invoice]`); `app validate` and the publish check refuse a
  `task` link to a task it does not list (`DBD-VIEW-065`), and the Gateway refuses one before the Runner group is asked. The request waits in the
  Gateway's outbox while the Runner group is away, for an hour at most (a request still not taken then expires, is never run, and is recorded as
  `run-request.expired` in the Gateway's audit); the popup shows the run's outcome within 10 seconds, or the run's id with **Check again**. When
  the console links a Gateway group that has a limited outbound list, it adds the Runner group's address to `gateway/outbound.yaml`. The
  person is named on the run and gets no role on the Runner. The Runner has the routes `POST /api/v1/run-requests` and
  `GET /api/v1/run-requests/<id>`, for a Gateway of a linked group only. The Gateway's state gains the `scheduling` module, added when it starts. A
  `task` link in a dashboard published outside an app is refused. What to do: list under `runner` the tasks an app's views start
  (docs/apps.md, "Tasks an app may start").

## Every file the suite keeps has a backup kind

- **New: the Restore page's Files tab lists every file and folder a service, the signer and the host keep, with how each is backed up.** Read it, or
  the same list in docs/backup-and-recovery.md, "Every file and folder and its backup", before you plan your backups: it names the signer's
  folder `/etc/dbdatakit/signer`, `host.yaml`, every file of `host-keys/` and the OpenBao node's volume `dbdatakit-vault`, which the old table
  left out. A test fails when a service writes a file the list does not name.
- **Corrected: losing the signer's keys makes every server and machine join again, even with the sealed root export.** `dbdatakit signer
  replace-keys` refuses an export whose root is not the signer's current one, and a signer that lost its keys makes a new root at its next start.
  Back up `/etc/dbdatakit/signer` whole, taken while the container `dbdatakit-signer` is stopped. docs/suite-trust.md, "The signer".

## The upgrade's way back stops a statement that waits

- **Changed: each statement of the upgrade's way back of the state database runs for at most 30 minutes and waits at most 60 seconds for a lock
  another session holds.** Before, a statement on SQL Server or in the state container could wait with no end, and a statement on an external PostgreSQL server stopped
  after 30 seconds, too short to copy a large database. An upgrade or a rollback that waits for a lock now stops with a message that names the
  statement. What to do: end the session that holds the lock, then run `dbdatakit upgrade` or `dbdatakit upgrade rollback` again. docs/host-service.md,
  "The way back".

## An administrator sets a service's log level for a time, and the console's Logs page searches each service's log

- **New: the operations `log-level show`, `log-level set` and `log-level clear` on the console, the Gateway, the Runner, the Workspace service and
  the ODBC proxy** (`POST /api/v1/operations/log-level/<verb>`, the MCP tools `log_level_show`, `log_level_set` and `log_level_clear`, and
  `log_level_set_on_<server>` and the others through the console), for an administrator of the service. A level is set for the whole service or
  one logger, for 1 minute to 7 days, and takes effect for the next entry; after its time, or at a restart, the `logs:` section's level is back.
  What to do: nothing (`docs/error-handling.md`, "The level set while a service runs").
- **New: the console's Logs page (`/logs`, under Operate, administrators).** It reads the console's log or a server's, finds a failure by its id or
  by the sentence a person was shown, searches by time, level, logger and text, sorts and counts, opens an entry to its exception and its
  failure's detail, and sets a level for a time (`docs/error-handling.md`, "The Logs screen").
- **Changed: the `logs:` section's level decides what every logging provider of a service writes: the log, the error stream, which the container
  platform keeps as the service container's log, and the Windows event log.** Before, it decided only what `logs.db` kept: the Runner and the ODBC
  proxy wrote `information` and up of their own loggers and `warning` and up of the rest to the error stream, the console `warning` and up, whatever
  the section said, and `level: debug` kept no debug entry. A level set while the service runs reaches the error stream too. The framework's loggers
  and gRPC's (`Microsoft.`, `System.`, `Grpc.`) write `warning` and up there too. A service ignores every rule of the framework's `Logging`
  settings, both a rule for every provider (`Logging__LogLevel__Default`) and a rule for one provider (`Logging__Console__LogLevel__Default`). The
  Windows event log gets warnings and errors only, and nothing below the service's level. What to do: a service run with `Logging__...__LogLevel__...`
  variables sets the level in the `logs:` section instead.
- **Changed: every service writes one line for each entry to its error stream, `<Level>: <text>` with the whole exception after the text.** The
  Gateway wrote the framework's console format to its standard output, and the Workspace service wrote only the warnings of its outbound list and
  its certificate. The entries of the Runner's outbound list, its connections' checks, its hosted connections and its data-change notices, of the
  console's outbound list, of the Gateway's public listener and modules, and of the ODBC proxy's Flight listener now reach `logs.db` too, with a
  logger's name such as `DbDataRunner.Outbound`, and the levels decide them. What to do: a tool that read the Gateway's standard output reads its
  error stream.
- **Changed: the ODBC proxy records each call of `failure show`, `log search`, `log-level set` and `log-level clear` in its `audit.log`**, as the
  person's call. What to do: nothing (`docs/odbc-proxy.md`, "Its audit").

## Recordings of a run for a project's tests

- **New: a Runner records what each HTTP slot of a run sends and gets, for a test of the project.** Tick **Record the HTTP requests and answers, for a test of the project** before **Run now with these inputs** in the task's panel, call `task_run_on_<runner>` with `record_http: true`, or send `{"record_http": true}` to `POST /api/v1/tasks/.../run`. The run's detail lists each slot under **HTTP recordings**, an agent reads them with `run_recordings_on_<runner>` and `run_recording_on_<runner>`, and **Review** shows a slot's every request and answer; only from the review does **Add to the draft's tests** write the `http-recording/1` file into the Workspace draft the version came from (`tests/recordings/<slot>.json`), uncommitted until the person commits the draft. An agent's `recording_add_on_<workspace>` asks the person every time, and the console's approval shows the same review. Request headers and bodies, cookies, credential headers and credential query parameters are left out, and every secret the Runner knows is replaced by `***`. A run in `prod` may be recorded: the task's panel warns before it starts, the answer of `task run` carries the warning, the file names its `channel`, and its review warns again ([Recordings of a run](integrations.md#recordings-of-a-run)).
- **Changed: a run request that sets an input whose name starts with `dbdatakit.` is refused with 400 (exit 1 from `tasks run`), from a person's run and from a linked Gateway's run request (`POST /api/v1/run-requests`) alike.** Those names are the Runner's own words to a task (`dbdatakit.dry_run`, `dbdatakit.record_http`). A caller could set `dbdatakit.dry_run=true` as an input and get a dry run of a task that does not declare one, which runs for real. What to do: use `--dry-run` or `{"dry_run": true}` and rename any input of your own that starts with `dbdatakit.`.
- **Changed: the Runner's `task run` operation answers 400, not 422, when it refuses what the request asks for:** a dry run of a task that declares none, an input whose name starts with `dbdatakit.`. `POST /api/v1/tasks/.../run` answered these 400 already; `POST /api/v1/operations/task/run` now answers the same. What to do: a client that read 422 for these reads 400.
- **Changed: a Workspace file write or recording larger than 1 MiB is answered 413, not 422.** The operation's failure now says the input is too large, and every route of the operations answers it 413. What to do: a client that reads 422 for a file that is too large reads 413.
- **Changed: an `http-recording/1` file with a response header whose name holds a credential word is refused, naming the entry.** The loader refused only `Authorization`, `Proxy-Authorization`, `Cookie`, `Set-Cookie`, `X-Api-Key`, `X-Auth-Token` and `X-CSRF-Token`; it now refuses any name with `authorization`, `x-auth`, `token`, `secret`, `cookie`, `session`, `password`, `credential`, `signature`, `api-key`, `apikey` or `csrf` in it (`X-Session-Id`, `X-Amz-Signature`). What to do: remove the header from the file; a test that needs it reads it from the job's own code.
- **Changed: the warning before a recorded run in `prod` names the age the Runner keeps a recording, and `GET /api/v1/tasks/<package>/<channel>/<task>/schedule` carries it as `recording_warning`.** The Runner writes the warning from its `state.retention` (the age of `http_recordings.http_recording`, `7 days` when `server.yaml` sets `tables: { http_recordings.http_recording: 7 }`), and the task's panel shows the warning that read carries, so the panel and the answer of `task run` give the same text. `recording_warning` is null for a task outside production. What to do: nothing.

## A Runner writes a run that completed with failures as `completed_with_failures`

- **Changed: a Runner's API, its operations and `dbdatakit-runner runs list` write the outcome of a run that completed with failures as
  `completed_with_failures`, in place of `completedwithfailures`.** It is the word a package's after-run trigger already lists in `on`, so a run's
  outcome reads the same in a manifest, an answer and a screen. A filter (`?outcome=`, `--outcome`, the operation `run list`) still takes
  `completedwithfailures`. What to do: a script or an agent that compares a run's outcome with `completedwithfailures` compares it with
  `completed_with_failures`. DbDataRunner/README.md, "What is served".

## A task that changes table structure starts through `task run` with its statements

- **Changed: a task that declares the capability `ddl` starts only through the Runner's operation `task run`, called by the console with the
  statements a person approved.** The console's screen (`POST /api/runner-runs/<server>/<package>/<channel>/<task>`) now runs `task run on <server>`
  as the person, which needs the operator role on the Runner where it needed the administrator role on the console, and an agent starts the same run
  with `task_run_on_<runner>` and `statements`, approved in the person's inbox every time. The Runner's run route (`POST /api/v1/tasks/.../run`)
  refuses such a run even with the console's approval in its header, and `task run` refuses it without the approval or with other statements than
  the ones signed. What to do: nothing for the console's screen. A client that sent the approval header to the run route calls the console instead.
- **New: an operation's failure can carry data beside its sentence, and a failure because another server did not answer is answered 502.** A web
  answer has the data as `details`, and an agent reads it as JSON on the line after the sentence. Example: `run list` on a Runner that is stopped
  answers 502 with `runner-1 did not answer.`, and the console's audit records the call as `failed`. What to do: a client that read 422 for a server
  that did not answer reads 502.
- **Changed: Build's `apply_plan`, `init`, `sample_data` and `seeds` and a Store model's `deploy` and `contract` declare the capability `ddl`,
  and run only the statements a person approved.** A Runner starts them only through the console's `task run` with the signed statements; `tasks run` and the run route refuse them, and
  their dry runs need no approval. The task compares the approved statements with what it is about to run and fails, changing nothing, when they
  differ. The statements of `apply_plan` are the plan's text, so a run carries it in `plan_text`; the dry runs of `init`, `sample_data` and
  `seeds` report theirs as `statementText`, and `connection sample-data --format json` lists them under `statements`. The Store's `deploy` has no `dry_run` input any
  more: its dry run is the Runner's (the Deploy tab's **Dry run**, or `"dryRun": true` on `POST /api/deploys/<deploy>/runs`), and its report and the contract's carry
  the exact statements as `statementText`. `POST /api/deploys/<deploy>/runs` takes `statements`, and `POST /api/deploys/<deploy>/contract` takes
  the plan's `statements`. What to do: republish a Build project or a Store model so its manifest carries the capability; a script that ran
  `deploy` with `dry_run=false` or `apply_plan` from the command line starts them from the console instead; on the Runs tab, `sample_data` and
  `seeds` apply after a dry run, with its statements approved.
- **Changed: a viewer on a Runner reads a database's shape.** The built-in package's `discover` and `describe` (`POST /api/v1/metadata/<channel>/<task>`)
  need the viewer role, not operator. A package's own `discover` and `describe` start for a viewer only in a version an administrator allowed to run
  outside the sandbox in that channel, and otherwise still need the operator role. Example: a person with the viewer role refreshes a Build
  project's catalog from `dev`. What to do: nothing.
- **New: the Workspace builds a Build project's operations package, and the console deploys it with the refresh package.** A build of a Build project
  holds `artifact/operations/` beside the refresh package, named after it with `-ops`; a deploy to a Runner sends both to the same channel, and the
  operations package is a deploy of its own (route `operations-package`, `deployed.operations` in the answer). The Runs tab offers `apply_plan`,
  `ack`, `sample_data` and `seeds` with their inputs and a dry run; `apply_plan` takes the plan's text and runs after the person approves it.
  Example: publishing build `4f1c...` of `shop` to `dev` stages `shop` and `shop-ops`. What to do: nothing; a project whose operations package Build
  refuses fails its build with Build's words.
## A service's lasting log level is kept in the console's configuration repository and set on the Logs page

- **Changed: the `logs:` section (`level`, `keep_days`) moved out of the settings file on each machine into each service's file in the console's
  configuration repository: `logs.yml` at its root for the console, `servers/<instance id>/runner.yaml` for a Runner group,
  `servers/<instance id>/workspace.yaml` for the Workspace, the Gateway's `server.yaml` (where it was), and the new
  `servers/<instance id>/proxy.yaml` for the ODBC proxy, whose configuration folder now holds that file beside `sources/`.** Each service reads the
  section again when a new copy of its folder arrives, so a level kept applies without a restart; the console reads `logs.yml` after each commit.
  With no section, a service writes `information` and up and keeps 14 days. A `logs:` section left in the console's `settings.yaml` or in the
  `server.yaml` of a Runner, the Workspace or the ODBC proxy stops the start, and the message names that file and the file the section is read
  from now. What to do: remove the section from the settings file, start the service, then set the level and the days again on the console's Logs
  page under Keep (`docs/error-handling.md`, "The log a service keeps").
- **New: Keep on the console's Logs page sets a service's lasting level and the days its log keeps.** The console commits the file in the
  person's name and sends the folder to each instance (`GET` and `PUT /api/logs/<service>/settings`; an administrator of the console sets it, a
  viewer reads it). What to do: nothing.
- **New: the Workspace edits saved queries and access rules as a form.** A semantic file's `queries:` and `access:`, and a Store model's `access:`, open as cards in the form of the file (and stay YAML in the YAML tab); the Gateway's **Promote to the model** text can be pasted into the queries of the file. What to do: nothing; to add a section a file lacks, use **Add:** at the foot of the form.

## Each server holds only its group's part of the trust policy, and a machine cut off from the console imports it from a file

- **Changed: the console sends each server the part of the trust policy for its group, and each host the hosts' part, in place of the whole
  policy.** A server of one zone no longer learns the rules, certificates or secret names of another zone; with a policy that names no zones, every
  server still holds all of its rules and certificates. A server refuses another group's part, naming where it came from. What to do: nothing.
- **New: `groups:` in `trust-policy.yaml` sets a group's own staleness ceiling** (`gateway/dmz: stale_days: 2`), in place of the policy's
  (`docs/suite-trust.md`, "The policy"). What to do: nothing.
- **New: `dbdatakit signer export-policy <part> <file>` on the console's machine and `dbdatakit policy import <file>` on another machine** carry a
  group's part of the policy to services that cannot reach the console; each service takes it from its host within ten minutes
  (`docs/suite-trust.md`, "A peer that cannot reach the console"). The host API has the call `policy` for it. What to do: nothing.
- **New: `dbdatakit status` prints the host's links to the console, and the console records each server's last fetch of the policy itself**, so
  Monitoring shows a server that stopped reporting with its last fetch and the deadline of its policy. Each service keeps its links in
  `links.json` (format `link-book/1`), so a restart keeps them. What to do: nothing.
- **Correction: a server of one zone learns the certificates of a group of another zone when a rule of its own names that group.** Zones limit
  only the rules that read a secret or a source, so a call rule may cross zones: with `caller: runner` and `call: gateway/dmz`, the part for
  `gateway/dmz` holds the certificates of every Runner group. An ODBC proxy's part now holds a rule that reads a source through any proxy only when
  the rule's caller shares a zone with the proxy (`docs/suite-trust.md`, "Each peer's part of the policy"). What to do: write a call across zones
  with the caller's group (`runner/eu`) to tell the other zone only about that group.

## Build projects: tests, the support matrix, query columns and comparing tables

- **New: a Build project's tab Tests runs its model tests and shows the violating rows**, the tab **Support** shows which model features each connection's engine supports, a native model's **Describe columns** writes the query columns into its file, and the tab **Compare** compares two tables of the published version. A comparison's **Show values** answers values to the screen and records none. What to do: nothing.
- **New: the Runner's built-in package `dbdatakit-metadata` has the task `facts`** (version and database settings), and the Sync Provisioning tab reads a source's settings with it (`POST /api/workspace-catalog/<workspace>/<project>/facts`), so a setting that is off is shown as missing in the offline plan; the table's own state is still the preflight's. What to do: a Runner and a console of this release read it; nothing to change.
- **Changed: the tasks `semantic_check` and `key_map_show` no longer record the values that `show_values` reads.** The keys, members and business keys are answered to the person who started the run; the step `view-result` and the run's log keep the counts and names. What to do: read the values on the Workspace's Runs tab, which shows the answer; a run started from the Runner's screens records counts only.

## An app instance answers at a host name bound to it

- **Changed: the names an app instance is served at are host bindings, kept in `gateway/host-bindings.yaml` of the Gateway's configuration folder (format `host-bindings/1`), not addresses of the instance.** A binding names a host name of the group's host-name list, or one a wildcard entry of it covers, and an instance; the instance answers at the name's root, and only `/-/` stays the Gateway's there. An administrator edits them in the Host names part of the instance editor on the Gateway's Apps screen, with `PUT /api/v1/host-bindings`, or in the file in the console's repository. The kinds `subdomain` and `custom`, the path of an address, `primary`, a custom domain's own certificate, the DNS challenge and `POST /api/v1/app-instances/{name}/verify-address` are gone: a name's certificate is the one the host-name list gives it. An instance stored with `addresses` is refused when it is read, naming the instance and the new file, and a portal manifest with `portal.addresses` is refused naming the field. What to do: for each instance that had addresses, put each name on the host-name list (or under a wildcard of it), save the instance again (the Apps screen, `PUT /api/v1/app-instances/{name}` or `apps instance-save`), and bind the name to it; remove `addresses` from a portal's manifest and publish it again.
- **Changed: the root of a name nothing is bound to redirects to the default app host's root when an instance is bound to that name, and the public listener's 404 is an HTML page for a browser.** Another client still gets the JSON body. What to do: nothing.
- **Changed: an instance a name is bound to is not removed, and a host-name list that would no longer cover a bound name is not saved, until the binding is removed.** Both refusals name the binding. What to do: remove the binding first.
- **Fixed: a name bound to an app instance answers 404 for every other instance's paths under `/-/apps/`.** The session cookie at a bound name reaches every path of that name, so a page served there could ask `/-/apps/<other>/api/v1/token` for a token of another instance the person holds a role on. A bound name now serves under `/-/apps/` only its own instance, the instances a bound portal mounts, the slots and bundle of the portal that frames its instance, and the module's own paths under `/-/apps/-/` (the shell's script, the sign-in return address and the catalog). A navigation menu at a bound name, and a portal's menu drawn around an instance, leave out the entries that answer 404 there. The Host names card and `GET`/`PUT /api/v1/host-names` warn when an instance is bound to the default app host. A name nothing is bound to serves every instance as before. What to do: open an instance at a name nothing is bound to (`https://<name>/-/apps/<instance>/`) or at its own bound name. When an instance is bound to the default app host, links to other instances at that name answer 404; mark a name nothing is bound to as the default app host if people follow those links. Moving the mark also ends the redirect of the roots of unbound names to the instance bound to the old default app host.

## The console's identity home in its audit

- **Fixed: the console records its identity home, and forgetting the Gateway that is the home ends it.** The audit refused the entry the console writes when it sets the home up at a Gateway, takes up a move of it, or forgets it, because its verb held a hyphen. Setting the home up left a warning in the console's log, and **Forget** on that Gateway answered with an error after it had removed the server and deleted the home's client secret, while the console kept signing people in through the home until it restarted. The entry's verb is `server.identity_home`. What to do: nothing; a console that forgot its home's Gateway before this fix starts without the home once it restarts.

## An app instance's name is its own; its channel is a field

- **Changed: an app instance has a name of its own, unique in the Gateway group, and its channel is a field (`channel`, `prod` when absent).** Two instances may run one app in one channel, and an instance in `test` has its own name and address (`/-/apps/billing-orders-fix/`, its token audience `app:billing-orders-fix`). A reference in the old `<instance>~<channel>` form (`/-/apps/acme~preview/`, the audience `app:acme~preview`, a save of `acme~preview`) is refused with a message naming it. `PUT`/`DELETE /api/v1/app-instances/{name}/channels/{channel}` answer 400 saying the channel is a field; `PUT /api/v1/app-instances/{name}` takes `channel`, `previews` and `create` (with `create: true` a taken name is refused, naming the instance that has it), and `apps instance-save` takes `--channel` and `--previews`. What to do: remove a preview made before (`DELETE /api/v1/apps/{app}/channels/preview` once no instance runs it) and send the build again with **Preview with data**, which makes a preview instance of its own name. Instance definitions an older Gateway kept in a channel other than production are no longer read.
- **Changed: a preview is an instance of its own that names the instance it previews (`previews: billing-eu`).** It runs in a channel other than production, is opened by the people who may open the instance it previews, and reads that instance's settings and bindings live. Its one setting of its own, `preview.writes`, is off by default; on, its writes go to its own Store draft layer. What to do: nothing.
- **Changed: the console's `POST /api/deploys` for a preview takes `previews` (the instance it previews), and optionally `previewName` (by default `<app>-<draft>`) and `channel` (by default `dev`), in place of `previewInstance`.** A body that still names `previewInstance` is refused (400) with a message saying to use `previews`. The deploy record's `preview` gains `previews`. What to do: a script that sent `previewInstance` sends `previews`.

## App instances outside production: a warning, and preview bindings

- **New: saving an app instance outside production that writes data a production instance uses warns, and a binding can be a preview binding.** The save's answer (`PUT /api/v1/app-instances/{name}`, `apps instance-save`, the `app-instance save` tool) and the Apps screen name the binding and the production instances. A preview binding, `{"copy": "default", "preview": true}` (`--preview-bind`), keeps what the instance writes to that model in its own draft. Nothing is refused. What to do: mark the bindings of test instances that should not change production's data (`docs/apps.md`, "What an instance writes").
- **Fixed: a change action of an app's dashboard or report now follows the rules of the app's data calls.** Before, a preview's action wrote the data although a preview keeps no change, an app that may only propose changes to an entity (`change request`) applied them at once where the model needed no approval, and an instance bound to a copy the group does not serve wrote the default copy. Now a preview refuses a change action or keeps it in its draft (a task action still runs in production), a `change request` entity gives a change request, and the other copy is refused. What to do: check data that an app's preview or a `change request` app may have changed through such actions.

## Production is a setting of the install's channels list

- **New: the install's channels list, `channels.yaml` (`channels/1`) at the root of the console's configuration repository, says which channels are production; more than one may be.** Each other channel names the production channel its read slots fall back to (`reads_from`). The console copies the file into the configuration folder of every Gateway and Runner, and the console's Settings, Channels page edits it. An install without the file has the list a new install starts with: `prod` production, `test` and `dev` reading from it, so nothing changes until you write one.
- **Changed: every rule that treated the channel `prod` as production reads the list** (a preview's channel, the production-binding confirmation, a recorded run's warning, the preflight and the hold of a staged version, a host name's binding, the Runner's slot check). A channel named `prod` that the list does not mark production is a test channel like any other.
- **Changed: a Runner group whose `runner.yaml` names no `channels` serves every channel of the list (before: `prod` and `dev`).** To keep the earlier set, write `channels: [prod, dev]` in its `runner.yaml`. A `runner.yaml` that names a channel not on the list is refused when the console sends it; a Runner that finds one at start leaves it out and lists it with the problems of its status, and the console refuses a list that leaves out a channel a Runner group's `runner.yaml` names.
- **Changed: a Gateway keeps its app instance definitions apart from the channels, under the storage key `~app-instances`.** Renaming, reordering or unmarking a channel no longer changes where they are found. Instances an earlier Gateway kept in `prod` are not read and not served: the Gateway names each, with its app, in its log at start and on the Apps screen. What to do: before upgrading, note each instance's app, channel, settings and bindings (the Apps screen, or `GET /api/v1/app-instances`); after it, make each again under the same name (Apps screen, **New instance**, or `PUT /api/v1/app-instances/<name>` with `"create": true`), and bind its host names again if a binding names it.
- **New: a channels list that leaves out a channel waits for a confirmation.** `channels set` warns: it answers code `confirm` with a message naming each channel left out and what stays stored under its name (a rename moves nothing), and saves nothing until it is called again with `confirm_leaving: true`; the Channels page shows the message with **Save the list anyway**. An app instance on a channel off the list keeps serving, and the task actions of its views are refused naming the channel. What to do: a script sends `confirm_leaving: true`, then moves each item `channel-orphan list` gives (`channel-orphan move`).
- **New: merging or abandoning a draft retires its previews.** The console removes, as the person who merged or abandoned it, each preview instance its deploys name for the draft and the preview's draft rows in the Gateway's Store; a preview the person may not remove stays, and the draft's deploys say why.

## A refused change is forecast as refused

- **Changed: the forecast of a dashboard or report action says `refuse`, with the reason, when the Gateway would refuse the change: a preview of an app whose writes are off, or an app bound to a copy the group does not serve; it said `apply`.** `will` of `.../actions/{link}/forecast` and `.../batches/forecast` has the new value `refuse`. The popup shows the reason and its confirm button is disabled, as is Submit in the review of a set. What to do: a program that calls the forecast routes itself handles `refuse` as a change it cannot send; the popup and the review of a set need nothing.

## A run reads its production channel's read bindings

- **Fixed: a Runner run in a channel that is not production uses the production channel's binding of a read slot the channel leaves unbound.** Before,
  the version published (the publish takes that binding) and then every run of it failed, saying the slot had no binding in the channel. The run now
  resolves its slots by the rule the publish checks; a write slot unbound in the channel still refuses the run.

## A Sync set's source-only connections are read slots

- **Changed: a replication set's package marks each connection that no enabled replication writes to as `access: read`.** A test channel that leaves such a slot unbound now reads production's connection with its read login and a warning; before, the publish or the trial was refused until the slot was bound, and a binding to production's connection needed an administrator's confirmation. A connection stays a write slot when it is a target, the source of a change tracking, CDC, trigger audit or logical slot reader or of a reader of a driver in the repository, or has a hook that runs on the source (`DbDataRunner/README.md`, "Logins of a Sync replication set"). What to do: publish the set again. In a channel that should not read production's data, bind the slot to a connection of its own.
- **Changed: the offline provisioning plan says the source needs no setup for an Oracle Flashback, scripted-query, `MsSqlBatchReload` or `KeyReconcile` reader**; before, it said `not known from the cache`. What to do: nothing.
- **Removed: `env: sync-secret` in a package manifest.** A manifest that names it is refused, naming the file and saying the form is gone; no package the current version builds declares it. A version already on a Runner that declares it cannot be read, and its tasks do not run. What to do: publish that set again.

## What is left under a channel off the list

- **New: the console lists what each Gateway and Runner still holds under a channel the channels list does not hold, and moves or removes it.** After a rename or a removal, the Channels page (and the operations `channel-orphan list`, `channel-orphan move`, `channel-orphan remove`; `GET /api/channels/orphans`) names each package or app version, slot binding, app instance, channel a Runner group serves and console binding left under the old name, with its server, and each server that did not answer. Move sends each to a channel of the list through the server's own calls; Remove takes it away. Each Gateway and Runner answers the new `GET /api/v1/definitions` (a viewer's) with what it holds under each channel. What to do: after renaming a channel, open Settings, Channels and move each item listed.

## Production's data read from a test channel, and moves into production

- **Changed: a run in a channel that is not production gets only the read login of a read slot the channel leaves unbound.** Such a slot uses the binding of the production channel the channel reads from; before, the run got that connection's write login too. Now `build-login` puts only `DBDATAKIT_BUILD_<SLOT>_READ`, and a task that asks the Runner for the slot's write login is refused, naming the slot and the channel. What to do: a task that writes through such a slot binds it in its own channel to a connection of its own.
- **New: the task's panel on the Runner and the answer of `task run` warn when a run reads production's data through a read slot its channel leaves unbound,** naming the channel, each slot, the connection and the production channel. The schedule read (`GET .../tasks/{package}/{channel}/{task}/schedule`) carries it as `production_read_warning`.
- **Fixed: moving an app's version off a channel the list no longer holds keeps its signature.** `channel-orphan move` published an app's version again through the Gateway's app call, unsigned and without its build record; it now promotes it over the shared definitions route as a release does, with the signature and the build record, and moves a staged version too. A version the Gateway refuses (an unsigned app where the Gateway requires signatures for apps) is reported with the Gateway's words, and nothing is retired from the old channel.
- **New: a move into a production channel warns, and a Runner package goes there as a deploy into production goes.** The Channels page warns before **Move** when the target is production, and the answer of `channel-orphan move` carries the warning (`warning`). A package that declares the preflight task is staged held, its preflight runs, and it is activated when the preflight finds no error; errors refuse it until the person confirms (**Activate anyway**, `confirm_preflight: true`). A staged version of a Runner package moved into production is staged held. A preflight that has not ended within the wait leaves the version staged and held there and refuses the move; move it again once the run has ended.
- **Fixed: a Runner whose `runner.yaml` names a channel the list does not hold starts.** It serves the channels that are on the list, logs the stray name and lists it with the problems of its status (`GET /api/v1/status`, the Runner's Tasks page), so it stays up and accepts the corrected copy the console sends; the channels it serves change at its next start. Before, it did not start.
- **Changed: `channel-orphan move` and `channel-orphan remove` carry the traits `writes-data`, `reads-definitions` and `writes-definitions` (effect class target data writes), and `remove` also `deletes`.** They change what the servers serve and run. An agent policy that leaves out tools which write data leaves them out too.

## The Store's command-line zip

- **Changed: the Store's command-line zip (`dbdatastore-v<version>-<platform>.zip`) no longer carries `libduckdb.so` / `duckdb.dll`.** A model's
  seeds run in DuckDB in the Store runtime package on a Runner, which carries the engine. What to do: nothing.

## Build's deploy plan in the Workspace

- **New: the Models and plan tab of a `build` draft makes a deploy plan on the Runner and takes the answers to its questions.** It needs a build
  published to a Runner with this release, whose operations package has the task `deploy_plan`; publish the build again. The answers are written to
  `answers/<connection>.yml` of the draft, to be committed with it.
- **Fixed: the views of a Build project's refresh package read the project's tests, models and semantic models.** The refresh package now
  carries the project's sources (`models/`, `samples/`, `seeds/`, `macros/`, `hooks/`, `views/`, `semantic/`, `tests/`), the same files as the
  operations package. Before, it held only the compiled files: `tests` found no test, `compare` with no key said the table "has no grain or
  unique key", `semantic_check` said the project has no semantic models, and `status` and `preflight` saw no model. What to do: publish the
  build again; a version published before keeps the old files.
- **New: the answers file is a registered format, `build-answers` (open, `docs/formats.json`).** Its place in a project, `answers/<connection>.yml`,
  is defined once, in `answers-file.json` of `DbDataKit.Build.Models`, which the Workspace's Models and plan tab reads; Build's library offers the same place as `AnswerFileLoader.PathOf`.
  What to do: nothing.

## A Sync replication set has a trial run

- **New: the task `trial` of every published replication set, started from the button Try on each replication's line of a Sync project's Runs tab.** It runs a replication once into the connections the run's channel binds, at most the rows asked (1 to 100,000) into each table, one bulk-load pass per mapping, and keeps no position, so the replication's drain carries on where it was. A trial that succeeds in a channel that is not production is the trial run `require_trial_run` asks for. In a production channel the line shows a warning beside Try, and the trial runs. A replication named `trial` is refused at publish, naming its `task.yaml`. What to do: rename a replication named `trial`, then publish the set again so its package has the task.
- **Changed: every task of a replication set opens its connections through their slots, as the channel binds them.** The drain, `provision`, `preflight`, `preview`, `try-strategy`, `discover`, `describe` and `library-validate` ask the Runner for each slot and sign in with the address and the login of the connection the channel binds, whatever that connection is named; before, they opened the address in the package's connection file with a login the Runner put in their environment under the bound connection's name, so a slot bound to a connection of another name left them without a login. The set's slots no longer ask for the login in the environment. What to do: bind every slot the set writes to in each channel it runs in, and publish again a set that was published before.

## The Workspace warns when a run reads production's data

- **New: every Workspace screen that runs a task of a deployed version shows the Runner's warning when the run reads production's data through a read slot its channel leaves unbound.** It shows beside the button before the run, and again once the run is queued or answered: on every button of a project's Runs tab, on Preview rows, Try and Compare, on Apply of the Provisioning tabs, on the deploy plan, on a Store project's Deploy tab and on Validate of the Libraries tab. The console's run calls (`POST /api/deploys/{id}/runs`) carry the warning as `warning`, and `GET /api/deploys/{id}/production-read-warning?task=&served=` gives it before a run: of the version the deploy put on the Runner, or with `served=true` of the version the channel serves. What to do: a script that called the read without `served` for a run of the served version adds `served=true`.
- **Fixed: a view run with Show values on the Runs tab runs the version the channel serves**, as every run there does except a Build operation's (below); before, it ran the version the deploy staged. What to do: nothing.
- **Fixed: Dry run of a Build operation on the Runs tab runs.** It was refused with "A dry run is of the version the deploy staged". What to do: nothing.
- **Fixed: the warning beside Dry run of a Build operation is that of the version the dry run runs**, the one the deploy staged; it was that of the version the channel serves. What to do: nothing.
- **Fixed: Apply and Run of a Build operation on the Runs tab run the version their Dry run ran**, the one the newest deploy put on the Runner; they ran the version the channel served, so while a deploy was staged and not served, Apply of `sample_data` or `seeds` failed without changing anything, because the served version's statements differed from the approved ones, or, when both versions listed the same statements, loaded the served version's seeds. A line has one warning, of that version. After a newer deploy, Apply waits for a new dry run. What to do: nothing.

## The host's suite key is wrapped under its master key

- **Changed: the host keeps the key of its suite certificate in `host-keys/suite/key.json`, wrapped under its master key, and no longer in the plain file `suite/key.pem`; `dbdatakit key rotate` wraps it again.** A host that finds `suite/key.pem` does not start, and `dbdatakit join` refuses it, naming the file. What to do: on each host, delete `host-keys/suite/key.pem` and `host-keys/suite/certificate.pem` and join again. The host of the console's machine joins by itself; for another machine, forget it with `sudo dbdatakit host forget <machine>` on the console's machine and run the join command the console prints.

## Only the host initialises a zone's OpenBao cluster

- **Changed: a vault node's listener takes only a caller that presents a certificate issued under the suite's root.** Any other caller is
  refused at the TLS handshake, so a program on the network can no longer initialise a new zone's cluster (`sys/init`) before its host does. The
  host, the other nodes and the services already present one. The node's configuration is now part of its container's fingerprint, so each node
  restarts once after the upgrade, unseals itself and rejoins its cluster. What to do: a person who called a node's API from another machine (with
  `curl` or `bao`) runs the command in the node's container instead, with the node's certificate (docs/vaults.md, "Setting up the cluster"; a
  snapshot is restored there too, "Snapshots of the cluster").
- **Changed: the host of a zone's first node refuses a cluster it finds initialised while it keeps no recovery key and the signer has no record
  of the zone's set-up.** It used to log "initialised by another host" and use the cluster. It now asks the signer whether the cluster's set-up
  was recorded (the console's route `POST /api/v1/trust/vault/seal/state`, the signer protocol's call `seal-state`); when it was not, the host
  logs an error, writes none of the zone's rules into the cluster, and its link `vault-rules` is an error at once. `dbdatakit status` on the
  first node's machine prints it as an error, and the console's Monitoring shows it when that machine is the console's. What to do: if it shows,
  remove the node's container and volume on each machine of the zone so that the host initialises the cluster again (docs/vaults.md, "A cluster
  someone else initialised").
- **Changed: every host of a zone checks, once the cluster is set up, that its node holds that cluster, and the first node's host no longer
  initialises a node that lost its volume by itself.** The first node's host keeps the cluster's id in `vault-recovery.json` and reports it to
  the signer with the set-up: the signer protocol's call `seal-set-up` now takes JSON of `zone` and `cluster`, the signer keeps the id in its
  records, and `seal-state` answers it. Each host compares the id its node answers (`GET /v1/sys/seal-status`) with that id before each pass of
  the zone's rules. A node that is not initialised in a zone of one node, or that holds another cluster, is refused as an error, the same way as
  a cluster someone else initialised, also when every node of the zone lost its volume. A `seal-set-up` of the zone alone, as a host of an
  earlier release sends it, is refused naming why. What to do: after a node lost its volume, restore a snapshot of the cluster in the node's
  container, which brings the cluster's id back, or run `dbdatakit vault reset` on the first node's machine to set the cluster up again with no
  secrets (docs/vaults.md, "A node that lost its cluster").
- **Check a zone set up before this release.** Neither its first node's host nor the signer kept the cluster's id. At its first look after the
  upgrade, the first node's host takes the id its node holds then and reports it to the signer; until then the other hosts cannot compare and use
  the cluster with a warning in their log. If someone initialised a node before the upgrade, that id is theirs, and no one can tell from the id. What
  to do: read the first node's host's log from before the upgrade (`docker logs dbdatakit`). A line that the cluster was "initialised by another
  host", where no other host was the zone's first, means someone else holds the cluster's root token; so does a log that does not reach back to
  the set-up, if you cannot rule it out. Then set the zone up again: remove every node's container and volume, run `dbdatakit vault reset` on the
  first node's machine, and write the zone's secrets again (docs/vaults.md, "A node that lost its cluster").
- **New: `dbdatakit vault reset` on the machine of a zone's first OpenBao node.** It asks the host to initialise its node as a new cluster at its
  next look, when it finds the node not initialised, and changes nothing while the node still holds the cluster the host set up. What to do:
  nothing.
- **Changed: every host of a zone writes the zone's OpenBao rules only once the signer records that the cluster was set up.** Until then the link
  `vault-rules` fails with the reason `answer`. A host of this release whose console or signer is older cannot ask, and writes no rules until
  both are upgraded; the cluster keeps the rules written before. What to do: upgrade the console's machine first.

## A machine's join token names its machine

- **Changed: a machine's join token names the machine it joins, and the host's suite certificate carries that name, not the name the joining host states.** `setup invite host` takes `--machine <name>`, the Add a server screen asks for "The machine" beside the services, and `POST /api/join-tokens` and the agent tool `join_token_create` take `machine` for the product `host`; the printed command passes it to `dbdatakit join --machine`. A join that states another name is refused, naming both, and a machine that holds a host's certificate that has not ended and is not revoked gets no second one until it is forgotten on the console (`dbdatakit host forget`). A host of a zone's cluster gives the seal key only to a host whose certificate names exactly one machine, the node it asks for. The console's state gains the column `machine` of the `host_token` table, added at its start. What to do: a machine's token made before this release names no machine, and its join is refused with `The join token names no machine`: make a new command for the machine. A script that runs `setup invite host` adds `--machine`. A machine that joined already keeps its certificate, and the signer records its machine from that certificate at its next renewal, so the machine gets no second certificate from then on. A host that lost its suite certificate is refused until its machine is forgotten, the console's own machine included; the host of the console's machine tries such a join again after a wait that doubles up to five minutes, and joins by itself once the machine is forgotten.

## Trust between suite peers, after the security review

- **Changed: the published policy names each issued certificate by its SHA-256 fingerprint, and peers and the console compare it.** The list of
  issued certificates in `published-policy/1` gains `fingerprint` beside the serial, kind and group, so a certificate made with an issuing key
  outside the signer that copies a listed serial, kind and group is refused. A peer refuses a policy whose list has no fingerprints, naming where
  it came from, and fetches a new one. What to do: upgrade the console's machine and every server and machine together; a peer of an earlier
  release reads the new list, and a peer of this release refuses a policy an earlier signer signed until the console signs a new one, within the
  hour.
- **Changed: every request a peer signs with its suite certificate's key names its call and the name asked for, and the signer takes each proof
  once, also after it restarts.** The proof of a renewal, of a vault node's or reconciler's certificate, of the console's management key and of
  the seal key's calls now signs `dbdatakit-peer-proof/1`, the call, the name, the request, a nonce and the time; the signer refuses a proof made
  for another call or name, and keeps the nonces it took in its records (`nonces` of `signer-records/1`) for ten minutes. A host of a zone's
  cluster answers a waiting request for the seal key only when it was signed within the last hour. What to do: upgrade the console's machine and
  every server and machine together; a peer of an earlier release cannot renew its certificate with a signer of this release, and joins again if
  its certificate ended meanwhile.
- **Changed: a signer takes the policy number a peer holds only from the peer's own proof.** A peer signs the number of the policy it holds with
  its suite certificate's key when it fetches the policy or renews (`held` of the console's trust calls is now `number` and `proof`), and the signer
  takes a number at or above its own only with that proof and at most an hour above its time. A number the console passes on without it no longer
  raises the next policy's number or stops the signer's renewals; the console raises a `PolicyNumberRefused` alert on Monitoring instead. What to
  do: upgrade the console's machine and every server and machine together.

## The zone's rules stand only as long as the policy they came from

- **Changed: the reconciler of a zone's host removes the zone's read roles once the policy they were written from is past its staleness ceiling and
  it has no newer part** (the console does not answer, or answers with a part past the ceiling or numbered below the one the host holds). The link
  `vault-rules` of the host fails as an error, and services read nothing from that zone's vault until a fresh part writes the roles back. A host
  records in the cluster, in the policy `dbdatakit-rules-until`, until when the rules stand. What to do: nothing; keep the console reachable from
  each zone's hosts.
- **New: a node the trust policy no longer places is removed from the zone's Raft cluster** by the reconciler of another machine of the zone, at its
  next pass. The reconciler's OpenBao policy gains reading the Raft configuration and autopilot state, and `remove-peer`; a cluster set up before
  this release lacks them, and its hosts' `vault-rules` link fails as refused after writing the rules. What to do: for a cluster set up before this
  release, start it again (docs/vaults.md, "A cluster someone else initialised"), or write the new policy with a root token. A removed node rejoins
  only with an empty volume: run `docker volume rm dbdatakit-vault` on its machine before the policy places it in the zone again
  (docs/vaults.md, "A node that leaves the zone").

## A kept copy of a secret goes when the policy stops granting it

- **Changed: a Gateway or a Runner deletes the copy it keeps of a secret its policy no longer lets it read** from that zone's vault, when it
  receives the newer policy and when it starts. An outage of the vault no longer lets it run on such a copy. The vault still answers each read while
  it is reachable. What to do: nothing. A policy rule must grant every secret a service is to run on through an outage, as it must for the zone's
  vault to let the service read it.
- **Changed: a signed policy's staleness ceiling above 30 days is read as the default of 7.** The policy file already refuses one. What to do:
  nothing.

## A host takes no older release from the console

- **Changed: an upgrade the console asks for to a release older than the one the machine runs is refused**, naming both versions. Rollback of the
  last upgrade, and `dbdatakit upgrade` on the machine, still go back. `dbdatakit upgrade` now keeps the release's files in
  `/etc/dbdatakit/releases/<version>`, so the host knows which release it runs. What to do: nothing.
- **Fixed: a release version whose time has a leading zero, such as `2026.12.20.0900`, is read as a version.** The update checks rejected it, so a
  release cut before 10:00 UTC was not offered. What to do: nothing.

## The vault nodes keep an audit log

- **New: every OpenBao node records the requests it answers, and the console searches the log.** The node's configuration declares a file audit
  device on its volume, which OpenBao's API cannot turn off, so the host makes the node's container again once, on the same volume. The host
  renames the file daily, keeps 30 days unless an administrator chooses otherwise, and warns before the volume fills: a full volume makes the node
  refuse every request. An administrator searches the log of the node on the console's machine on the Monitoring page,
  under **Vault audit log**; the other nodes' logs stay on their own machines and in the syslog copy. The administrator may name a syslog server
  there for a copy, which each node's host sends from its own network. The settings are in `vault-audit.yaml` of the console's configuration repository
  (`vault-audit/1`); the operations are `vault-audit show`, `set` and `search`. What to do: watch the free space of the machines that hold a node.

## A message names a file by its service and its server

- **A message that points at a file of a program names the program, its folder and the machine, not an absolute path**, for example "`server.yaml`
  in the data folder of the Runner (`dbdatakit-runner`) on `db-01`". A service's container is told the machine's name in the new variable
  `DBDATAKIT_HOST_MACHINE`, so the host service replaces each service's container once at the upgrade. What to do: nothing; a script that matched a
  path in a message matches the new wording.

## Replaced keys are refused

- **New: the suite's root signs a key list** naming the issuing key, the policy key and the publisher key in force (`key-list/1`), when the
  signer makes its keys and at each `dbdatakit signer replace-keys`. Every policy carries it, the console's listener for peers gives it to anyone
  (`GET /api/v1/trust/keys`), and each peer keeps the highest in `trust/key-list.json`. A peer refuses a policy, a management key, a new version and a
  certificate made with a key the list does not name, the console's certificate included, and refuses a list numbered below the one it holds, or
  of the same number naming other keys. `dbdatakit signer status` shows the list's number.
- **Changed, a clean break: a policy with no key list is refused**, naming where it came from, and a signer whose keys were made before this
  release signs no policy and no management key. What to do: after upgrading, run `dbdatakit signer replace-keys <sealed root>` on the signer's
  machine (or `dbdatakit-console trust replace-keys` with the signer in the console's process). Calls between peers stop until each has renewed
  its certificate, up to ten minutes; a group that lives on imported policies needs the console to renew.
- **Changed: each zone's OpenBao certificate roles take only the listed issuing key**, the read roles, `dbdatakit-nodes` and
  `dbdatakit-reconciler` alike, and the reconciler rewrites them when the list changes. A certificate of a replaced issuing key no longer signs
  in after the reconciler's next pass. When a restored snapshot brings back roles that name a replaced key, the host of the zone's first node
  rewrites the two cluster roles with a 60-second token made from its recovery key, once per key list and only when they name another key. What to do: nothing; a cluster set up before this release has its
  roles rewritten at the first pass after the upgrade.

## Sign-in return addresses at an identity home on another server

- **New: with `apps.home.authority` set, the Gateway's Apps screen lists the return address of each bound host name, warns while the home's client lacks one, and adds it there.** An identity home gets `POST /api/v1/identity/clients/{id}/redirect-uris`, the operation `app-client redirect-add` and `dbdatakit-gateway identity client-redirect-add`: they add https return addresses to a client and keep the ones it has. `GET /api/v1/host-bindings` answers `sign_in` for such a Gateway. What to do: nothing; open the Apps screen of a Gateway whose home is elsewhere to see whether an address is missing.

## Entra group overage is logged

- **New: the identity home logs a warning when a person signs in through Entra with a token that left their groups out** (more groups than a token carries), naming `groupMembershipClaims`. The person is signed in and no Entra group gives them a role, as before. What to do: nothing, unless the warning appears; then limit the groups the app registration sends.

## Gateway: file watchers are let go

- **Fixed: the Gateway no longer keeps a watcher on a configuration folder it only checked.** Each check of configuration files (a data source write
  or publish, a server setting, a folder the console sends), each `config check` and `config show`, and each refused start left one open. On Linux
  that is one of the 128 inotify instances a user has by default, so a long-running Gateway could stop seeing changes to its files.

## A Workspace project follows a git remote

- **New: a Workspace project can be made from a git remote, or given one, and follows it.** On the Workspaces page, **New project** has **From a git remote**, and a project's card has **Give it a git remote**; the routes are `POST /api/v1/projects` with `remote`, `PUT /api/v1/projects/{id}/remote` and `POST /api/v1/projects/{id}/fetch`. The card says when the remote has new commits, and a draft has **Update from the project** (`POST .../{id}/pull`, `.../pull/abort`), which lists the files both sides changed until they are resolved and committed. The remote's login is a `vault:` reference, read from the Workspace's vaults when it connects; every clone, fetch and push goes through the Workspace's outbound list. The `workspace` state module is at version 3 (the project's remote), added when the server starts. What to do: to follow a remote, add its host to the Workspace's outbound list and put its token in a vault the Workspace reads.
- **Changed: merging a draft of a project that follows a git remote pushes the draft's branch and answers the pull request's page, where it answered 409.** The operation `workspace merge` does the same, and the draft stays until it is abandoned. What to do: nothing; abandon the draft once its pull request is merged.
- **Changed: `AuthenticatedGitServer`, the git remote over HTTP that asks for a login, is in the test library `DbDataKit.Testing.Git`.** What to do: a test project that used it from `DbDataKit.Config.Git.Tests` references `Testing.Git`.

## A new kind of Workspace project is one class

- **New: a kind of project declares the forms of its files and publishes Gateway definitions with no other code.** `GET /api/v1/project-kinds` answers, per kind, `files` (which files the Files area shows as forms) and `schemas` (the JSON schemas of those forms), and a publish route may name a `definition` kind: a build writes the definitions under `artifact/definitions/`, and the console publishes each to a Gateway as a version of that kind, signed over the build record. The Workspace's state keeps any kind's name, so `WorkspaceModule.ProjectKinds` is gone; the server's list of kinds is `StandardProjectKinds`, and `project create --kind` offers what it lists. What to do: nothing. A kind is added by the steps in `DbDataWorkspace/README.md`, "Adding a kind of project".

## Releases offer the definition kinds a Gateway accepts

- **Changed: the Releases screen no longer offers `report-catalog`.** No Gateway accepted it: a release with such an item stopped there with "the kind is not registered here". The screen now reads the kinds a release promotes from the console (`GET /api/releases/kinds`). Nothing to do.

## Agents are authored in the Workspace

- **New: a Workspace project of kind `agent` holds agent definitions, instructions, skills and knowledge, with scripted test conversations.** Make one on the Workspaces screen (**New project**, kind **Agents**) or with `dbdatakit-workspace project create <id> --kind agent`. The **Conversations** tab runs `agents/<name>/tests/conversations/*.yml` with the model's replies written in each file, so no model is called, and a knowledge file's editor lists the agents of the project it reaches. The Workspace has the operations `conversation run` and `knowledge preview` (`POST .../workspaces/{id}/conversations/test` and `.../knowledge/preview`), which an agent calls as `conversation_run_on_workspace` and `knowledge_preview_on_workspace`. The project publishes nothing yet. What to do: nothing.

## Agents run in Runner tasks

- **New: a package's task can run an agent, on a model the Runner holds.** Publish the agent to the Runner as a definition of kind `agent` (`PUT /api/v1/definitions/agent/<name>`; each skill it names as kind `skill` and each subagent as kind `agent`, published and bound like the agent, with them in the `depends_on` of the request's body, such as `["skill:lookup-order","agent:refunds"]`), bind its model slot in the channel (`PUT /api/v1/bindings/<channel>/agent/<name>` with `{"slots": {"model:default": "<connection>/<model>"}}`, the connection a model-provider connection the console handed the Runner), and name it in the `depends_on` of the package's publish request (`agent:<name>`). The job runs it with `RunnerAgent.LoadAsync(Agents, "<name>", ct)` of `DbDataKit.Agents.Runner`. The Runner opens the model with the key it holds, checks the address against its outbound list, and records each model call as a turn in the group's `agents` module (origin `runner`). A run whose channel does not serve the agent or bind its model slot fails before it starts, naming what is missing. The Runner's protocol gains the calls `ReadDefinition`, `ModelChat` and `RecordEvaluation`, the hosted API `model/1` and the start field `definitions`; a task host and a job library of an earlier build keep working. What to do: nothing; the Runner's state gains the tables of the `agents` module (conversations, turns, evaluations) when it starts.
- **New: an agent's evaluation set runs on a Runner, and a promotion of an agent reads its score.** The Runner ships the built-in package `dbdatakit-agents` in `builtin/dbdatakit-agents/` beside its program. `POST /api/v1/agents/<name>/evaluate` with `{"channel": "test"}` (operator) installs it in the channel the first time and runs the agent's set on the model the channel binds; `GET /api/v1/agents/<name>/evaluations` reads the scores. When the console promotes an agent between Runner groups and its agent policy sets a minimum score for the target channel, a version whose latest evaluation on the source group is below it or missing is held with a warning naming the score (409, code `evaluation`); `"confirmEvaluation": true` in `POST /api/promotions` (`confirm_evaluation` on `channel-orphan move`) promotes it, and the console keeps the confirmation in its audit (`evaluation.confirm`) and in the version's note. The console's evaluation panel shows the same warning (its answer's `promotion.refusal` is now `promotion.warning`). A Runner refuses a publish of any package named `dbdatakit-agents` or `dbdatakit-metadata`, and keeps a score only from a run of the built-in package it installed itself. What to do: a Runner installed from files must include `builtin/dbdatakit-agents/`, as the release's archive does. A package of yours named `dbdatakit-agents` or `dbdatakit-metadata` is refused: publish it under another name. In a Runner group with `require_signatures` on, the unsigned built-in package is refused, so an evaluation there answers 409 and every promotion of an agent from that group with a minimum set warns "never evaluated": confirm the warning, or evaluate the version on a group that does not require signatures.

## Sync's provision runs only the statements a person approved

- **Changed: a Sync set's task `provision` declares `ddl` and a dry run.** **Apply on the Runner** on a Sync project's Provisioning tab, and on a replication's Provisioning tab in the Sync Designer, first runs the dry run on the Runner: it plans with the read login, changes nothing and shows the statements it would run. Once the person ticks that they read and approve them, the run carries them, the console signs them, and the task runs only those: when the databases changed since the dry run, the run fails before it changes anything. A run of `provision` without approved statements is refused by the Runner (403), so a script or agent that started it directly now runs the dry run first, reads `statementText` from its step `provision-statements` and sends it as `statements`. What to do: publish the set again, so the Runner holds a version whose `provision` declares `ddl`.

## A Build plan that drops a column a linked Gateway serves is refused before it runs

- **New: the console checks an approved `apply_plan` with the Gateways linked with the Runner's group before it queues it.** The plan's dry run records the columns the plan drops, renames away or retypes; **Apply** names that dry run (`checkedRun`), and the console refuses the apply (409) when a published consumer on a linked Gateway reads one of them, naming the consumer, its channel and the Gateway. The Runs tab of the build project shows each refused consumer with **Allow**, which adds it to the task input `allow_consumers`; the allowance is audited as `build.contract.allow_consumer`. **Apply** of `apply_plan` now waits for a dry run of the same plan. What to do: run **Dry run** before **Apply**; a caller of `POST /api/deploys/{id}/runs` for `apply_plan` sends `checkedRun` with the dry run's id.

## Alerts from the console and from each server

- **New: alert kinds `stale-link`, `server-down`, `unlinked-group`, `certificate-expiry` and `old-backup`, and a `days` setting for the last two.** All are off. What to do: turn on the ones you want on the console's Delivery page, tab Alerts.
- **New: a Runner and a Gateway send their own alerts (failed runs of a Runner's tasks, a stale link to the console), so they arrive while the console is down.** The console writes the rules that are on and their channels into an `alerting/` folder of each server's configuration folder and hands each server a copy of the channels' connections; secret values are not copied. A channel that a Runner's or a Gateway's alert rule names holds `vault:` references only, in a zone those servers can read. The tab Alerts says which server cannot send, and why. What to do: move the secrets of such a channel to a vault, and add the mail server or webhook to each server's outbound list. A Runner's state gains the `delivery` module when it starts, and a Gateway's the table `connection_copy`. A state backup is now told as old after twice the service's backup interval. Upgrade Runners and Gateways with the console: an older server refuses a configuration folder that has `alerting/`.
- **Changed: the setup checklist has no step for alerts of failed quality checks, and the Quality page says they are paused.** What to do: nothing.

## A job's HTTP client keeps to its connection

- **Changed: `OutsideHttp` refuses more addresses before anything is sent, and says which.** A scheme-relative address (`//other.example/x`) used to be sent as a path under the connection's address; it is now read as the address of that host and refused unless the connection lists it. A `Host` header that names another host than the request's address is refused, for `OutsideHttp` and for a hosted `IHttpConnection`. A client made from an `HttpClient` of your own (`new OutsideHttp(client)`) sends only to the scheme, host and port of its base address. The message names the connection and the refused host, for example "Nothing was sent: the connection 'vendor' does not reach that address on the host 'other.example' ...". What to do: remove a doubled leading slash from a path, and list a host the job needs in `hosts.extra`.

- **Fixed: a missing SQL library is named.** A Workspace that cannot load `polyglot_sql_ffi` used to answer a compile, lowered text or sample with "The service could not complete the request.". It now answers 409 with "The SQL library libpolyglot_sql_ffi.so is missing" and what puts it there (`scripts/fetch-polyglot.sh` in a checkout), and a build fails with the same words. What to do: nothing.
## Dashboards and reports are pages (`page/1`)

- **Changed: a dashboard or report file starts with `schema: page/1` in place of `schemaVersion: 1`; its `kind` stays `dashboard` or `report`.** A file that still says `schemaVersion: 1` is refused with `DBD-VIEW-067`, naming the file and what to write. Change the first line of each file under `dashboards/`, `reports/` and an app's `views/` that has `layouts` (a view spec, the grid, form and detail files and an app's mini dashboards, keeps `schemaVersion: 1`), and publish again.
- **Changed: the widget type `embed` is `external`.** Write `type: external` in place of `type: embed`; the keys (`url`, `with`, `link_text`) and the rule that only a dashboard may have one are the same. An app's view spec keeps its own `kind: embed`.
- **Changed: dashboards and reports are published, listed and served as one kind, `page`.** The Gateway's routes are `/api/v1/pages` (each item has its `kind`; `?kind=dashboard` or `report` narrows the list) and `/api/v1/pages/{name}/...` in place of `/api/v1/dashboards/...` and `/api/v1/reports/...`; a person's own documents are under `/api/v1/my/pages/{name}`, and an app's data route is `api/v1/data/pages/<file>`. The registry kind is `page`, so a release item, a trust kind and a lineage node of a dashboard or report say `page`. A name is one page whichever its kind: a Build project with the same name under `dashboards/` and `reports/` is refused at deploy naming both, and `dashboard new` or `report new` refuses a name the other folder has. What was published as a `dashboard` or `report` definition before is not served: publish it again from its file.
- **Changed: the audit verbs `view.*` are `page.*`** (`page.list`, `page.open`, `page.render`, `page.export`, `page.preview`, `page.action`, `page.batch`, `page.my.*`). A search of the audit for the old verbs finds only entries from before.
- **Changed: a subscription's kind is `page` for a dashboard or report and `app-page` for a custom page of an app.** A subscription of kind `dashboard` or `report` is refused when it is made, and one made before fails when it runs, saying to write `kind: page`: make it again from the Delivery page. The report catalog lists our pages with the id `page/<name>` (key `views:page/<name>`), and the custom pages of apps under the folder `/App pages` with the id `app-page/<instance>.<name>`.

## Access rules and PDF export are operations

- **New: an agent can ask about a Gateway's access rules and install its PDF export component.** The console's MCP endpoint and built-in agent offer `access rules`, `access explain` (about yourself), `access rules-all`, `access explain-any`, `access coverage`, `views-export show` and `views-export install`, with the Gateway's role checks; `explain`, `explain-any` and `coverage` read data, so an agent data rule may refuse them. The Access rules screen and the export card run the same operations. What to do: nothing; to keep agents from reading who sees what, add a rule under `data-rules:` in `agent-policy.yml` with `actions: { reads-data: refuse }`.
- **Changed: the refusals of these calls and of the mask key are worded as the operations' are and are recorded in the audit.** A viewer who rotates the mask key reads `'mask-key rotate' needs the role 'admin', ... Nothing ran.` and the Gateway's audit has `mask-key.rotate` with the outcome `role: ...`. What to do: update a script that matched the old sentence.
- **Changed: the audit entries of these calls name the operation, as their refusals do.** `access mask-key rotate` is `mask-key.rotate`, `access explain` is `access.explain-any`, `access coverage` is `access.coverage` and `export.install` is `views-export.install`. A search of the audit for the old names finds only entries from before. What to do: update a search or a report that names them.

## App tokens come only from the identity home of the Gateway's own group

- **Changed: when `apps.home.authority` names a home that is not the Gateway group's own, apps get no token and no data.** People still sign in there. The token and data calls answer 503 with the reason, the Gateway warns when it starts, and the console's **Apps** screen says so (`GET /api/v1/host-bindings` answers `sign_in.other_group`). What to do: remove `apps.home.authority` to use the group's own home.

## The Gateway serves knowledge projects

- **New: the Gateway module `knowledge` serves the knowledge projects published to its group.** List it in `modules:` of the Gateway's
  `server.yaml`. A knowledge project published to the group (`PUT /api/v1/definitions/knowledge-project/<name>`) is staged: each instance of the
  module checks its items, writes them into an index of that version's own, embeds the changed chunks and reports ready, and the last one ready
  activates it. A rollback serves the previous version's index at once. The instance's state gains the tables of the `knowledge` module, and of
  `knowledge_vectors` where the engine holds vectors (SQL Server 2025, PostgreSQL with pgvector), only when the module is listed. What to do:
  nothing, unless you want a Gateway group to serve knowledge.
- **New: a Gateway channel embeds its knowledge with the model its `embeddings` slot binds.** The slot is kept in `gateway/bindings.yaml` under
  the kind `embedding-model` and the name `knowledge`; bind it with `PUT /api/v1/bindings/<channel>/embedding-model/knowledge` and
  `{"slots": {"embeddings": "builtin/all-minilm-l6-v2"}}`. The model's files are published to the same channel as the definition
  `embedding-model` (`PUT /api/v1/definitions/embedding-model/all-minilm-l6-v2`); each instance writes them into its volume, checks them against the
  recorded hashes and runs the model in its own process. The Gateway's image is larger by the ONNX Runtime library. What to do: nothing; without a
  binding, knowledge on the Gateway is searched by words.
- **Changed: a release promotes knowledge projects and embedding models between Gateway groups.** The Releases screen offers the kinds
  `knowledge-project` and `embedding-model`; the model a group's channel embeds with stays that group's own binding. What to do: nothing.
- **New: a model connection may say `provider: builtin`**: the built-in embedding models, which run in the product's own process (no endpoint, no
  key, `purpose: embeddings`). The console accepts such a connection and shows it as not usable, because it does not run the model itself. What to
  do: nothing.

## Actions: a project kind and a published kind that waits for approval

- **New: the Workspace has a kind of project `action`, whose actions are published to a Gateway as the definition kind `action`.** An action is a
  file `actions/<name>.yaml` (`action/1`): parameters, an output, a role, and either a code body in C# or SQL beside it or a declarative change of
  one Store row (`where`, `from_state`, `to_state`, `fields`). The body's language, files and parameter types are those of a Sync script. A C# body's
  packages are pinned by their hashes in the built version; the draft's `<name>.lock` is not written for you, and when the draft has one, the build
  holds the packages to it. The Workspace checks each file and shows it as a form; a deploy from the Builds tab
  stages each action on the Gateway. The Gateway checks a declarative action against the Store model it holds and refuses an unknown attribute or
  state, naming it. Calling an action is not available yet. What to do: nothing.
- **New: an administrator approves one exact version of trusted code, `POST /api/v1/definitions/{kind}/{name}/approve` `{"version": n}`, on a
  Gateway's shared publish API.** A version of an action cannot be made active in a channel until it is approved, and a publish of an
  action that asks to serve at once is refused. `GET /api/v1/definitions/{kind}/{name}` says for each version of such a kind whether it is approved.
  The console relays the call for an administrator of the Gateway. What to do: approve each version of an action before you activate it.
- **New: a release promotes actions between Gateway groups.** The Releases screen offers the kind `action`. Approving a release approves the action
  versions in it on their target, so a release is approved only once those versions exist on their source, and the approver's name is what each target
  records. What to do: list the Store model an action changes before the action, when the target does not hold it yet.
- **New: `identity.home` in the console's `settings.yaml` names the Gateway group whose identity home the console signs people in through.** The console writes it when it first chooses a home (the home it already uses, or the first Gateway that joins), and an administrator changes it on the Users screen (the card **Identity home**, then **Change the identity home**) or with `dbdatakit console setup identity-home <gateway>`. A change ends the sessions of the old home, stops the tokens of MCP clients signed in through it and takes every role from its people at the console. A console of an earlier release refuses a `settings.yaml` with an `identity:` section. What to do: nothing on upgrade; people who used the old home are invited at the new one after a change.

## Windows and Entra sign-in are set on a screen

- **New: the Gateway's Identity home page has a card, Signing in from outside, for `identity.windows` and `identity.entra` of `server.yaml`.**
  Restart the Gateway (every instance of its group) after a save.
- **Changed: `identity.entra.clientSecret` is a `vault:` reference.** A Gateway whose file holds a `secret:`, `env:` or `file:` reference, or the
  secret itself, does not start: the message names `server.yaml` and the setting. Put the app's secret in a vault the Gateway has a connection to
  (a file in `vaults/` of its data directory, on every instance of a group; `docs/vaults.md`) and write `clientSecret: vault:<connection>/<path>#<field>`.
- **Fixed: Windows sign-in on a home under `/-/identity`, on the public listener.** Turning it on there made the home answer no request.

## A second machine joins a console at its install

- **New: `install.sh --system -- join ...` and `dbdatakit service install ... -- join ...` install a machine that joins a console on another machine.** The words after `--` are the join command the console printed. The host takes its `services:` from the services and groups the token names, and starts no service, a console included, until the join succeeds. `dbdatakit vm create ... -- join ...` does the same for a VM on Linux. Plain `dbdatakit join` on a machine whose host has started no service, with the install's four services in `host.yaml`, does the same instead of refusing `services.console`. What to do: nothing for a machine that is installed already.

## Console alerts and the identity home

- **Changed: a server whose answer to the console's checks cannot be read gets an alert of its own, and the other servers are checked as usual.** A malformed certificate, backup or link answer stopped the whole pass before. An alert that is kept while its server does not answer now keeps its severity after the console restarts (the state gains a column). What to do: nothing.
- **Fixed: a change of the console's identity home that fails leaves nothing behind.** When the console cannot record the new home, `identity.home`, the old home, its sessions and its client secret stay as they were, and the console's new client is removed from the new Gateway. What to do: nothing.

## Promotions, Gateway deploys and Store references make the checks they describe

- **Changed: a Runner package promoted into a production channel goes through the checks of a deploy there.** The Promote action (`POST /api/promotions`), a release's item and a version moved off a channel that left the list now stage the version held in the production channel, run the package's `preflight` when it declares one, and activate it through the Runner's administrator call, which refuses a version that has had no trial run where the group requires one (`require_trial_run`). A refusal leaves the version staged and held, and the channel serves what it served before. Preflight errors answer 409 with the code `preflight`; the same promotion with `confirmPreflight: true` (Activate anyway in the Promote dialog) activates it. What to do: run a trial of a version in a channel that is not production before promoting it into a group that requires one; a script that promotes into production handles the 409 and the 202 the promotion answers while the preflight or the runs in flight have not ended.
- **Changed: a release's item is done only once its version serves.** A runner item into a channel that is not production is published served, not staged; an item into production goes through the checks above and stops the release when the Runner refuses it or its preflight finds errors. What to do: when a release stops at a preflight's errors you accept, activate the held version on the Runner, then resume the release.
- **Changed: a deploy to a Gateway publishes in the channel it names.** `POST /api/deploys` to a Gateway with `channel` publishes the models, data sources, dashboards, reports and definitions in that channel and binds their slots there; an app goes through `PUT /api/v1/apps/{app}/channels/{channel}`. With no channel it goes to `prod`, as before; a channel that is not on the install's list is refused. What to do: a script that sent `channel` to a Gateway deploy and expected `prod` leaves it out. The Gateway serves models, data sources, dashboards and reports from `prod` only.
- **Changed: a Store value that points at another model is checked on write.** The Gateway reads the other model's rows on its own data source, and a value whose row is not there is refused with the rule `reference`, as a reference inside one model is. So is a value pointing at a model the Gateway does not serve. What to do: publish the referenced model to the same Gateway, and correct rows that point at rows that do not exist.
- **Fixed: the description of `depends_on` in the Runner's `package publish` operation names what the Runner takes:** `kind:name@version` or `kind:name`, not `name@range`. What to do: nothing.

## The suite's release formats and the Workspace server's settings have new schema names

- **Changed: `release/1` is `dbdatakit-release/1`, `release-images/3` is `dbdatakit-release-images/3`, `release-trust/1` is `dbdatakit-release-trust/1`, and
  the Workspace server's `workspace.yaml` starts with `schema: workspace-settings/1` in place of `schema: workspace/1`.** Each keeps its number and its
  fields. A file with the old name is refused with a message that names the file and the new name; nothing is converted. What to do: in each
  `servers/<instance id>/workspace.yaml` of the console's configuration repository that holds a Workspace server's settings, change the first line to
  `schema: workspace-settings/1`. The release files are written by the release, so there is nothing else to edit, except on a machine with an installed
  host service (the next entry).
- **An installed host service that accepts only `release-images/3` needs one upgrade by hand.** It refuses this release's `images.json`, from the console
  and from `dbdatakit upgrade`, and changes nothing. What to do on Linux, as root:
  1. Remove the host's container, which leaves the services running: `docker rm -f $(docker ps -aq --filter label=dbdatakit.host.self)` (`podman` in
     place of `docker` on a machine that runs Podman).
  2. Run this release's `install.sh` with `--system` and `--version <version>`. It keeps `/etc/dbdatakit/host.yaml` and starts the host from the
     release's host image.
  3. Upgrade the services: `dbdatakit upgrade --images /etc/dbdatakit/releases/<version>/images.json` (with `--admin <login>` for a state database on
     another server).

  On Windows, the host in the keeper's VM refuses `dbdatakit upgrade --release` the same way and runs on as it was. Where the VM has an SSH key
  (`--ignition`), run the three steps in the VM, with the release's files and images there. Without one, make the VM again with this release, as
  `docs/vm-keeper.md`, "What the keeper refuses", describes for a VM an earlier keeper made; the services' state stays in the old VM's data disk.

## The install's channels are its lifecycle

- **Changed: the channels list `channels.yaml` (`channels/1`) is replaced by the lifecycle `lifecycles/default.yaml` (`lifecycle/1`), and an old `channels.yaml` is refused, not converted.** Each channel has `kind:` (`development`, `test` or `production`) in place of `production: true`, and `may_read:` (a list of channels whose data it may read) in place of `reads_from:`. Every rule that treated a channel as production now asks whether its kind is `production`. A console whose configuration repository still holds `channels.yaml` refuses each action that needs the channels, naming `channels.yaml` and `lifecycles/default.yaml`; a Gateway or Runner with the file in its folder does the same until the console sends its folder again. A new install's lifecycle (`prod` of kind production, `test` of kind test and `dev` of kind development, both with `may_read: [prod]`) is written when the console starts and finds neither file. A read slot a non-production channel leaves unbound uses the binding of the first production channel its `may_read` names; a channel whose `may_read` names none has no such fallback. The `channels show` and `channels set` operations and `GET`, `PUT /api/channels` take and answer `kind` and `may_read` in place of `production` and `reads_from`, and their answer has no `is_default`. What to do: open the console's Settings, Channels page after the upgrade, give each channel its kind and the channels it may read (name there the production channel each channel read from before), and save: the save writes `lifecycles/default.yaml`, deletes `channels.yaml` and takes the old copies out of the servers' folders. An install that kept the list a new install starts with needs only the save.

## A Workspace repository is a workspace of several projects

- **Changed: every repository the Workspace server hosts needs `workspace.yaml` at its root (`schema: workspace/1`), which lists its projects by name, kind and folder.** A workspace is the git repository, and a project is a folder of it. A repository without the file is not served: `project add` and a project made from a git remote are refused with a message that names `workspace.yaml`, and a hosted repository that has no file serves no projects, while the list of projects names the repository and says why. A new project made on the server gets the file. What to do: for each repository added by `project add` or cloned from a remote, commit a `workspace.yaml` at its root that lists the one project at the root, such as `schema: workspace/1`, then `projects:` and `  orders: {kind: app, path: .}`. Repositories the server made already have the project at their root: add the same file there, on a draft that you merge.
- **New: one repository holds several projects.** `POST /api/v1/projects` (and `project create`, and the New project form) takes a `workspace` and a `path`. A new workspace name makes that workspace, with the project in the folder. A workspace the server hosts gets the project as a new folder, with its line in `workspace.yaml`, committed. A draft belongs to the whole workspace: every project of the workspace lists the same drafts, one commit and one merge take the edits of all of them, and checks, builds and the other calls of a kind run on the project's folder. A project's name is unique on the server. What to do: nothing.
- **Changed: a role a token holds for a project is held for its workspace.** The server checks the right to read, and every other role, on the workspace a project is in. What to do: nothing. The console gives no per-project roles.

## Sync's engine and drivers are shared libraries

- **Changed: Sync's engine and drivers are assemblies named `DbDataKit.Sync.*`.** `DbDataSync.TaskRunner`'s engine is `DbDataKit.Sync.Engine`, and `DbDataSync.State`, `.Tracking`, `.Planning`, `.Verification` and `.Drivers.<engine>` are `DbDataKit.Sync.State` and so on; the program `dbdatasync-runtime` and its package keep their names. A `driver.yaml` whose `base` names a type by its old assembly (`DbDataSync.Drivers.Jdbc.JdbcGenericDriver, DbDataSync.Drivers.Jdbc`) fails to load, naming the driver and the type, and says what to write; a `driver.csx` or transform script with `using DbDataSync.Drivers.MsSql;` fails to compile, naming the new namespace. What to do: write the new names, `DbDataKit.Sync.Drivers.Jdbc.JdbcGenericDriver, DbDataKit.Sync.Drivers.Jdbc` and `using DbDataKit.Sync.Drivers.MsSql;`.
- **New: a DuckDB file can be a replication's target, for a run on sample data.** A sync project in the Workspace still does not offer DuckDB as a target. Rows are staged into a table in the file with batched inserts and applied with `ChangeApply` (an incremental pass) or `DeleteInsert` (a reload). Each staging table numbers its rows from a sequence of its own, made in the file and dropped with the table. `dbdatasync library validate duckdb --connection <name>` now stages and writes a scratch table in the file, as it does on the other engines. What to do: nothing.

## What a task reported it read and wrote is kept as long as the run history

- **Changed: the Runner removes a task's recorded reads and writes once no run has reported them for the age of the run history.** Before, the rows were
  kept for good, so `lineage provenance` showed the outside systems of tasks whose runs were long gone. The age is 30 days, or what `state.retention`
  sets for the runs (`runs.run`); a figure for `runner.task_lineage` takes its place, and `forever` keeps every row. What to do: nothing, unless you want
  the rows kept longer than the runs: set `tables: { runner.task_lineage: forever }` under `state.retention` in the Runner's `server.yaml`.

## The Workspace's routes, operations and tools name workspaces, drafts and projects

- **Changed: the Workspace server's routes.** What belongs to a whole workspace is under `/api/v1/workspaces/{workspace}/drafts/{draft}` (the files by their path in the repository, changes, history, commit, push, pull, merge, events); a kind's calls, builds and previews are under `.../drafts/{draft}/projects/{project}/...`, where the files are also served by their path in the project's folder. A workspace is made with `POST /api/v1/workspaces` (with its first project at its root, or cloned from a `remote`), a project is added with `POST /api/v1/workspaces/{workspace}/projects`, and a workspace's git remote is `PUT /api/v1/workspaces/{workspace}/remote` and `POST .../fetch`. The list `GET /api/v1/workspaces` counts each project's `drafts` (it was `workspaces`), a draft list answers `drafts`, and a build's summary names its `draft`. The old routes under `/api/v1/projects` are gone, with no alias: a script that calls one gets 404 from the server, or 403 from the console's relay. What to do: change scripts to the new routes (`DbDataWorkspace/README.md`, "Workspaces and projects").
- **Changed: a project's name is unique in its workspace only.** The workspaces `sales` and `finance` may each hold a project called `models`; a new workspace may not take the name of one the server hosts. What to do: nothing.
- **Changed: the Workspace's operations and agent tools.** `workspace list|create|abandon|changes|commit|merge|check` are `draft ...`, and the console's tools are `draft_list_on_workspace` and so on. Every input names its `workspace` first, a draft is `draft`, and a kind's operations name the `project`; `file list|read|write|delete` take an optional `project` and, without one, a path in the repository. The roles are checked on the workspace. The local command `dbdatakit-workspace workspace list [--project]` is `draft list [--workspace]`. What to do: change scripts and agent instructions to the new names.
- **Changed: a build's record (`build-record/1`) names its `workspace`, `draft` and `project`.** It named the project and the draft as `workspace`. A version deployed before keeps the record it was signed with. What to do: nothing.
- **Changed: the note of a version deployed from the Workspace ends with `[workspace:<server>/<workspace>/<project>/<draft>]`.** A Runner's task panel links to the draft's Runs tab from it; a version deployed before shows no link. What to do: nothing.
- **Changed: the Workspace's screen addresses are `/<workspace>/<project>/<draft>/...`.** Ada's draft `ada-fix` of the project `models` of the workspace `sales` is at `/servers/<server>/sales/models/ada-fix/files`; a project made with its workspace at its root, `orders`, is at `.../orders/orders/ada-fix/files`. An address of the old shape `/<project>/<draft>/...` opens nothing. What to do: open the draft again from the Workspaces page and replace saved links.
- **Changed: the console's deploys name the workspace, the project and the draft apart.** `POST /api/deploys` takes `workspace`, `project` and `draft` (the draft was `workspace`); `GET /api/deploys` filters by `workspace`, `project`, `draft` and `build`, and each deploy it lists names the three; the agent tools `deploy_create` and `deploy_list` take the same inputs. A body of the old shape is refused, naming the fields. Deploys the console kept before are changed in place: the draft moves to `draft`, and `workspace` is the project's workspace, which then had the project's name. What to do: change scripts and agent instructions that call `POST /api/deploys` or `deploy create` to send `workspace`, `project` and `draft`.
- **Changed: the console's reads and development logins for a project are under `/api/workspace-catalog/{server}/{workspace}/{project}` and `/api/workspace-dev-logins/{server}/{workspace}/{project}`.** What to do: nothing; the Workspace's screens call the new routes.

## The Workspaces page shows each workspace with its projects and drafts

- **Changed: the Workspaces page has a card per workspace, not per project.** Each card lists the workspace's projects with their kind and folder, its drafts, and **New draft**; an administrator adds a project to the workspace from the card (a name, a kind, a folder) and removes one (asked twice). The draft of a workspace of several projects opens on its own page at `/<workspace>/<draft>`, which lists the projects, shows the changes of all of them under the project each file is in, and commits and merges them once; a project's page of such a draft links to it. A draft of a workspace of one project still opens on that project. What to do: nothing.
- **New: `DELETE /api/v1/workspaces/{workspace}/projects/{project}` (administrator) removes a project from its workspace.** Its line in `workspace.yaml` and its folder go in one commit on the workspace's branch, which the git history keeps. The project at a workspace's root, and any project of a workspace that follows a git remote, are refused with 409 and the reason; a draft made before keeps the folder until it is updated from the workspace. The console relays the call. What to do: nothing.

## Lineage ids name a deployment, and a Build package describes its models as nodes

- **Changed: the lineage ids of the suite's own objects are `dbdatakit://<deployment>/<kind>/...`; an id of the old form `suite://<instance>/<kind>/<name>` is refused, naming the file or the record.** Until deployments exist, the deployment is the service group's id, or `<group>~<channel>` for a dashboard or report the Gateway serves in one channel: a Gateway's data source is `dbdatakit://<group>/data-source/<name>`, a dashboard in `test` is `dbdatakit://<group>~test/dashboard/<name>` (every channel's node, production's too, now names its channel), and a Runner's task is `dbdatakit://<group>/task/<package>/<task>`. Build's `lineage/design.json` names its measures `<package>/semantic:<model>/<member>`, and the Runner names them in `<group>~<channel>` of the channel that serves the version. What is refused: a package's `lineage/design.json` with a `suite://` id (the Runner leaves its lineage out and says why in the answer's `problems`), a `check/1` file whose `dataset` is one, a knowledge item whose subject is one, a task's kept lineage line that is one (left out and named in `problems`), a graph kept in the `lineage` module, and a stored quality result for one (reading the check's results fails, naming the check). What to do: publish Build projects again so their packages carry the new ids; write any `check/1` file or knowledge item that names a `suite://` id again with the object's name or its new id.
- **New: a Build package's `lineage/design.json` describes each model as a node of the dependency graph.** The file (`package-lineage/1`, changed in place) gains `project` and `nodes`: for each built or native model, the tables it reads with their columns, the tables it writes with their columns, types and key, and its refresh plan's task, `expected_every` and `freshness` check. Each edge into a model's table names the model's node (`node`). A file whose `nodes` section has another shape is refused, naming the file and the place. What to do: nothing; publish a project again to add the section to its package.

## A Store model's package carries its lineage

- **New: a model's deploy package has `files/lineage/design.json`.** It holds each entity table with its columns on the slot `storage`, and the model as a node `entity-model:<name>` with the types the model declares, its key, and the entity models its references name. A Runner names the tables with the connection the channel binds to `storage`, so the console's Lineage page shows them. What to do: build and publish a Store project again to add the file to its package.

## A key call is a relationship

- **New: a surrogate key call is read as a relationship.** When a model's query calls another model's key (`date_key(s.sold_on) AS date_key`), the lineage of the project has a key edge from the owner's key column to that column, so a Build package published again shows it on the console's Lineage page. A semantic file that uses both models joins them on it without a `relationships:` entry, when the owner's `grain` is the key's column; `project show semantic` marks it `key call` (`origin: key`), and `connection check` tests it for orphan keys and a repeated key. A fact that now reaches one model by two paths is refused as `ambiguous_relationship`. What to do: publish Build projects again for the key edges; give the relationships an `x_role` in the semantic file where the compile says a join is ambiguous.

## A sync project's Sample tab runs the replication

- **New: the Sample tab of a sync project runs the replication on its sample source tables and shows the target rows.** The run is from one DuckDB file to another in the Workspace's process, so no database is opened. Source filters and column expressions run in DuckDB; one DuckDB refuses is left out and the tab says so. Scripts, hooks, columns from a relationship and writers other than `ChangeApply` and `DeleteInsert` are not run. The answer of `POST .../sync-sample` has the new fields `targets` and `runError`. The Workspace server's program now includes Sync's engine. What to do: nothing.
- **Fixed: a replication into a DuckDB file lost rows on every pass after the first.** The staging table's ordinals continued from earlier passes, and the writer, which works in chunks from 1 to the staged row count, skipped the rows above it while the pass ended as succeeded. Each staging table now numbers its rows from 1. What to do: load a DuckDB target made by an earlier build again.

## A Sync package's lineage names tables by slot

- **Changed: a Sync package's `lineage/design.json` names each table by the slot its connection becomes, and describes each mapping as a node of the dependency graph.** The Runner names the tables with the connection the channel binds to the slot, so the Lineage page shows the databases a channel really uses and a run joins its table whatever the channel binds. The file gains `project` and `nodes`: for each mapping, the tables it reads with their columns and the table it writes with its columns, types and key. A read slot a channel leaves unbound takes its production channel's binding in the Lineage page, as a run does. A relationship's joined table is now an edge into the target, and its columns no longer show as columns of the source table. What to do: build and publish a sync project again.

## Lineage shows a served entity model once

- **Changed: a Gateway's lineage names a served entity model `dbdatakit://<group>~prod/entity-model/model-<name>/<name>` (it was `dbdatakit://<group>/entity-model/<name>`), and the console shows one node where a Runner runs the model's package and a Gateway serves the model.** What to do: a script or saved link that names the old id in `lineage impact`, `lineage provenance` or `?node=` takes the new one.
- **Changed: a Runner's lineage ids start with the group's instance id (`dbdatakit://runner-<guid>/...`, `runner-<guid>~<channel>`), not the group's name (`main`).** Two Runner groups with no `group:` line no longer get the same ids. What to do: a script or saved link that names a Runner's node id takes the new one.

## The Lineage page lists what each definition reads and writes

- **New: a Runner's lineage has a `definitions` list.** For each version a channel serves, it holds every definition of the package (a Build model, a replication mapping, an entity model) with the tables it reads and writes, named as in the graph. `GET /api/v1/lineage` on a Runner, `GET /api/lineage` on the console and the operation `lineage show` send it, and the console's Lineage page lists it under the graph. What to do: nothing; a package published before without a `nodes` section in `lineage/design.json` adds no entry until it is built and published again.
- **New: a Gateway's lineage has a `definitions` list too.** For each version of a semantic model, an app or a dashboard or report that a channel serves, it holds the definition with what it reads and writes: a semantic model the tables of its data sources, with the columns its members use; an app the semantic models and entity models its manifest lists; a page the semantic models and Store models it queries. A page's read, and an app's when the app is views alone, lists the members its widgets use, with each member's catalog type when the same Build project builds the model. The Workspace's build writes each as `lineage/design.json`, sent with the version (an app's is one of its package's files). What to do: nothing; a version published before adds no entry until it is built and published again.
- **Changed: the Gateway's lineage names a served semantic model and its measures and attributes in production, with the project that published it.** The model was `dbdatakit://<group>/semantic-model/<name>` and is now `dbdatakit://<group>~prod/semantic-model/<project>/<name>`, the same id its node has in `definitions`; a member was `dbdatakit://<group>/semantic/<model>/<member>` and is now `dbdatakit://<group>~prod/semantic/<project>/<model>/<member>`. A model whose version carries no node (set up in the Gateway's configuration, or published before) has no project: `dbdatakit://<group>~prod/semantic-model/<name>`. What to do: a reference you keep to a served model or member by its old id names no node any more; write the new id.
- **Changed: the `nodes` section of `lineage/design.json` refuses a read or a write that is neither a table, a node nor a definition's name (`semantic-model:sales`), naming it.** What to do: nothing for a file a build wrote.

## Build and Sync open their connections with the shared connection code

- **Changed: a Sync connection bound by a Runner's channel takes the bound connection's TLS, timeouts and properties.** A replication set's task
  reads the bound connection's definition as the Runner keeps it: its `tls` section, when it writes one, decides encryption and certificate checks
  (a connection in Sync's own form still says them in its properties), its `timeouts` replace the file's, and its `properties` go over the file's.
  What to do: a bound connection whose server has a certificate the Runner does not trust needs `tls: { verify: false }` or its `ca_file` in the
  console's connection, not in the Sync project's file.
- **New: a Sync replication set reads a source through the ODBC proxy.** A connection file `engine: odbc`, `access: readonly` with an
  `odbc_proxy` section (no address or login) loads as a source; in a Runner task the Runner opens it and the set reads it a whole table at a time
  (`BatchReload`). Outside a Runner task it cannot be opened. Before, Sync refused such a file. What to do: nothing.
- **Changed: Build opens a DuckDB or ODBC origin with the shared providers.** An ODBC origin's string gets the connection file's TLS settings over
  it, as a SQL Server or PostgreSQL login does (a SQL Server or PostgreSQL ODBC driver's `Encrypt`, `TrustServerCertificate` or `sslmode` in the
  login no longer decide by themselves), and the driver's read-only attribute is asked for on a read login. What to do: an ODBC origin whose server
  has a certificate that is not trusted needs `tls: { verify: false }` in its connection file.
- **Changed: a Flight SQL login no longer reads its token from an environment variable or a program.** `token_env` and `token_command` are gone
  from the Flight SQL login grammar, for Build's origins and everywhere else; a login that has either fails, naming the option. What to do:
  write the token in the login as `token=...` and keep the login in the vault (the Runner resolves its `vault:` reference); a token that
  expires is renewed outside the suite and written to the vault.

## A move that breaks a reader is held until it is confirmed

- **New: a publish, activation, switch or rollback of a Runner package that removes or retypes a column another definition reads is held with a warning naming each reader.** The Runner answers 409, code `compatibility`, with the `findings`, and the same call with `confirm_compatibility: true` goes ahead; the Runner keeps the confirmation in its audit (`runner.package.compatibility`) and in the note of the move. A publish to stage is stored with a hold naming the readers, so it waits for an administrator's activation. Every activation runs the check again, so a staged version whose reader was published while it was staged does not activate by itself: it waits behind a hold naming the reader. A version that removes a column no definition reads moves with no warning.
- **New: the console checks a move on a Runner against the Gateway groups linked with it** (their semantic models, apps, dashboards and reports), as the person who makes it, and keeps a confirmation in its audit (`compatibility.confirm`). The console's promotions and deploys, and the tools `deploy_create` and `deploy_activate`, take `confirmCompatibility` (`confirm_compatibility`). A Gateway group that does not answer is a line of the warning, not a refusal.
- **New: the Runner's Packages screen shows a held move's readers** in its activation, switch, rollback and Promote dialogs, with **Go ahead anyway**, and shows the hold a staged version waits behind (`hold` of a channel's `staging`).
- **New: `POST /api/v1/definitions/integration/{name}/compatibility` on a Runner** answers what a move would change in the package's nodes and which readers it breaks, without the move (a viewer's).
- **Changed: a slot that no channel binds names its tables in its own package**, as `<engine>://@<slot>@<package>@<deployment>/...`, so two packages that leave a slot of one name unbound are no longer joined in the lineage. The Runner's `problems` still names the unbound slot.

## A Sync mapping reads several sources into one table

- **New: a Sync table mapping may list several sources and declare a `sourceColumn`.** Each source is a connection with its own schema and table, and an optional `name` (the connection's name when left out). Every row gets its source's name in the source column, which leads the target's key; a pass of one source replaces only that source's rows, and each source keeps its own position. The sync project's mapping page has a Sources card to add and name them, and the Runner's `preview` and `try-strategy` tasks take a `source` input. A source with no position loads in the pass itself, with the mapping's Bulk Load reader, from a position captured before it is read; no Bulk Load batch is queued for it. A mapping of several sources with no `sourceColumn`, or with `defaultSegmenting`, is refused when it is saved, naming the mapping. What to do: nothing for a mapping of one source (`DbDataSync/docs/replication-concepts.md`, "Many sources into one table").

## Peers are named in SPIFFE's form

- **Changed, a clean break: a trusted suite peer's certificate names it `spiffe://<trust domain>/<kind>/<group>/<instance>`**, such as
  `spiffe://suite.example.com/runner/eu/runner-1`, in place of `dbdatakit:runner:eu:runner-1`; a console, a host and a Workspace have no group
  segment (`spiffe://suite.example.com/console/console-1`). The names change everywhere they appear: the signer's protocol and records, the
  published policy's issued and revocation lists, the console's `instances.yaml` (`peer:`), the host API's `config` answer, link books, OpenBao's
  certificate roles (`allowed_uri_sans: spiffe://suite.example.com/runner/eu/*`) and the vault's audit search. A certificate, a signer's records or
  an `instances.yaml` entry with a name of the earlier form is refused, with a message that names it. What to do: set the install up again and join
  each server and each machine again. This release also brings the key list ("Replaced keys are refused" above), so it is done once.
- **New: the trust domain.** The administrator names it in `host.yaml` on the console's machine (`signer: { trust_domain: suite.example.com }`)
  before the signer's first start; without it the signer makes one (`dbdatakit-7f3a9c21e0b4`). The signer writes it into the suite's root, and it
  never changes. What to do: add `signer.trust_domain` before setting the install up again if you want a name of your own.
- **Changed: a Runner or a Gateway that joins with no group is in the group `main`**, the group its settings already default to, and the console
  lists it there. What to do: nothing.

## A change to a served model that breaks what people saved is held until it is confirmed

- **New: a Gateway holds a publish, activation, switch, rollback or retirement of a semantic or entity model that drops or retypes a member something uses.** It answers 409, code `compatibility`, with the published definitions that use it (`findings`) and the saved dashboards, reports and queries counted per member (`saved_readers`). The same call with `confirm_compatibility: true` goes ahead. What to do: a script that publishes or removes a model sends the confirmation when it means to break its readers.
- **New: opening a saved dashboard, report or query says which member its model no longer has.**
- **Changed: what was saved before this version is counted only after it is saved again.**

## A Sync source that does not match its mapping

- **New: a Sync table mapping takes `onMismatch` (`fail`, the default, or `skip`), and a column mapping takes `default` or `defaultNull`.** A source does not match when its table is not there or lacks a mapped column that has no default; `fail` stops the run naming the source and the column, and `skip` leaves that source out with a warning. A default fills a column for a source that lacks it. The set's preflight reports the same, and the mapping's page in the Workspace edits the keys (`DbDataSync/docs/replication-concepts.md`, "A source that does not match").
- **Changed: a run reads a source's column list before it reads the source, and a mapped column that is not there ends the run with that message, not with the database's error.** What to do: nothing; to keep such a mapping running, give the column a default or set `onMismatch: skip`.

## A step that drops a column asks the compatibility check

- **Changed: Build's `apply_plan` on a Runner and a Store model's contract are held with a warning naming every node that reads a column they take away, and go ahead once each is confirmed.** The readers are the nodes of every kind the Runner's group and the Gateway groups linked with it serve, in every channel: Build models, replications, entity models, semantic models, apps and pages (a page or an app through the model it reads). The console answers 409 with code `compatibility`, `findings`, `not_checked` and `confirm` in place of `consumers_refused`; `consumers` stays, one entry per reader or server. What to do: confirm each reader in `allow_consumers` (Build) or `allowConsumer` (the contract) by its node id, `<name>@<channel>` or its name; a server that did not answer is confirmed as `server:<name>`, which replaces `gateway:<name>`.
- **Changed: `dbdatabuild connection deploy --allow-consumer` takes a node id, `<name>@<channel>`, a name, or `server:<name>`** (it took `gateway:<name>`). DDB-444 names each reader and the model a page reads it through; the apply's document records the confirmations in `consumers_allowed`. What to do: replace `gateway:<name>` with `server:<name>` in scripts.
- **Fixed: a page's `store` query depends on the entity model it reads** (`entity-model:<name>` in its `depends_on`), not on a semantic model of that name, so the page can be published when the entity model is active in the channel.

## The console no longer offers Build's commands to an agent

- **Removed: the Agents screen's "The build helper" card and the choice of a Build server, project and draft in a chat, with the routes `GET /api/agents/build-targets` and `POST /api/agents/build-helper/install`; `POST /api/agents/conversations` takes `agent` and `title` only.** They called a Build server, which no longer exists, so none of them worked. An agent made from one before (`agents/build-helper/`) names tools that do not exist and is reported by `agent check`. What to do: delete `agents/build-helper/`, `skills/dbdatabuild/` and `build-surface.json` from the console's directory if they are there, or edit the agent to name the Workspace's operations.

## An approved agent step runs with the roles held when it is approved

- **Changed: a step of the console's built-in agent that waited for approval is checked against the person's roles again once they answer.** It ran with the roles held when the step was asked, so a role taken away, or an account switched off, while the step waited had no effect on it. What to do: nothing.

## A Build model that reads the table a replication mapping writes

- **New: a mapped Build model may name the replication mapping of a Sync project in the same workspace that writes its table** (`replication: <sync project>/<replication>/<mapping>`, with `connections:` naming the Build connection it reads through). Its name, columns and grain come from the mapping's column cache; the Workspace's check resolves it through `workspace.yaml` and reports a reference to a missing project, replication or mapping, or to a mapping with no cached columns, at the model file. The format `build-model/2` changed in place. What to do: nothing for existing models. In a Workspace model's form, **Replication mapping** offers the mappings of the workspace's Sync projects.
- **New: a Build package carries `rendered/replications.json` (format `build-replications/1`) when a model names a mapping, and Build's `preflight` warns, naming both slots, when the channel binds the Build connection's slot and the Sync package's target slot to different connections.** A Runner task can ask which connection its channel binds a slot of another package to (the protocol call `SlotBinding`, a name only). What to do: publish the Build project again from the Workspace after adding such a model; a package published from the command line outside a workspace cannot resolve the reference.

## Only servers read secrets and sources by the trust policy

- **Changed: a `read_secrets` or `read_source` rule of `trust-policy.yaml` (`trust-policy/1`, changed in place) names a Gateway, a Runner, a Workspace or an ODBC proxy as its caller.** A rule that names a console, a host, a vault node or a reconciler fails to read, naming the file and the line, so the console refuses to publish the policy. A peer grants no such read whatever its copy says, and a zone's reconciler removes the role it wrote for one. What to do: remove such a rule from `trust-policy.yaml`; nothing else needed it.

## A Build project reads a source behind the ODBC proxy

- **New: a Build project's connection file takes an `odbc_proxy` section** (`engine: odbc`, `access: readonly`, no address or login). In a Runner task the Runner opens it and the task reads its rows and its catalog (tables, columns, primary keys) through it, with parameters written `@name`; outside a Runner task opening it fails naming the connection. Before, Build refused such a file. What to do: nothing.

## One backup set for every server

- **Changed: under the host service every server writes a snapshot every day into `/etc/dbdatakit/backups/<service>` and keeps seven.** Each
  snapshot holds the server's state and a copy of the part of its volume a restore needs (`volume.json`, `volume/`), never a key. The host mounts
  the folder at `/backup` in each service's container, so each container is made again at the host's next start. Keep the folder on another disk, or
  copy it off the machine. How often and how many: the Restore page's State tab, card Backup set, or the operations `backup-set show` and
  `backup-set set` (`backup.yml` of the console's configuration repository). A server run as a program writes into `<directory>/<service>` of that
  set, or where its own `state.housekeeping.backup_directory` says (`docs/backup-and-recovery.md`, "The backup set").
- **New: the Monitoring page shows how old each server's newest snapshot is**, with a warning when it is more than twice its interval old or no folder
  is set, and a failure when the last one failed, with why.
- **New: a server writes no snapshot when the disk of its backup folder would keep less than 1 GiB free** beside room for one more snapshot as large
  as its newest; the Monitoring page says how much is free and how much is needed. What to do: free space there, lower `keep`, or move the folder.
- **New: `every_hours` of the backup set is from 1 to 720 and `keep` from 1 to 100**, and a server run as a program refuses a set's folder inside its
  own volume (its report says why). What to do: nothing, unless a value outside those was set.
- **Changed: the console holds back a server whose `connection` holds a password written out** (a Gateway's `state.connection` with
  `Password=hunter2`), as it already did for `password:` and `connection_string`, and no snapshot copies a configuration file that holds one
  (`volume.json` names it). What to do: replace the value with a secret reference (`Password=secret:state-db`).

## A server's role ceiling is in the signed policy, not its certificate

- **Changed: a trusted suite peer's certificate carries exactly one URI, its name, and a server's role ceiling is listed by the signer in the signed policy (`published-policy/1`, `signer-records/1`, both changed in place), under `ceilings`, by the server's name.** The signer writes it from the join token it recorded and keeps it through each renewal; `ceilings` in `trust-policy.yaml` fails naming the line, so the console cannot raise a ceiling. A certificate of an earlier release carries the ceiling as a second URI (`dbdatakit-ceiling:...`) and is refused by every peer. What to do: forget each server and machine on the console and join it again with a new join token; to change a server's ceiling later, join it again with a token that names the roles you want.

## A Build run can start the replication mappings its models read

- **New: a run on a Runner can start a task of another package in its channel and wait for its end** (the runner protocol's `StartTask`, `Run.StartTaskAsync(package, task, inputs)` in `DbDataKit.Jobs`). A Build package may start the task of a replication whose mapping one of its models reads (`rendered/replications.json`), with `run_all: true` and `mappings` naming those mappings; the Runner refuses any other start, naming the package, the task and why, and refuses a run in the sandbox. The started run names the run that started it in the run history, in `run show` (`parent_run`) and on the Runner's Runs page (**Started by run**); cancelling the caller cancels it; a Runner with one run slot runs both; a chain of starts is bounded by the trigger chain depth (`docs/channel-bindings.md`, "A run starts a task of another package"). What to do: nothing.
- **Changed: the state module `runs` adds the column `run.parent_run_id`.** The upgrade adds it; earlier runs have none.

## The trust policy names the machine of every vault node

- **Changed: an OpenBao node runs only on a machine the trust policy names, the console's own included** ([docs/vaults.md](vaults.md#a-zones-vault)). `trust-policy/1` changes in place: a zone with no `vault:`, or an `openbao` vault with no `nodes`, is refused naming the file, the line and the zone, where it used to mean one node on the console's machine. A policy with no zones names its one zone's vault under a new top-level `vault:` (`vault: {nodes: [{machine: console-1.example.com}]}`), which the published policy and its parts carry (`published-policy/1`, in place). The signer takes a node's machine from the policy alone: the key `console_machine` left its `vault`, `seal`, `seal-set-up` and `seal-state` calls, and a policy that no longer names a machine revokes its node's and reconciler's certificates, for zone `main` as for the others. What to do: the host of a new console's machine writes the top-level `vault:` at its first join (`setup invite host --machine <name> --vault-node`); on an existing install, add to `trust-policy.yaml` the console's machine, by the name `dbdatakit host list` shows, under `vault: nodes:` when the policy names no zones, or under the `vault: nodes:` of each zone that named none. Until you do, that zone runs no node and its secrets cannot be read; the Trust policy screen marks it.

## A workspace lists its releases

- **Added: the workspace file (`workspace.yaml`, `workspace/1`) takes `releases:`, a list of the paths of the workspace's release files (`release/1`).** A release file names the projects a release includes, the service groups and connections a deployment of it names, and what it offers; cutting a release will write its version and needs. The Workspace reads the section strictly: a path that is not a file of the repository, or one listed twice, fails naming `workspace.yaml` and the line. What to do: nothing; a workspace file without `releases:` reads as before (`DbDataWorkspace/README.md`, "Releases").

## A Sync mapping writes one source into several targets

- **New: a Sync table mapping may list several targets, each with an optional `name` (the connection's name when left out).** Each pair of a source and a target runs on its own and keeps its own position, so a target that fails does not stop the others: the run logs `the target '<name>' failed` and ends failed once the other targets are written. A pair with no position loads in the pass itself, with the mapping's Bulk Load reader. A target past the first has its columns read from its own catalog in each run, so targets on different engines write with their own types. The sync project's mapping page has a Targets card to add and name them, and the set's `provision` plans every target. A mapping of several targets is refused, naming the mapping, when its reader discards the changes behind a position (`PgLogicalSlot` with `advanceSlot: true`, `TriggerAudit` with `pruneAcknowledged: true`), when it is saved and when it runs. What to do: nothing for a mapping of one target (`DbDataSync/docs/replication-concepts.md`, "One source into several targets").
- **Changed: a Sync mapping keeps each position under a key that names its target as well as its source, with one target or several.** Adding, removing or reordering targets leaves the other targets' positions as they were. A position stored before this version is under the old key and is not carried over: each mapping loads its target again once, on its first pass after the upgrade, as a new mapping does. What to do: nothing; expect that one load for each mapping, and run it at a quiet time for a large table.

## A run of a Sync replication can be limited to named mappings

- **New: a run of a replication's task takes `mappings`, a JSON list of mapping names, with `run_all`.** It makes one pass of each and ends. While a run of the task is going, it is queued behind it and not refused (`DbDataRunner/README.md`, "Running named mappings of a replication").
- **Changed: a replication set published by this version has the key `wait_for_running` on the drain's input `mappings`, and an older Runner refuses the package.** What to do: upgrade the Runners before publishing replication sets from this version.

## A group keeps what it serves by deployment

- **Breaking: the state module `definitions` of every Runner and Gateway group keeps what is served by deployment and names each channel by a stable id, and does not convert what it kept by channel name.** When a Runner or a Gateway first opens its state after the upgrade, the module's new version drops what each channel served, its activation and staged holds, the instance status and the events; every published version and its files stay. The service starts and logs a warning naming the state database and the module `definitions`. The Packages screen of the Runner and the Gateway's definition screens show nothing served, and no task runs, until a version is served again. What to do: after the upgrade, publish each definition again, or promote a stored version again, to every channel that served it (on the Runner's Packages screen, **Switch** to the version in each channel; on the Gateway, publish it from the Workspace again). Nothing else changes: the routes, the commands and the screens name channels as before.

## A release's need names the readers that may read any member

- **Added: a need in a release file (`release/1`) takes `any_member`, the readers of the release that may read any member of the model it needs, each as `<project>/<kind>:<name>` (a dashboard with semantic SQL, an app with code).** A need with `any_member` may leave out `reads`. A reader written another way fails, naming the file, the line and the need. Nothing to do for a file that has no such key.

## A Build refresh runs the replication mappings its models read

- **New: a refresh on a Runner runs, before its loads, the mapping of each periodic replication that a loaded model reads, and the loads that read its table start once that run has ended.** The run is the Sync package's replication task in the same channel, with `run_all: true` and the mapping; when the replication's own run is going, it waits for it and then runs. A failed run skips the models that read the table (`skipped: upstream failed`, naming the mapping) under the plan's `on_failure`. A continuous replication's mapping is not run. `connection refresh` on the command line runs no mapping and says so. The JSON document of `connection refresh` adds `mapping_runs` and a `mapping` on each result (`DbDataBuild/DESIGN.md`, "Mapping runs in a refresh"). What to do: nothing.
- **Changed: `rendered/replications.json` (`build-replications/1`) records `continuous` for each reference, and `rendered/<connection>/loads.yml` carries a `replications:` list when a loaded model reads such a mapping.** A package published before this version is refused by a Runner of this version, naming the file and saying to publish it again. What to do: publish each Build project that reads a replication mapping again from the Workspace.
- **New: Build's `preflight` warns when the Runner would not run a mapping the package's models read in the channel**, naming the mapping, the Sync package and the reason; the runner protocol adds `CheckStart` (`Run.StartRefusalAsync` in `DbDataKit.Jobs`), which answers whether a start would be allowed and starts nothing. What to do: nothing.

## A Runner keeps a task's records by deployment

- **Breaking: the Runner's state modules `runner_progress` and `runner` keep a task's progress, task projection, trigger cursors and task lineage by deployment, and do not convert what they kept by channel name.** When a Runner first opens its state after the upgrade, the modules' new versions drop those tables and start empty, and the Runner logs a warning naming each module. Every task starts with no checkpoint, state value, processed-file ledger, idempotency key, dead letter, waiting webhook or step and unit result; no task is scheduled until its version is activated again; each trigger follows what happens after that. Queued runs, schedules' positions and pauses kept under the old owner `<package>/<channel>` are no longer read. What to do: after the upgrade, activate each package's version again in each channel (**Switch** on the Runner's Packages screen), check the first run of each task that resumes from a checkpoint and set or rewind its checkpoint on the task's page where it should not start over, and pause again the tasks that should stay paused.
- **Changed: the state module `runs` adds the columns `run.deployment` and `run.task`.** A task's run history is read by its deployment, so it stays whole when its channel is renamed; a run keeps the channel's name when it ran. Earlier runs have no deployment: they show in the channel's run list and not in a task's history.
- **New: a Runner runs the tasks of each named deployment registered in a channel it serves, beside the channel's own deployment.** With `sales-eu` and `sales-us` in `prod`, the task `refresh` of one package runs in both, each with its own checkpoint, run history and pause (`docs/publishing.md`, "Deployments and the channel id").
- **Changed: a Runner's run is recorded under the job id `<package>/<deployment key>/<task>`, not `<package>/<channel>/<task>`.** Two named deployments of one channel are two jobs, so a failed-run alert of one no longer hides or recovers the other's; an alert's message names the task as `sales/prod/refresh in deployment sales-eu` (or `sales/prod/refresh` in the channel's own deployment), and the run API, `runs list --json` and the Runner's Runs page name a named deployment (`deployment`). Runs recorded before keep the old job id and are not read by the failed-run alerts: an alert raised for one is told as recovered once after the upgrade, and the task's next failed run raises it again. A query of the run history by the old job id (`GET /api/activity/runs?job=`) finds only runs recorded before. What to do: nothing.

## A channel cannot be renamed

- **Changed: the console refuses a save of the channels list that leaves out one channel and adds another.** `channels set` answers 409 with the code `rename`, and the **Settings, Channels** page no longer lets a saved channel's name be edited; a list that removes one row and adds another shows why it cannot be saved. The knowledge and agents tables, a Gateway's app instances and the progress of a stand-alone run name a channel by its name, so a new name would leave them under the old one. A save that only adds channels, or only leaves channels out, works as before. `DefinitionDeployments.RenameChannel` is gone. What to do: to put `qa` in place of `test`, save the list with `qa` added, save it again without `test` and confirm, then move each item left under `test` to `qa` with **Move** under "Left under channels off the list" (or `channel-orphan move`). A script that saved a new list in one call makes the two saves.

## A Build slot bound to a connection with a user and a password

- **Changed: a Build package's slot can be bound to a connection whose login is a user and a `password_secret`, such as a Sync project's target.** The Runner writes `DBDATAKIT_BUILD_<SLOT>_READ` and `_WRITE` as a whole connection string, made from the connection's address, `tls:`, timeouts and `properties:` with the user and the password. Before, the variable held the bare password, and the refresh failed with `ConnectionPolicyException`. This works for SQL Server, PostgreSQL, MySQL, MariaDB and Oracle connections; for another engine the run is refused, naming the slot, the connection and the engine. What to do: a Build project that reads what a replication writes can bind its slot to the replication's target connection, instead of a second connection that holds a whole connection string.

## A load a refresh skipped is a skipped unit

- **Changed: on a Runner, a refresh's load that did not run is recorded `skipped` in the run's units, with its reason as the error** (`upstream failed: the run of the mapping ... failed`). Before, it was recorded `completed`, and a retry of the run did not load it. A job's unit body can now throw `UnitSkippedException(reason)` to record its unit skipped. What to do: nothing; a script that reads `GET /api/v1/runs/{id}/units` sees `skipped` for these loads.
