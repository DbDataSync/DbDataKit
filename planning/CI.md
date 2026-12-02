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
- **Tier 3 and the promotion of `next`** (`docs/ci-lessons.md`, "The promotion run"): the workflow **Promotion** runs every suite with every leg
  (Build's full conformance included) on `next` twice a day and by hand, lists the tests retried in the last week, and fast-forwards `main` to
  the tested commit when it is green. A stable release refuses a commit without a green tier 3 run. A push to `main` or `next` still runs every
  leg; the repository variable `DBDATAKIT_CI_PUSH_AFFECTED` switches pushes to what their pull request ran.
- **Windows legs** run on every push in seven workflows: the Gateway, Runner, Sync, Shared, `dist`, and two in `dist-msi`. On a pull request they
  run only when a Windows-specific project or file changed.
- **Flakes:** recorded in `docs/ci-lessons.md` and rerun by the reviewer; `docs/ci-flakes.md` starts the tracked list.
- **The status page** (`docs/ci-lessons.md`, "The status page"): the workflow **Status page** writes `STATUS.md` to the branch `status` every
  three hours and after each Promotion run: each plan and subject by status, the totals, the tests retried in the last week, and charts of the
  backlog since the first commit of `planning/`, counted on `next`.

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
| CI-20 | Fix the flake `docs/ci-flakes.md` lists with "fix task: CI-20" (first seen 2026-11-30): Views.Hosting `ViewsActionsTests.Thirty_staged_edits_are_one_call_to_the_store_of_thirty_changes_as_the_viewer` asserts that the audit's detail does not contain `"300"`, and the detail holds a random batch id, which can contain those digits (`"batch_id":"df5300cf..."`). The assertion checks that no value is in the audit by a sub-string a random id can hold, as the Delivery test `ConnectionChannelTests` ("dns") did | none | S | the test checks the detail's fields (no field holds a value of the changes) rather than a sub-string of the whole text, and passes 20 runs in a row on Linux; its entry says "fix merged" |
| CI-21 | Fix the flake `docs/ci-flakes.md` lists with "fix task: CI-21" (first seen 2026-11-30): Runner.Kit `ProtocolTests.A_job_that_ignores_the_cancel_is_ended_by_the_task_when_the_grace_period_is_over` (SQLite, Windows) gives a job that ignores the cancel a grace period of 300 ms and asserts the run ended within 3.5 s of the cancel; on the Windows runner it took 3.66 s. Find where the time goes (the task's wait, the process end, the store's write) and make the test wait on the run's end and assert on what the task recorded, not on wall-clock time | none | S | the test passes 20 runs in a row in the Windows loop job (CI-15) or, before that exists, the cause is shown from the log; its entry says "fix merged" |
| CI-22 | Fix the flake `docs/ci-flakes.md` lists with "fix task: CI-22" (first seen 2026-11-30): Gateway `Flight.MetadataTests.Metadata_requires_authentication_and_respects_data_source_access` on Windows answers `Unavailable` where `PermissionDenied` is expected. Its cause is not confirmed: the port changes merged for it (a host binds port 0 itself; `TestPorts.StartAsync`) did not explain the `Unavailable`, and the test now names the status detail and the transport failure when it sees another status, so the next failure's log is where to start; a worker with high reasoning effort does it | none | S | the cause is shown from a failure's log and fixed, and the test passes 20 runs in a row in the Windows loop job (CI-15) or, before that exists, the fix is explained from the log; its entry says "fix merged" |
| CI-23 | **Chromium's libraries from the package cache:** the `playwright` jobs of the console and of Build ask Playwright for the packages it needs (`npx playwright install-deps --dry-run chromium` prints the `apt-get install` command), install that list through `.github/actions/apt-cache` with `packages:`, and run `npx playwright install chromium` without `--with-deps`, so an outage of Ubuntu's servers does not fail the browser stories; `scripts/check_apt_cache.py` refuses `--with-deps` in a workflow | none | S | both `playwright` jobs pass with the cache filled, their logs show no request to Ubuntu's servers, and the check's test refuses a workflow that runs `--with-deps` |
| CI-24 | Fix the flake `docs/ci-flakes.md` lists with "fix task: CI-24" (first seen 2026-12-01, on the pull request of `work/agenttools`, which changes neither the spec nor the Runner): the console's Playwright story `runner.spec.ts:38` writes a gone instance's row straight into the running Runner's SQLite `state.db` with Node's `DatabaseSync` and no busy timeout, so a write of the Runner on the same file at that moment fails the insert at once with `database is locked`. Inferred from the log: the failure came 1.2 s into the test, at that insert. Give the test's connection a busy timeout (or retry the insert while the file is busy), or have the Runner write the row through what it already offers | none | S | the story passes in CI, and a test of the helper that writes the row shows it waiting for a lock another connection holds instead of failing |
| CI-25 | Fix the flake `docs/ci-flakes.md` lists with "fix task: CI-25" (first seen 2026-12-02, on the pull request of `work/agenttools`, which does not change Build): Build's `WebServerTests.A_request_without_the_token_for_another_host_or_from_another_origin_is_refused` sends `GET /api/file?path=dbdatabuild.yml` without the token and got `OK` where `Forbidden` is expected (`WebServerTests.cs:106`); the requests before it in the same test, `POST /api/run` without the token among them, were refused. `docs/ci-lessons.md` already says it fails in the full unit suite and passes alone, so look for state the class shares with other tests (the server's one-time link, the token, the port, a fixture shared across classes) that lets a request without the token through. Cause not known; a worker with high reasoning effort does it | none | S | the cause is named in the fix's commit and in `docs/ci-lessons.md`; a test reproduces it (or the order of tests that let the request through runs in the suite); the unit suite passes 20 runs in a row on Linux with the class among the others |

