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
  `dist-msi`, the repository checks and the planning checks, each running on pushes to `main` or `next`. A pull request into either starts only the
  workflow **Pull request** (tiers 1 and 2), which calls them. There are also release workflows, branch cleanup and **Merge main into next**.
- **Tiers 1 and 2 on a pull request** (`docs/ci-lessons.md`, "Which changes start which workflow"): `scripts/affected.py` chooses the suites and their
  legs from the projects' references.
- **Change detection by hand-kept path lists on a push.** `_changes.yml` skips a product's jobs when no path in its list changed. The lists are wide:
  Sync's list includes all of `Shared/`, `DbDataKit/` and `testenv/`. So a push that changes any shared library starts Sync's jobs, with their engine
  containers.
- **Slow jobs held back by a label.** `_changes.yml` has a `slow` output that is true after a merge, on request, and on a pull request only with the
  `ci:full` label. Only Build uses it.
- **Tier 3 and the promotion of `next`** (`docs/ci-lessons.md`, "The promotion run"): the workflow **Promotion** runs every suite with every leg
  (Build's full conformance included) on `next` twice a day and by hand, lists the tests retried in the last week, and fast-forwards `main` to
  the tested commit when it is green. A stable release refuses a commit without a green tier 3 run. A push to `main` or `next` still runs every
  leg; the repository variable `DBDATAKIT_CI_PUSH_AFFECTED` switches pushes to what their pull request ran.
- **Windows legs** run on every push in seven workflows: the Gateway, Runner, Sync, Shared, `dist`, and two in `dist-msi`. On a pull request they
  run only when a Windows-specific project or file changed.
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
| CI-29 | Fix the flake `docs/ci-flakes.md` lists with "fix task: CI-29" (first seen 2026-12-02, on the pull request of `work/sandbox`, #552): the `dist-msi` job `windows (dbdatagateway)` hung in "Install, upgrade and remove DbDataGateway" until the job's timeout cancelled it, and a cancelled job leaves no log, so the step that hung is not known. Give every wait in `dist/tests/msi-e2e.ps1` (msiexec, the service starting and stopping, the port answering) a bound of its own that fails with a line naming what it waited for, and give the step a `timeout-minutes` below the job's, so a hang fails the step with its log kept | none | S | a test of the script, or a run with a wait made to hang, shows the step failing with the line naming the wait before the job's timeout; its entry says "fix merged" |
| CI-32 | GitHub has started none of this repository's scheduled workflows since 2026-12-02 04:23 UTC (Promotion, Status page, Backup branch cleanup, the Build conformance run), and turning each workflow off and on again did not help. Until it is fixed, a Claude scheduled task ("DbDataKit: start promotion, status and branch cleanup", 03:41 and 15:41 UTC) starts Promotion with the same check as its `start` job, and dispatches Status page and Backup branch cleanup. Find why the schedules stopped (the default branch's workflow files, the repository's Actions settings, GitHub's own notices on inactive or throttled schedules) and fix it; then remove the scheduled task, and say in `docs/ci-lessons.md` what stopped the schedules | none | S | each scheduled workflow has started on its own schedule for two days in a row (the runs' `event` is `schedule`), and the Claude scheduled task is deleted |

## Proposed decisions

### CI-P13: when the promotion run runs, and when it starts nothing (default, awaiting the owner)

**Scenario.** On Tuesday a pull request merges into `next` at 10:00 and another at 14:00. At 15:41 UTC the scheduled run on `main` starts tier 3 on
the head of `next`; it takes one to two hours (77 jobs; the first green scratch run took 2 hours on busy runners), is green at 17:30, and `main` moves. At 03:41 the next morning nothing new is on `next`, so the
scheduled run starts nothing. On Wednesday the 15:41 run is red because a Windows test failed twice; at 03:41 on Thursday, with no new commit on
`next`, the schedule starts tier 3 on the same commit again.

**Options.**
1. (Built) Twice a day, at 03:41 and 15:41 UTC. The schedule starts nothing when `next` is the same commit as `main`, or when the head of `next`
   already has a green or running run; a red head is tested again by the next schedule, which gives a flaky failure a second chance.
2. As 1, but a red head is not tested again until `next` moves or a person starts a run: a real failure costs one tier 3 run, not two a day.
3. Once a day.

**Recommendation.** 2 once the flake list (CI-3) is short; 1 until then, while flaky Windows tests still turn runs red.

### CI-P14: what tier 3 leaves out (default, awaiting the owner)

**Scenario.** A change to the DAX emitter merges into `next` without touching the files that start the Analysis Services job on a pull request.
The promotion run is green and moves `main`, but the semantic suite never ran against a real Analysis Services.

**Options.**
1. (Built) Tier 3 runs every suite as a push runs it when everything changed. It leaves out the jobs that run only by hand or on their own
   files: Shared CI's Analysis Services job (Windows, about 6 minutes plus installing Analysis Services), Sync's staging benchmarks, and the
   release workflows' packaging. The compatibility job against the previous release (CI-4), SANDBOX's connection conformance suites and its
   hostile-job tests do not exist yet; each joins tier 3 as its own workflow when its task builds it.
2. Also the Analysis Services job in every promotion run.

**Recommendation.** 2: tier 3 is the one place a Windows-only conformance suite can run without a person remembering it, and twice a day costs
about 20 Windows runner minutes.

### CI-P15: which releases need a green tier 3 run (default, awaiting the owner)

**Scenario.** Ana releases only the Runner with `gh workflow run dbdatarunner-release.yml --ref main` on the commit `main` was promoted to, then
a planning push lands on `main` and she releases the Gateway on the new head. Both pass the gate: the first commit has its own green Promotion
run, the second only changed planning since. A beta of the Gateway on a commit tier 3 never ran on passes too.

**Options.**
1. (Built) Every release workflow (the suite release and each product's own) checks it before it builds, unless the release is a beta, a
   snapshot or a dry run. A run counts when it was dispatched (a scheduled run on `main` tests nothing) and succeeded on the commit, or on the
   nearest commit before it when only planning, documentation or Markdown changed since and the commit's Repository checks run is green. A run
   on any branch counts, since it tested the same commit.
2. Only the suite release checks it; a product's own release keeps its check of the product's CI run.
3. As 1, and a beta needs it too.

**Recommendation.** 1: a product released alone ships to the same people as the suite.

### CI-P16: what a push runs once the switch is on (default, awaiting the owner)

**Scenario.** The owner sets `DBDATAKIT_CI_PUSH_AFFECTED` to `true`. A pull request with the label `ci:full` changes
`Shared/src/DbDataKit.Store/Store.cs` and merges into `next`. The push to `next` runs what `scripts/affected.py` answers for the pushed commits:
Shared CI with its engines and the unit tests of the products that reference the library, without Windows and without Build's slow engines. The
label does not reach the push, so the push runs less than the pull request did; everything else runs in the next promotion run.

**Options.**
1. (Built) The push asks `scripts/affected.py` for the pushed range (`before..after`), with no labels, and turns Build's slow engines off.
   Distribution files, Distribution MSI and the Sandbox wslc check keep their own path lists, as before. A push whose `before` commit is not
   in the history (the first push of a branch) runs every leg.
2. As 1, and the push reads the labels of the pull request it merged (one more API call per suite), so a `ci:full` pull request runs
   everything again on its push.

**Recommendation.** 1: the promotion run covers the rest within half a day, and a merged pull request ran its own selection already.

### CI-P17: what the status page counts as merged and as ready (default, awaiting the owner)

**Scenario.** The task of the plan CIFLOW that builds the promotion run is finished: its branch `backup/ci-<n>` has no wip file left, and
the reviewer has not merged it into `next` yet. The task that made the `next` branch merged into `next` yesterday, and the promotion run has not
moved `main` since. The owner opens `STATUS.md` on the branch `status`. In the plan CIFLOW it reads the first task as ready and the second as
merged. `python3 -I scripts/plan_status.py CIFLOW` (which looks at `main`) prints the first as in progress and the second as unknown;
`plan_status.py CIFLOW --base next` prints the second as merged.

**Options.**
1. (Built) Merged means a commit on `next` names the task (its row has left the subject). Ready means the task's branch has no wip file
   (`planning/ROLES.md`, "The wip file"): it waits for the reviewer. In progress means the branch has one.
2. As 1, but merged means a commit on `main` names it, and a task on `next` and not yet on `main` gets its own column, "on next".
3. As 1, but ready means a task that is not started and not blocked (it can start now), and the page has no column for a finished branch.

**Recommendation.** 1: `next` holds all planning, so its rows and its commits agree; a task on `next` is merged for planning even before the
promotion run moves `main`. A task that can start is the "Not started" column.

### CI-P18: how the trend counts a renamed subject (default, awaiting the owner)

**Scenario.** On 2026-11-28 the subjects COMMANDLINES, AGENTACCESS and TASKENGINE were renamed CLI, AGENTS and RUNNER, and their tasks
renumbered under the new slugs. The trend's numbers for that day say 106 opened and 92 closed. The open-tasks line moves only by the net 14.
The first commit of `planning/` (2026-11-17) had 169 rows.

**Options.**
1. (Built) A task is its id. A row whose id changes is closed under the old id and opened under the new one. The rows of the first commit of
   `planning/` are the starting backlog, not tasks opened that day.
2. As 1, but a commit in which a subject file disappears and another appears with the same number of rows counts that subject's rows as moved,
   neither opened nor closed.
3. As 1, but the first commit's 169 rows count as opened on 2026-11-17.

**Recommendation.** 1: the open-tasks line, the chart that shows the backlog shrinking, is right either way, and a rename is rare. 2 would
guess, and 3 makes the first bar so tall that every other bar is hard to read.

### CI-P19: what the branch `status` keeps (default, awaiting the owner)

**Scenario.** The workflow **Status page** runs on each push to `next` and once a day at 11:23 UTC. Each run adds one commit with the new
`STATUS.md` on top of `status`, about 12 KB, so the branch keeps every page: on a day with ten merges into `next`, about eleven commits, a few
thousand a year. The scratch run on 2026-12-02 took 11 seconds of a Linux runner (3 for the checkout of `next` without file contents, 5 for the
page and the week's retry reports).

**Options.**
1. (Built) Every page is kept as a commit.
2. Each run replaces the branch with one commit (a forced push), so `status` holds only the newest page.

**Recommendation.** 1: the history lets anyone see the page as it was on a given day with `git log status`, and the runs cost a few minutes of a
small runner a day.

### CI-P20: the trend charts as the history grows (default, awaiting the owner)

**Scenario.** In six months the trend has about 200 days. The charts still draw one point per day, so the labels under them crowd together and
the bars become thin lines. The table under the charts keeps every day.

**Options.**
1. (Built) One point per day for the whole history.
2. One point per day for the last 90 days, and a third chart with one point per week since the first commit of `planning/`.

**Recommendation.** 1 until the history passes 90 days, then 2.

### CI-P21: what counts as "one run" for the limit of 20 failures (default, awaiting the owner)

**Scenario.** The Shared job runs `dotnet test --solution DbDataKit.Shared.slnx`, which starts each test project as its own test program. The
state engine is down, so `DbDataKit.State.Tests` has 15 failures and `DbDataKit.State.Engines.Tests` has 30. The first program's 15 run again;
the second's 30 do not. In Sync's job, one `scripts/test_retry.sh vstest` command runs every Sync test project, and 25 failures across them run
none again.

**Options.**
1. (Built) One run is one test program for xunit v3 and one command for VSTest. The Retry package's `--retry-failed-tests-max-tests` counts per
   test program, and the VSTest script counts per command; neither needs to know about the job's other steps.
2. One run is the whole job: the 46 failures above run none again. xunit v3 cannot do this with the package's option; the job would need its own
   retry step after all the test steps, reading every program's results (the replacement in "Replacing the Microsoft retry package").

**Recommendation.** 1. A test program with up to 20 failures among others with more is rare, and when it happens its retries cost seconds.

### CI-P22: where the tests of a run that was not retried appear (default, awaiting the owner)

**Scenario.** PostgreSQL does not start in a Runner job, and 48 tests of `DbDataKit.State.Engines.Tests` fail in one run. The job fails. Its retry
report has an empty `tests` list and one entry under `not_retried`: the suite, 48 failures, the limit of 20 and the first failure (by name). The job's
summary shows one line for the run and its first failure, and the run gets one warning. The promotion run's list of tests retried in the last week
does not count the 48 tests.

**Options.**
1. (Built) The run is named under `not_retried`, with its count and first failure; its tests are not listed one by one. The report's schema is
   `retry-report/2`, and the promotion run reads `/1` and `/2`.
2. Each of the 48 tests is listed in `tests` with one failed attempt, as `failed`. The weekly list then counts each of them as a test that failed,
   though it never failed twice, and the run gets 48 warnings.

**Recommendation.** 1: a mass failure is one problem, and the weekly list stays a list of flaky tests.

### CI-P23: browser stories keep retrying every failure (default, awaiting the owner)

**Scenario.** The console's server does not start for the Playwright job, after the `webServer` check passed, and 40 stories fail. Playwright runs
each of them again, and the job takes twice as long to fail.

**Options.**
1. (Built) Leave Playwright as it is: `retries: process.env.CI ? 1 : 0` retries every failed story. Playwright has no option to retry only when
   fewer than N stories failed. Its `maxFailures` stops the whole run after N failures, retries included, so the stories after it never run.
2. Set `maxFailures: 21` on CI: a mass failure stops the run early, but a run with a few flaky stories near the end can also stop before they run.
3. A wrapper that runs Playwright with `retries: 0`, reads its JSON report and runs the failed stories again by name (`--grep`) when there are 20
   or fewer, like the VSTest script.

**Recommendation.** 1 for now: a server that does not start usually fails the `webServer` check before any story runs, so nothing is retried. 3
if a browser job is ever seen retrying a mass failure (the console's job has about 140 story files, so such a retry costs real time).

### CI-P24: the browser jobs install only what the runner lacks (default, awaiting the owner)

**Scenario.** The runner image has `libasound2t64` at an older version, and Chromium needs nine font packages the image does not have.
`npx playwright install-deps --dry-run chromium` no longer prints an `apt-get install` command with Playwright's whole list (1.64.1 and 1.65.0, the
releases the two jobs use). It simulates the install and prints only the packages missing on this runner: the nine fonts. `--with-deps` installed
the same nine and also upgraded `libasound2t64` to the mirror's version ("2 upgraded, 9 newly installed").

**Options.**
1. (Built) Install the missing packages Playwright names. Packages the image already has stay at the image's version, and Chromium launched with
   them in every scratch run.
2. Install Playwright's whole list, as `--with-deps` did. Playwright prints that list only on the way to running `apt-get`, so the action would
   have to catch it with a stand-in `sudo` on `PATH`. That depends on how Playwright calls `sudo`, and a job running as root skips `sudo`, so
   Playwright would run `apt-get` against the mirror.

**Recommendation.** 1: it installs what Chromium needs, and asks Playwright the documented way.

### CI-P25: Playwright's answer is kept per runner image (default, awaiting the owner)

**Scenario.** The dry run took 5 to 13 seconds on a runner (apt reads its package lists from a cold disk). With it in every job, the step took about
6 seconds longer than `--with-deps`. Times of the package part, until the browser download starts, from the scratch runs on `backup/ci-23-try`:

| Install | Runs | Seconds |
| --- | --- | --- |
| `--with-deps` | 8 | 8.5, 8.8, 9.5, 10.0, 14.7, 17.1, 20.5, 227 (the mirror was slow in that one) |
| the action, both caches filled | 7 | 7.8 to 9.5 |
| the action, Playwright's answer not kept yet (dry run) | 5 | 11.4 to 18.6 |

**Options.**
1. (Built) Keep Playwright's answer in the Actions cache under the job, the Playwright release and the runner image (`ImageOS`, `ImageVersion`),
   and run the dry run only when one of them is new. GitHub rolls a new image out over days, so a week can see two answers per job.
2. Run the dry run in every job: one cache entry fewer, about 6 seconds more per browser job.
3. Key the answer on the Playwright release and the ISO week instead of the image: fewer dry runs, but a new image within the week that lacks one
   more package would fail Chromium's launch until the next week.

**Recommendation.** 1: it is the only option measured cheaper than `--with-deps`, and a new image never gets a stale answer.

### CI-P26: the check also refuses `playwright install-deps` (default, awaiting the owner)

**Scenario.** A new job runs `sudo npx playwright install-deps chromium` and then `npx playwright install chromium`. That is `--with-deps` in two
steps: Playwright runs `apt-get update` and `apt-get install` against the mirror.

**Options.**
1. (Built) `scripts/check_apt_cache.py` refuses `playwright install-deps` without `--dry-run` in a workflow or action step, as it refuses
   `--with-deps`.
2. Refuse only `--with-deps`, as the task said.

**Recommendation.** 1: both run apt against the mirror.

### CI-P27: a planning push to `main` reaches the status page only at the next push to `next` (default, awaiting the owner)

**Scenario.** At 10:00 a session pushes a new subject to `main`. **Merge main into next** merges it into `next` a minute later, but it pushes with
the workflow's own token, and GitHub starts no workflow for a push made with that token. So the push to `next` starts no run of **Status page**,
and the push to `main` starts none either. The new subject shows on the page at the next merge of a pull request into `next`, or at 11:23 UTC
the next day if nothing merges. The same holds for the tests retried by a Promotion run: before this change the page also ran after each
Promotion run; now the table is at most a day old.

**Options.**
1. (Built, as asked) The page runs on a push to `next`, once a day and by hand.
2. As 1, and also after each run of **Merge main into next** and of **Promotion** (`workflow_run`, about 15 seconds each): the page shows a
   planning push within a few minutes and the retried tests after each tier 3 run. `workflow_run` is a trigger GitHub starts from the copy of the
   file on `main`, like a schedule, but it is started by an event rather than a clock.
3. As 1, and **Merge main into next** pushes with a token that starts workflows (a GitHub App's), which would also start the product workflows on
   `next` for each planning push.

**Recommendation.** 2: planning pushes to `main` are the most frequent change to what the page shows, and the two extra triggers cost about a
minute of a small runner a day.

### CI-P28: the shallow checkout of Repository checks keeps `--history-optional` through the runner (default, awaiting the owner)

**Scenario.** Repository checks checks out one commit (`fetch-depth: 1`). `check_plans.py` cannot find a merged task in a history it does not have,
so the job used to run it with `--history-optional`, which makes that a warning. The job now runs `python3 -I scripts/checks.py --tests`, which runs
each check with no arguments.

**Options.**
1. (Built) `checks.py --history-optional` passes the flag to the checks that read the git history (`HISTORY_CHECKS`, today `check_plans` alone); a
   test checks that each of them still accepts it. The job runs `checks.py --tests --history-optional`.
2. Check out the whole history in that job (`fetch-depth: 0`) and run `checks.py --tests` with no flag: the job then fails on what a full clone fails
   on, and the checkout takes longer.

**Recommendation.** 1: the job keeps what it did before, and a person on a full clone runs the same command without the flag.

### CI-P29: the job "No work in progress" runs only the premerge check (default, awaiting the owner)

**Scenario.** **Pull request** and **Promotion** call Planning work in progress, whose job "No work in progress" ran `check_no_wip.py`. It now runs
`python3 -I scripts/checks.py --premerge --only no_wip`. Repository checks runs `checks.py --tests` without `--premerge`, so a pull request runs each
check once.

**Options.**
1. (Built) The wip job runs the premerge check alone, through the runner; a new `premerge_*.py` needs its own `--only` line there.
2. The wip job runs `checks.py --premerge`: every check and every premerge check, so a new premerge check runs with no workflow change, and the
   other checks run twice on each pull request (about 6 seconds).

**Recommendation.** 1 while `premerge_no_wip` is the only premerge check; 2 once there is a second.

### CI-P30: the runner shows a passing check's output only when it warns (default, awaiting the owner)

**Scenario.** `check_old_plan_refs.py` passes and prints a warning when a baseline line can shrink, which the reviewer acts on. `checks.py` prints
one line per check and hides a passing check's output.

**Options.**
1. (Built) The output of a check is shown under its line when it fails or when it holds the word "warn" in any case.
2. Always show every check's output: the warnings stay, and the list of checks is lost among the lines.
3. Never show a passing check's output: a warning is seen only by running the check alone.

**Recommendation.** 1.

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

**Later** (the owner, 2026-12-02: take the short Windows list now, and revisit if these areas cause problems). A pull request runs a suite's Windows
leg only when it changes a file on the `WINDOWS` list in `scripts/affected.py` (Windows service hosting, Windows certificates, the Gateway's 32-bit
ODBC worker and its package script, the MSI, PowerShell and batch files). Four projects have code paths that only a Windows machine tests and are not
on it: `DbDataKit.Runner.Limits` (job objects), `DbDataKit.Runner.TaskHost`, `DbDataKit.Hosting.Children`, and the Gateway server (DPAPI, ACLs, the
text ODBC driver). A change to one of them runs its Windows tests only on `next`, after the merge. Example: a change to the job-object code in
`Runner.Limits` passes its pull request on Linux and fails the Windows leg on `next` an hour later.

Open questions:

- Do failures on `next` that a pull request's Windows leg would have caught come from these four projects often enough to add them to `WINDOWS`?
  The retry reports and the promotion run show where Windows failures appear.
- Which of the four, if not all?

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

## Shared areas touched

- `.github/workflows/` (every CI workflow's triggers), `scripts/` (the affected-project script and its tests), `docs/ci-lessons.md`,
  `docs/ci-flakes.md`, the release docs, `.claude/agents/reviewer.md`.
