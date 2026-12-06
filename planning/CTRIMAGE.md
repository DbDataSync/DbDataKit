# CTRIMAGE: the images of the four services

## Goal

The console, the Workspace, the Runner and the Gateway run from images built on one Linux base image, one image per service with its own user and
entry point, with configuration on a host folder and data on a volume per service, state on SQL Server or PostgreSQL, and the old install paths gone.
Before any of it is built, a spike proves the parts the design rests on, on Windows with wslc and in a test domain. The overall design is the plan
[CONTAINERS](plans/CONTAINERS.md) and its [direction](plans/CONTAINERS/DIRECTION.md).

## What exists today

- Docker Compose quickstart (`dist/compose`) with one image per service for the console and the Gateway.
- The sandbox runtime image and wslc support (`DbDataKit.Sandbox.Wslc`), with the probe `Shared/tests/DbDataKit.Sandbox.WslcProbe` (a session from a
  service, under a local and a virtual account, and the policy check), run in CI by `sandbox-wslc.yml` on Windows Server 2025.
- State engines: SQLite, SQL Server and PostgreSQL (`DbDataKit.State*`, about 90 files touch SQLite).
- Installs: MSI (`dist/msi.py`, `dist-msi-ci.yml`), `install.sh`, `install.ps1 -InstallService`, Scoop; Windows and systemd hosting per service.
- The development instance runs the four services as processes (`scripts/dev-instance.sh`), with SQLite state.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CTRIMAGE-1 | The proving spike ([SPIKE.md](plans/CONTAINERS/SPIKE.md)): a spike package the owner runs on a domain-joined Windows Server with wslc and in a test domain, which runs every check of the spike in order and writes its results to one folder to send back: wslc under a service at boot, volumes owned by a service's user and a volume per run, the per-service images' users, containers' profile and memory, host loopback, the Windows front (HTTP.sys with Windows sign-in, client addresses and a forwarded request with a signed header, HTTP/2 and gRPC through it), and Kerberos inside a container (a keytab made from a password, SQL Server, PostgreSQL, HTTP and LDAP sign-in, and accepting a ticket for an SPN). The spike package's checks that need no domain also run in a job of `sandbox-wslc.yml`. The results go into the plan's direction file. Code worth keeping is named in the results, to be adapted by the tasks that need it | none | L | the CI job runs the spike package's checks that need no domain and passes; the owner's run in a test domain is recorded in the direction file with its results file |
| CTRIMAGE-2 | The base image and the console's and the Gateway's images, started from the spike's Dockerfiles: a base image with every file of the four services and every native part they need (DuckDB, the Build library, Bun, Linux ODBC drivers, krb5, the knowledge module's embedding model); one image per service built on it, each with its own unprivileged `USER` and entry point; packages installed with `scripts/apt-install.sh --archives`, DuckDB and the Build library from `duckdb-cache` and `native-cache`, as the Gateway's Dockerfile does today (an `apt-get` in a build fails in a cloud session); each image's health check calls the program's `health check` command, as today's images do; a CI job builds them; a CI check finds no setuid or setgid file in any image; the licence of each native part is checked and shipped in the image, as Bun's is. The images join the console the way INSTALLER-18 makes the quickstart join, not by announcement | CTRIMAGE-1, INSTALLER-18 | M | CI builds the base, console and Gateway images and the setuid check passes; `dist/compose/check.sh` starts the two, each running as its own user ID, and the Gateway joins the console with no `instance confirm` |
| CTRIMAGE-9 | The Runner's and the Workspace's images (neither has a Dockerfile today) and the minimal runtime image for sandboxed runs, with its own user and none of the services' programs, which replaces `DbDataSandbox/runtime-image` and is named by the launcher's `runtimes` setting. Until CTRSANDBOX-1, a Runner in a container has no sandbox and runs author code only with `sandbox.missing: allow` | CTRIMAGE-2 | M | CI builds the three images and the setuid check passes; `dist/compose/check.sh` starts the four services, each as its own user ID, joined, and a Build refresh task runs on the Runner's container |
| CTRIMAGE-3 | A service's files split between a host folder and a volume. Today a service has one folder (`DBDATAKIT_DATA_<X>`, `/data` in the images) with its settings, secrets, certificate and state. On the host folder: `server.yaml` or `settings.yaml`, `join-request.yaml`, `FIRST-RUN.txt`, `startup-failure-*.txt` and backups. On the volume: the secret store and its key ring, the certificate, git workspaces, packages, caches and DuckDB files, under a second folder setting beside `DBDATAKIT_DATA_<X>`. Every path comes from configuration, so no service code depends on running in a container. The Gateway's local admin channel (the only one today; the other three get theirs with INSTALLER-7) is a socket in a folder inside its own container (a tmpfs or the volume, since the root is read-only), which no other container mounts. The development docs say Windows development runs in WSL with the checkout in the distro's file system | CTRIMAGE-9 | M | the image test starts each service with its host folder and volume and finds each file where the list puts it; no container sees another's volume or admin channel; `scripts/dev-instance.sh start` still runs the four services as processes |
| CTRIMAGE-4 | Every suite's state on PostgreSQL: SQLite is the state engine of the product suites' tests, not only of `DbDataKit.State*` (about 54 test files in the Gateway's suite, 38 in the Runner's, 25 in the console's, and some 30 more test projects); each suite's harness opens PostgreSQL (a schema or a database per test, on the development instance's PostgreSQL or `testenv`'s), and each CI job that runs those suites gets the engine. SQLite stays as an engine until CTRIMAGE-8; `Microsoft.Data.Sqlite` as a data source in tests is not state and stays | CLOUDDEV-8 | L | every product's suite passes on PostgreSQL with no test opening a SQLite state, in CI |
| CTRIMAGE-5 | The old install paths removed: the MSI and its jobs, the per-service installs and the per-service Windows and systemd hosting of the four services, and the Windows CI runs of their suites. The code the direction lists under "Kept through the removals" stays, with its tests and the Windows CI jobs that run them (the Gateway's 32-bit worker, the SSAS executor and the `semantic-ssas` job), so the ODBC proxy (ODBCPROXY-4, ODBCPROXY-5) takes them over later and nothing is lost for good: 32-bit ODBC sources and SSAS have no path from the containers until then (owner, 2026-12-06: a gap in features is fine, losing one is not). It lists the tasks and documents it voids and updates them | CTRHOST-1, CTRHOST-8 | M | CI passes with those jobs gone, `scripts/checks.py` passes, and the kept code's tests still run |
| CTRIMAGE-7 | The test-domain lab, on a Linux machine with KVM (the owner's Ubuntu 26.04): Packer builds a generalized Windows Server 2025 image (evaluation ISO, unattended install, virtio drivers, WinRM); a script makes a libvirt network and the VMs from it (`dc1`, the domain controller and DNS, which is also the spike's second machine; `srv1`, a domain member with WSL and wslc, SQL Server Developer and IIS with Windows sign-in); an Ansible playbook over WinRM promotes the domain, joins the member, makes the spike's service account with AES and its SPN, and installs what each VM needs; both VMs are snapshotted once built, so a run starts clean. It lives under `testenv/windows-domain/`, written so CI runners can be built from the same parts later (the CI subject's open design "Self-hosted runners from the test-domain lab"): the Packer template and the VM script take the VM's role and count as settings, and the playbook is split into roles (domain controller, domain member, WSL, SQL Server, IIS) that a runner's build can reuse | none | M | checked by hand, since no CI runner can run nested virtualization: the owner builds the lab from the README's steps on the Ubuntu machine, `spike.ps1 check` passes on `srv1`, and the steps and the result are in the README |
| CTRIMAGE-8 | SQLite is no longer a service's state engine: a service's configuration (and `state move`, and the console's state connections) that names SQLite fails at start or is refused, naming the setting; the services' state suites run on SQL Server and PostgreSQL only. The SQLite engine stays in `DbDataKit.State` for local, single-process uses, which a production state engine never is: Sync's own run state (`DbDataSync.State`), `RunSimulator` in `DbDataKit.Jobs.Testing` (an author's job tests with no server) and `dbdatabuild connection refresh --results` (owner, 2026-12-06: the reasons for removing SQLite were its locking and its tests on Windows, and that no production state is SQLite; both are avoided this way). Tests of SQLite-only service behaviour go with it; SQLite may stay in tests wherever it helps, during the transition or for good (owner, 2026-12-06). The quickstart uses a PostgreSQL container. It lists what it voids (CI-21, CI-24, CI-P49, the SQLite rows of the docs) and updates them | CTRIMAGE-4 | M | the services' state suites pass with no SQLite rows; a test starts a service with `engine: sqlite` and checks the message; Sync's, `RunSimulator`'s and Build's SQLite uses still pass their tests |
| CTRIMAGE-10 | The release builds and pushes the service images and the runtime image in place of the two image rows of `suite-release.yml`, writes their digests into the release's metadata (which the host service checks, CTRHOST-4), and releases the host service as a product (its `dist.json`) | CTRIMAGE-9, CTRHOST-1 | M | a release dry run in CI builds the images and the metadata lists a digest for each; the old image rows are gone |
| CTRIMAGE-11 | Spike check S25, with no domain, in the spike's CI job: with host loopback off, the host process serves a call from a container and tells two containers apart, through a relay process it starts in each container serving a Unix socket there (the host API's transport on Windows); two container networks in one session; a run on its own volume reaching the Runner through the relay, with the host carrying its frames, and inputs copied into the run's volume by the host. The result goes into the plan's direction file | CTRIMAGE-1 | S | the `spike` job of `sandbox-wslc.yml` records S25, and DIRECTION names the transport |
| CTRIMAGE-12 | The owner's run of the spike in the test-domain lab (CTRIMAGE-7), the half of the spike CI cannot run, and the check before a release that is not for testing (owner, 2026-12-06: it does not gate phase 2): the checks that need the domain, a second machine, a restart and a soak; a session writes the results into the plan's direction file and changes the tasks they decide. CTRIMAGE-1's row leaves this subject when its branch merges, since its CI half is done | CTRIMAGE-1, CTRIMAGE-7 | S | the owner's `results.zip` is recorded in the direction file, with the tasks it changes |

