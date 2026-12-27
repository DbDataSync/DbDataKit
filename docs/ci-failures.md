# Open CI failures

This page lists every CI job that fails on the integrated code and has no fix confirmed yet: a push run of **Pull request** on `dev` (tier 4)
or a **Tier 3 on test** run of the promotion workflow (tier 5). A failure on a pull request's own branch is the job of the worker that opened it
and does not come here. How the tiers run: `docs/agent-workflow.md`, "What CI runs for a branch".

## This page and the flake list

A failure goes on one of two pages:

- Every run of the job fails since a commit, or the failure has not been seen to pass with the same code: a row here.
- The job failed and then passed on a retry or a rerun with the same code: an entry in [ci-flakes.md](ci-flakes.md).

A row here whose job later passes with no fix in between was a flake. It moves to `docs/ci-flakes.md` in one commit, with the run that passed.
A flake whose test now fails on every run is a failure. It gets a row here, and its entry in `docs/ci-flakes.md` stays.

## How a failure is found

The session's scheduled task runs this twice a day, at 05:47 and 17:47 UTC, two hours after each promotion run starts, when its tier 5 run
has usually ended:

```
git fetch origin dev && python3 -I scripts/ci_failures.py --repo DbDataSync/DbDataKit --hours 13 --ref origin/dev
```

It prints each failed job of the push runs on `dev` and the tier 5 runs on `test` of the last 13 hours that neither page names, such as:

```
51315780307  test  e6247449f5  console / windows-host-hyperv  https://github.com/DbDataSync/DbDataKit/actions/runs/51315780307/job/158557582155
```

and `nothing new` when every failed job is named. A page names a job in three ways:

- A row of this page has the job's name in the column Job. Until the row names its fix, it covers that job in every later run. Once Fix
  names a commit, the row covers the job only in runs of code without that commit, so a failure of the job in code with the fix is printed:
  the fix did not work, or the job fails for another reason. When git cannot tell, because either commit is not in the checkout the script
  reads (a shallow clone, or no `git fetch` first), the job is printed.
- An entry of `docs/ci-flakes.md` has the job's name as the first name in backticks in the column Test: the whole job is what flakes, such as
  `sandbox-wslc / wslc on Windows Server 2025` hanging. A job named later in the cell, beside the test that flaked in it, is not covered:
  a flake entry never leaves its page, so naming the job there would hide every later failure of that job.
- Either page holds the job's id, written `job 158557582155`.

The jobs that only sum up the others, **Pull request passed** and **Tier 3 report**, are printed only when no other job of their run failed.

## Adding and closing a row

For each job the script prints, the session reads the job's log, then:

- The log shows a test or a signature that `docs/ci-flakes.md` lists: the failure is that flake, and nothing more is recorded. Each run of the
  script reads the last 13 hours, so it prints that job at most once more.
- Otherwise: it adds a row here, and starts a worker on the fix or sends the cause to the worker whose branch touches that code. The row names
  that branch in Who fixes it. A job printed in code that holds its row's fix gets a new row, and the old row stays until the job's first
  green run.

The worker fixes the failure forward, by a pull request into `dev`. When it merges, the session writes its merge commit and pull request in Fix,
such as `9e0b03ce2 (#720)`. The row leaves the list in the commit
that names the first green run of the job after the fix: a push run on `dev` for a failure first seen on `dev`, a tier 5 run on `test` for one
first seen on `test`. That commit's message names the run.

While a row is more than a day old and its failure is on `dev`, or while `main` has not moved for two days, workers merge only fixes. The status
page shows both: the number of rows here and how long `main` has gone without moving.

`scripts/check_ci_failures.py` (in the repository checks) fails when the table below loses its columns or a row does not hold what its column
asks:

- First seen: the date, the branch (`dev` or `test`) and the run, as `2026-12-23, test, run 51315780307`.
- Job: one or more job names, each in backticks, as GitHub shows them.
- Likely cause: what is known so far, or `not known yet`.
- Who fixes it: `unassigned`, or the branch in backticks, such as `` `backup/ci-47` ``.
- Fix: `none yet`, or the fix's merge commit, followed by its pull request.

## Open failures

| First seen | Job | Likely cause | Who fixes it | Fix |
| --- | --- | --- | --- | --- |
| 2026-12-26, dev, run 52026379410 | `gateway / linux` | `GatewayTaskActionsTests.A_request_the_Runner_group_does_not_take_in_time_expires_is_never_sent_and_is_audited(engine: "sqlserver")` failed on both tries: the request's expiry was 400 milliseconds of real time, and on SQL Server the first send took longer, so the request had expired before the test read it as started (`Expected: Started, Actual: Failed`). The test now moves the outbox's clock past the expiry instead of waiting | `backup/trust-1-2` | c816fb11a (#809) |
| 2026-12-27, dev, run 52038539947 | `console / servers` | `CatalogReadFromRunnerTests.A_read_in_dev_answers_the_connection_recorded_as_read_from_dev...` failed on both tries at line 133 with `Expected: Forbidden, Actual: OK`. Since #806, a person with the viewer role on a Runner may read a database's shape through the built-in package, and the test still expected that read to be refused. The test now reads the shape as the viewer too, and checks that the Runner records the run as the viewer's | `backup/ci-fix-1` | 2535f9ab5 (#812) |
| 2026-12-26, dev, run 52026379410 | `shared / State and Scheduling suites (SQL Server 2022, PostgreSQL 16)`, `shared / dbdatakit / DbDataKit (ubuntu-latest, state)` | `DefinitionFormatTests.The_migrations_are_appended_and_the_one_that_drops_the_bindings_is_not_compatible_with_the_version_before` failed on both tries at line 95 with `Expected: 8, Actual: 9`: TRUST-1 part A (#805) added the definitions module's ninth migration, which drops the trust store, and the test still counted eight. Failed again in run 52035962110 (e7b5811ff, #806). The test now names the ninth migration; both jobs passed in run 52038539947 (20cd97e6d) | `backup/trust-1-2` | c816fb11a (#809) |
| 2026-12-26, dev, run 52026379410 | `console / playwright` | `first-run.spec.ts:144` failed on both tries: Monitoring showed one row that was neither ok nor a warning. The console's signer link, whose key lasts an hour, was always within a day of its deadline and showed as an error. Failed again in runs 52031884975 (184071e60) and 52035962110 (e7b5811ff, #806). The link is an error now only once a renewal of the management key was missed; the job passed in run 52038539947 (20cd97e6d) | `backup/trust-1-2` | c816fb11a (#809) |
