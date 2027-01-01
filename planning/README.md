# Planning

The one index of open work. Each subject has a file `planning/<SLUG>.md` with its goal, what exists, its tasks (`<SLUG>-<n>`, in priority order), what it
needs from other subjects, its proposed decisions (`<SLUG>-P<n>`) and the shared areas it touches. How the work is run, and who may edit what, is
[ROLES.md](ROLES.md). How the product works, and why, is in the product documentation (`docs/`, the READMEs), never here.

Subjects in priority order. The owner sets the order, the status and the assignment.

| # | Subject | Goal | Status | Assigned |
| --- | --- | --- | --- | --- |
| 1 | [TRUST](TRUST.md) | One way for trusted suite peers to trust each other: a signer with an offline root issues every peer a certificate, every call between peers is mutual TLS, and one signed policy says who may call what | ready | unassigned |
| 2 | [OPENBAO](OPENBAO.md) | Secrets kept in OpenBao, one cluster per zone (one node by default), or the customer's own vault, read by each DbDataKit service with its suite certificate under the suite's policy | ready | unassigned |
| 3 | [CTRIMAGE](CTRIMAGE.md) | A spike proves the design; the four services run from images on one Linux base, one per service with its own user; state on SQL Server or PostgreSQL; the old install paths gone | active | unassigned |
| 4 | [CTRHOST](CTRHOST.md) | A small host service on Linux and Windows starts and upgrades the containers, gives each its own key and endpoint, and on Windows serves them through HTTP.sys with Windows sign-in | next | unassigned |
| 5 | [CTRSANDBOX](CTRSANDBOX.md) | Sandboxed runs start beside the service containers from their own image, each with its own folder, and reach the Runner's socket directly | queued | unassigned |
| 6 | [KERBEROS](KERBEROS.md) | The containers sign in to SQL Server, PostgreSQL and HTTP with a keytab made from a service account's password, and accept Windows sign-in on Linux | queued | unassigned |
| 7 | [ODBCPROXY](ODBCPROXY.md) | Windows-only and 32-bit ODBC drivers, and SSAS, are read through a read-only Windows proxy, joined to the suite, that the console configures | queued | unassigned |
| 9 | [TRUSTZONES](TRUSTZONES.md) | The console links Gateway and Runner groups; Serving asks Work through an outbox; Work tells and reads Serving; logins per service | next | unassigned |
| 10 | [CERTIFICATES](CERTIFICATES.md) | Certificates a company CA issues for the endpoints outside clients use, in open designs; calls between trusted suite peers use TRUST's suite certificates | active | unassigned |
| 11 | [ALERTING](ALERTING.md) | Failed runs, checks, approvals, a silent console or a dead server reach a person, from the console and from each service | queued | unassigned |
| 12 | [DATAQUALITY](DATAQUALITY.md) | The checks of replications, Store models, data sources and catalogs are evaluated; a blocked dataset keeps its last good version served | queued | unassigned |
| 13 | [AUTHORING](AUTHORING.md) | Everything the deleted servers did is done from Workspace projects, with browser stories | queued | unassigned |
| 14 | [SYNCAUTHORING](SYNCAUTHORING.md) | A Workspace sync project's replications are authored in the Sync screens restored as its Designer, with Files beside it as the fallback | queued | unassigned |
| 15 | [PAGEFORMAT](PAGEFORMAT.md) | `page/1` replaces `dashboard/1`, `report/1` and `view-spec/1` | queued | unassigned |
| 16 | [PUBLISHING](PUBLISHING.md) | Every kind on the one publish API: per-kind routes gone, apps by file, the approver's signature, `blocked_by_check` | queued | unassigned |
| 17 | [SUBSCRIPTIONS](SUBSCRIPTIONS.md) | Subscriptions run as Runner tasks, as the subscriber | queued | unassigned |
| 18 | [REPORTCATALOGS](REPORTCATALOGS.md) | Reports on outside report servers found in the suite: a Runner task reads each catalog, the Gateway shows it per person, each entry links out | queued | unassigned |
| 19 | [APPHOSTING](APPHOSTING.md) | Host names, modules and apps on the Gateway's listeners: one front door, host bindings, certificates per name | queued | unassigned |
| 20 | [BACKUPRESTORE](BACKUPRESTORE.md) | One backup set, one key backup, one restore drill in CI | queued | unassigned |
| 21 | [KNOWLEDGE](KNOWLEDGE.md) | Knowledge served by the Gateway and authored in the Workspace | queued | unassigned |
| 22 | [CHANNELS](CHANNELS.md) | Sync trial runs from the Workspace; previews removed on merge (Build test targets moved to RELEASES) | queued | unassigned |
| 23 | [SEMANTICS](SEMANTICS.md) | Semantic models checked, typed, described and configurable; SSAS bounded | queued | unassigned |
| 24 | [MASTERDATA](MASTERDATA.md) | A change feed on the store module, native entity ids, instances, entities over Flight SQL | queued | unassigned |
| 25 | [RUNNER](RUNNER.md) | Runner limits and accounts, Sync state on the target, lineage retention, availability tests | queued | unassigned |
| 26 | [CODECLEANUP](CODECLEANUP.md) | No dead code or stale docs of the deleted servers; the old state path gone | queued | unassigned |
| 27 | [FABRICSERVING](FABRICSERVING.md) | A Fabric warehouse as a Gateway data source, signed in with Entra; close to working, low priority until the product is consistent | open design | unassigned |
| 28 | [AGENTTOOLS](AGENTTOOLS.md) | What an agent can do in the console and the Gateway, over MCP or embedded, as the person: one implementation per operation, data rules per channel, the MCP endpoints and their tools | queued | unassigned |
| 29 | [SAMPLEDATA](SAMPLEDATA.md) | Sample data for every model (by query or generated from structure and hints) to run transforms, build tests and stand in for real data | queued | unassigned |
| 30 | [CLI](CLI.md) | Fewer programs for a person to run, each keeping only the commands that run and configure the services; Build, Sync and the Store are called as libraries | queued | unassigned |
| 31 | [DOCSREVIEW](DOCSREVIEW.md) | Reference docs the owner approves, and every doc and plan checked against them | queued | unassigned |
| 32 | [WORKSPACEISOLATION](WORKSPACEISOLATION.md) | The Workspace service calls no other service and holds no login to a data system; the control service deploys what it builds | queued | unassigned |
| 35 | [SANDBOX](SANDBOX.md) | Author code runs sandboxed and reaches outside systems only through hosted connections; testable on the Workspace with no live system | active | unassigned |
| 36 | [CI](CI.md) | A pull request runs only what its change touches; everything runs weekly and on demand; a stable release needs a green full run; flakes are tracked to a fix (draft) | queued | unassigned |
| 37 | [SYNC](SYNC.md) | Sync after the Designer: watching and operating runs, the replication and script pages, Preview SQL, MySQL and Oracle privileges, the installed-suite story | queued | unassigned |
| 38 | [CONNECTIONS](CONNECTIONS.md) | Every connection kind has a form with Test, a channel never reaches production's connection, each kind proven on a real system | queued | unassigned |
| 39 | [INTEGRATIONS](INTEGRATIONS.md) | The integration product's features: `DbDataKit.Jobs`, its sources and targets, triggers and screens | open design | unassigned |
| 40 | [ACTIONS](ACTIONS.md) | Scripts that apps and agents call to do something: the format, where they run, the editor; elevated actions wait for the security model | queued | unassigned |
| 41 | [AGENTS](AGENTS.md) | Agents authored, tested and run: definitions, providers, test conversations, evaluation, the console's chat, the Gateway, integrations | queued | unassigned |
| 42 | [TESTING](TESTING.md) | Every screen has a browser story that runs in CI; the installed suite as one test fixture | queued | unassigned |
| 43 | [BUILD](BUILD.md) | Build's remaining work as a Workspace project and a Runner package, starting with its tracking | queued | unassigned |
| 44 | [LINEAGE](LINEAGE.md) | Lineage the suite cannot see on its own: declared entries, OpenLineage export, tracing a value back | queued | unassigned |
| 45 | [SEEDS](SEEDS.md) | Reference data (real rows such as country codes) kept in a project and deployed with its version, built the same way as sample data | queued | unassigned |
| 46 | [CONFIG](CONFIG.md) | One source of configuration in the console's repository with local copies on each DbDataKit service; secrets managed from the console and kept in OpenBao or the customer's vault | needs review | unassigned |
| 47 | [IDENTITY](IDENTITY.md) | The directory of people, kept by each Gateway group's identity module; the console signs people in through it and keeps only break-glass administrators | needs review | unassigned |
| 48 | [CODEQUALITY](CODEQUALITY.md) | Guidelines for async work, threads and disposal with a written escape hatch; analyzers turned on only after a trial shows what they find | needs review | unassigned |
| 49 | [DEADCODE](DEADCODE.md) | Code nothing uses but is tested and may be useful again, listed so it is neither mistaken for live code nor deleted as a chore | queued | unassigned |
| 50 | [SECURITYREVIEW](SECURITYREVIEW.md) | Fresh reviews on the Fable model of the security design and its critical code: trust, the signer and OpenBao now; backups and recovery once the recovery key design is approved | queued | unassigned |
| 51 | [NAMING](NAMING.md) | Clear names for the suite's services, chosen with the owner and applied everywhere; not urgent | queued | unassigned |
| 52 | [WINDOWSVM](WINDOWSVM.md) | The keeper's Linux VM runs and stops cleanly on every targeted Windows host | queued | unassigned |
| 53 | [RELEASES](RELEASES.md) | Releases and deployments that carry their connections, one dependency system, and Build running Sync mappings | open design | unassigned |

## Plans

Plans in priority order. A plan groups the tasks that reach one outcome (`planning/ROLES.md`, "Plans"); `python3 -I scripts/plan_status.py <NAME>` prints where each task stands.

1. [CONTAINERS](plans/CONTAINERS.md): the four services in images on one Linux base under a host service, with a Windows front, a Windows ODBC proxy and Kerberos, proved first by a spike
2. [CIFLOW](plans/CIFLOW.md): code through the `next` branch and a daily full run, one automatic retry, flakes fixed by pattern, a status page
3. [AGENTDEV](plans/AGENTDEV.md): a development instance in a cloud session, and agents working on the suite over MCP as a person
4. [SEEDSANDSAMPLES](plans/SEEDSANDSAMPLES.md): sample data and seeds in one table file format, edited in a grid, deployed with a version
5. [SYNCDONE](plans/SYNCDONE.md): Sync's remaining work for long-term consistency (lower priority, not urgent)

## Parked

Work that is not scheduled is in [PARKED.md](PARKED.md), each item with its whole design.
