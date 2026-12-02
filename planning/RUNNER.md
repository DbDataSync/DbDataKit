# RUNNER: the Runner and the engines it runs

## Goal

The Runner limits work per connection, runs a package under its own account, runs Sync replications on Windows, follows Sync's state on the target,
shows and resolves divergence, keeps run lineage under retention, and its groups are tested for availability and outages.

## What exists today

- The Runner (`DbDataRunner/README.md`, `Shared/src/DbDataKit.Runner/README.md`): packages, limits per package, the memory watchdog over the process tree,
  retries, triggers, groups, staging and activation, posture choices, the operator screens.
- Not built: a concurrency limit per connection; the cgroup v2 path never ran in CI; a per-package account (`PerPackageAccount` exists, nothing switches).
- Sync on the Runner: the drain, bulk loads, verification and `provision` run as tasks; Sync's state on the target (`tracking:`) has writers for SQL
  Server and PostgreSQL; the follower of a Runner-owned Sync to the state database, the persisted divergence and its resolve are not built on the Runner.
- Build tracking onto the follower is built in part; the console shows divergence and the tracking mode; switch-primary is a refusal, not an action.
- The Sync integration CI job takes about 39 minutes with a 45-minute limit.
- Run lineage: the Runner keeps `task_lineage` with no retention; Store packages emit no design lineage; the apps host emits no graph of its own.
- `OutageTests` cover the console and a Gateway's store; no test of two Gateway instances behind a balancer; no outage rows for the Workspace and the Runner.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| RUNNER-1 | Concurrency limit per connection: a second resource per work item claimed together, set as a Runner setting per connection copy | none | M | a task over a connection with limit 1 holds a second task on that connection while another package's task runs |
| RUNNER-2 | The cgroup v2 limits path run somewhere: a CI job on a host that delegates a subtree, or a documented manual run | none | S | the cgroup test runs and passes in that job (or the manual run's result is in the Runner README) |
| RUNNER-3 | A per-package account: on Linux a configured user through a `setuid` helper, on Windows a configured account with its password as a secret reference | none | L | a task runs as the configured account and cannot read the Runner's state or key files; without the choice the package is refused naming it |
| RUNNER-8 | Lineage retention on the Runner (`task_lineage` pruned with the run retention), Store packages' design lineage, the apps host's own graph | none | M | runs older than the retention are gone after a prune; a published Store model's package shows its entities in the console's graph |
| RUNNER-12 | In a group of Runners, a run whose answer the console waits for (**Preview rows**, **Try**) is pinned to the instance that takes the call: that instance queues it for itself only, and the console's call that waits for the answer reaches the same instance, so the rows never leave that instance's memory and the first ask is answered. `docs/authoring-metadata.md` ("What the Runner does with an answer") follows; until it is built, a call that reaches another instance answers `gone` | none | M | a test with a group of two Runner instances behind one address: a `preview` taken by one instance runs there, and the console's answer call returns its rows on the first ask, never `gone` |
| RUNNER-13 | The kit's `OutsideHttp` sends only to the hosts of its connection. Today a request whose path is a full address (`GetAsync("https://other.example/x")`) goes to that address with the connection's sign-in attached. The client refuses such a path before anything is sent, as `HttpConnector` already does, and follows the connection's host list ("Which hosts an HTTP connection may reach", `planning/SANDBOX.md`): a request to an extra host is allowed, and the sign-in goes only to the hosts marked for it | SANDBOX-12 | S | tests in `DbDataKit.Runner.Kit.Http.Tests`: a full or scheme-relative address that is not on the list is refused and nothing is sent; a request to an extra host with no sign-in goes out without the sign-in header |
| RUNNER-14 | A Runner dry run only for a task that says it has one. A task's manifest declares `capabilities: [dry-run]` when its run honours `--dry-run`; `tasks run --dry-run` and `{"dry_run": true}` on `POST .../run` are refused for any other task, naming it and saying the run would be real; the `ddl` approval is skipped only for a dry run of a task that declares it. Build's `apply-plan`, `ack`, `sample-data`, `tests`, `status`, `compare`, `preflight` and `check`, and Sync's `preflight`, declare it; .NET integration jobs on the task host do not yet (their dry run is partial), and Build refresh and Store `deploy` keep running only for real until the open design below says what their dry run is | none | S | Runner tests: a task without the capability is refused with `--dry-run` (API 4xx, command line exit 1) and its `ddl` approval is still asked; a declared task still dry-runs; Build and Sync package tests: the listed tasks carry the capability |

## Open designs

### What a dry run means, per kind of work

What a dry run means, per kind of work (replication, Build refresh, Store deploy, integration jobs, executables): its intent, what it proves, how, and
what it does not prove; until then only tasks that declare support take `--dry-run`. Today a Sync drain or `provision`, a Build refresh or `catch-up`,
a Store `deploy` or `contract` and an executable that does not speak the protocol run for real when given the flag; a .NET integration job is guarded
only where it writes through the kit. Build refresh (`connection refresh --dry-run`) and Store `deploy` (its own input `dry_run`) have preview modes of
their own that a dry run could map onto.

## Needs from other subjects

- INSTALLER-22: a Runner under the real Windows service in CI.

## Proposed decisions

### RUNNER-P1: how a task declares that it takes a dry run (default, awaiting the owner)

**Context.** The Runner now refuses a dry run of a task that does not declare one (`DbDataRunner/README.md`, "Dry runs"). The manifest format
`package/1` is frozen (`docs/formats.json`). The declaration is a value in the task's existing `capabilities:` list, `dry-run`, the way `ddl` is: the
strict reader already accepts any label there, so the reader file and its recorded hash are unchanged and a manifest written before still reads.

**Scenario.** Ana publishes a Build project. Its `package.yaml` lists the task `preflight` with `capabilities: [dry-run]`. She runs
`dbdatarunner tasks run orders/dev/preflight --dry-run` and the run is queued; `dbdatarunner tasks run orders/dev/prod-hourly --dry-run` exits 1
naming the task and saying it would run for real (the API answers 400 with the same text, and the refusal is audited).

**Options.**

1. A capability label `dry-run` in `capabilities:` (built as the default). No format change; a Runner older than this release reads the label and
   ignores it, as it ignores `ddl`.
2. A key of its own on the task, such as `dry_run: supported`. Clearer to read, but it changes the frozen `package/1` reader: a `package/2`, or a
   second in-place change the owner allows.
3. A list of modes, such as `dry_run: [preview, plan]`, ready for the later design of what a dry run means per kind of work. The same format change
   as option 2, and the modes are not designed yet.

**Recommendation.** Option 1: it fits the frozen format, follows `ddl`, and the open design "What a dry run means, per kind of work" can still move
to option 3 with `package/2` when the modes are known. The status of the refusal (400) is part of the default too; 409 or 422 are the others.

### RUNNER-P2: whether an author's own package may declare a dry run (default, awaiting the owner)

**Context.** The generated manifest of a .NET integration job does not declare `dry-run`, because the kit guards only the writes that go through its
own parts. Nothing stops an author from writing `capabilities: [dry-run]` by hand in an integration's or an executable's `package.yaml`; the
Runner then accepts the dry run, and the job writes for real wherever its own code does not check `Run.DryRun`.

**Scenario.** Ben's integration `crm-sync` posts to a CRM through its own `HttpClient`. He adds `capabilities: [dry-run]` to the task and runs it
with `--dry-run` to see what it would send. The Runner queues it, and the posts reach the CRM.

**Options.**

1. Allow it (built as the default): the declaration is the author's statement, and the docs and the release note say to add it only when every
   write of the run honours `Run.DryRun`.
2. The manifest validator refuses `dry-run` on a task of an integration or an executable until the open design says what their dry run is; only
   the built-in packages may declare it.
3. Allow it with a warning when the version is published: the publish answer and the Packages page say the task's dry run is the author's own.

**Recommendation.** Option 1 for now, with option 3 added by the open design: a refusal would also stop an author whose job honours the flag
everywhere.


## Shared areas touched

- `DbDataKit.Runner*`, `DbDataKit.Scheduling` (work queue), `DbDataKit.Tracking`, `DbDataKit.Lineage`, `DbDataKit.Hosting.Children`.
- `.github/workflows/dbdatasync-ci.yml`, `dbdatarunner-ci.yml`, `docs/formats.json` (`lineage-entries/1`), `docs/ui-editors.md`.
