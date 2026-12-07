# CI: targeted checks on a pull request, everything once a week

**Draft.** Being worked out with the owner.

## Goal

A pull request runs only what its change can break. It always runs the fast repository checks. It runs the build and tests of the projects the change
touches, and of the projects that depend on them, found from the projects' references. Everything else runs once a week, and on demand before a stable
release: every suite on every engine (including the previous release of each state engine), Windows and Linux, the browser stories, the installers, and
the conformance suites and their test servers. A stable release waits for a green full run of the commit it ships.

CI covers the builds, the test runs and the releases in GitHub Actions; which tests exist and what they cover is TESTING's.

A flaky test is tracked, not just rerun. It is on a list until it is fixed, and the list stays short.

Example: Ana changes a method in `DbDataKit.Connections.Http`.

- **On her pull request:** the repository checks run, plus the build and tests of that library and of the projects that reference it: `DbDataKit.Jobs`,
  the console, the Gateway. Sync's engine suites don't run, because they don't reference it, so no SQL Server, Oracle or MySQL container starts.
- **On Sunday:** the weekly full run covers everything.

## What exists today

- **The workflows.** One CI workflow per product (Build, Gateway, the console, Runner, Store, Sync, Workspace), plus Shared, `dist` (installers),
  the repository checks and the planning checks, each running on pushes to `main` or `next`. A pull request into either starts only the
  workflow **Pull request** (tiers 1 and 2), which calls them. The MSI install tests (`dist-msi-ci.yml`) run only when started by hand. There are also release workflows, branch cleanup and **Merge main into next**.
- **Tiers 1 and 2 on a pull request** (`docs/ci-lessons.md`, "Which changes start which workflow"): `scripts/affected.py` chooses the suites and their
  legs from the projects' references.
- **Change detection by hand-kept path lists on a push.** `_changes.yml` skips a product's jobs when no path in its list changed. The lists are wide:
  Sync's list includes all of `Shared/`, `DbDataKit/` and `testenv/`. So a push that changes any shared library starts Sync's jobs, with their engine
  containers.
- **Slow jobs held back by a label.** `_changes.yml` has a `slow` output that is true after a merge, on request, and on a pull request only with the
  `ci:full` label. Only Build uses it.
