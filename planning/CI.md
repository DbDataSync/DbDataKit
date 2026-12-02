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

- **On her pull request:** the repository checks run, plus the build and tests of that library and of the projects that reference it: the Runner kit,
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
- **One scheduled full run:** Build's conformance suite (`dbdatabuild-conformance-full`, nightly).
- **Windows legs** run on every push in seven workflows: the Gateway, Runner, Sync, Shared, `dist`, and two in `dist-msi`. On a pull request they
  run only when a Windows-specific project or file changed.
- **Flakes:** recorded in `docs/ci-lessons.md` and rerun by the reviewer; `docs/ci-flakes.md` starts the tracked list.

## Three tiers

**Tier 1: every pull request, always.** Fast checks that need no build of the products:

- the repository checks (`scripts/check_*.py` and their tests) and the planning checks (`check_plans`, `check_no_wip`);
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

**Tier 3: weekly, and on demand.** Everything, on every platform it supports:

- every .NET suite on Linux and Windows;
- every engine, including the previous release of each state engine;
- every browser story;
- the installers: the MSI, the Scoop and install scripts, the compose quickstart;
- Build's conformance suite, which moves from nightly to here;
- the connection conformance suites of SANDBOX's connectors, with their test-server containers;
- the sandbox backends and the hostile-job tests (SANDBOX);
- the compatibility job against the previous release.

