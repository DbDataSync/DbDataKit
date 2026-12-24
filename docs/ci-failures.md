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

- A row of this page has the job's name in the column Job. The row then covers that job in every later run until the row leaves the list.
- An entry of `docs/ci-flakes.md` has the job's name in backticks in the column Test.
- Either page holds the job's id, written `job 158557582155`.

The jobs that only sum up the others, **Pull request passed** and **Tier 3 report**, are printed only when no other job of their run failed.

## Adding and closing a row

For each job the script prints, the session reads the job's log, then:

- The log shows a test or a signature that `docs/ci-flakes.md` lists: the failure is that flake, and nothing more is recorded. Each run of the
  script reads the last 13 hours, so it prints that job at most once more.
- Otherwise: it adds a row here, and starts a worker on the fix or sends the cause to the worker whose branch touches that code. The row names
  that branch in Who fixes it.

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
| 2026-12-23, test, run 51315780307 | `console / windows-host-hyperv` | the join after the upgrade named the server's self-signed certificate while the server served its suite certificate. The upgrade to the second release in the keeper's VM fails: `dbdatakit upgrade --release ...` exits with code 1 in the step "The Windows service runs the suite in the keeper's VM and serves its web addresses through the front". The same step failed in run 51375146825 on `test` and run 51354409130 on `dev`; the job passed on `test` in run 51240127615 ; #720 fixed it after all three runs, and the next tier 5 run on `test` confirms it | unassigned | 9e0b03ce2 |