- **Tier 3 and the promotion of `next`** (`docs/ci-lessons.md`, "The promotion run"): the workflow **Promotion** runs every suite with every leg
  (Build's full conformance included) on `next` twice a day and by hand, lists the tests retried in the last week, and fast-forwards `main` to
  the tested commit when it is green. When sessions pushed only planning and docs to `main` during the run, it pushes a merge of the tested
  commit and `main` instead, and brings that merge into `next`; when `main` gained code, it refuses. A stable release refuses a commit without
  a green tier 3 run. A push to `main` or `next` still runs every leg; the repository variable `DBDATAKIT_CI_PUSH_AFFECTED` switches pushes to what their pull request ran.
- **Windows legs** run on every push in five workflows: the Gateway, Runner, Sync, Shared and `dist`. On a pull request they
  run only when a Windows-sensitive change reaches the suite (`docs/ci-lessons.md`, "Windows legs on a pull request").
- **Flakes:** `docs/ci-flakes.md` is the tracked list, and the reviewer reruns a job only for a failure it names; the promotion run's report
  marks each retried test by whether the list names it and lists the entries without a merged fix. The workflow **Test loop** runs one test N
  times by hand, to confirm a fix on the system where the test failed.
- **The status page** (`docs/ci-lessons.md`, "The status page"): the workflow **Status page** writes `STATUS.md` to the branch `status` on each
  push to `next` and once a day: each plan and subject by status, the totals, the tests retried in the last week, and charts of the backlog since
  the first commit of `planning/`, counted on `next`.

## Three tiers

**Tier 1: every pull request, always.** Fast checks that need no build of the products:

- the repository checks (`scripts/check_*.py` and their tests) and the planning checks (`check_plans`, `premerge_no_wip`);
- formatting and lint of what changed.

These run in a few minutes. A pull request that changes only docs or planning runs this tier and nothing else.

**Tier 2: a pull request, for what it touches.** The projects to build and test come from the change, not from hand-kept lists:

- **.NET:** the projects whose files changed, plus every project that references them, directly or through others, found from the `.csproj` references
  in `DbDataKit.slnx`.
- **Web:** the packages under `Shared/web` whose files changed, plus the packages that depend on them, found from each `package.json`.
- **What runs for those projects:**
  - the build, with warnings as errors;
  - the unit tests on Linux, with state on SQLite;
  - the vitest suites of the web packages;
  - the engine tests (SQL Server, PostgreSQL) of the projects whose own files changed, not of the projects that only depend on them.
- **Windows:** runs on a pull request only when a changed project is Windows-specific (Windows hosting, the MSI, the 32-bit ODBC worker).
- **Browser stories:** run when a web package or the console changed.
- **A full run on request:** the `ci:full` label runs tier 3 on that pull request.

Example: Ben changes `Shared/web/sync-ui/src/RefreshPanel.tsx`. Tier 2 runs vitest for `sync-ui` and the packages that depend on it (`workspace`, the
console), the console's web build, and the browser stories. No .NET project builds and no engine starts.

**Tier 3: twice a day on `next`, and on demand.** Everything, on every platform it supports:

- every .NET suite on Linux and Windows;
- every engine, including the previous release of each state engine;
- every browser story;
- the installers: the MSI, the Scoop and install scripts, the compose quickstart;
- Build's conformance suite;
- the connection conformance suites of SANDBOX's connectors, with their test-server containers;
- the sandbox backends and the hostile-job tests (SANDBOX);
- the compatibility job against the previous release.

It runs on `next` twice a day, and a green run moves `main` to the tested commit. It also runs on any branch by hand, and must be green on the
commit a stable release ships.

**After a merge to `main`.** Tier 2 runs again for the merged change, because `main` may have moved since the pull request's run. Nothing more.

**What a failure in each tier does.**

- **Tiers 1 and 2:** a failure blocks the merge.
- **Tier 3:** a failure on `main` opens a tracked item naming the suite and the first commit it failed on, and holds the next stable release until it's
  green. It doesn't block pull requests.

## Flakes

A flaky test is one that fails and then passes on a rerun with no change.

- **The list.** Every known flake is in `docs/ci-flakes.md`: the test, the signature of its failure, when it was first seen, and the task that fixes it.
- **Reruns.** The reviewer reruns a failed job only when the failure matches an entry on the list. A failure that matches nothing is treated as real.
- **Leaving the list.** A test leaves the list when a fix has merged and the test has passed in four weekly runs since. The fix is the cause found and
  fixed, never a skip or a longer wait with no reason.
- **A new flake.** It gets its entry and its fix task in the same week it's first seen.
- **The weekly run** reports how many entries the list has and which failed that week.

Example: `RunnerDataChangedTests` fails on Windows with `409 Conflict`. It matches the entry "409 while the queue item finishes", so the reviewer
reruns it once. A failure in the same test with `ArgumentOutOfRangeException` matches no entry, so it goes back to a worker as a real failure.

## A stable release

- **Before shipping:** a stable release ships only a commit with a green tier 3 run. The release workflow checks that before it builds, and refuses with
  a message naming the run, or the missing run, when there's none. A snapshot or beta release doesn't need one.
- **Getting the run:** the person cutting the release starts tier 3 on the commit by hand when no promotion run covered it.

## The plan CONTAINERS

The plan CONTAINERS (`planning/plans/CONTAINERS/DIRECTION.md`) removes SQLite as a state engine (CTRIMAGE-4) and the Windows runs of the four
services' suites and the MSI jobs (CTRIMAGE-5). When those land, the work here that serves only them goes with them: CI-21, CI-22, CI-24, CI-27 and
CI-44, the Windows and SQLite groups of CI-45, CI-P49 and the open design "Windows legs for projects with Windows-only code paths"; about 30 of the
58 rows of `docs/ci-flakes.md` name Windows or SQLite. Until then they stay as they are. CI-28 (the wslc probe under a service account) matters more,
since wslc becomes the production path on Windows; it belongs beside the spike's jobs in `sandbox-wslc.yml`.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CI-46 | A Shared job whose part has no projects passes: when the `pick` step of `.github/workflows/_shared.yml` writes a part with 0 projects (a pull request that changes only other Shared projects), `actions/setup-dotnet`'s cache is not saved from a NuGet folder that was never made, so the job passes with nothing built (seen on PR #598: `shared / dbdatakit / DbDataKit (ubuntu-latest, state)` and `(windows-latest, state)` failed in the post step with `Cache folder path is retrieved for .NET CLI but doesn't exist on disk`); the lesson goes into `docs/ci-lessons.md` beside the related entry in "Workflow files" | none | S | a pull request that changes one Shared project outside a part shows that part's job green, with nothing built |
| CI-47 | **A test that stopped passing on a date.** `DbDataRunner.Tests.OwnershipApiTests.The_paired_client_a_build_server_uses_reads_changes_and_reports_and_a_viewer_pairing_is_refused_in_words` writes a decision at the fixed time 2026-11-07 12:15 UTC and reads it back; since 2026-12-07 the read answers none on SQLite, SQL Server and PostgreSQL, on every retry, so promotion fails (run 47839252503). The test takes its times from the clock it runs on, or from the harness's fake clock, never from a fixed date; and every C# test is searched for other fixed dates that a retention or expiry window will reach the same way | none | S | the class passes in CI on all three engines; a check or a test fails on a fixed date compared with a window, or the search's findings are listed in the commit |
| CI-4 | The compatibility job runs the previous release's programs against the current build (waits for the first stable release); the release workflows write `release.json` with the compatibility generation, so the console's "outside N-1" mark shows for a release from GitHub, not only from a mirror | none | M | the `compatibility` job pairs the previous stable console with the current Gateway and Runner and the reverse, and a publish and a query pass; a snapshot release carries `release.json` with its generation and the console's Upgrades page marks a release outside N-1 from it |
| CI-6 | Run the other products' suites on the 2025 engines (SQL Server 2025, pgvector PostgreSQL) | none | S | the Gateway, Runner and Build conformance jobs pass on the 2025 profiles |
| CI-7 | Split the Sync integration CI job: engine suites in one job, pairs and Runner suites in another, each starting only its containers (re-measure first) | none | S | each job finishes in under 25 minutes with a limit of 30; the union of the filters is the old filter |
| CI-9 | Fix the flake `workspace-publish.spec.ts:130` that `docs/ci-flakes.md` lists with "fix task: CI-9" (first seen 2026-11-29): the preview's write answered 401 where 403 was expected. Its cause is not found: the 401 comes from the apps host's `_token` (the story does not check that answer, so the token can be missing) or from the data gateway's check of the token; make the story say which, then fix the cause in the test or the code, never by skipping or quarantining the test; the entry's Fix column then says what merged | none | S | the story passes 20 runs in a row (looped by hand or in a job), and its entry says "fix merged", in CI |
| CI-21 | Fix the flake `docs/ci-flakes.md` lists with "fix task: CI-21" (first seen 2026-11-30): DbDataKit.Jobs `ProtocolTests.A_job_that_ignores_the_cancel_is_ended_by_the_task_when_the_grace_period_is_over` (SQLite, Windows) gives a job that ignores the cancel a grace period of 300 ms and asserts the run ended within 3.5 s of the cancel; on the Windows runner it took 3.66 s. Find where the time goes (the task's wait, the process end, the store's write) and make the test wait on the run's end and assert on what the task recorded, not on wall-clock time | none | S | the test passes 20 runs in a row in the Windows loop job (`test-loop.yml`) or, before that exists, the cause is shown from the log; its entry says "fix merged" |
| CI-22 | Fix the flake `docs/ci-flakes.md` lists with "fix task: CI-22" (first seen 2026-11-30): Gateway `Flight.MetadataTests.Metadata_requires_authentication_and_respects_data_source_access` on Windows answers `Unavailable` where `PermissionDenied` is expected. Its cause is not confirmed: the port changes merged for it (a host binds port 0 itself; `TestPorts.StartAsync`) did not explain the `Unavailable`, and the test now names the status detail and the transport failure when it sees another status, so the next failure's log is where to start; a worker with high reasoning effort does it. Searched on 2026-12-02: the 67 Windows Gateway jobs that ran the suite to the end from 2026-11-30 to 2026-12-02 (the `DbDataGateway CI` `windows` job and the `gateway / windows` job of **Pull request** and **Promotion**, first attempts and reruns) hold no failure and no retry of this test, so the cause is still not confirmed and no fix is made; the next failure's log or the Windows loop job (`test-loop.yml`) starts it | none | S | the cause is shown from a failure's log and fixed, and the test passes 20 runs in a row in the Windows loop job (`test-loop.yml`) or, before that exists, the fix is explained from the log; its entry says "fix merged" |
| CI-24 | Fix the flake `docs/ci-flakes.md` lists with "fix task: CI-24" (first seen 2026-12-01, on the pull request of `work/agenttools`, which changes neither the spec nor the Runner): the console's Playwright story `runner.spec.ts:38` writes a gone instance's row straight into the running Runner's SQLite `state.db` with Node's `DatabaseSync` and no busy timeout, so a write of the Runner on the same file at that moment fails the insert at once with `database is locked`. Inferred from the log: the failure came 1.2 s into the test, at that insert. Give the test's connection a busy timeout (or retry the insert while the file is busy), or have the Runner write the row through what it already offers | none | S | the story passes in CI, and a test of the helper that writes the row shows it waiting for a lock another connection holds instead of failing |
| CI-27 | Fix the flake `docs/ci-flakes.md` lists with "fix task: CI-27" (first seen 2026-12-02, on the pull request of `work/runner`, #543, which does not change the Gateway): Gateway `ViewsModuleTests.A_gateway_with_no_delivery_channels_enqueues_by_the_kind_the_console_stored_and_sends_nothing_itself` (Windows) creates two subscriptions already due, calls `RunPassAsync` and finds the first one's `LastOutcome` still null where `sent` is expected. Cause not known; one guess to check first is that the gateway's own scheduled pass claimed the subscription in the same moment, so the test's pass saw nothing due and the other pass had not recorded its outcome yet. Find where the outcome goes (the log, the subscription's row, the delivery store) and make the test wait on the outcome it means rather than on one pass; a worker with high reasoning effort does it | none | S | the cause is named in the fix's commit; the test passes 20 runs in a row in the Windows loop job (`test-loop.yml`) or, before that exists, the fix is explained from the log; its entry says "fix merged" |
| CI-28 | Fix the flake `docs/ci-flakes.md` lists with "fix task: CI-28" (first seen 2026-12-02, on the pull request of `work/sandbox`, #552): in the job `sandbox-wslc`, the wslc probe run as the service `WslcProbe` under a local account with its session storage in the account's profile stopped writing after its container timings, so `session.Terminate()` of the wslc SDK (`Program.cs` of `DbDataKit.Sandbox.WslcProbe`) is the first step to suspect; the service ran until `Wait-Service` gave up at 600 s. Windows servicing (Windows Modules Installer) ran on the runner at the same time. Find whether `Terminate` hangs, give the step a timeout of its own that writes what it was waiting on into the report, and make the check fail with that line rather than after 600 s | none | S | the cause is named in the fix's commit, or the probe reports the step that hung; its entry says "fix merged" |
| CI-32 | GitHub has started none of this repository's scheduled workflows since 2026-12-02 04:23 UTC (Promotion, Status page, Backup branch cleanup, the Build conformance run), and turning each workflow off and on again did not help. Until it is fixed, a Claude scheduled task ("DbDataKit: start promotion, status and branch cleanup", 03:41 and 15:41 UTC) starts Promotion with the same check as its `start` job, and dispatches Status page and Backup branch cleanup. Find why the schedules stopped (the default branch's workflow files, the repository's Actions settings, GitHub's own notices on inactive or throttled schedules) and fix it; then remove the scheduled task, and say in `docs/ci-lessons.md` what stopped the schedules | none | S | each scheduled workflow has started on its own schedule for two days in a row (the runs' `event` is `schedule`), and the Claude scheduled task is deleted |
| CI-44 | After `test-loop.yml` reaches `main`, run the loop on Windows for the console's `ConsoleDeployTests` (the console's prod hold and the wait for the Runner's `ready`), the port helpers (`TestPorts` in the changed suites: Delivery, XmlaForwarder, Web, Config.Git, Identity `OpenIdFlowTests`, Hosting.Startup, Upgrade, Runner.Limits `ProcessLimitsTests`, the console's `ConsoleFederationTests`, `ConsoleOneAccountTests` and `IdentityHostTests`, the console's, Runner's and Workspace's `ServerStartupTests`, the Gateway's `DevelopmentModeTests` and `GroupStateTests`) and the waits that replaced fixed sleeps (the Runner's `RunnerHarness.TicksAsync` classes, the Gateway's `McpApprovalTests` and `AppsModuleTests`, the Sync `DrainPlanningGapsTests`, `RunExecutorTests` and `MsSqlChangeTrackingVersionTimeTests`, Build's `RefreshRulesConformanceTests` and the Runner's `RunnerServerTests`), 20 runs each; a failure reopens its cause. First, a run on a passing test and one on a test made to fail every other run show that the loop reports N passes and the failures with their output | none | S | each named class passes 20 runs in the loop on `windows-latest`, the runs named in the commit that records them; a class that fails has an entry in `docs/ci-flakes.md` naming the task that fixes it |
| CI-45 | **The flakes found in the month's reruns, fixed by cause.** The entries of `docs/ci-flakes.md` that name CI-45, grouped by what looks like one cause each: (1) a fake recorder read while it is written: Delivery `EmailChannelTests` (as the `DataChangeNotifierTests` entry); (2) telemetry on Windows: Hosting `OutboundHostTests.The_telemetry_endpoint_is_added...` finds no export; (3) the Runner scheduler on SQLite on Windows: `SchedulerTests` "Gave up waiting for N runs" (first seen with the rollback journal; state files now use the write-ahead log, CI-P49, so a new failure is checked against that); (4) the Gateway on Windows: `AppsModuleTests` (500), `ViewsModuleTests` (a widget stopped at 30 s; a statement's record), `HostingEndpointTests` (access denied to a path), `EndToEndTests.Many_handshakes...` (socket buffer space); (5) one cause each: Build `ApplyConformanceTests` and `PlanLowererTests`, the Build templates conformance's testenv start, Apps.Bundling `SandboxedBuildTests`, Config.Git `GitRemotePusherTests`, Runner.Execution `TaskExecutorTests` (exit 137), Secrets.Windows `DpapiKeyProtectorTests`, the console's `ConsoleFederationTests`, Views `WidgetSchemaTests`, Runner `RunnerMetadataTests`, Sync `FlightSqlIntegrationTests`; (6) two jobs near their limits, not flaky tests: Build's runtime package on Windows (20 minutes, the conformance build) and the console's browser stories (30 minutes): a pull-request job never gets a raised limit, so what they build or run is pruned or split. Each cause is found and fixed, never skipped or given a longer wait without a reason; a worker with high reasoning effort does it, one group per branch | none | L | each entry that names CI-45 says "fix merged" with its cause, and each Windows one passes 20 runs in `test-loop.yml` |

## Proposed decisions

### CI-P48: a program a test starts as a process starts again on new ports when its ports step fails (default, awaiting the owner)

**Context.** The console's server tests (`DbDataKit.Server.Servers.Tests`) start the Gateway, the Runner and the Workspace as processes on ports
from `TestPorts.Free()`. Another program could bind such a port first, and the start then failed the test.

**Scenario.** A test starts a Runner with `--listen https://127.0.0.1:21043`. Another test process binds 21043 a moment before. The Runner prints
"The start failed at the ports step: Port 21043 cannot be bound" and exits 1. `RealProcess.StartOnFreePortsAsync` sees that line, takes a new
port and starts the Runner again, up to five times; any other end fails the test with the Runner's output. `SingleServerSetupTests` makes its
first setup run again in a new folder on new ports when a service's start failed at the ports step.

**Options.**

1. As built (the default): the test reads the program's output and starts it again on new ports when the ports step failed.
2. The programs start on port 0 and the test reads each bound port from their output. A Gateway of a group must listen on the group's ports, and
   `SingleServerSetupTests` and the join tests compare the ports written in the settings with what the console lists, so these tests would
   still need option 1; the programs would also need to print every listener's port in a form the tests can read.

**Recommendation.** Option 1: it covers every test that starts a program, with no change to the programs.

### CI-P49: every SQLite state file uses the write-ahead log with `synchronous = NORMAL`, in tests and in the services (default, awaiting the owner)

**Context.** Each store call opens a connection of its own to the state file. With the rollback journal and `synchronous = FULL`, every commit
flushed the journal and the file, and a reader's lock kept a writer from committing. Measured on `windows-latest` (a temporary test in the
workflow Test loop, two rounds per setting): one write took about 35 ms, and with four writers and two readers on one file a write waited up to
5 s and a read up to 1.3 s (7 s for the whole load). WAL with `synchronous = NORMAL` brought that load to 1.3 s, a write's longest wait to about
0.35 s and a read's to 0.3 s. WAL with `synchronous = FULL` still let a write wait 1.3 s; `synchronous = NORMAL` or pooling with the rollback
journal changed nothing. WAL, `NORMAL` and pooled connections together made one write 0.3 ms and a tick 2 ms. The settings are now in
`SqliteStateDialect.OnConnectionOpened` for the main file and every attached file, without pooling; the loops on Windows passed 20 runs each
(Runner `SchedulerTests`, State.Engines, State.Cli, Scheduling in one job each; State in four jobs of 5, since one run takes 3.5 to 6 minutes).

**Scenario.** Ana runs a Runner on Windows with its state in SQLite. Its loops, its API calls and the tasks it starts write the same file; a
tick no longer waits seconds on the file's lock. Beside `state.db` she sees `state.db-wal` and `state.db-shm` while the Runner has the file
open. If the machine loses power, the last commits before the cut can be missing when it starts again; the file is never damaged. A test
uses the same file settings as the service it tests.

**Options.**

1. As built (the default): WAL and `synchronous = NORMAL` for every state file, in the services and in tests, no pooling.
2. The same, with `synchronous = FULL`: no commit is lost on a power cut, and a write under load can still wait about a second on Windows.
3. Option 1 with pooled connections: a store call costs a fraction of a millisecond, but a pooled connection keeps the file open after the
   call, so on Windows a folder with a state file cannot be deleted or replaced until the pool is cleared (tests that remove their folder, a
   state move that replaces a file). A task of its own, with a change to every place that removes or replaces a state file.
4. The rollback journal in the services and WAL only in the tests' own state files: the tests would no longer show the locks the services
   meet, and a test that starts a service would still use the service's setting.

**Recommendation.** Option 1: it removes the waits of seconds, keeps the tests on the setting the services use, and changes nothing about
when a file can be removed. A state that must not lose a commit on a power cut runs on SQL Server or PostgreSQL.

## Open designs

### Replacing the Microsoft retry package

**Later** (the owner, 2026-12-02: keep it for now). The xunit v3 test projects retry a failed test with `Microsoft.Testing.Extensions.Retry`,
under the Microsoft Testing Platform Tools licence, not an open-source one: an organization may use it to develop and test software released under
an OSI-approved licence (this repository is MIT), and an Enterprise (over 250 PCs or users, or over US$1M in revenue) may not use it for anything
else. If the code is ever developed or released under other terms, the package has to go. The repository's own `scripts/test_retry.py` already
retries the VSTest suites (Sync and Build) and could cover the xunit v3 projects too.

Open questions:

- Replace it now, or only when the licence would stop applying?
- Is `scripts/test_retry.py` the replacement, or another open-source retry?

### Windows legs for projects with Windows-only code paths

**Later.** The four projects this design was about now run their Windows legs on a pull request: `DbDataKit.Runner.Limits`,
`DbDataKit.Runner.TaskHost` and `DbDataKit.Hosting.Children` are on the `WINDOWS` list in `scripts/affected.py`, and a changed line in the Gateway
server that carries a platform mark (DPAPI, a native call, an operating-system check) runs the Gateway's Windows leg (`docs/ci-lessons.md`,
"Windows legs on a pull request"). The Gateway server as a whole is not on the list: a change to its ACL or text ODBC driver code with no mark on the
changed line runs its Windows tests only on `next`. Example: a change to how the Gateway builds an ODBC connection string for the text driver passes its
pull request on Linux and fails the Windows leg on `next` an hour later.