It runs on `main` every week. It also runs on any commit by hand, and must be green on the commit a stable release ships.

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
- **Getting the run:** the person cutting the release starts tier 3 on the commit by hand when the weekly run didn't cover it.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CI-2 | **The promotion run and the release gate.** One workflow runs tier 3 (every suite, Linux and Windows) on `next` once or twice a day and by hand; when it is green it fast-forwards `main` to that commit (its file is `.github/workflows/promotion.yml`, the one file `scripts/check_branches.py` lets push to `main`), and `scripts/check_no_wip.py` runs here instead of on pull requests into `main`. Build's nightly conformance run moves into it. A red run names the failed suites, and every run lists the tests retried in the last week from the jobs' retry reports (`docs/ci-lessons.md`, "Retries and the retry report"). The stable release workflow refuses a commit without a green tier 3 run | CI-13 | M | a run started by hand covers every suite in tier 3 and moves `main` to the tested commit when green; a red run leaves `main` where it was; a stable release on a commit with no green run is refused, naming the missing run |
| CI-3 | **The flake list.** `docs/ci-flakes.md` holds every flake rerun in the last month, each with its fix task; the weekly run reports the list; the CI docs (`docs/ci-lessons.md`, `docs/agent-workflow.md`, the release docs) describe the tiers | CI-2 | S | the list holds every flake rerun in the last month; the docs name the workflows that exist |
| CI-4 | The compatibility job runs the previous release's programs against the current build (waits for the first stable release); the release workflows write `release.json` with the compatibility generation, so the console's "outside N-1" mark shows for a release from GitHub, not only from a mirror | none | M | the `compatibility` job pairs the previous stable console with the current Gateway and Runner and the reverse, and a publish and a query pass; a snapshot release carries `release.json` with its generation and the console's Upgrades page marks a release outside N-1 from it |
| CI-6 | Run the other products' suites on the 2025 engines (SQL Server 2025, pgvector PostgreSQL) | none | S | the Gateway, Runner and Build conformance jobs pass on the 2025 profiles |
| CI-7 | Split the Sync integration CI job: engine suites in one job, pairs and Runner suites in another, each starting only its containers (re-measure first) | none | S | each job finishes in under 25 minutes with a limit of 30; the union of the filters is the old filter |
| CI-9 | Fix the flake `workspace-publish.spec.ts:130` that `docs/ci-flakes.md` lists with "fix task: CI-9" (first seen 2026-11-29): the preview's write answered 401 where 403 was expected. Its cause is not found: the 401 comes from the apps host's `_token` (the story does not check that answer, so the token can be missing) or from the data gateway's check of the token; make the story say which, then fix the cause in the test or the code, never by skipping or quarantining the test; the entry's Fix column then says what merged | none | S | the story passes 20 runs in a row (looped by hand or in a job), and its entry says "fix merged", in CI |
| CI-13 | **Check the `next` branch on GitHub.** Built: CI runs for `next` as for `main`, the workflow **Merge main into next**, `scripts/check_branches.py`, the section "Branches" of CLAUDE.md and the pointers to it. Left: the checks that need the workflows on `main`, made once the task's pull request has merged and `next` exists | none | S | a planning push to `main` shows a green **Merge main into next** run within minutes and `next` contains that commit; a test pull request into `next` runs the workflow **Pull request** (its job `wip` is **Planning work in progress**) and merges when it is green (checked by hand once: it needs the workflows on `main`) |
| CI-15 | **A Windows loop job.** A workflow started by hand runs one named test N times (20 by default) on a Windows runner and reports each run's result and the failure output, so a Windows-only fix is confirmed rather than inferred | none | S | a run on a passing test reports N passes; on a planted flaky test it reports the failures with their output |
| CI-16 | **The status page.** A scheduled job (every few hours, and after each promotion) writes `STATUS.md` to the branch `status`: each plan's merged, in progress, ready and blocked counts (`scripts/plan_status.py`), each subject's open tasks and open proposals, the totals, the tests retried in the last week (from the jobs' retry reports, `docs/ci-lessons.md`, "Retries and the retry report"), and charts GitHub draws (Mermaid) of tasks opened and closed per day and the backlog over time, worked out from the history of `planning/` so the trend starts in the past | none | M | the page on `status` is under 6 hours old and its counts match `plan_status.py` and the subject files at that commit; the trend chart has a point per day back to the first commit of `planning/` |
| CI-17 | **Test hosts bind port 0 themselves**, in every suite: a host that needs a known port before it starts retries with new ports when one is taken (`TestPorts.StartAsync`, built), and the pick-then-bind helpers are removed; a worker with high reasoning effort does it | none | M | no test outside the helper finds a port by binding port 0 and letting it go (a check, or a test over the sources); each changed suite passes on Linux and in the Windows loop job (CI-15) |
| CI-18 | **SQLite in tests on Windows:** one setting for the state database in tests (pooling, journal mode, busy timeout) chosen from measurements, so a scheduler tick or a store call does not wait seconds on file locks; a worker with high reasoning effort does it | CI-15 | M | the Runner `SchedulerTests` and the state suites pass 20 runs in the Windows loop job |
| CI-19 | **Waits on events, not wall-clock time,** in tests: a search of the suites for fixed sleeps and timeouts that stand for "long enough", each replaced by waiting on the event or state the test means; a worker with high reasoning effort does it | none | L | the search finds no fixed sleep used as a wait outside a list of allowed ones, and the changed suites pass on Linux and in the Windows loop job |
| CI-20 | Fix the flake `docs/ci-flakes.md` lists with "fix task: CI-20" (first seen 2026-11-30): Views.Hosting `ViewsActionsTests.Thirty_staged_edits_are_one_call_to_the_store_of_thirty_changes_as_the_viewer` asserts that the audit's detail does not contain `"300"`, and the detail holds a random batch id, which can contain those digits (`"batch_id":"df5300cf..."`). The assertion checks that no value is in the audit by a sub-string a random id can hold, as the Delivery test `ConnectionChannelTests` ("dns") did | none | S | the test checks the detail's fields (no field holds a value of the changes) rather than a sub-string of the whole text, and passes 20 runs in a row on Linux; its entry says "fix merged" |
| CI-21 | Fix the flake `docs/ci-flakes.md` lists with "fix task: CI-21" (first seen 2026-11-30): Runner.Kit `ProtocolTests.A_job_that_ignores_the_cancel_is_ended_by_the_task_when_the_grace_period_is_over` (SQLite, Windows) gives a job that ignores the cancel a grace period of 300 ms and asserts the run ended within 3.5 s of the cancel; on the Windows runner it took 3.66 s. Find where the time goes (the task's wait, the process end, the store's write) and make the test wait on the run's end and assert on what the task recorded, not on wall-clock time | none | S | the test passes 20 runs in a row in the Windows loop job (CI-15) or, before that exists, the cause is shown from the log; its entry says "fix merged" |
| CI-22 | Fix the flake `docs/ci-flakes.md` lists with "fix task: CI-22" (first seen 2026-11-30): Gateway `Flight.MetadataTests.Metadata_requires_authentication_and_respects_data_source_access` on Windows answers `Unavailable` where `PermissionDenied` is expected. Its cause is not confirmed: the port changes merged for it (a host binds port 0 itself; `TestPorts.StartAsync`) did not explain the `Unavailable`, and the test now names the status detail and the transport failure when it sees another status, so the next failure's log is where to start; a worker with high reasoning effort does it | none | S | the cause is shown from a failure's log and fixed, and the test passes 20 runs in a row in the Windows loop job (CI-15) or, before that exists, the fix is explained from the log; its entry says "fix merged" |
| CI-23 | **Chromium's libraries from the package cache:** the `playwright` jobs of the console and of Build ask Playwright for the packages it needs (`npx playwright install-deps --dry-run chromium` prints the `apt-get install` command), install that list through `.github/actions/apt-cache` with `packages:`, and run `npx playwright install chromium` without `--with-deps`, so an outage of Ubuntu's servers does not fail the browser stories; `scripts/check_apt_cache.py` refuses `--with-deps` in a workflow | none | S | both `playwright` jobs pass with the cache filled, their logs show no request to Ubuntu's servers, and the check's test refuses a workflow that runs `--with-deps` |
| CI-24 | Fix the flake `docs/ci-flakes.md` lists with "fix task: CI-24" (first seen 2026-12-01, on the pull request of `work/agenttools`, which changes neither the spec nor the Runner): the console's Playwright story `runner.spec.ts:38` writes a gone instance's row straight into the running Runner's SQLite `state.db` with Node's `DatabaseSync` and no busy timeout, so a write of the Runner on the same file at that moment fails the insert at once with `database is locked`. Inferred from the log: the failure came 1.2 s into the test, at that insert. Give the test's connection a busy timeout (or retry the insert while the file is busy), or have the Runner write the row through what it already offers | none | S | the story passes in CI, and a test of the helper that writes the row shows it waiting for a lock another connection holds instead of failing |

## Proposed decisions

### CI-P1: what a push to `main` or `next` runs (default, awaiting the owner)

**Scenario.** A pull request changes `Shared/src/DbDataKit.Connections.Http`. On the pull request, the Gateway runs its Linux unit tests only: no
Windows leg, no SQL Server. The reviewer merges it into `next`. The push to `next` then starts the Gateway's workflow by its path list (`Shared/` is
in it) and runs every job, the Windows leg and the engines included, as before.

