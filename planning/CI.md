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
- **Flakes:** recorded in `docs/ci-lessons.md` and rerun by the reviewer; `docs/ci-flakes.md` starts the tracked list.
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
| CI-3 | **The flake list.** `docs/ci-flakes.md` holds every flake rerun in the last month, each with its fix task; the weekly run reports the list; the CI docs (`docs/ci-lessons.md`, `docs/agent-workflow.md`, the release docs) describe the tiers | none | S | the list holds every flake rerun in the last month; the docs name the workflows that exist |
| CI-4 | The compatibility job runs the previous release's programs against the current build (waits for the first stable release); the release workflows write `release.json` with the compatibility generation, so the console's "outside N-1" mark shows for a release from GitHub, not only from a mirror | none | M | the `compatibility` job pairs the previous stable console with the current Gateway and Runner and the reverse, and a publish and a query pass; a snapshot release carries `release.json` with its generation and the console's Upgrades page marks a release outside N-1 from it |
| CI-6 | Run the other products' suites on the 2025 engines (SQL Server 2025, pgvector PostgreSQL) | none | S | the Gateway, Runner and Build conformance jobs pass on the 2025 profiles |
| CI-7 | Split the Sync integration CI job: engine suites in one job, pairs and Runner suites in another, each starting only its containers (re-measure first) | none | S | each job finishes in under 25 minutes with a limit of 30; the union of the filters is the old filter |
| CI-9 | Fix the flake `workspace-publish.spec.ts:130` that `docs/ci-flakes.md` lists with "fix task: CI-9" (first seen 2026-11-29): the preview's write answered 401 where 403 was expected. Its cause is not found: the 401 comes from the apps host's `_token` (the story does not check that answer, so the token can be missing) or from the data gateway's check of the token; make the story say which, then fix the cause in the test or the code, never by skipping or quarantining the test; the entry's Fix column then says what merged | none | S | the story passes 20 runs in a row (looped by hand or in a job), and its entry says "fix merged", in CI |
| CI-15 | **A Windows loop job.** A workflow started by hand runs one named test N times (20 by default) on a Windows runner and reports each run's result and the failure output, so a Windows-only fix is confirmed rather than inferred | none | S | a run on a passing test reports N passes; on a planted flaky test it reports the failures with their output |
| CI-17 | **Test hosts bind port 0 themselves**, in every suite: a host that needs a known port before it starts retries with new ports when one is taken (`TestPorts.StartAsync`, built), and the pick-then-bind helpers are removed; a worker with high reasoning effort does it | none | M | no test outside the helper finds a port by binding port 0 and letting it go (a check, or a test over the sources); each changed suite passes on Linux and in the Windows loop job (CI-15) |
| CI-18 | **SQLite in tests on Windows:** one setting for the state database in tests (pooling, journal mode, busy timeout) chosen from measurements, so a scheduler tick or a store call does not wait seconds on file locks; a worker with high reasoning effort does it | CI-15 | M | the Runner `SchedulerTests` and the state suites pass 20 runs in the Windows loop job |
| CI-19 | **Waits on events, not wall-clock time,** in tests: a search of the suites for fixed sleeps and timeouts that stand for "long enough", each replaced by waiting on the event or state the test means; a worker with high reasoning effort does it | none | L | the search finds no fixed sleep used as a wait outside a list of allowed ones, and the changed suites pass on Linux and in the Windows loop job |
| CI-21 | Fix the flake `docs/ci-flakes.md` lists with "fix task: CI-21" (first seen 2026-11-30): DbDataKit.Jobs `ProtocolTests.A_job_that_ignores_the_cancel_is_ended_by_the_task_when_the_grace_period_is_over` (SQLite, Windows) gives a job that ignores the cancel a grace period of 300 ms and asserts the run ended within 3.5 s of the cancel; on the Windows runner it took 3.66 s. Find where the time goes (the task's wait, the process end, the store's write) and make the test wait on the run's end and assert on what the task recorded, not on wall-clock time | none | S | the test passes 20 runs in a row in the Windows loop job (CI-15) or, before that exists, the cause is shown from the log; its entry says "fix merged" |
| CI-22 | Fix the flake `docs/ci-flakes.md` lists with "fix task: CI-22" (first seen 2026-11-30): Gateway `Flight.MetadataTests.Metadata_requires_authentication_and_respects_data_source_access` on Windows answers `Unavailable` where `PermissionDenied` is expected. Its cause is not confirmed: the port changes merged for it (a host binds port 0 itself; `TestPorts.StartAsync`) did not explain the `Unavailable`, and the test now names the status detail and the transport failure when it sees another status, so the next failure's log is where to start; a worker with high reasoning effort does it. Searched on 2026-12-02: the 67 Windows Gateway jobs that ran the suite to the end from 2026-11-30 to 2026-12-02 (the `DbDataGateway CI` `windows` job and the `gateway / windows` job of **Pull request** and **Promotion**, first attempts and reruns) hold no failure and no retry of this test, so the cause is still not confirmed and no fix is made; the next failure's log or the Windows loop job (CI-15) starts it | none | S | the cause is shown from a failure's log and fixed, and the test passes 20 runs in a row in the Windows loop job (CI-15) or, before that exists, the fix is explained from the log; its entry says "fix merged" |
| CI-24 | Fix the flake `docs/ci-flakes.md` lists with "fix task: CI-24" (first seen 2026-12-01, on the pull request of `work/agenttools`, which changes neither the spec nor the Runner): the console's Playwright story `runner.spec.ts:38` writes a gone instance's row straight into the running Runner's SQLite `state.db` with Node's `DatabaseSync` and no busy timeout, so a write of the Runner on the same file at that moment fails the insert at once with `database is locked`. Inferred from the log: the failure came 1.2 s into the test, at that insert. Give the test's connection a busy timeout (or retry the insert while the file is busy), or have the Runner write the row through what it already offers | none | S | the story passes in CI, and a test of the helper that writes the row shows it waiting for a lock another connection holds instead of failing |
| CI-27 | Fix the flake `docs/ci-flakes.md` lists with "fix task: CI-27" (first seen 2026-12-02, on the pull request of `work/runner`, #543, which does not change the Gateway): Gateway `ViewsModuleTests.A_gateway_with_no_delivery_channels_enqueues_by_the_kind_the_console_stored_and_sends_nothing_itself` (Windows) creates two subscriptions already due, calls `RunPassAsync` and finds the first one's `LastOutcome` still null where `sent` is expected. Cause not known; one guess to check first is that the gateway's own scheduled pass claimed the subscription in the same moment, so the test's pass saw nothing due and the other pass had not recorded its outcome yet. Find where the outcome goes (the log, the subscription's row, the delivery store) and make the test wait on the outcome it means rather than on one pass; a worker with high reasoning effort does it | none | S | the cause is named in the fix's commit; the test passes 20 runs in a row in the Windows loop job (CI-15) or, before that exists, the fix is explained from the log; its entry says "fix merged" |
| CI-28 | Fix the flake `docs/ci-flakes.md` lists with "fix task: CI-28" (first seen 2026-12-02, on the pull request of `work/sandbox`, #552): in the job `sandbox-wslc`, the wslc probe run as the service `WslcProbe` under a local account with its session storage in the account's profile stopped writing after its container timings, so `session.Terminate()` of the wslc SDK (`Program.cs` of `DbDataKit.Sandbox.WslcProbe`) is the first step to suspect; the service ran until `Wait-Service` gave up at 600 s. Windows servicing (Windows Modules Installer) ran on the runner at the same time. Find whether `Terminate` hangs, give the step a timeout of its own that writes what it was waiting on into the report, and make the check fail with that line rather than after 600 s | none | S | the cause is named in the fix's commit, or the probe reports the step that hung; its entry says "fix merged" |
| CI-32 | GitHub has started none of this repository's scheduled workflows since 2026-12-02 04:23 UTC (Promotion, Status page, Backup branch cleanup, the Build conformance run), and turning each workflow off and on again did not help. Until it is fixed, a Claude scheduled task ("DbDataKit: start promotion, status and branch cleanup", 03:41 and 15:41 UTC) starts Promotion with the same check as its `start` job, and dispatches Status page and Backup branch cleanup. Find why the schedules stopped (the default branch's workflow files, the repository's Actions settings, GitHub's own notices on inactive or throttled schedules) and fix it; then remove the scheduled task, and say in `docs/ci-lessons.md` what stopped the schedules | none | S | each scheduled workflow has started on its own schedule for two days in a row (the runs' `event` is `schedule`), and the Claude scheduled task is deleted |
| CI-38 | Fix the flake `docs/ci-flakes.md` lists with "fix task: CI-38" (first seen 2026-12-04, on the pull request #586, which does not change the console): `ConsoleDeployTests.A_build_is_staged_in_prod_as_Build_and_stage_asks_like_in_any_channel_and_nothing_is_served_or_checked` (Windows) found version 1 active and nothing staged, `(1, null)`, where staging it in prod should leave `(null, 1)`. Find what activates a version staged in prod (a deploy pass or a second request racing the stage on a loaded runner is a guess to check first), fix it in the product or the test, and add a lesson to `docs/ci-lessons.md` | none | S | the test passes in five runs of `console / test (windows-latest)`, named in the commit; the flake's entry says "fix merged" |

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

## Proposed decisions

### CI-P31: the bounds of the MSI install test's waits (default, awaiting the owner)

**Context.** `dist/tests/msi-e2e.ps1` now bounds each wait: an msiexec call 300 s, a start of the service 120 s, and the workflow gives each phase's
step 10 minutes in a job of 30. In passing runs an msiexec call takes under 20 s and the Gateway's start 17 to 29 s (with 1 s of CPU: it waits).

**Scenario.** The upgrade of the Gateway hangs in the MSI's custom action that stops the service. After 300 s the step fails with `TIMED OUT:
msiexec /i "...\v2.msi" has not ended after 300 s`, the `powershell.exe ... Stop-Service` process and the service's `STOP_PENDING` state, and the
logs are uploaded as `msi-logs-dbdatagateway`.

**Options.**

1. As built: 300 s, 120 s, 10 minutes: room for a slow runner, a hang still fails within 6 minutes of its start.
2. Tighter: 120 s, 60 s, 5 minutes: a hang fails sooner, and a slow but working start of the Gateway (29 s seen) is closer to the bound.

**Recommendation.** Option 1, until the logs of a failure show what is slow.

### CI-P32: the MSI's own start and stop of a service wait with no limit (awaiting the owner)

**Context.** The MSI that `dist/msi.py` builds stops the service before it replaces the files (custom action `StopService`, `Stop-Service -Force`)
and starts it again after an upgrade (`StartService`, `Start-Service`). Both wait for as long as the service says it is stopping or starting, and
msiexec waits for each with no limit. The test now bounds its own msiexec calls, so a hang there fails the test with the custom action's command
line; an administrator's upgrade has no such bound. (The hang the test met in run 47166625968 was another: the runner itself stopped answering.)

**Scenario.** Ana upgrades DbDataGateway with `msiexec /i dbdatagateway-2026.12.msi /qn` while the service runs. The Gateway does not finish
stopping. The install never ends, and nothing says why.

**Options.**

1. Leave the MSI as it is; only the test is bounded.
2. Bound both custom actions in `dist/msi.py`: the stop waits up to 60 s, then ends the service's process and goes on (the files must be replaced);
   the start waits up to 60 s and leaves a line in the installer's log when the service is not running yet. A task of INSTALLER, which owns the MSI.
3. As 2, but a stop that runs out fails the install, which rolls back and keeps the old version running.

**Recommendation.** Option 2: an upgrade always ends, and the installer's log says what was slow.

### CI-P34: the name of the job that moves main (default, awaiting the owner)

**Context.** The last job of **Promotion** is named "Fast-forward main". It now pushes either the tested commit (a fast-forward) or a merge of the
tested commit and `main`.

**Scenario.** A run merges. The run's page shows the job "Fast-forward main", and its summary says "Moved `main` from ... to ... by merge".

**Options.**

1. As built: keep "Fast-forward main", the name `docs/ci-lessons.md`, the subject and people already search for.
2. Rename it "Move main to the tested commit", and change the rows of `docs/ci-lessons.md` that name it.

**Recommendation.** Option 1: the summary says which way it went, and the old name finds every row that helps.

### CI-P36: a change to the root build settings runs no Windows leg (default, awaiting the owner)

**Context.** A change to a file every build reads (`Directory.Build.props`, `Directory.Packages.props`, `global.json`, `scripts/affected.py`) selects
every suite. Before, it also ran every Windows leg; now it runs the Windows legs only when the changed lines are Windows-sensitive (a SQLite package,
a platform mark).

**Scenario.** A pull request bumps `Microsoft.Extensions.Logging` in `Directory.Packages.props`. Every Linux job runs; no Windows leg runs, and the
Windows legs run on `next` after the merge. A pull request that bumps `Microsoft.Data.Sqlite` runs every Windows leg.

**Options.**

1. As built: Windows legs only for Windows-sensitive lines of those files; a package bump that matters on Windows is caught on `next`.
2. Every change to `Directory.Packages.props` or `global.json` runs every Windows leg (about 2 hours of Windows job time per such pull request).

**Recommendation.** Option 1: the owner's rule keeps Windows legs for Windows-sensitive changes, and a package bump is the same on both systems in
almost every case; the label `ci:full` runs every leg when a bump is in doubt.

### CI-P37: Build's runtime package job builds with the analyzers off (default, awaiting the owner)

**Context.** The job `build / runtime package` compiles about 125 projects. It now builds them with `-p:RunAnalyzers=false`, because the `unit`
job of the same run builds the same projects with the analyzers on and runs whenever this job runs. Together with compiling each project once,
its build and publish steps went from 107 to 140 s to 69 s on Linux and from 123 to 222 s to 131 s on Windows; the analyzers are part of that
gain, not measured apart.

**Scenario.** A pull request adds code to `Shared/src/DbDataKit.Runner` that an analyzer warns about. The `unit` jobs fail on it, with warnings as
errors; the runtime package job passes and does not report it a second time.

**Options.**

1. As built: the analyzers run in the `unit` jobs only.
2. Analyzers on in this job too: the same check twice, and a slower job.

**Recommendation.** Option 1: the check stays in every run that has this job, once.

### CI-P38: the Windows runtime package leg on a pull request (awaiting the owner)

**Context.** The `win-x64` leg of `build / runtime package` runs on a pull request when a Windows-sensitive change reaches Build (the `windows`
leg of `scripts/affected.py`). It takes about 4 minutes on a normal runner and reached 20 on a slow one (run 47457335443, a change to the
workflow's Windows jobs). What it proves on Windows is the publish of the single file, its unpacking under the runner's cache and the Runner's
start of it. A Windows-sensitive change to a shared library that Build references is already tested on Windows by `build / unit (windows-latest)`.

**Scenario.** A pull request changes a path separator in `Shared/src/DbDataKit.Config.Yaml`. Today the Build unit tests and the runtime package
job both run on Windows. With option 2, only the unit tests run on Windows, and the runtime package runs on Windows in the promotion run.

**Options.**

1. As built: the leg runs for every Windows-sensitive change that reaches Build.
2. The leg runs on a pull request only when the change is Windows-sensitive and Build's own files changed (the `windows` and `own` legs), or
   with the label `ci:full`; every full run keeps it.

**Recommendation.** Option 1 for now: with each project compiled once the leg takes about 4 minutes, under the 10-minute target. Option 2 if it
again comes near its limit.

## Shared areas touched

- `.github/workflows/` (every CI workflow's triggers), `scripts/` (the affected-project script and its tests), `docs/ci-lessons.md`,
  `docs/ci-flakes.md`, the release docs, `.claude/agents/reviewer.md`.