Open question:

- Do failures on `next` that a pull request's Windows leg would have caught still come from the Gateway server often enough to put its folders on
  `WINDOWS`? The retry reports and the promotion run show where Windows failures appear.

### How fresh the package cache must be for a release

Release images take their Ubuntu packages from the weekly package cache, like every other CI job (`docs/ci-lessons.md`, "Package mirror
outages"), so a release can miss up to a week of security updates. The owner wants to discuss later whether release jobs fetch fresh packages
first, refresh the cache more often, or stay as built.

Open questions:

- How fresh must a release's packages be?
- Does a release build check for newer packages than the ones it installs?

### Which CI jobs take the JDBC jars from the cache

**Later** (the owner, 2026-12-01). The owner allowed the JDBC jar cache for CI only, and only where the JDBC tests run. Today the cache is used by
every job that builds the JDBC test project (`docs/ci-lessons.md`, "Maven Central answers 429"), and `scripts/check_jdbc_cache.py` requires it there.
Nothing outside CI uses it: local builds leave JDBC out (`DBDATAKIT_TEST_SKIP_JDBC=true`, set by `scripts/build-slot.sh`).

| Job | Builds the JDBC project | Runs its tests |
| --- | --- | --- |
| Sync `dotnet-integration` | yes | yes, with the engines |
| Sync `dotnet`, `dotnet-windows` | yes | the tests outside `Category=Integration` only |
| Repository checks `solution` | yes (`DbDataKit.slnx`) | no |

Open questions:

- Do the JDBC tests outside `Category=Integration` need the jars? If not, `dotnet` and `dotnet-windows` build with JDBC left out.
- Should `solution` build with JDBC left out and no cache, so the jars are fetched only where their tests run?
- Should `check_jdbc_cache.py` change from "a job that builds the project uses the cache" to "only a job that runs the JDBC tests builds it"?

### Pinning Actions and scanning dependencies

**Later** (the owner, 2026-12-04: move the old reviews' findings to open designs). What: the workflows under `.github/` name about 160 actions by a
mutable version tag (`actions/checkout@v7` and the like), none by commit SHA. There is no `.github/dependabot.yml`, no step that runs
`dotnet list package --vulnerable`, and `NuGetAudit` is not configured, so only the SDK's default audit at restore looks at known vulnerabilities.

Why here: a moved tag runs new code in every CI job, with the job's token, without a change in this repository; and a vulnerable NuGet package is
noticed only if the default audit catches it.

Open questions:

- Pin actions by commit SHA? If so, how are the pins kept current (Dependabot, Renovate, or a scheduled job of our own), and does
  `docs/ci-lessons.md` get a rule and a check for new uses?
- Which dependency scan runs, and where: `NuGetAudit` settings in `Directory.Build.props` (all packages, failing at which severity), a
  `--vulnerable` step in the weekly run, Dependabot alerts, or several?

### A branch for planning and docs

**Later** (the owner, 2026-12-04: "Do the smaller fix now, and add the open design"). What: planning and docs commits go to a long-lived branch of
their own, which merges into `next` with only the repository checks. `main` then moves only through promotion, so promotion's fast-forward of `main`
always succeeds, and `main` is exactly what passed the full run.

Why here: promotion failed twice on 2026-12-03 because `main` moved while it ran. One move was a session's own docs push (run 47195153939); the
other was planning pushes from another session. The smaller fix, built since, merges planning-only moves of `main` at promotion instead (`docs/ci-lessons.md`, "The promotion run").

Open questions:

- What is the branch called, and which checks does a push to it need?
- The wording of `CLAUDE.md` and `planning/ROLES.md` (the branch table, and "planning goes to `main` straight away") changes, and only the owner
  changes those files.
- What replaces the workflow "Merge main into next"?
- A check that the branch holds only planning and docs.
- Where does the status page read planning from?
- Planning on `main` would lag the branch by up to one promotion: is that acceptable?

### The test domain's files and the engine jobs

`scripts/affected.py` selects every suite's engine jobs for a change under `testenv/**`, and so for a change under `testenv/samba-ad/**` (testenv's
Samba AD domain controller), which none of those jobs starts; the Sandbox wslc check, which does, is selected for it as well. A known follow-up:
take `testenv/samba-ad/**` out of the engine jobs' `testenv/**` rule, so it selects only the jobs that start the test domain, once KERBEROS-3 uses
the profile too (`scripts/tests/test_affected.py` covers the rule).

### Self-hosted runners from the test-domain lab

**What.** Runners of the suite's own, built from the parts of the test-domain lab (CTRIMAGE-7) on a Linux machine with KVM:

- **Windows runners in a test domain**, rebuilt on a schedule from the lab's Packer image with the runner's role of the playbook added, joined to
  the lab's domain controller. They run what GitHub's hosted runners cannot: Kerberos and Windows sign-in against a real domain controller,
  SQL Server and IIS with Windows authentication, wslc on a domain member, and the host service's install with a restart.
- **Linux runners** on the same machine, with Docker, KVM and `testenv`'s images already pulled, for the suites that spend most of their time
  starting engines, and for the CONTAINERS images and the host service's install tests.

Each runner is ephemeral: a fresh VM (or a VM reverted to its snapshot) per job, registered with a just-in-time configuration and removed after the
job, so no job sees what another left behind.

**Why.** The owner accepts a process that rebuilds the Windows runners periodically (2026-12-06), and wants testing quality and speed: real domain
checks in CI rather than by hand, and engines that do not have to be pulled and started from nothing on each run.

**Open questions.**

- **The repository is public.** A self-hosted runner that takes jobs from pull requests of forks would run anyone's code inside the lab's network.
  Options: the self-hosted jobs run only on pushes to the suite's own branches, on schedules and on `workflow_dispatch`, never on `pull_request`
  from a fork; a runner group limited to named workflows; the lab's network kept apart from the owner's other machines; GitHub's approval for
  outside contributors' workflows.
- How often the Windows image is rebuilt (the evaluation licence lasts 180 days; Windows updates monthly), and what job checks a rebuilt image
  before runners use it.
- Which suites move to the Linux runners first, and what stays on GitHub's hosted runners so a lab outage does not stop CI.
- The machine's capacity: how many Windows and Linux runners at once, with nested virtualization for wslc.

## Shared areas touched

- `.github/workflows/` (every CI workflow's triggers), `scripts/` (the affected-project script and its tests), `docs/ci-lessons.md`,
  `docs/ci-flakes.md`, the release docs, `.claude/agents/reviewer.md`.