## Open designs

## Needs from other subjects

- CTRHOST-1: the host service starts the images on Linux, so the install tests use it.
- PAGEFORMAT-12: whether the export component's Chromium and fonts go in the base image, in place of its release zips, `-export` image and Windows
  leg.

## Proposed decisions

### CTRIMAGE-P16: a service's systemd unit, Linux user, logs folder and startup-failure file keep the product's name (default, awaiting the owner)

**Context.** The programs are renamed `dbdatakit-<service>`. `SuiteService` used one name, `Program`, for the program and for the service's systemd
unit, Linux user, logs folder (`/var/log/dbdatakit/<name>`) and startup-failure file. It now holds both: `Name` (`dbdatagateway`) and `Program`
(`dbdatakit-gateway`). The task's row keeps the Windows service, MSI and Scoop names; it does not name the systemd unit or the Linux user.

**Scenario.** Ana installs the Gateway with `install.sh --system`. The program is `/opt/dbdatagateway/dbdatakit-gateway`; the unit is
`dbdatagateway.service`, running as the user `dbdatagateway`; a failed start writes `/var/log/dbdatakit/dbdatagateway/startup-failure-dbdatagateway.txt`.
She types `dbdatakit-gateway service check` and `systemctl status dbdatagateway`.

**Options.** (a) Keep the product's name for the unit, the user, the logs folder and the failure file (built). Nothing on a machine moves, and
CTRIMAGE-5 deletes the per-service units. (b) Rename them `dbdatakit-<service>` too: one name everywhere, but every install's unit, user, folders and
file permissions move, and the install tests change, for code CTRIMAGE-5 deletes.