**Options.**
1. (Built) A push runs every leg of each product whose path list matches, until the promotion run (CI-2) runs everything on `next`. A Windows or
   engine failure that the pull request skipped shows on `next` within the hour.
2. A push runs tier 2 too: `_changes.yml` calls `scripts/affected.py` with the push's range, so a push runs what its pull request ran. Fewer runs on
   `next`, but nothing covers the skipped legs until CI-2 exists.
3. Option 2 once CI-2's promotion run is green on `next` for a week.

**Recommendation.** 1 now and 3 later: until the full run exists, the push is the only run that covers what a pull request skipped.

### CI-P2: whether tier 2 waits for tier 1 (default, awaiting the owner)

**Scenario.** A pull request changes `Shared/src/DbDataKit.Store/Store.cs` and adds a task row with a wrong id to `planning/STORE.md`. `check_plans.py`
fails in Repository checks after about two minutes.

**Options.**
1. (Built) Tier 2 starts with tier 1. The suites run anyway, and the pull request shows the planning failure and the suites' results together.
2. Tier 2 starts after tier 1 passes. The suites do not run, and the author fixes the row and pushes again. This saves runner time on such a pull
   request, and every pull request waits a few minutes longer for its suites. Repository checks would split first: its solution build and pin
   downloads take longer than the checks themselves, so they would move to tier 2.

**Recommendation.** 1: most tier 1 failures come with a code change that the author wants tested in the same run, and the wait would apply to every
pull request.

### CI-P3: which projects count as Windows-specific (default, awaiting the owner)

**Scenario.** A pull request changes the job object code in `Shared/src/DbDataKit.Runner.Limits`. It is not on the Windows list, so the pull request
runs the Runner's and the shared libraries' Linux legs only. The Windows leg of Runner CI, which tests the job object on Windows, runs after the merge,
on `next`.

**Options.**
1. (Built) `WINDOWS` in `scripts/affected.py`: `DbDataKit.Hosting.WindowsService`, `DbDataKit.Hosting.Certificates.Windows`, the Gateway's 32-bit
   ODBC worker (`DbDataGateway.Worker`) and its package script (`DbDataGateway/build/`), the MSI (`dist/msi.py`, `dist/tests/`), and every
   PowerShell or batch file.
2. Option 1 plus the projects with Windows code paths that only a Windows runner tests: `DbDataKit.Runner.Limits`, `DbDataKit.Runner.TaskHost`,
   `DbDataKit.Hosting.Children`, and the Gateway server (its DPAPI, ACL and text ODBC driver code runs only on Windows).
3. Every project whose suite has a Windows leg counts, so Windows runs whenever that suite runs (close to how pull requests ran before).

