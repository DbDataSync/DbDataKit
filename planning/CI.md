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
  the repository checks and the planning checks, all called by the workflow **Pull request**, which runs on every pull request into `dev` and every push to `dev` and starts only the suites the change
  affects (tiers 1 and 3); tier 5 on `test` runs them all. There are also release workflows and branch cleanup.
- **Tiers 1 and 3 on a pull request** (`docs/ci-lessons.md`, "Which changes start which workflow"): `scripts/affected.py` chooses the suites and their
  legs from the projects' references.
- **Change detection by hand-kept path lists on a push.** `_changes.yml` skips a product's jobs when no path in its list changed. The lists are wide:
  Sync's list includes all of `Shared/`, `DbDataKit/` and `testenv/`. So a push that changes any shared library starts Sync's jobs, with their engine
  containers.
- **Slow jobs held back by a label.** `_changes.yml` has a `slow` output that is true after a merge, on request, and on a pull request only with the
  `ci:full` label. Only Build uses it.
- **Tier 5 and the promotion of `next`** (`docs/ci-lessons.md`, "The promotion run"): the workflow **Promotion** runs every suite with every leg
  (Build's full conformance included) on `next` twice a day and by hand, lists the tests retried in the last week, and fast-forwards `main` to
  the tested commit when it is green. When sessions pushed only planning and docs to `main` during the run, it pushes a merge of the tested
  commit and `main` instead, and brings that merge into `next`; when `main` gained code, it refuses. A stable release refuses a commit without
  a green tier 5 run. A push to `main` or `next` still runs every leg; the repository variable `DBDATAKIT_CI_PUSH_AFFECTED` switches pushes to what their pull request ran.
- **Windows legs** run on every push in four workflows: Shared (the tests of the libraries the host service and the ODBC proxy use), the
  console's (the host service with the keeper's VM), the ODBC proxy's and `dist`. On a pull request they run only when a Windows-sensitive
  change reaches the suite (`docs/ci-lessons.md`, "Windows legs on a pull request").
- **Flakes:** `docs/ci-flakes.md` is the tracked list, and the reviewer reruns a job only for a failure it names; the promotion run's report
  marks each retried test by whether the list names it and lists the entries without a merged fix. The workflow **Test loop** runs one test N
  times by hand, to confirm a fix on the system where the test failed.
- **The status page** (`docs/ci-lessons.md`, "The status page"): the workflow **Status page** writes `STATUS.md` to the branch `status` on each
  push to `next` and once a day: each plan and subject by status, the totals, the tests retried in the last week, and charts of the backlog since
  the first commit of `planning/`, counted on `next`.

## The tiers in CI

Numbered as in `docs/agent-workflow.md`, "What CI runs for a branch": tier 2 (the build) runs on the worker's machine, and tier 4 is
tier 3's suites run again on the push to `dev`.

**Tier 1: every pull request, always.** Fast checks that need no build of the products:

- the repository checks (`scripts/check_*.py` and their tests) and the planning checks (`check_plans`, `premerge_no_wip`);
- formatting and lint of what changed.

These run in a few minutes. A pull request that changes only docs or planning runs this tier and nothing else.

**Tier 3: a pull request, for what it touches.** The projects to build and test come from the change, not from hand-kept lists:

- **.NET:** the projects whose files changed, plus every project that references them, directly or through others, found from the `.csproj` references
  in `DbDataKit.slnx`.
- **Web:** the packages under `Shared/web` whose files changed, plus the packages that depend on them, found from each `package.json`.
- **What runs for those projects:**
  - the build, with warnings as errors;
  - the unit tests on Linux, with state on SQLite;
  - the vitest suites of the web packages;
  - the engine tests (SQL Server, PostgreSQL) of the projects whose own files changed, not of the projects that only depend on them.
