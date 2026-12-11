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

The plan CONTAINERS (`planning/plans/CONTAINERS/DIRECTION.md`) has removed SQLite as a service's state engine (the Runner story's flaky write into a SQLite `state.db` went with it: it now
writes its row into the Runner's PostgreSQL state) and the Windows runs of the four services' suites and the MSI jobs
(CTRIMAGE-5). When CTRIMAGE-5 lands, the work here that serves only them goes with it: the Windows and SQLite groups of CI-45 and the open design "Windows legs for projects with Windows-only code paths"; about 30 of the
58 rows of `docs/ci-flakes.md` name Windows or SQLite. Until then they stay as they are. CI-28 (the wslc probe under a service account) matters more,
since wslc becomes the production path on Windows; it belongs beside the spike's jobs in `sandbox-wslc.yml`.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CI-4 | The compatibility job runs the previous release's programs against the current build (waits for the first stable release); the release workflows write `release.json` with the compatibility generation, so the console's "outside N-1" mark shows for a release from GitHub, not only from a mirror | none | M | the `compatibility` job pairs the previous stable console with the current Gateway and Runner and the reverse, and a publish and a query pass; a snapshot release carries `release.json` with its generation and the console's Upgrades page marks a release outside N-1 from it |
| CI-6 | Run the other products' suites on the 2025 engines (SQL Server 2025, pgvector PostgreSQL) | none | S | the Gateway, Runner and Build conformance jobs pass on the 2025 profiles |
| CI-7 | Split the Sync integration CI job: engine suites in one job, pairs and Runner suites in another, each starting only its containers (re-measure first) | none | S | each job finishes in under 25 minutes with a limit of 30; the union of the filters is the old filter |
| CI-9 | Fix the flake `workspace-publish.spec.ts:130` that `docs/ci-flakes.md` lists with "fix task: CI-9" (first seen 2026-11-29): the preview's write answered 401 where 403 was expected. Its cause is not found: the 401 comes from the apps host's `_token` (the story does not check that answer, so the token can be missing) or from the data gateway's check of the token; make the story say which, then fix the cause in the test or the code, never by skipping or quarantining the test; the entry's Fix column then says what merged | none | S | the story passes 20 runs in a row (looped by hand or in a job), and its entry says "fix merged", in CI |
| CI-27 | Fix the flake `docs/ci-flakes.md` lists with "fix task: CI-27" (first seen 2026-12-02, on the pull request of `work/runner`, #543, which does not change the Gateway): Gateway `ViewsModuleTests.A_gateway_with_no_delivery_channels_enqueues_by_the_kind_the_console_stored_and_sends_nothing_itself` (Windows) creates two subscriptions already due, calls `RunPassAsync` and finds the first one's `LastOutcome` still null where `sent` is expected. Cause not known; one guess to check first is that the gateway's own scheduled pass claimed the subscription in the same moment, so the test's pass saw nothing due and the other pass had not recorded its outcome yet. Find where the outcome goes (the log, the subscription's row, the delivery store) and make the test wait on the outcome it means rather than on one pass; a worker with high reasoning effort does it | none | S | the cause is named in the fix's commit; the test passes 20 runs in a row in the Windows loop job (`test-loop.yml`) or, before that exists, the fix is explained from the log; its entry says "fix merged" |
| CI-28 | Fix the flake `docs/ci-flakes.md` lists with "fix task: CI-28" (first seen 2026-12-02, on the pull request of `work/sandbox`, #552): in the job `sandbox-wslc`, the wslc probe run as the service `WslcProbe` under a local account with its session storage in the account's profile stopped writing after its container timings, so `session.Terminate()` of the wslc SDK (`Program.cs` of `DbDataKit.Sandbox.WslcProbe`) is the first step to suspect; the service ran until `Wait-Service` gave up at 600 s. Windows servicing (Windows Modules Installer) ran on the runner at the same time. Find whether `Terminate` hangs, give the step a timeout of its own that writes what it was waiting on into the report, and make the check fail with that line rather than after 600 s | none | S | the cause is named in the fix's commit, or the probe reports the step that hung; its entry says "fix merged" |
| CI-32 | GitHub has started none of this repository's scheduled workflows since 2026-12-02 04:23 UTC (Promotion, Status page, Backup branch cleanup, the Build conformance run), and turning each workflow off and on again did not help. Until it is fixed, a Claude scheduled task ("DbDataKit: start promotion, status and branch cleanup", 03:41 and 15:41 UTC) starts Promotion with the same check as its `start` job, and dispatches Status page and Backup branch cleanup. Find why the schedules stopped (the default branch's workflow files, the repository's Actions settings, GitHub's own notices on inactive or throttled schedules) and fix it; then remove the scheduled task, and say in `docs/ci-lessons.md` what stopped the schedules | none | S | each scheduled workflow has started on its own schedule for two days in a row (the runs' `event` is `schedule`), and the Claude scheduled task is deleted |
| CI-45 | **The flakes found in the month's reruns, fixed by cause.** The entries of `docs/ci-flakes.md` that name CI-45, grouped by what looks like one cause each: (1) done (Delivery `EmailChannelTests`: the fake SMTP server records under a lock and the test waits for the session to end); (2) telemetry on Windows: Hosting `OutboundHostTests.The_telemetry_endpoint_is_added...` finds no export; (3) the Runner scheduler on SQLite on Windows: `SchedulerTests` "Gave up waiting for N runs" (first seen with the rollback journal; state files now use the write-ahead log, `Shared/src/DbDataKit.State/README.md`, so a new failure is checked against that); (4) the Gateway on Windows: `AppsModuleTests` (500), `ViewsModuleTests` (a widget stopped at 30 s; a statement's record), `HostingEndpointTests` (access denied to a path), `EndToEndTests.Many_handshakes...` (socket buffer space); (5) one cause each: Build `ApplyConformanceTests` and `PlanLowererTests`, the Build templates conformance's testenv start, Apps.Bundling `SandboxedBuildTests`, Config.Git `GitRemotePusherTests`, Runner.Execution `TaskExecutorTests` (exit 137), Secrets.Windows `DpapiKeyProtectorTests`, the console's `ConsoleFederationTests`, Views `WidgetSchemaTests`, Runner `RunnerMetadataTests`, Sync `FlightSqlIntegrationTests`; (6) two jobs near their limits, not flaky tests: Build's runtime package on Windows (20 minutes, the conformance build) and the console's browser stories (30 minutes): a pull-request job never gets a raised limit, so what they build or run is pruned or split. Each cause is found and fixed, never skipped or given a longer wait without a reason; a worker with high reasoning effort does it, one group per branch | none | L | each entry that names CI-45 says "fix merged" with its cause, and each Windows one passes 20 runs in `test-loop.yml` |
| CI-49 | **The wslc spike's cleanup fails on a held disk.** `spike.ps1 remove` deletes the session's `storage.vhdx` while wslc still holds it (`spike.ps1:513`, "being used by another process"), twice on 2026-12-10, each passing on a rerun: wait for the wslc session to end and release the disk before deleting it, retrying the delete for a bounded time, and name the process still holding the file when it gives up | none | S | the job `sandbox-wslc / The container spike on wslc (no domain)` passes with no rerun in ten runs in a row, and its entry in `docs/ci-flakes.md` names the fix |
| CI-50 | Fix the flake `docs/ci-flakes.md` lists with "fix task: CI-50" (first seen 2026-12-10, on the pull request of `work/batch-30`, #604, which does not change the spike): the wslc spike's check S12, run by its service, ends in `error` with `COMException 0x80010108: The object invoked has disconnected from its clients` from the wslc SDK after the container that exhausts the session's memory is killed (exit 137), while the script's half measures it. Find whether the SDK's session object is lost when the session's VM reclaims memory, and have the service reopen it (or record the check as measured with the reason) instead of failing the job | none | S | the job `sandbox-wslc / The container spike on wslc (no domain)` passes S12 in ten runs in a row, and its entry in `docs/ci-flakes.md` names the fix |
| CI-51 | **Jobs on `ubuntu-latest` fail when GitHub gives them an Ubuntu 26.04 runner.** `ubuntu-latest` is moving to 26.04, and on those runners `.github/actions/apt-cache` cannot install `unixodbc-dev` (`E: Unable to locate package`, three tries), and the Playwright job's font packages fail the same way; it failed `gateway / linux` twice and the playwright job once on 2026-12-10, each passing on a rerun that drew a 24.04 runner. Find what 26.04 calls or where it keeps these packages and make the install work on both, or pin the affected jobs to `ubuntu-24.04` until it does, and add the lesson to `docs/ci-lessons.md` | none | S | the `gateway / linux` and `console / playwright` jobs install their packages on an `ubuntu-26.04` runner (a run pinned to it) and on `ubuntu-24.04` |
| CI-52 | Fix the flake `docs/ci-flakes.md` lists with "fix task: CI-52" (first seen 2026-12-10, on the pull request of `work/batch-34`, #609, which does not change the spike): the wslc spike's check S05, run by its service, fails with "after-wslservice-restart: the services run and answer each other"; the session came back after the WSLService restart with its volume, but the two services did not answer each other, and after `wsl --shutdown` the service saw no end of the session. Find whether the services' containers or their network are not started again with the session, or the check asks before they are ready, and fix the check or the service's restart | none | S | the job `sandbox-wslc / The container spike on wslc (no domain)` passes S05 in ten runs in a row, and its entry in `docs/ci-flakes.md` names the fix |

## Proposed decisions

### CI-P50: a wslc session whose `Terminate` does not return is recorded, not failed, in the probe and the spike (default, awaiting the owner)

**Context.** On GitHub's Windows Server 2025 runner, wslc's `Session.Terminate()` sometimes does not return: four of nine spike runs on
2026-12-10 recorded it for S25's second session, and the probe's report twice ended where it calls it (the hang of `wslc-check.ps1`). The probe
now runs every wslc call as a step bounded on a thread of its own and names the step in its report. A hung `Terminate` is recorded as what
wslc did, the session is left running, and the run passes; any other call that does not return fails the run with its step named. S25 records
which call of its end did not return and still passes, as it did before. The same holds for every other end of a session in the job: the
launcher probe's session, and the spike service's own session, whose restart in S07 hung the checks step until its 25-minute limit (run
48696849886 on `backup/ci-49`). The service now leaves a session whose `Terminate` or `Dispose` does not return in 60 s, lists it in its
status and in `sessions-left.json` in its data folder (so a restarted service process goes on with the new session), and starts its next
session under the next name and storage folder (`dbdatakit-spike-2` in `WslcData-2`); S07 then records that the
end did not return and does not look for the volume's data, which the new session's volumes cannot have. A probe run whose storage folder a
left session still holds takes the next free folder too.

**Scenario.** The probe runs as the service `WslcProbeVa`. Its checks pass, then `Terminate` does not return within 60 s. Its report says
`session terminated: no: Terminate did not return within 60 s, and the session is left running`, the second start is not tried, and the report
ends `result: pass`. The job goes on to the next run, which uses a session name of its own.

**Options.**

1. As built (the default): record it and pass, in the probe, the launcher probe, S25 and S07; the report and the job's log show every
   occurrence.
2. Fail the run with the step named, as the row of CI-28 first asked: the job is red whenever wslc does it, which was about one run in three.
3. Record it, and fail only when it happens in more than one run of the same job.

**Recommendation.** Option 1. The hang is in wslc, outside this repository, and the check is there to find what wslc does with the
launcher's options; failing would block every batch for it. The sandbox launcher also calls `Terminate` when it stops
(`WslcContainers.Dispose` in `DbDataKit.Sandbox.Wslc`), with no bound; that is SANDBOX's to bound.

### CI-P51: `spike.ps1 remove` leaves the storage folder of a wslc session that did not stop, with a warning (default, awaiting the owner)

**Context.** A wslc session whose end did not return keeps its disks (`storage.vhdx`, `swap.vhdx`) attached after the spike's service
stopped, so the data folder cannot be deleted (the cleanup failures of 2026-12-10, always S25's session). The job cannot stop that session's
virtual machine: on dispatches of `backup/ci-49` (runs 48676204733 and 48683861972) its worker `vmwp.exe` had already exited while Windows
still listed it (`Stop-Process` answered `Cannot find a process`), `hcsdiag list` showed the machine in state `Unknown`, Restart Manager named
`System` as the holder of the disks, and WSLService stayed `StopPending` for 120 s when asked to stop. Only a restart of Windows releases them.
`remove` now waits 60 s; when the disks still held are all in the storage folder of a session the service reported as left (its status lists
it), it prints the holders and `hcsdiag list`, leaves that folder, names it in a warning and removes everything else. A disk held in any other
folder still fails `remove`.

**Scenario.** The owner runs `.\spike.ps1 remove` on the test server after a run where S25 left its session. `remove` says `Left in place:
C:\ProgramData\DbDataKitSpike\WslcData-s25 ... restart Windows, then delete the folder`, removes the service, the URL reservations, the
firewall rules and the other folders, and exits with success. On the hosted runner the job goes green, with the warning in its annotations.

**Options.**

1. As built (the default): leave the left session's folder with a warning; fail on any other held disk.
2. Fail `remove` whenever a disk is held, naming the folder and its holders; the job is red each time wslc leaves a session (about one run
   in three on 2026-12-10 and 2026-12-11).
3. Leave the folder only with a switch (`-KeepHeldSessions`), which the CI job passes; by hand `remove` fails as in option 2.

**Recommendation.** Option 1: S25 already records the session that did not end as what wslc did, the disks cannot be released without a
restart, and the hosted runner is discarded after the job.

### CI-P52: S12 passes as measured when the session ends with the memory hog (default, awaiting the owner)

**Context.** In some runs the session's VM stops answering when the hog fills the session's memory: the hog ends with 137 and every object
of that session is disconnected. S12 now records `the session outlived the hog: no` with how the end was seen, waits for the service to start
the session again (at most 3 minutes), asks the services there, and is `measured`. It fails only when the session does not come back. Run
48676200807 on `backup/ci-49` did this: the session came back with its services in 9.3 s.

**Scenario.** The owner reads `results.md`: S12 is `measured`, with `the session outlived the hog: no: ... seen by a call to the session that
failed` and `the session and its services back after the hog ms: 9326`.

**Options.**

1. As built (the default): measured, failing only when the session does not come back.
2. Fail S12 whenever the session ends with the hog: the plan then has to show that one container cannot end the session, which the runs show
   it can.

**Recommendation.** Option 1: what the session does is what the spike is for, and the result decides how much memory the session needs
(SPIKE.md, "What the results decide").

### CI-P53: the spike's service waits up to 90 s for each container's server before it counts a session generation (default, awaiting the owner)

**Context.** S04 and S05 failed because the service said `ready` once the two service containers were started, and svc-b's first call
reached svc-a 0.2 to 0.4 s later, before svc-a's server listened (`Connection refused (svc-a:8080)`). The service now asks each container's
`/health` from inside the session and counts the new generation only when both answer. It waits up to 90 s per container; a slower start
fails that start with a message naming the container, and the service tries again as it does for any failed start.

**Scenario.** S04 kills the service's process. The new process makes the containers again; svc-a's server answers `/health` after 1.8 s,
the service counts generation 3 and says `ready`, and svc-b's call to svc-a succeeds at once.

**Options.**

1. As built (the default): 90 s per container, then the start fails naming the container.
2. A shorter limit (30 s): a server that never starts is found sooner, with less room for a slow start on a loaded runner.
3. No limit of its own: the check's limit ends a start that never answers, with a less precise message.

**Recommendation.** Option 1.

### CI-P54: limits on the wslc job's steps and on each command its scripts run (default, awaiting the owner)

**Context.** On the hosted runner a wslc call sometimes waits on a virtual machine that does not stop, and nothing bounded the probe step,
the launcher check or the step that tries `wslc`, so each ran until the job's limit and lost its log. Each now has limits below the job's:
`timeout-minutes` of 15 on the probe step, 20 on the launcher check, 12 on the try step and 9 on the spike's collect and remove step (they
normally take about 2.5, 1.5, 0.2 and 1.2 minutes). Inside the scripts each command has its own limit: `wslc build` 600 s, `save` 300 s, each probe
run 300 or 420 s, the Runner's test 900 s, each `wslc` command of the try step 180 s, the spike's S24 in `collect` 3 minutes, and `remove`
stops the spike's service within 90 s before ending its process. At a command's limit the script prints the host's memory, the `vmmem` and
`vmwp` processes and `hcsdiag list` (`wslc-host.ps1`), ends the command and fails with its name. The job limits are unchanged.

**Scenario.** `wslc run` in the try step does not return. After 180 s the step prints the host's state, with `vmwp.exe` marked as exited but
still held and the VM in state `Unknown`, ends `wslc` and fails with `wslc run ... did not end within 180 s; it was ended`. The next steps
still run and upload what they have.

**Options.**

1. As built (the default): the limits above.
2. Only the step limits, no command limits: a hang still ends, but the log does not say which command or what the host looked like.
3. No new limits: a hang ends at the job's limit with no log, as before.

**Recommendation.** Option 1.

### CI-P55: S04 and S05 do not restart WSLService while a session is left (default, awaiting the owner)

**Context.** A wslc session whose end did not return keeps WSLService from stopping: asked to stop, it stays `StopPending`, and
`Restart-Service WSLService` waited 21 minutes in S05 (run 48706146032 on `backup/ci-49`) until the checks step's limit. When the service has
left a session (its status lists it, or `sessions-left.json` in its data folder does), S04's remedy that restarts WSLService and S05's phase
`after-wslservice-restart` are not tried; each records `not tried: a session left earlier keeps WSLService from stopping:` with the session's
name. With no left session the restart runs as before, bounded at 120 s, and fails naming the service's status.

The restart of WSLService is also what frees the name of the session that S04's killed process held. While a session is left, the
service's next process therefore takes the next name and folder as soon as wslc answers that the session exists, lists the taken one as
left, and S04 records `killed: the new process took the next session` (run 48712602931 on `backup/ci-49` tried the taken name for 23 minutes
before this). When the service is still not ready after S04, S04 fails with what the service is waiting on and the run stops there.

**Scenario.** S07's restart left the session `dbdatakit-spike` in `WslcData`. S05 measures `wsl --shutdown`, then records
`after-wslservice-restart: not tried: a session left earlier keeps WSLService from stopping: dbdatakit-spike in ...\WslcData` and passes.

**Options.**

1. As built (the default): skip and record.
2. Fail S05 when a session is left: the job is red whenever wslc leaves a session in an earlier check.
3. Run the checks that restart WSLService before the checks that can leave a session: fewer skips, but the order of the checks no longer
   follows the plan's list and S25 can still leave one first on a rerun.

**Recommendation.** Option 1: the skip says why, and a run with no left session still measures the restart.

### CI-P56: the runner sometimes stops answering in the wslc job (awaiting the owner)

**Context.** In about four of thirty `sandbox-wslc / wslc on Windows Server 2025` jobs on `backup/ci-49`, and once in the spike's job, the
runner stopped answering while a wslc call waited on a virtual machine that did not stop: the step stayed running past its own
`timeout-minutes`, the steps after it stayed pending, the job ended at its limit and its log returned 404. CI-28's run on #609 and promotion
run 48636693490 look the same. No limit in the scripts or the workflow can end a step once the runner itself stops answering. The fifteen
latest runs on `backup/ci-49` did not hit it.

**Scenario.** A batch pull request's `sandbox-wslc` job hangs this way. The pull request waits for the job's limit and is rerun; the rerun
usually passes.

**Options.**

1. Keep the job as a required check, and rerun when it happens.
2. Keep it out of the required checks: it runs on each pull request and nightly, and a failure is reported without blocking the merge.
3. Report it to WSL (microsoft/wsl) with the evidence (`vmwp.exe` exited but still listed, `hcsdiag list` showing `Unknown`, WSLService
   `StopPending`), with option 1 or 2 meanwhile.

**Recommendation.** Option 3 with option 1 while it stays rare; option 2 if it blocks a batch again.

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

**What.** Runners of the suite's own, built from the parts of the test-domain lab (`testenv/windows-domain/`) on a Linux machine with KVM:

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

### The test-domain lab's files and the engine jobs

`scripts/affected.py` selects every product suite's build, tests and engine jobs for a change under `testenv/**`, and so for a change under
`testenv/windows-domain/**` (the test-domain lab on a KVM machine), which no suite reads; the repository checks read its README. A known
follow-up: add `testenv/windows-domain/**` to `TIER1_ONLY` in `scripts/affected.py` and leave it out of the product workflows' `testenv/` path
filters, so such a change runs the repository checks only (`scripts/tests/test_affected.py` covers the rule).

## Shared areas touched

- `.github/workflows/` (every CI workflow's triggers), `scripts/` (the affected-project script and its tests), `docs/ci-lessons.md`,
  `docs/ci-flakes.md`, the release docs, `.claude/agents/reviewer.md`.