**Recommendation.** 2: these are the projects whose failures have shown only on Windows (`docs/ci-lessons.md`, "Windows"); the list stays short.

### CI-P4: what an affected suite runs (default, awaiting the owner)

**Scenario.** A pull request changes a file under `DbDataGateway/src/DbDataGateway.Server/Serving/`. The Gateway's own files changed, so Gateway CI
runs everything but Windows. The console references the Gateway, so Kit CI runs its unit tests (`DbDataKit.Server.Tests` on Linux). The console's
servers job, which starts a real Gateway against SQL Server, and its browser stories do not run, because the console's own files did not change.

**Options.**
1. (Built) A suite whose own files changed runs its engine jobs, its image and compose jobs and its browser stories (`own`, `engines`); a suite that
   only references the change runs its unit tests (`dotnet`). The console's browser stories also run when a web package changed. Each suite runs its
   whole unit suite (its solution filter); only Shared CI narrows it to the affected projects. The previous engines (`state-older-engines`) never run
   on a pull request.
2. Also run the console's servers job and browser stories when a product they start changed (the Gateway, Runner, Workspace, Store, Sync's and
   Build's command lines).
3. Narrow every product's unit run to its affected test projects, as Shared CI does.

**Recommendation.** 2: the console's servers job is the one end-to-end test of a Gateway or Runner change before it reaches `next`. Option 3 later,
when the products' unit runs are measured.

### CI-P5: files the script cannot place (default, awaiting the owner)

**Scenario.** A pull request adds `licenses/THIRD-PARTY.txt`, or `.github/CODEOWNERS`. No project, package or rule names it.

**Options.**
1. (Built) A file no rule places selects every suite with every leg, Windows included. A change to `.github/actions/`, the root build settings, the
   DuckDB or Bun pin or their fetch scripts, `scripts/apt-install.sh`, this workflow or `scripts/affected.py` does the same (`EVERYTHING`).
2. Such a file selects tier 1 only, and a person adds `ci:full` when it matters.

**Recommendation.** 1: a skipped suite is a test that did not run; the files are rare, and the run's summary names the file that selected everything,
so a rule can be added for it.

### CI-P6: the label `ci:full` and the check to require (default, awaiting the owner)

**Scenario.** A reviewer adds the label `ci:full` to a pull request whose run has finished. Nothing starts: a label does not start the workflow, and
a re-run reads the labels the first run saw. The reviewer pushes an empty commit (`git commit --allow-empty`), and the new run selects everything.

**Options.**
1. (Built) The label takes effect on the next push. The check to require in a branch protection is `Pull request / Pull request passed`, which
   every pull request reports, whatever it skips.
2. The workflow also starts when a label is added. Adding any other label then cancels the running checks and starts them again, because a newer run
   of a pull request cancels the older one.

**Recommendation.** 1: labels are added more often than `ci:full` is.

### CI-P7: the licence of the xunit v3 retry package (default, awaiting the owner)

**Scenario.** Every xunit v3 test project references `Microsoft.Testing.Extensions.Retry` (2.5.1), which gives `dotnet test` its
`--retry-failed-tests 1`. Unlike the test platform itself (MIT), this package is published under Microsoft's "Testing Platform Tools" licence, and
NuGet asks to accept it. That licence lets anyone use it to test applications released under an open source licence. For any other application, an
organisation with more than 250 PCs or users, or $1M in yearly revenue, may use it only with a paid Visual Studio subscription, and a smaller one
with up to five people at once. This repository is MIT today, so its use here is allowed. If DbDataKit were later released under a closed licence, its CI would need that subscription or another retry.

**Options.**
1. (Built) Use the package. It retries in the test platform itself, restarts the test host for the failed tests only, and handles theories and
   `--minimum-expected-tests`.
2. Retry xunit v3 suites with `scripts/test_retry.py` too (as the VSTest suites are): run the suite, then run it again with `--filter-method` for the
   failed tests. No licence question; about 60 more lines in the script, and a theory's cases all run again, as with VSTest.

**Recommendation.** 1 while the repository is open source; switch to 2 before any release under a closed licence.

### CI-P8: which test runs retry (default, awaiting the owner)

**Scenario.** A vitest test of `Shared/web/console` fails once in Kit CI's `web` job, or a Python test in `scripts/tests` fails once in Repository
checks. Neither is retried: the job fails, and the reviewer reruns it if the failure matches `docs/ci-flakes.md`. On a person's machine, a
Playwright story that fails is not retried either (`retries: process.env.CI ? 1 : 0`).