## Proposed decisions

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

**Scenario.** The status page lists the tests retried in the last week. It lists the repository's artifacts, keeps those named
`retry-report-*` from the last seven days, downloads each and reads its `tests`. A job in which no test failed uploaded nothing, so the page counts
retried tests but cannot say how many jobs ran without one.

**Options.**
1. (Built) One JSON file per job, `schema: retry-report/1` (described in `docs/ci-lessons.md`, "Retries and the retry report"), uploaded only when
   a test failed at least once, as the artifact `retry-report-<job>-<run attempt>`, kept 30 days. Tests that failed twice are in it too, as
   `failed`. It is a CI file, not a product format, so it is not in `docs/formats.json`; its `schema` field carries its version.
2. As 1, and every job uploads a report, empty when no test failed, so a reader can also count the jobs that ran clean (one more artifact per
   job, about 60 per full run).
3. As 1, and the promotion run also collects the week's reports into one file on the branch `status`, so readers do not each page through
   the artifacts API.

**Recommendation.** 1 now; 3 if the status page finds the artifact listing slow (the promotion run reads the last week's reports in about two seconds
today, three pages of artifacts). The status page reads them on every run with the same reader, and its whole page takes about 5 seconds.

### CI-P12: when the planted-test job runs (default, awaiting the owner)

**Scenario.** A pull request changes `Shared/src/DbDataKit.Store/Store.cs`. Repository checks runs the job `test-retry`, which builds two small
planted test projects, installs Playwright and runs each runner twice (about 3 minutes on its own runner, beside the solution build). A pull
request that changes only `scripts/test_retry.py` does not run it: the script's own tests in `scripts/tests` run instead.

**Options.**
1. (Built) It runs when a .NET project is affected (a package update included) and on every push to `main` or `next`.
2. Only on a push and in the full run, and on a pull request that changes the retry's own files (`scripts/test_retry*`,
   `.github/actions/retry-report/`, `Directory.Packages.props`, the Playwright configurations). It needs a leg of its own in `scripts/affected.py`.

**Recommendation.** 1 until the promotion run has run tier 3 on `next` for a while, then 2.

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

### CI-P19: what the branch `status` keeps and how often it is written (default, awaiting the owner)

**Scenario.** The workflow **Status page** runs at 00:23, 03:23, 06:23 and so on (UTC), and after each Promotion run. Each run adds one commit with
the new `STATUS.md` on top of `status`, about 12 KB, so the branch keeps every page: about ten commits a day, a few thousand a year. The scratch
run on 2026-12-02 took 11 seconds of a Linux runner (3 for the checkout of `next` without file contents, 5 for the page and the week's retry
reports).

**Options.**
1. (Built) Every three hours and after each Promotion run; every page is kept as a commit.
2. As 1, but each run replaces the branch with one commit (a forced push), so `status` holds only the newest page.
3. Every six hours (the most the page may lag) and after each Promotion run: half the runs.

**Recommendation.** 1: the history lets anyone see the page as it was on a given day with `git log status`, and the runs cost about two minutes
of a small runner a day.

### CI-P20: the trend charts as the history grows (default, awaiting the owner)

**Scenario.** In six months the trend has about 200 days. The charts still draw one point per day, so the labels under them crowd together and
the bars become thin lines. The table under the charts keeps every day.

**Options.**
1. (Built) One point per day for the whole history.
2. One point per day for the last 90 days, and a third chart with one point per week since the first commit of `planning/`.

**Recommendation.** 1 until the history passes 90 days, then 2.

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