**Recommendation.** (a).

### CTRIMAGE-P17: a command's JSON document names the new program in its `schema` (default, awaiting the owner)

**Context.** The shared command line writes `--format json` as `{"schema": "<program>.output/1", ...}` and the Gateway's checked-in
`schemas/output.schema.json` has the same id. Nothing in the suite reads the field.

**Scenario.** A script runs `dbdatakit-runner tasks list --format json` and gets `"schema": "dbdatakit-runner.output/1"`, where it got
`"dbdatarunner.output/1"` from `dbdatarunner`. The release note says so.

**Options.** (a) The id follows the program (built: it is made from the program's name). (b) Keep the product's id in it (`dbdatarunner.output/1`):
each product passes a second name to the command line, for a field nobody reads.

**Recommendation.** (a).

### CTRIMAGE-P18: an in-place upgrade across the rename leaves a Windows service naming the old file (awaiting the owner)

**Context.** The MSI keeps a service's registration on an upgrade, and the console's Upgrades screen swaps the program folder under the registered
service. Both were written when a program's file never changed name.

**Scenario.** Ana runs the MSI of this release over an earlier Gateway, or presses Upgrade on the console's Upgrades screen. The new folder holds
`dbdatakit-gateway.exe`; the service `DbDataGateway` still starts `dbdatagateway.exe`, which is gone, and does not start. `install.sh --system` writes
the unit again, and the `dbdatakit-full` Scoop package registers its services again, so those two routes work.

**Options.** (a) Say it in the release note (written): uninstall the earlier release and install this one; settings and data stay. (b) Make the MSI
register the service again on an upgrade: a change to the MSI, which CTRIMAGE-5 deletes. The Upgrades screen runs the earlier release's code, so it
cannot be fixed from this release.

**Recommendation.** (a): no install of the suite is in use yet, and the routes that break are the ones CTRIMAGE-5 removes.

### CTRIMAGE-P19: the owner's files name the new programs (awaiting the owner)

**Context.** Three files change only with the owner's approval and still name an old program; `scripts/program_names_baseline.txt` tolerates the
two lines the check finds, and the check fails when they change without the baseline.

**Proposed text.**
- `docs/architecture.md`: "the `dbdatakit` server program" (Control service) becomes "the `dbdatakit-console` program"; the table's Program column
  becomes `dbdatakit-console`, `dbdatakit-workspace`, `dbdatakit-runner`, `dbdatakit-gateway`; "`dbdatakit` is the control service's program" (Terms)
  becomes "`dbdatakit-console` is the control service's program, and `dbdatakit` is the host service's"; "(`dbdatakit identity run`)" becomes
  "(`dbdatakit-console identity run`)".
- `.claude/skills/product-docs/SKILL.md`: the example `dbdatakit user invite --role admin --email ana@example.com` becomes
  `dbdatakit-console user invite --role admin --email ana@example.com`.
- `CLAUDE.md`: the folder table's `dbdatakit` host, `dbdatarunner` and `dbdataworkspace` become `dbdatakit-console`, `dbdatakit-runner` and
  `dbdatakit-workspace` (CTRHOST-12 carries CLAUDE.md's program-name lines).

**Recommendation.** Apply the text, then delete the two lines of `scripts/program_names_baseline.txt`.

### CTRIMAGE-P20: the Gateway's 32-bit ODBC worker keeps the name `dbdatagateway-worker` (default, awaiting the owner)

**Context.** The row renames the four services' programs. The Gateway also starts a 32-bit worker, `worker/dbdatagateway-worker.exe`, kept through
CTRIMAGE-5 until the ODBC proxy (`dbdatakit-proxy-x32`, ODBCPROXY) takes it over.

**Scenario.** An administrator lists the Gateway's folder on Windows and sees `dbdatakit-gateway.exe` beside `worker\dbdatagateway-worker.exe`.

**Options.** (a) Keep it (built): it is replaced by the proxy's program. (b) Rename it `dbdatakit-gateway-worker`: the Gateway's default path, the
packaging and its tests change for a program that is going away.

**Recommendation.** (a).

## Shared areas touched

- `dist/`, `testenv/`, `scripts/dev-instance.sh`, `DbDataKit.State*`, `DbDataKit.Hosting*`, `.github/workflows/`, `Shared/tests/DbDataKit.Sandbox.WslcProbe`.