**Options.**
1. (Built) The .NET suites (xunit v3 and VSTest) and the two Playwright suites retry, in every CI workflow except the release workflows (they test
   what a green CI run already tested). Vitest, the Python tests and `dist/tests` do not. Playwright retries on CI only, so a person running a story
   sees its first failure.
2. Also vitest: `--retry=1` with its JSON reporter, read by `test_retry.py report` (a fourth reader, about 30 lines).
3. Also the release workflows, so a flake does not stop a release.

**Recommendation.** 1, and 2 when the first vitest flake is listed in `docs/ci-flakes.md`: no vitest or Python flake is known today.

### CI-P9: a limit on how many tests are retried (default, awaiting the owner)

**Scenario.** The SQL Server container of Runner CI's `engines` job stops halfway through the suite, and 180 tests fail. Each is run once more, the
second run fails the same way, and the step takes twice as long; on a slow runner the job may reach its `timeout-minutes` and be cancelled, so its
failures show as a cancellation.

**Options.**
1. (Built) No limit: every failed test runs once more, as the request says.
2. No retry when more than 20 tests failed in one run (`--retry-failed-tests-max-tests 20` for xunit v3, the same limit in `test_retry.py vstest`):
   so many failures are not flakes, the job fails at once, and the log says the retry was skipped and why. A flaky test among them is not retried.

**Recommendation.** 2: a mass failure has one cause, and running it again costs runner time and can turn a failure into a cancellation.

### CI-P10: the reviewer's rerun after the automatic retry (default, awaiting the owner)

**Scenario.** `SchedulerTests.A_loop_that_stalled_and_wakes_up(Sqlite)` fails on Windows, is retried in the job, and fails again, with the
signature its entry in `docs/ci-flakes.md` lists. The reviewer's rule (`.claude/agents/reviewer.md`, step 3) is to rerun a job whose failure
matches an entry, so the reviewer reruns the job: the test runs a third and a fourth time.

**Options.**
1. (Built) The rule stays as it is: the reviewer reruns a job once when its failure matches an entry.
2. A test failure that matches an entry is real once it has failed twice in one job: the reviewer reports it, and the entry's fix task gets
   priority. The reviewer still reruns a job once for the infrastructure failures of `docs/ci-lessons.md` ("Infrastructure"), such as a container
   that did not start, which no test retry covers.

**Recommendation.** 2: the automatic retry already gives a flake its second chance, and a test that fails twice in a row is failing often enough to
block. It changes `.claude/agents/reviewer.md` and this subject's "Flakes" section.

### CI-P11: the retry report's shape and where it is kept (default, awaiting the owner)

**Scenario.** CI-16's status page lists the tests retried in the last week. It lists the repository's artifacts, keeps those named
`retry-report-*` from the last seven days, downloads each and reads its `tests`. A job in which no test failed uploaded nothing, so the page counts
retried tests but cannot say how many jobs ran without one.

**Options.**
1. (Built) One JSON file per job, `schema: retry-report/1` (described in `docs/ci-lessons.md`, "Retries and the retry report"), uploaded only when
   a test failed at least once, as the artifact `retry-report-<job>-<run attempt>`, kept 30 days. Tests that failed twice are in it too, as
   `failed`. It is a CI file, not a product format, so it is not in `docs/formats.json`; its `schema` field carries its version.
2. As 1, and every job uploads a report, empty when no test failed, so a reader can also count the jobs that ran clean (one more artifact per
   job, about 60 per full run).
3. As 1, and the promotion run (CI-2) also collects the week's reports into one file on the branch `status`, so readers do not each page through
   the artifacts API.

**Recommendation.** 1 now; 3 with CI-2 if CI-16 finds the artifact listing slow.

### CI-P12: when the planted-test job runs (default, awaiting the owner)

**Scenario.** A pull request changes `Shared/src/DbDataKit.Store/Store.cs`. Repository checks runs the job `test-retry`, which builds two small
planted test projects, installs Playwright and runs each runner twice (about 3 minutes on its own runner, beside the solution build). A pull
request that changes only `scripts/test_retry.py` does not run it: the script's own tests in `scripts/tests` run instead.

**Options.**
1. (Built) It runs when a .NET project is affected (a package update included) and on every push to `main` or `next`.
2. Only on a push and in the full run, and on a pull request that changes the retry's own files (`scripts/test_retry*`,
   `.github/actions/retry-report/`, `Directory.Packages.props`, the Playwright configurations). It needs a leg of its own in `scripts/affected.py`.

**Recommendation.** 1 until CI-2's full run exists, then 2.

## Open designs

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
