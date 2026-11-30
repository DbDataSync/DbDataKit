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

- **27 workflows.** One CI workflow per product (Build, Gateway, the console, Runner, Store, Sync, Workspace), plus Shared, `dist` (installers),
  `dist-msi`, the repository checks and the planning checks, each running on pull requests into `main` or `next` and on pushes to either. There are also release workflows,
  branch cleanup and **Merge main into next**.
- **Change detection by hand-kept path lists.** `_changes.yml` skips a product's jobs when no path in its list changed. The lists are wide: Sync's list
  includes all of `Shared/`, `DbDataKit/` and `testenv/`. So a change to any shared library starts Sync's jobs, with their engine containers. A list
  that is too narrow misses a change, as when a Sync source change didn't start the shared Sync driver tests (fixed with #478).
- **Slow jobs held back by a label.** `_changes.yml` has a `slow` output that is true after a merge, on request, and on a pull request only with the
  `ci:full` label. Only Build uses it.
- **One scheduled full run:** Build's conformance suite (`dbdatabuild-conformance-full`, nightly).
- **Windows legs** run on pull requests in seven workflows: the Gateway, Runner, Sync, Shared, `dist`, and two in `dist-msi`.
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
| CI-1 | **The pull-request tiers.** `scripts/affected.py` (standard library only) works out from the changed files which .NET projects and web packages to build and test, from their references; a short list in the script names the Windows-specific projects. One pull-request workflow runs tier 1, then tier 2 from the script's answer; the browser stories run when a web package or the console changed. The product workflows lose their `pull_request` trigger | none | M | the script's tests: a change to `DbDataKit.Connections.Http` selects the Runner kit, the console and the Gateway, and not Sync's engine tests; a change to `docs/` selects tier 1 only; a pull request runs only the new workflow |
| CI-2 | **The promotion run and the release gate.** One workflow runs tier 3 (every suite, Linux and Windows) on `next` once or twice a day and by hand; when it is green it fast-forwards `main` to that commit (its file is `.github/workflows/promotion.yml`, the one file `scripts/check_branches.py` lets push to `main`), and `scripts/check_no_wip.py` runs here instead of on pull requests into `main`. Build's nightly conformance run moves into it. A red run names the failed suites and the tests the retry report (CI-14) shows. The stable release workflow refuses a commit without a green tier 3 run | CI-13 | M | a run started by hand covers every suite in tier 3 and moves `main` to the tested commit when green; a red run leaves `main` where it was; a stable release on a commit with no green run is refused, naming the missing run |
| CI-3 | **The flake list.** `docs/ci-flakes.md` holds every flake rerun in the last month, each with its fix task; the weekly run reports the list; the CI docs (`docs/ci-lessons.md`, `docs/agent-workflow.md`, the release docs) describe the tiers | CI-1, CI-2 | S | the list holds every flake rerun in the last month; the docs name the workflows that exist |
| CI-4 | The compatibility job runs the previous release's programs against the current build (waits for the first stable release); the release workflows write `release.json` with the compatibility generation, so the console's "outside N-1" mark shows for a release from GitHub, not only from a mirror | none | M | the `compatibility` job pairs the previous stable console with the current Gateway and Runner and the reverse, and a publish and a query pass; a snapshot release carries `release.json` with its generation and the console's Upgrades page marks a release outside N-1 from it |
| CI-6 | Run the other products' suites on the 2025 engines (SQL Server 2025, pgvector PostgreSQL) | none | S | the Gateway, Runner and Build conformance jobs pass on the 2025 profiles |
| CI-7 | Split the Sync integration CI job: engine suites in one job, pairs and Runner suites in another, each starting only its containers (re-measure first) | none | S | each job finishes in under 25 minutes with a limit of 30; the union of the filters is the old filter |
| CI-9 | Fix the flake `workspace-publish.spec.ts:130` that `docs/ci-flakes.md` lists with "fix task: CI-9" (first seen 2026-11-29): the preview's write answered 401 where 403 was expected. Its cause is not found: the 401 comes from the apps host's `_token` (the story does not check that answer, so the token can be missing) or from the data gateway's check of the token; make the story say which, then fix the cause in the test or the code, never by skipping or quarantining the test; the entry's Fix column then says what merged | none | S | the story passes 20 runs in a row (looped by hand or in a job), and its entry says "fix merged", in CI |
| CI-13 | **Check the `next` branch on GitHub.** Built: CI runs for `next` as for `main`, the workflow **Merge main into next**, `scripts/check_branches.py`, the section "Branches" of CLAUDE.md and the pointers to it. Left: the checks that need the workflows on `main`, made once the task's pull request has merged and `next` exists | none | S | a planning push to `main` shows a green **Merge main into next** run within minutes and `next` contains that commit; a test pull request into `next` runs the product CIs and **Planning work in progress** and merges when they are green (checked by hand once: it needs the workflows on `main`) |
| CI-14 | **One automatic retry, reported.** A test that fails is run once more in the same job (xunit v3's retry, VSTest's rerun, Playwright's `retries: 1`); a test that passes on the retry does not fail the job but is written to a retry report the job uploads, and the promotion run (CI-2) and the status page (CI-16) list every test retried in the last week; a test that fails twice fails the job. Nothing is skipped | none | M | a planted test that fails once passes the job and appears in the report; one that fails twice fails it |
| CI-15 | **A Windows loop job.** A workflow started by hand runs one named test N times (20 by default) on a Windows runner and reports each run's result and the failure output, so a Windows-only fix is confirmed rather than inferred | none | S | a run on a passing test reports N passes; on a planted flaky test it reports the failures with their output |
| CI-16 | **The status page.** A scheduled job (every few hours, and after each promotion) writes `STATUS.md` to the branch `status`: each plan's merged, in progress, ready and blocked counts (`scripts/plan_status.py`), each subject's open tasks and open proposals, the totals, the tests retried in the last week (CI-14), and charts GitHub draws (Mermaid) of tasks opened and closed per day and the backlog over time, worked out from the history of `planning/` so the trend starts in the past | none | M | the page on `status` is under 6 hours old and its counts match `plan_status.py` and the subject files at that commit; the trend chart has a point per day back to the first commit of `planning/` |
| CI-17 | **Test hosts bind port 0 themselves**, in every suite: a host that needs a known port before it starts retries with new ports when one is taken (`TestPorts.StartAsync`, built), and the pick-then-bind helpers are removed; a worker with high reasoning effort does it | CI-14 | M | no test outside the helper finds a port by binding port 0 and letting it go (a check, or a test over the sources); each changed suite passes on Linux and in the Windows loop job (CI-15) |
| CI-18 | **SQLite in tests on Windows:** one setting for the state database in tests (pooling, journal mode, busy timeout) chosen from measurements, so a scheduler tick or a store call does not wait seconds on file locks; a worker with high reasoning effort does it | CI-14, CI-15 | M | the Runner `SchedulerTests` and the state suites pass 20 runs in the Windows loop job |
| CI-19 | **Waits on events, not wall-clock time,** in tests: a search of the suites for fixed sleeps and timeouts that stand for "long enough", each replaced by waiting on the event or state the test means; a worker with high reasoning effort does it | CI-14 | L | the search finds no fixed sleep used as a wait outside a list of allowed ones, and the changed suites pass on Linux and in the Windows loop job |
| CI-20 | Fix the flake `docs/ci-flakes.md` lists with "fix task: CI-20" (first seen 2026-11-30): Views.Hosting `ViewsActionsTests.Thirty_staged_edits_are_one_call_to_the_store_of_thirty_changes_as_the_viewer` asserts that the audit's detail does not contain `"300"`, and the detail holds a random batch id, which can contain those digits (`"batch_id":"df5300cf..."`). The assertion checks that no value is in the audit by a sub-string a random id can hold, as the Delivery test `ConnectionChannelTests` ("dns") did | none | S | the test checks the detail's fields (no field holds a value of the changes) rather than a sub-string of the whole text, and passes 20 runs in a row on Linux; its entry says "fix merged" |
| CI-21 | Fix the flake `docs/ci-flakes.md` lists with "fix task: CI-21" (first seen 2026-11-30): Runner.Kit `ProtocolTests.A_job_that_ignores_the_cancel_is_ended_by_the_task_when_the_grace_period_is_over` (SQLite, Windows) gives a job that ignores the cancel a grace period of 300 ms and asserts the run ended within 3.5 s of the cancel; on the Windows runner it took 3.66 s. Find where the time goes (the task's wait, the process end, the store's write) and make the test wait on the run's end and assert on what the task recorded, not on wall-clock time | none | S | the test passes 20 runs in a row in the Windows loop job (CI-15) or, before that exists, the cause is shown from the log; its entry says "fix merged" |
| CI-22 | Fix the flake `docs/ci-flakes.md` lists with "fix task: CI-22" (first seen 2026-11-30): Gateway `Flight.MetadataTests.Metadata_requires_authentication_and_respects_data_source_access` on Windows answers `Unavailable` where `PermissionDenied` is expected. Its cause is not confirmed: the port changes merged for it (a host binds port 0 itself; `TestPorts.StartAsync`) did not explain the `Unavailable`, and the test now names the status detail and the transport failure when it sees another status, so the next failure's log is where to start; a worker with high reasoning effort does it | none | S | the cause is shown from a failure's log and fixed, and the test passes 20 runs in a row in the Windows loop job (CI-15) or, before that exists, the fix is explained from the log; its entry says "fix merged" |

## Proposed decisions

### CI-P2: the browser stories still install Chromium's libraries from the mirror (default, awaiting the owner)

**Scenario.** Ubuntu's servers are down. The `playwright` jobs of the console and of Build run `npx playwright install --with-deps chromium`, which
runs `apt-get update` and `apt-get install` against the mirror, and fail. The cache does not cover them, because Playwright picks the package list
for its own version.

**Options.**

1. Leave them as they are (now): the browser stories fail during an outage.
2. Ask Playwright for its list (`npx playwright install-deps --dry-run chromium` prints the `apt-get install` command), install that list through
   `.github/actions/apt-cache` with `packages:`, then run `npx playwright install chromium` without `--with-deps`.
3. Run the browser stories in Playwright's own container image (`mcr.microsoft.com/playwright`), which has the libraries, so the job installs none.

**Recommendation.** Option 2: it uses the cache the other jobs use and keeps the jobs on the runner as they are. It needs a task in this subject.

### CI-P3: `scripts/check_apt_cache.py` in the lists of checks to run before a push (default, awaiting the owner)

**Scenario.** A worker adds an image that runs `apt-get install`. CI's `package-versions` job runs `scripts/check_apt_cache.py` and fails the pull
request. The worker did not run it before pushing, because the lists of checks in `CLAUDE.md` and `.claude/agents/worker.md` name
`check_duckdb_cache.py` and `check_native_cache.py` and not the new check. Only the owner changes those files.

**Options.**

1. Add `python3 -I scripts/check_apt_cache.py` to the check lists in `CLAUDE.md` ("Build and test") and `.claude/agents/worker.md` ("Before you
   push"), beside `check_native_cache.py`.
2. Leave the lists as they are: CI still runs the check on every pull request that changes a workflow, an action, a script or a Dockerfile.

**Recommendation.** Option 1, so a worker finds the problem before CI does.

### CI-P4: how code reaches `main` before the promotion run exists (awaiting the owner)

**Scenario.** CI-13 has merged and `next` exists. The reviewer merges the pull requests of CI-1 and CI-14 into `next`. The promotion run (CI-2) is
not built, so `main` takes no code, and a release cut from `main` ships none of it. When CI-2 itself merges into `next`, its scheduled workflow does
not run either: GitHub runs a schedule only from the default branch, `main`, so the promotion workflow first has to reach `main` some other way.
CLAUDE.md, "Branches", says only the promotion run writes code to `main`.

**Options.**

1. Until CI-2 has run once, the reviewer fast-forwards `main` to a commit of `next` by hand when the owner says so (`git push origin <sha>:refs/heads/main`,
   a fast-forward only, never forced), after that commit's runs on `next` are green. The first such push brings `promotion.yml` to `main`.
   `scripts/check_branches.py` reads files only, so it does not stand in the way.
2. No code reaches `main` until CI-2 lands; CI-2's first run is started by hand from `next` (`gh workflow run promotion.yml --ref next`, which needs
   the file on `main` too, so this still needs one push of it to `main`).
3. Keep pull requests going into `main` until CI-2 is built, and switch the reviewer to `next` only then.

**Recommendation.** Option 1: code keeps reaching `main` at the owner's pace, and the step disappears once the promotion run exists.

### CI-P5: the branch on which a conflict of **Merge main into next** is resolved (default, awaiting the owner)

**Scenario.** A session pushes an edit of `planning/CI.md` to `main` while `next` holds a task's own edit of the same lines. **Merge main into next**
fails and names `planning/CI.md`. Someone has to merge `main` into a branch made from `next`, resolve the file and merge that branch into `next` by a
pull request. CLAUDE.md, "Branches", lists the names every agent uses, and none of them is meant for this.

**Options.**

1. The reviewer does it on `work/<slug>` of the subject whose change on `next` conflicts (`work/ci` here), made fresh from `next`, and merges it
   by a pull request like any other (now: `docs/ci-lessons.md`, "The next branch", says the reviewer resolves it, without naming the branch).
2. A name of its own, such as `work/next-sync`, added to the table in CLAUDE.md.

**Recommendation.** Option 1: no new name, and the subject's own reviewer knows the change that conflicts.

### CI-P6: CLAUDE.md lines and check lists that still describe pull requests into `main` (awaiting the owner)

**Scenario.** After CI-13, a worker reads CLAUDE.md. "Build and test" still says `check_no_wip.py` runs "before a pull request into `main` merges"
and in CI "on pull requests into `main` and on pushes to `main`"; "Making changes" says the reviewer "merges its pull request ... into `main`" and
that "a pull request into `main` cannot merge while any file exists under `planning/wip/`". The lists of checks to run before a push (CLAUDE.md
"Build and test", `.claude/agents/worker.md` "Before you push") do not name `scripts/check_branches.py`, which Repository checks runs. ROLES.md and
the reviewer's brief also use `backup/<topic>` for a commit waiting to reach `main`, a name the "Branches" table does not list. CI-13 changed only
the section "Branches" in CLAUDE.md, as approved.

**Options.**

1. Change those CLAUDE.md lines to say `next` (`check_no_wip.py`: "on pull requests into `next` or `main` and on pushes to either"; the reviewer
   merges its pull request into `next`), add `python3 -I scripts/check_branches.py` to both check lists beside `check_old_plan_refs.py`, and add a
   row `backup/<topic>` ("a commit for `main` waiting for CI or a review", written by a session or the reviewer) to the "Branches" table.
2. Leave them until CI-2 changes where `check_no_wip.py` runs, and fix all the lines then.

**Recommendation.** Option 1, so an agent reading CLAUDE.md is not sent to `main`.

### CI-P7: where a worker and the reviewer start their branches (awaiting the owner)

**Scenario.** CI-1 has merged into `next` and the promotion run has not moved `main` yet. A worker starts a task from `origin/main`, as
`.claude/agents/worker.md` says, so its branch lacks CI-1's code; its tests pass there and the combined result on `next` can still fail. The reviewer
likewise creates `work/<slug>` from `origin/main` and merges `next` in only when it prepares the pull request.

**Options.**

1. A worker starts `backup/<slug>-<n>` from `origin/next` and merges `next` into it when `next` moves; the reviewer creates `work/<slug>` from
   `origin/next`. `next` always contains `main` (**Merge main into next**), so the branch still has every planning and docs change.
2. Keep starting from `main` (now): branches carry only promoted code and the reviewer's merge of `next` finds the conflicts.

**Recommendation.** Option 1: a branch is tested against the code it will merge into.

## Open designs

### How fresh the package cache must be for a release

Release images take their Ubuntu packages from the weekly package cache, like every other CI job (`docs/ci-lessons.md`, "Package mirror
outages"), so a release can miss up to a week of security updates. The owner wants to discuss later whether release jobs fetch fresh packages
first, refresh the cache more often, or stay as built.

Open questions:

- How fresh must a release's packages be?
- Does a release build check for newer packages than the ones it installs?

## Shared areas touched

- `.github/workflows/` (every CI workflow's triggers), `scripts/` (the affected-project script and its tests), `docs/ci-lessons.md`,
  `docs/ci-flakes.md`, the release docs, `.claude/agents/reviewer.md`.