- **Windows:** runs on a pull request only when a changed project is Windows-specific (the host service's Windows code, the keeper, the ODBC proxy).
- **Browser stories:** run when a web package or the console changed.
- **A full run on request:** the `ci:full` label runs tier 5 on that pull request.

Example: Ben changes `Shared/web/sync-ui/src/RefreshPanel.tsx`. Tier 3 runs vitest for `sync-ui` and the packages that depend on it (`workspace`, the
console), the console's web build, and the browser stories. No .NET project builds and no engine starts.

**Tier 5: twice a day on `next`, and on demand.** Everything, on every platform it supports:

- every .NET suite on Linux, and on Windows the host service, its front, the keeper and the ODBC proxy;
- every engine, including the previous release of each state engine;
- every browser story;
- the installers: the host service's install, and Scoop for the host service and the ODBC proxy;
- Build's conformance suite;
- the connection conformance suites of SANDBOX's connectors, with their test-server containers;
- the sandbox backend (containers) and the hostile-job tests (SANDBOX);
- the compatibility job against the previous release.

It runs on `next` twice a day, and a green run moves `main` to the tested commit. It also runs on any branch by hand, and must be green on the
commit a stable release ships.

**After a merge to `main`.** Tier 3 runs again for the merged change, because `main` may have moved since the pull request's run. Nothing more.

**What a failure in each tier does.**

- **Tiers 1 and 3:** a failure blocks the merge.
- **Tier 5:** a failure on `main` opens a tracked item naming the suite and the first commit it failed on, and holds the next stable release until it's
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

- **Before shipping:** a stable release ships only a commit with a green tier 5 run. The release workflow checks that before it builds, and refuses with
  a message naming the run, or the missing run, when there's none. A snapshot or beta release doesn't need one.
- **Getting the run:** the person cutting the release starts tier 5 on the commit by hand when no promotion run covered it.

## The plan CONTAINERS

The plan CONTAINERS (`planning/plans/CONTAINERS/DIRECTION.md`) has removed SQLite as a service's state engine (the Runner story's flaky write into a SQLite `state.db` went with it: it now
writes its row into the Runner's PostgreSQL state), the Windows runs of the console's, the Runner's, the Workspace's, the Gateway's, Build's, Sync's
and the Store's suites, the Gateway's 32-bit ODBC worker (a 32-bit source is read through the 32-bit ODBC proxy), and the MSI jobs. Windows legs
remain only for the host service, its front, the keeper, the ODBC proxy and the shared libraries they use (`docs/ci-lessons.md`, "Windows legs on a
pull request"). The wslc jobs of `sandbox-wslc.yml` are parked with wslc (`planning/PARKED.md`, "wslc, paused until Microsoft releases a stable
version").

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CI-4 | The compatibility job runs the previous release's programs against the current build (waits for the first stable release); the release workflows write `release.json` with the compatibility generation, so the console's "outside N-1" mark shows for a release from GitHub, not only from a mirror | none | M | the `compatibility` job pairs the previous stable console with the current Gateway and Runner and the reverse, and a publish and a query pass; a snapshot release carries `release.json` with its generation and the console's Upgrades page marks a release outside N-1 from it |
| CI-6 | Run the other products' suites on the 2025 engines (SQL Server 2025, pgvector PostgreSQL) | none | S | the Gateway, Runner and Build conformance jobs pass on the 2025 profiles |
| CI-7 | Split the Sync integration CI job: engine suites in one job, pairs and Runner suites in another, each starting only its containers (re-measure first) | none | S | each job finishes in under 25 minutes with a limit of 30; the union of the filters is the old filter |
| CI-32 | GitHub has started none of this repository's scheduled workflows since 2026-12-02 04:23 UTC (Promotion, Status page, Backup branch cleanup, the Build conformance run), and turning each workflow off and on again did not help. Until it is fixed, a Claude scheduled task ("DbDataKit: start promotion, status and branch cleanup", 03:41 and 15:41 UTC) starts Promotion with the same check as its `start` job, and dispatches Status page and Backup branch cleanup. Find why the schedules stopped (the default branch's workflow files, the repository's Actions settings, GitHub's own notices on inactive or throttled schedules) and fix it; then remove the scheduled task, and say in `docs/ci-lessons.md` what stopped the schedules | none | S | each scheduled workflow has started on its own schedule for two days in a row (the runs' `event` is `schedule`), and the Claude scheduled task is deleted |
| CI-45 | **The flakes found in the month's reruns, fixed by cause.** Two entries of `docs/ci-flakes.md` still say "fix task: CI-45", each a cause of its own, and neither has failed in a run that shows its cause yet. Build `ApplyConformanceTests` (a refresh refused by a key constraint, SqlException 2627; not reproduced in 43 runs here nor in the workflow Test loop on CI's runner, each test 40 times on SQL Server and PostgreSQL): a failure now names the statement that failed and, in the key map test, the identity and the map's rows. The testenv start of SQL Server 2025 (the server ends at its start with a core dump): `testenv.sh up` now prints the server's own fatal lines, the error log from the dump's folder, and the machine's processor topology at every start. What is left: read the next failure's report, find the cause and fix it, never by skipping or a longer wait without a reason; a worker with high reasoning effort does it | none | S | each entry that names CI-45 says "fix merged" with its cause |
| CI-46 | **The pinned downloads kept current** (approved by the owner, 2026-12-28): a workflow on a weekly schedule, and on demand, reads `duckdb.pin`, `polyglot.pin` and `DbDataSandbox/src/DbDataSandbox/gvisor.pin`, asks each vendor for its newest release, and for each newer one downloads it, checks it against the vendor's own checksums, writes the new pin with the steps the pin's own comment names (for polyglot: the commit, `gen-ast-types.sh` and `PolyglotNative.PinnedCommit`; for gVisor: each `x86_64.file.<path>` line from the new archive's files, keeping `runtime_args`), and opens one pull request into `dev` per pin, so the pull request runs the tests that pin touches; it does nothing when no pin is behind. The pull request is opened with a credential that starts CI on it (the built-in workflow token does not), which the owner sets in the repository's settings; the Scoop manifests read the pins, so they follow. | none | M | a script test of the update step against recorded vendor answers: a newer release writes the pin, the hashes and gVisor's file lines, a checksum that does not match writes nothing, an unchanged release opens nothing; one dispatched run on `dev` with no pin behind ends with no pull request |
| CI-47 | **Dependabot for the packages** (approved by the owner, 2026-12-28): `.github/dependabot.yml` keeps NuGet (`Directory.Packages.props`), npm (the three lockfiles) and the workflows' GitHub Actions current: weekly, on CI-46's day, one grouped pull request per ecosystem for minor and patch updates, a pull request of its own for each major version, and security updates as they are published. A pull request that fails CI is a CI failure of `docs/ci-failures.md`, fixed by a worker. `scripts/check_package_versions.py` still passes on its changes (versions only in the root `Directory.Packages.props`). | none | S | the configuration is valid (GitHub's Dependabot page shows each ecosystem checked, checked by hand since only GitHub runs it) and a script test checks every lockfile and `Directory.Packages.props` is named in it |

## Proposed decisions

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
| Sync `dotnet` | yes | the tests outside `Category=Integration` only |
| Repository checks `solution` | yes (`DbDataKit.slnx`) | no |

Open questions:

- Do the JDBC tests outside `Category=Integration` need the jars? If not, `dotnet` builds with JDBC left out.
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

### The test domain's files and the engine jobs

`scripts/affected.py` selects every suite's engine jobs for a change under `testenv/**`, and so for a change under `testenv/samba-ad/**` (testenv's
Samba AD domain controller), which none of those jobs starts. A known follow-up:
take `testenv/samba-ad/**` out of the engine jobs' `testenv/**` rule, so it selects only the job that starts the test domain (the Shared job
`kerberos-domain`; `scripts/tests/test_affected.py` covers the rule).

### Self-hosted runners from the test-domain lab

**What.** Runners of the suite's own, built from the parts of the test-domain lab (`testenv/windows-domain/`) on a Linux machine with KVM:

- **Windows runners in a test domain**, rebuilt on a schedule from the lab's Packer image with the runner's role of the playbook added, joined to
  the lab's domain controller. They run what GitHub's hosted runners cannot: Kerberos and Windows sign-in against a real domain controller,
  SQL Server and IIS with Windows authentication, the keeper's VM on nested Hyper-V and on ESXi, and the host service's install with a restart.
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
- The machine's capacity: how many Windows and Linux runners at once, with nested virtualization for the keeper's VM on nested
  Hyper-V, and an ESXi host for the same VM.

### The test-domain lab's files and the engine jobs

`scripts/affected.py` selects every product suite's build, tests and engine jobs for a change under `testenv/**`, and so for a change under
`testenv/windows-domain/**` (the test-domain lab on a KVM machine), which no suite reads; the repository checks read its README. A known
follow-up: add `testenv/windows-domain/**` to `TIER1_ONLY` in `scripts/affected.py` and leave it out of the product workflows' `testenv/` path
filters, so such a change runs the repository checks only (`scripts/tests/test_affected.py` covers the rule).

## Shared areas touched

- `.github/workflows/` (every CI workflow's triggers), `scripts/` (the affected-project script and its tests), `docs/ci-lessons.md`,
  `docs/ci-flakes.md`, the release docs, `.claude/agents/reviewer.md`.
