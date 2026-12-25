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
| 2026-12-24, dev, run 51612085282 | `shared / dbdatakit / DbDataKit (windows-latest, rest)` | `DbDataKit.Logs.Tests.LogBookTests.A_secret_the_process_knows_is_never_written` fails on both tries on Windows: `File.ReadAllBytes` of the test's `logs.db` throws `IOException` (the file is used by another process) at `LogBookTests.cs:185`, because the test read the file while the log book was open: SQLite holds the file for writing, and Windows refuses a read that shares the file for reading only. The log book opens its connections without a pool and frees the file when disposed; the test now reads the bytes after disposing it. It came with ERRORDETAILS-13 (#759) | `backup/ci-logbook-windows-1` | 97ecd0317 (#764) |
| 2026-12-24, test, run 51665087871 | `runner / state-engines (sqlserver)` | the job reaches its 15-minute limit inside `DbDataRunner.Tests` on SQL Server with no test failed (the run is cancelled, job 159703605741); seen the same way on PR #778's run; a test that hangs is likely, not known yet which | `backup/ci-runnerhang-1` | cd71ddb10 (#789) |
| 2026-12-25, test, run 51775073963 | `shared / dbdatakit / DbDataKit (ubuntu-latest, rest)` and `shared / dbdatakit / DbDataKit (windows-latest, rest)` | `DbDataKit.Logs.Tests.LogBookTests.Entries_and_details_older_than_the_period_are_gone` fails on both tries on both systems (`Assert.Null()` at LogBookTests.cs:111: a detail older than the period is still there); `scripts/ci_failures.py` did not list this run; cause: `Fail` stamped the detail with the system clock, not the test's clock, so from 2026-12-25 09:00 UTC it was newer than the test's cutoff | `backup/ci-logbook-1` | ccbf48a8f (#797) |
