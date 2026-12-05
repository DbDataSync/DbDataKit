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

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CI-4 | The compatibility job runs the previous release's programs against the current build (waits for the first stable release); the release workflows write `release.json` with the compatibility generation, so the console's "outside N-1" mark shows for a release from GitHub, not only from a mirror | none | M | the `compatibility` job pairs the previous stable console with the current Gateway and Runner and the reverse, and a publish and a query pass; a snapshot release carries `release.json` with its generation and the console's Upgrades page marks a release outside N-1 from it |
| CI-6 | Run the other products' suites on the 2025 engines (SQL Server 2025, pgvector PostgreSQL) | none | S | the Gateway, Runner and Build conformance jobs pass on the 2025 profiles |
| CI-7 | Split the Sync integration CI job: engine suites in one job, pairs and Runner suites in another, each starting only its containers (re-measure first) | none | S | each job finishes in under 25 minutes with a limit of 30; the union of the filters is the old filter |
| CI-9 | Fix the flake `workspace-publish.spec.ts:130` that `docs/ci-flakes.md` lists with "fix task: CI-9" (first seen 2026-11-29): the preview's write answered 401 where 403 was expected. Its cause is not found: the 401 comes from the apps host's `_token` (the story does not check that answer, so the token can be missing) or from the data gateway's check of the token; make the story say which, then fix the cause in the test or the code, never by skipping or quarantining the test; the entry's Fix column then says what merged | none | S | the story passes 20 runs in a row (looped by hand or in a job), and its entry says "fix merged", in CI |
| CI-17 | **Test hosts bind port 0 themselves: what is left.** `TestPorts` (`Shared/src/DbDataKit.Testing.Ports`) and the check `scripts/check_test_ports.py` are built, and every test that bound port 0 and let it go uses them. Left, by suite: **the console's real processes** (`DbDataKit.Server.Servers.Tests`, `Programs.FreePort()` in 18 files) take ports from `TestPorts.Free()`, but a start that fails on a taken port is not retried: `RealProcess.Start` retries when the program's startup-failure output names an address in use, or the programs start on port 0 and the test reads the port from their output; **the console's** `ConsoleFederationTests`, `ConsoleOneAccountTests` and `IdentityHostTests` take ports from `Free()` but do not start through `TestPorts.StartAsync`, because their ports are written into registered clients before the hosts start, so a retry registers them again; **Upgrade** (`DbDataKit.Upgrade.Tests`, `Machine.Port`) takes its port from `Free()` with no retry of the fake unit's open; **every suite**: a search for other helpers that hold a port and give it back before the host binds it (as `ServerStartupTests.Hold` did), which the check lets through when the helper's listener says `held` | none | M | each item above starts its host on port 0 or retries on a taken port, and its suite passes on Linux in CI |
| CI-18 | **SQLite in tests on Windows:** one setting for the state database in tests (pooling, journal mode, busy timeout) chosen from measurements, so a scheduler tick or a store call does not wait seconds on file locks; a worker with high reasoning effort does it | none | M | the Runner `SchedulerTests` and the state suites pass 20 runs in the Windows loop job |
| CI-19 | **Waits on events, not wall-clock time: what is left.** `scripts/check_test_waits.py` counts the fixed sleeps of the C# tests (the baseline `scripts/test_waits_baseline.txt` only shrinks) and most suites wait on events now. Left, by suite: **Sync** `DrainPlanningGapsTests` (1: the planner reads `DateTimeOffset.UtcNow`, so a sweep's cadence needs real time; a `TimeProvider` in `ReplicationPlanner`), `RunExecutorTests.AWaitingWorker...` (1: the worker shows no event when it starts its wait between passes), `MsSqlChangeTrackingVersionTimeTests` (1: two commits whose times must differ; wait on the engine's clock); **Build** `RefreshRulesConformanceTests` (1: "overdue" is read from the real clock by `connection status`); **Runner** `RunnerServerTests.A_restart_marks_the_runs...` (1: the instance lease runs out in real time; the harness's state and the host's start need one fake clock); **the console's browser stories**, which the check does not read: 5 fixed waits of 3 s for a host to read the group's definitions (`apps-authoring.spec.ts` 2, `apps-host.spec.ts` 2, `workspace-publish.spec.ts` 1); wait on the page or the definitions' version instead, and extend the check to `*.spec.ts` | none | M | the baseline is empty, the check reads the browser stories too, and the changed suites pass on Linux in CI |
| CI-21 | Fix the flake `docs/ci-flakes.md` lists with "fix task: CI-21" (first seen 2026-11-30): DbDataKit.Jobs `ProtocolTests.A_job_that_ignores_the_cancel_is_ended_by_the_task_when_the_grace_period_is_over` (SQLite, Windows) gives a job that ignores the cancel a grace period of 300 ms and asserts the run ended within 3.5 s of the cancel; on the Windows runner it took 3.66 s. Find where the time goes (the task's wait, the process end, the store's write) and make the test wait on the run's end and assert on what the task recorded, not on wall-clock time | none | S | the test passes 20 runs in a row in the Windows loop job (`test-loop.yml`) or, before that exists, the cause is shown from the log; its entry says "fix merged" |
| CI-22 | Fix the flake `docs/ci-flakes.md` lists with "fix task: CI-22" (first seen 2026-11-30): Gateway `Flight.MetadataTests.Metadata_requires_authentication_and_respects_data_source_access` on Windows answers `Unavailable` where `PermissionDenied` is expected. Its cause is not confirmed: the port changes merged for it (a host binds port 0 itself; `TestPorts.StartAsync`) did not explain the `Unavailable`, and the test now names the status detail and the transport failure when it sees another status, so the next failure's log is where to start; a worker with high reasoning effort does it. Searched on 2026-12-02: the 67 Windows Gateway jobs that ran the suite to the end from 2026-11-30 to 2026-12-02 (the `DbDataGateway CI` `windows` job and the `gateway / windows` job of **Pull request** and **Promotion**, first attempts and reruns) hold no failure and no retry of this test, so the cause is still not confirmed and no fix is made; the next failure's log or the Windows loop job (`test-loop.yml`) starts it | none | S | the cause is shown from a failure's log and fixed, and the test passes 20 runs in a row in the Windows loop job (`test-loop.yml`) or, before that exists, the fix is explained from the log; its entry says "fix merged" |
| CI-24 | Fix the flake `docs/ci-flakes.md` lists with "fix task: CI-24" (first seen 2026-12-01, on the pull request of `work/agenttools`, which changes neither the spec nor the Runner): the console's Playwright story `runner.spec.ts:38` writes a gone instance's row straight into the running Runner's SQLite `state.db` with Node's `DatabaseSync` and no busy timeout, so a write of the Runner on the same file at that moment fails the insert at once with `database is locked`. Inferred from the log: the failure came 1.2 s into the test, at that insert. Give the test's connection a busy timeout (or retry the insert while the file is busy), or have the Runner write the row through what it already offers | none | S | the story passes in CI, and a test of the helper that writes the row shows it waiting for a lock another connection holds instead of failing |
| CI-27 | Fix the flake `docs/ci-flakes.md` lists with "fix task: CI-27" (first seen 2026-12-02, on the pull request of `work/runner`, #543, which does not change the Gateway): Gateway `ViewsModuleTests.A_gateway_with_no_delivery_channels_enqueues_by_the_kind_the_console_stored_and_sends_nothing_itself` (Windows) creates two subscriptions already due, calls `RunPassAsync` and finds the first one's `LastOutcome` still null where `sent` is expected. Cause not known; one guess to check first is that the gateway's own scheduled pass claimed the subscription in the same moment, so the test's pass saw nothing due and the other pass had not recorded its outcome yet. Find where the outcome goes (the log, the subscription's row, the delivery store) and make the test wait on the outcome it means rather than on one pass; a worker with high reasoning effort does it | none | S | the cause is named in the fix's commit; the test passes 20 runs in a row in the Windows loop job (`test-loop.yml`) or, before that exists, the fix is explained from the log; its entry says "fix merged" |
| CI-28 | Fix the flake `docs/ci-flakes.md` lists with "fix task: CI-28" (first seen 2026-12-02, on the pull request of `work/sandbox`, #552): in the job `sandbox-wslc`, the wslc probe run as the service `WslcProbe` under a local account with its session storage in the account's profile stopped writing after its container timings, so `session.Terminate()` of the wslc SDK (`Program.cs` of `DbDataKit.Sandbox.WslcProbe`) is the first step to suspect; the service ran until `Wait-Service` gave up at 600 s. Windows servicing (Windows Modules Installer) ran on the runner at the same time. Find whether `Terminate` hangs, give the step a timeout of its own that writes what it was waiting on into the report, and make the check fail with that line rather than after 600 s | none | S | the cause is named in the fix's commit, or the probe reports the step that hung; its entry says "fix merged" |
| CI-32 | GitHub has started none of this repository's scheduled workflows since 2026-12-02 04:23 UTC (Promotion, Status page, Backup branch cleanup, the Build conformance run), and turning each workflow off and on again did not help. Until it is fixed, a Claude scheduled task ("DbDataKit: start promotion, status and branch cleanup", 03:41 and 15:41 UTC) starts Promotion with the same check as its `start` job, and dispatches Status page and Backup branch cleanup. Find why the schedules stopped (the default branch's workflow files, the repository's Actions settings, GitHub's own notices on inactive or throttled schedules) and fix it; then remove the scheduled task, and say in `docs/ci-lessons.md` what stopped the schedules | none | S | each scheduled workflow has started on its own schedule for two days in a row (the runs' `event` is `schedule`), and the Claude scheduled task is deleted |
| CI-44 | After `test-loop.yml` reaches `main`, run the loop on Windows for the console's `ConsoleDeployTests` (the console's prod hold and the wait for the Runner's `ready`), CI-17's port helpers (`TestPorts` in the changed suites: Delivery, XmlaForwarder, Web, Config.Git, Identity `OpenIdFlowTests`, Hosting.Startup, Upgrade, the console's, Runner's and Workspace's `ServerStartupTests`, the Gateway's `DevelopmentModeTests` and `GroupStateTests`) and CI-19's changed waits (the Runner's `RunnerHarness.TicksAsync` classes, the Gateway's `McpApprovalTests` and `AppsModuleTests`, and each class whose sleeps left `scripts/test_waits_baseline.txt`), 20 runs each; a failure reopens its cause. First, a run on a passing test and one on a test made to fail every other run show that the loop reports N passes and the failures with their output | none | S | each named class passes 20 runs in the loop on `windows-latest`, the runs named in the commit that records them; a class that fails has an entry in `docs/ci-flakes.md` naming the task that fixes it |
| CI-45 | **The flakes found in the month's reruns, fixed by cause.** The entries of `docs/ci-flakes.md` that name CI-45, grouped by what looks like one cause each: (1) a fake recorder read while it is written: Delivery `EmailChannelTests` (as the `DataChangeNotifierTests` entry); (2) telemetry on Windows: Hosting `OutboundHostTests.The_telemetry_endpoint_is_added...` finds no export; (3) the Runner scheduler on SQLite on Windows: `SchedulerTests` "Gave up waiting for N runs" (check against CI-18's SQLite setting first); (4) the Gateway on Windows: `AppsModuleTests` (500), `ViewsModuleTests` (a widget stopped at 30 s; a statement's record), `HostingEndpointTests` (access denied to a path), `EndToEndTests.Many_handshakes...` (socket buffer space); (5) one cause each: Build `ApplyConformanceTests` and `PlanLowererTests`, the Build templates conformance's testenv start, Apps.Bundling `SandboxedBuildTests`, Config.Git `GitRemotePusherTests`, Runner.Execution `TaskExecutorTests` (exit 137), Secrets.Windows `DpapiKeyProtectorTests`, the console's `ConsoleFederationTests`, Views `WidgetSchemaTests`, Runner `RunnerMetadataTests`, Sync `FlightSqlIntegrationTests`; (6) two jobs near their limits, not flaky tests: Build's runtime package on Windows (20 minutes, the conformance build) and the console's browser stories (30 minutes): a pull-request job never gets a raised limit, so what they build or run is pruned or split. Each cause is found and fixed, never skipped or given a longer wait without a reason; a worker with high reasoning effort does it, one group per branch | none | L | each entry that names CI-45 says "fix merged" with its cause, and each Windows one passes 20 runs in `test-loop.yml` |

## Proposed decisions

### CI-P39: one shared helper for test ports, handing out ports from 20000 to 29999 (default, awaiting the owner)

**Context.** Tests that need a port before their host starts took one by binding port 0 and letting it go. On Windows an outgoing connection takes
its local port from 49152 up, so it could take that port before the host bound it. The Gateway and the console each had a `TestPorts` of their own.

**Scenario.** A Runner test needs a known port for a setting. It adds `<DbDataKitReference Include="Testing.Ports" />` and calls
`TestPorts.Free()`, which hands out a port between 20000 and 29999 that this test process has not handed out before and that nothing listens on;
a host whose ports are in its settings starts through `TestPorts.StartAsync`, which builds it again on new ports when one is taken.

**Options.**

1. As built (the default): one project, `Shared/src/DbDataKit.Testing.Ports`, used by every suite, the Gateway's included; ports from 20000 to
   29999 (the console's former range), never twice in one process.
2. A copy of the helper in each product's tests, each with its own range.
3. One shared helper that binds port 0 and lets it go, as before, with the retry of `StartAsync` as the only defence.

**Recommendation.** Option 1: CLAUDE.md keeps shared code in `Shared/`, and a range below the outgoing ports removes the commonest way a port is
taken on Windows.

### CI-P40: a comment marks a test listener that is kept on purpose (default, awaiting the owner)

**Context.** `scripts/check_test_ports.py` fails on a test source that binds port 0, since that is how a port was found and then let go.

**Scenario.** `ServerStartupTests.Hold` binds a port and keeps its listener, so the test sees the server refuse that port. The line carries a
comment with the word `held` (or `kept`), and the check lets it through. A new test that binds port 0 to read a number and closes the listener
has no such comment and fails the check, naming the file and line.

**Options.**

1. As built (the default): the mark is a comment beside the listener.
2. A list of allowed files and lines in `scripts/`, which a reviewer sees change.

**Recommendation.** Option 1: the reason stays beside the code it explains, and moves with it.

### CI-P41: how the check of fixed sleeps in tests decides what is a wait (default, awaiting the owner)

**Context.** `scripts/check_test_waits.py` counts the `Thread.Sleep` and `Task.Delay` calls of the C# tests that stand for "long enough". The
files that still hold some are in `scripts/test_waits_baseline.txt`, which only shrinks.

**Scenario.** A test polls a run's status every 100 ms until a deadline: the sleep is the body of a loop, so it is a wait on the event and is not
counted. A test races `Task.Delay(30s)` against the event in `Task.WhenAny`: the delay is a bound, not counted. A fake job sleeps 2 s because
the test needs a job that takes time: the line says `// on purpose: ...` and is not counted. A new `await Task.Delay(500)` before an assert is
counted, and the check fails for its file.

**Options.**

1. As built (the default): a sleep in a loop or raced in `Task.WhenAny` is not counted; an allowed sleep says `on purpose` and why, beside it;
   the sleeps not yet replaced are a shrinking baseline of counts per file.
2. A list of allowed sleeps in a file of `scripts/`, and no baseline: the check runs only once every sleep is replaced.

**Recommendation.** Option 1: the check guards new code now, and the baseline shows what is left by suite.

### CI-P42: what the flake list takes in, and what the promotion report counts as listed (default, awaiting the owner)

**Context.** `docs/ci-flakes.md` is filled from reruns and from the retry reports; the promotion run's report (`scripts/promotion.py report`)
marks each retried test by whether the list names it.

**Scenario.** `ModuleReferenceRulesTests(module: "Views")` failed twice in one job in four runs, on a branch that broke it: it is not a flake and
gets no entry. A retried `A_plan_run_with_parallel_3_ends_with_the_same_data...` counts as listed, because the entry shortens it to
`A_plan_run_with_parallel_3...`. The report goes with the promotion run, twice a day, which stands for the "weekly run" of the flake rules.

**Options.**

1. As built (the default): an entry only for a failure that passed on its retry or rerun; a test counts as listed when its method name is in the
   list, or begins with a name the list shortens with `...`; the promotion run's report is the weekly report.
2. Entries for every failure a rerun followed, flaky or not, and an exact name match.

**Recommendation.** Option 1: the list stays the list of flakes, and shortened names keep its rows readable.

### CI-P43: the console holds a build it stages in `prod` without serving it (default, awaiting the owner)

**Context.** The Runner activates every staged version that nothing holds once each live instance has prepared it. A console deploy to `prod`
without `serve` (the Designer's **Build and stage for prod**) was therefore served a moment later, with no preflight. The console now stages it
with a hold; `docs/publishing.md` and `docs/authoring-metadata.md` describe that as built.

**Scenario.** Ana presses **Build and stage for prod**: the version stays staged and held until an administrator activates it or a deploy with
`serve` runs its preflight. She presses **Build and stage for dev**: the Runner activates it in `dev` once it is prepared, as before.

**Options.**

1. As built (the default): the hold in `prod` only.
2. The hold in every channel, so a staged build reaches no channel until someone activates it.

**Recommendation.** Option 1: the preflight rule is about `prod`, and option 2 would change how every staged build reaches `dev`.

### CI-P44: which pull requests the status page counts as review pull requests, and what a CI round is (default, awaiting the owner)

**Context.** The status page's "Review pull requests" measure (`docs/ci-lessons.md`, "How the work goes") was asked for the pull requests of
`work/batch-*` and the runs of the workflow "Pull request". Both exist only since 2026-12-02, so they give no "before" weeks.

**Scenario.** The reviewer merged `work/agenttools` into `main` on 2026-11-25 and `work/batch-16` into `next` on 2026-12-05. With the batch
branches only, the 14 days before a change of the instructions made on 2026-12-01 hold no review pull request at all.

**Options.**

1. As built (the default): every merged pull request from a branch `work/*`, into `next` or into `main`, counts; a CI round is a head commit CI
   ran on for the pull request (any workflow, event pull_request) plus each rerun.
2. Only `work/batch-*` into `next`, and only the runs of "Pull request" (plus reruns); the measure starts on 2026-12-02.

**Recommendation.** Option 1: it gives the baseline the owner asked for, and for a batch pull request it counts the same as option 2 (one
"Pull request" run per push).

### CI-P45: the origins of a task row beyond the four rules asked for (default, awaiting the owner)

**Context.** The rules asked for were: an owner's answer, CI-found, a follow-up of another task, a `Planning:` commit, and unknown for the rest.
Two kinds of commit fell into unknown: a session's planning commit that starts with the subject's slug (`APPHOSTING: the goal is ...`), and a
commit that starts with the id of the row it adds (`<SLUG>-<n>: add the task row`). CI-found was read as a row of CI added by a message that
names a flake or a fix (`Planning: two more CI flakes listed, fixed by ...`), so the planning commit that added this status page task to CI is new
work.

**Scenario.** On 2026-12-04 a session commits `APPHOSTING: one list of host names for the group` with a new row. With the asked rules alone it is
unknown; as built it is new work.

**Options.**

1. As built (the default): both kinds count as new work; unknown is 2 of the 377 rows added up to 2026-12-05.
2. Keep the four rules exactly; unknown grows to every slug-prefixed planning commit.
3. Count a row moved from another subject under a new id (two INSTALLER rows moved to CI) as its own origin, "moved", instead of new work or
   CI.

**Recommendation.** Option 1, with option 3 if the owner wants moves kept out of new work.

### CI-P46: how an answer is read against what was built (default, awaiting the owner)

**Context.** The rework rate compares each answered proposal with the option it said was built. Proposals mark that option in different ways, and
answers come in many forms (`"Confirmed" for P5, P6 ...; P11 "2"`, a body of bullets when the first line has none, `B`, `yes, as recommended`).

**Scenario.** The owner answers `A` to a design question of SYNCAUTHORING whose options A and B were not built yet. As built, it counts as
unknown, not as confirmed or changed. An answer "Go with your recommendations" counts the recommended option, compared with the built one.

**Options.**

1. As built (the default): the option marked "As built", "(the default)", "is built" or "(built)" is the built one; "as recommended", "your
   recommendation(s)", "as proposed" and "yes" stand for the **Recommendation** option; "fine" and "as it is" count as confirmed; an answer that
   names an option where none is marked built is unknown. Up to 2026-12-05: 194 confirmed, 79 changed, 93 unknown.
2. Count a design question answered with its recommended option as confirmed, so fewer answers are unknown.

**Recommendation.** Option 1: a design question changes nothing that was built, so it is not rework.

### CI-P47: when a task's lead time starts and ends, and which time an event counts at (default, awaiting the owner)

**Context.** Lead time is from the first commit on a task's branch to the commit on `main` that holds it. The branches are deleted when they merge,
and the promotion run fast-forwards `main`, so neither shows in git alone.

**Scenario.** A CI task's first commit was authored on 2026-12-05 at 01:39 UTC; `work/batch-16` merged it into `next` at 03:06; the Promotion
run on that commit ended at 03:55. As built, its lead time is 2.3 hours, counted in the week of 2026-11-30.

**Options.**

1. As built (the default): the start is the author time of the first commit whose message starts with the task id; the end is the merge of a
   pull request into `main`, the end of the first Promotion run that held a merge into `next`, or the commit itself when it was pushed to `main`.
   Every event counts at its own commit time (a row at the commit that added it, a change of the instructions at its commit time), not at the
   time it reached `next`.
2. End at the merge into `next` (no API needed), and count the next-to-main wait only in its own measure.

**Recommendation.** Option 1: it is what the row asked for, and option 2's number is already "Hours from first push to merge" plus the wait.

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

## Shared areas touched

- `.github/workflows/` (every CI workflow's triggers), `scripts/` (the affected-project script and its tests), `docs/ci-lessons.md`,
  `docs/ci-flakes.md`, the release docs, `.claude/agents/reviewer.md`.
