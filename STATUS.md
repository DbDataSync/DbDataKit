# Status

Written 2026-12-09 03:42 UTC from `next` at [3f972c92ac](https://github.com/DbDataSync/DbDataKit/commit/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7) (committed 2026-12-07 18:15 UTC). It counts on `next`, which holds all planning: planning pushed to `main` reaches it by the workflow "Merge main into next", and the task branches merge into it. A task is merged when its row has left its subject and a commit on `next` names it.

Statuses: **merged**; **ready**, its branch `backup/<slug>-<n>` has no wip file left (waiting for the reviewer); **in progress**, its branch has one; **blocked**, a task it depends on is not merged; **not started**; **unknown**, in no subject and named by no commit.

## Totals

278 open tasks in 44 subjects: 0 ready, 1 in progress, 129 blocked, 148 not started. 16 open proposed decisions.

## Plans

| Plan | Tasks | Merged | Ready | In progress | Blocked | Not started | Unknown |
| --- | --- | --- | --- | --- | --- | --- | --- |
| [CONTAINERS](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/plans/CONTAINERS.md) | 44 | 5 | 0 | 1 | 30 | 8 | 0 |
| [CIFLOW](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/plans/CIFLOW.md) | 11 | 11 | 0 | 0 | 0 | 0 | 0 |
| [AGENTDEV](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/plans/AGENTDEV.md) | 22 | 17 | 0 | 0 | 1 | 4 | 0 |
| [SEEDSANDSAMPLES](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/plans/SEEDSANDSAMPLES.md) | 14 | 11 | 0 | 0 | 3 | 0 | 0 |
| [SYNCDONE](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/plans/SYNCDONE.md) | 7 | 2 | 0 | 0 | 3 | 2 | 0 |

Each plan's tasks: `python3 -I scripts/plan_status.py <NAME> --base next`, where ready counts as in progress.

## Subjects

In the order of the index. Open tasks are the rows of the subject's task table.

| Subject | Index status | Open tasks | Ready | In progress | Blocked | Not started | Open proposals |
| --- | --- | --- | --- | --- | --- | --- | --- |
| [CTRIMAGE](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/CTRIMAGE.md) | active | 10 | 0 | 1 | 6 | 3 | 0 |
| [CTRHOST](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/CTRHOST.md) | next | 13 | 0 | 0 | 11 | 2 | 0 |
| [CTRSANDBOX](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/CTRSANDBOX.md) | queued | 4 | 0 | 0 | 4 | 0 | 0 |
| [KERBEROS](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/KERBEROS.md) | queued | 3 | 0 | 0 | 3 | 0 | 0 |
| [ODBCPROXY](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/ODBCPROXY.md) | queued | 5 | 0 | 0 | 4 | 1 | 0 |
| [INSTALLER](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/INSTALLER.md) | active | 7 | 0 | 0 | 3 | 4 | 0 |
| [TRUSTZONES](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/TRUSTZONES.md) | next | 13 | 0 | 0 | 8 | 5 | 0 |
| [CERTIFICATES](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/CERTIFICATES.md) | open design | 0 | 0 | 0 | 0 | 0 | 0 |
| [ALERTING](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/ALERTING.md) | queued | 6 | 0 | 0 | 4 | 2 | 0 |
| [DATAQUALITY](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/DATAQUALITY.md) | queued | 6 | 0 | 0 | 2 | 4 | 0 |
| [AUTHORING](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/AUTHORING.md) | queued | 13 | 0 | 0 | 2 | 11 | 0 |
| [SYNCAUTHORING](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/SYNCAUTHORING.md) | queued | 1 | 0 | 0 | 0 | 1 | 0 |
| [PAGEFORMAT](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/PAGEFORMAT.md) | queued | 16 | 0 | 0 | 12 | 4 | 0 |
| [PUBLISHING](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/PUBLISHING.md) | queued | 7 | 0 | 0 | 1 | 6 | 0 |
| [SUBSCRIPTIONS](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/SUBSCRIPTIONS.md) | queued | 3 | 0 | 0 | 3 | 0 | 0 |
| [REPORTCATALOGS](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/REPORTCATALOGS.md) | queued | 4 | 0 | 0 | 3 | 1 | 0 |
| [APPHOSTING](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/APPHOSTING.md) | queued | 7 | 0 | 0 | 3 | 4 | 5 |
| [BACKUPRESTORE](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/BACKUPRESTORE.md) | queued | 6 | 0 | 0 | 3 | 3 | 0 |
| [KNOWLEDGE](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/KNOWLEDGE.md) | queued | 11 | 0 | 0 | 10 | 1 | 0 |
| [CHANNELS](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/CHANNELS.md) | queued | 6 | 0 | 0 | 1 | 5 | 0 |
| [SEMANTICS](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/SEMANTICS.md) | queued | 8 | 0 | 0 | 1 | 7 | 0 |
| [MASTERDATA](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/MASTERDATA.md) | queued | 9 | 0 | 0 | 3 | 6 | 0 |
| [RUNNER](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/RUNNER.md) | queued | 6 | 0 | 0 | 0 | 6 | 0 |
| [CODECLEANUP](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/CODECLEANUP.md) | queued | 14 | 0 | 0 | 6 | 8 | 0 |
| [FABRICSERVING](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/FABRICSERVING.md) | open design | 0 | 0 | 0 | 0 | 0 | 0 |
| [AGENTTOOLS](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/AGENTTOOLS.md) | queued | 8 | 0 | 0 | 2 | 6 | 3 |
| [CLOUDDEV](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/CLOUDDEV.md) | active | 2 | 0 | 0 | 1 | 1 | 6 |
| [SAMPLEDATA](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/SAMPLEDATA.md) | queued | 5 | 0 | 0 | 3 | 2 | 0 |
| [CLI](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/CLI.md) | queued | 11 | 0 | 0 | 4 | 7 | 0 |
| [DOCSREVIEW](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/DOCSREVIEW.md) | queued | 6 | 0 | 0 | 3 | 3 | 0 |
| [WORKSPACEISOLATION](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/WORKSPACEISOLATION.md) | queued | 1 | 0 | 0 | 0 | 1 | 0 |
| [ERRORDETAILS](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/ERRORDETAILS.md) | queued | 9 | 0 | 0 | 5 | 4 | 0 |
| [PLUGINS](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/PLUGINS.md) | open design | 0 | 0 | 0 | 0 | 0 | 0 |
| [SANDBOX](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/SANDBOX.md) | active | 16 | 0 | 0 | 5 | 11 | 0 |
| [CI](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/CI.md) | queued | 12 | 0 | 0 | 0 | 12 | 2 |
| [SYNC](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/SYNC.md) | queued | 4 | 0 | 0 | 2 | 2 | 0 |
| [CONNECTIONS](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/CONNECTIONS.md) | queued | 3 | 0 | 0 | 0 | 3 | 0 |
| [INTEGRATIONS](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/INTEGRATIONS.md) | open design | 0 | 0 | 0 | 0 | 0 | 0 |
| [ACTIONS](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/ACTIONS.md) | queued | 4 | 0 | 0 | 4 | 0 | 0 |
| [AGENTS](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/AGENTS.md) | queued | 5 | 0 | 0 | 2 | 3 | 0 |
| [TESTING](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/TESTING.md) | queued | 6 | 0 | 0 | 2 | 4 | 0 |
| [BUILD](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/BUILD.md) | queued | 1 | 0 | 0 | 1 | 0 | 0 |
| [LINEAGE](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/LINEAGE.md) | queued | 1 | 0 | 0 | 0 | 1 | 0 |
| [SEEDS](https://github.com/DbDataSync/DbDataKit/blob/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7/planning/SEEDS.md) | queued | 6 | 0 | 0 | 2 | 4 | 0 |
| **Total** | | **278** | **0** | **1** | **129** | **148** | **16** |

## Trend

A task is opened on the day its row first appears in a subject and closed on the day it leaves it (merged, moved to another subject under a new id, or dropped). The rows of the first commit of `planning/` are the backlog it started with. Read from the first-parent history of `next`, by the day each commit landed.

From 2026-11-17, the first commit of `planning/`, to 2026-12-09: one point per day (UTC).

```mermaid
xychart-beta
    title "Tasks opened (bars) and closed (line) per day"
    x-axis ["11-17", "11-18", "11-19", "11-20", "11-21", "11-22", "11-23", "11-24", "11-25", "11-26", "11-27", "11-28", "11-29", "11-30", "12-01", "12-02", "12-03", "12-04", "12-05", "12-06", "12-07", "12-08", "12-09"]
    y-axis "Tasks" 0 --> 106
    bar [0, 61, 38, 13, 5, 2, 12, 14, 6, 9, 1, 106, 25, 18, 10, 17, 29, 12, 17, 40, 5, 0, 0]
    line [0, 14, 3, 2, 13, 8, 21, 4, 7, 17, 3, 92, 16, 17, 5, 24, 20, 19, 22, 19, 5, 0, 0]
```

```mermaid
xychart-beta
    title "Open tasks at the end of each day"
    x-axis ["11-17", "11-18", "11-19", "11-20", "11-21", "11-22", "11-23", "11-24", "11-25", "11-26", "11-27", "11-28", "11-29", "11-30", "12-01", "12-02", "12-03", "12-04", "12-05", "12-06", "12-07", "12-08", "12-09"]
    y-axis "Open tasks" 0 --> 278
    line [169, 216, 251, 262, 254, 248, 239, 249, 248, 240, 238, 252, 261, 262, 267, 260, 269, 262, 257, 278, 278, 278, 278]
```

<details><summary>The numbers</summary>

| Day | Opened | Closed | Open at the end of the day |
| --- | --- | --- | --- |
| 2026-12-09 | 0 | 0 | 278 |
| 2026-12-08 | 0 | 0 | 278 |
| 2026-12-07 | 5 | 5 | 278 |
| 2026-12-06 | 40 | 19 | 278 |
| 2026-12-05 | 17 | 22 | 257 |
| 2026-12-04 | 12 | 19 | 262 |
| 2026-12-03 | 29 | 20 | 269 |
| 2026-12-02 | 17 | 24 | 260 |
| 2026-12-01 | 10 | 5 | 267 |
| 2026-11-30 | 18 | 17 | 262 |
| 2026-11-29 | 25 | 16 | 261 |
| 2026-11-28 | 106 | 92 | 252 |
| 2026-11-27 | 1 | 3 | 238 |
| 2026-11-26 | 9 | 17 | 240 |
| 2026-11-25 | 6 | 7 | 248 |
| 2026-11-24 | 14 | 4 | 249 |
| 2026-11-23 | 12 | 21 | 239 |
| 2026-11-22 | 2 | 8 | 248 |
| 2026-11-21 | 5 | 13 | 254 |
| 2026-11-20 | 13 | 2 | 262 |
| 2026-11-19 | 38 | 3 | 251 |
| 2026-11-18 | 61 | 14 | 216 |
| 2026-11-17 | 0 | 0 | 169 |

</details>

## How the work goes

Weekly, from the week of 2026-11-16 (weeks start on Monday, UTC), from the git history of `next` and the GitHub API. Nothing here is filled in by hand. How each number is read: `scripts/status_measures.py`.

### Where new task rows come from

Each task row the first time it appears in a subject, by the commit that added it: **answer**, an owner's answer ("answered by the owner"); **CI**, a row of CI added by a commit about a flake or CI, or naming `docs/ci-flakes.md`; **follow-up**, the commit's message starts with a task id; **new work**, a `Planning:` commit or one that starts with a subject's slug; **unknown**, anything else. The 169 rows of the first commit of `planning/` are the backlog it started with.

```mermaid
xychart-beta
    title "New task rows (bars) and follow-ups among them (line)"
    x-axis ["11-16", "11-23", "11-30", "12-07"]
    y-axis "Rows" 0 --> 169
    bar [123, 169, 130, 5]
    line [18, 55, 84, 4]
```

| Week | New rows | Answer | CI | Follow-up | New work | Unknown |
| --- | --- | --- | --- | --- | --- | --- |
| 2026-12-07 | 5 | 3 | 1 | 0 | 0 | 1 |
| 2026-11-30 | 130 | 57 | 23 | 4 | 31 | 15 |
| 2026-11-23 | 169 | 43 | 7 | 5 | 114 | 0 |
| 2026-11-16 | 123 | 17 | 0 | 1 | 104 | 1 |

### Answers that changed what was built

Each proposal an owner's answer names (a commit "<ids>: answered by the owner: <answer>"), the first time: **confirmed** when the answer says confirmed, as built, agreed or as it is, or names the option the proposal said was built; **changed** when it names another option or says something else; **unknown** when the commit gives no answer, or names an option and the proposal's built option cannot be read. The rate is changed against confirmed and changed.

```mermaid
xychart-beta
    title "Proposals answered (bars) and changed (line)"
    x-axis ["11-16", "11-23", "11-30", "12-07"]
    y-axis "Proposals" 0 --> 302
    bar [40, 59, 302, 11]
    line [21, 11, 54, 1]
```

| Week | Answered | Confirmed | Changed | Unknown | Rate changed |
| --- | --- | --- | --- | --- | --- |
| 2026-12-07 | 11 | 6 | 1 | 4 | 14% |
| 2026-11-30 | 302 | 198 | 54 | 50 | 21% |
| 2026-11-23 | 59 | 16 | 11 | 32 | 41% |
| 2026-11-16 | 40 | 4 | 21 | 15 | 84% |

### Review pull requests

Each merged pull request from a branch `work/*` (the reviewer's batches, into `next`, and into `main` before `next` existed), in the week it merged: the hours from the first commit of its branch to the merge, the CI rounds it took (each head commit CI ran on for the pull request, plus each rerun; API) and the tasks it brought (the task ids that start its commits' messages).

```mermaid
xychart-beta
    title "Hours from a review branch's first commit to its merge (median)"
    x-axis ["11-16", "11-23", "11-30", "12-07"]
    y-axis "Hours" 0 --> 2.8
    bar [2.8, 1.4, 1.0, 0]
```

| Week | Reviews | Hours to merge (median) | CI rounds (mean) | Tasks per review (mean) |
| --- | --- | --- | --- | --- |
| 2026-12-07 | 0 | – | – | – |
| 2026-11-30 | 79 | 1.0 | 2.9 | 1.8 |
| 2026-11-23 | 27 | 1.4 | 3.7 | 1.7 |
| 2026-11-16 | 12 | 2.8 | 3.0 | 2.1 |

### From next to main

Each Promotion run on `next` that moved `main` (API), in the week it ended: the hours from the oldest merge of a pull request into `next` it brought to the run's end. The first run of the period is left out, since what it brought is not known. Failed: the Promotion runs on `next` that ended in failure, in the week they started.

```mermaid
xychart-beta
    title "Hours a merge into next waits for main (median)"
    x-axis ["11-16", "11-23", "11-30", "12-07"]
    y-axis "Hours" 0 --> 20.2
    bar [0, 0, 6.3, 20.2]
```

| Week | Promotions | Wait in hours (median) | Failed runs |
| --- | --- | --- | --- |
| 2026-12-07 | 1 | 20.2 | 2 |
| 2026-11-30 | 6 | 6.3 | 8 |
| 2026-11-23 | 0 | – | 0 |
| 2026-11-16 | 0 | – | 0 |

### Lead time of a task

Each task, in the week `main` first held it: the days from the first commit whose message starts with its id to that moment (the merge of a pull request into `main`, or the Promotion run that brought a merge into `next`; API).

```mermaid
xychart-beta
    title "Days from a task's first commit to main (median)"
    x-axis ["11-16", "11-23", "11-30", "12-07"]
    y-axis "Days" 0 --> 1
    bar [0.3, 0.1, 0.6, 0.7]
```

| Week | Tasks on main | Lead time in days (median) |
| --- | --- | --- |
| 2026-12-07 | 6 | 0.7 |
| 2026-11-30 | 119 | 0.6 |
| 2026-11-23 | 69 | 0.1 |
| 2026-11-16 | 32 | 0.3 |

### Changes of the working instructions

Each commit since the first week that changed `CLAUDE.md`, `planning/ROLES.md` or `.claude/agents/*.md`, with each measure for the 14 days before it and the 14 days after it (fewer when it is recent; the column says how many). Several changes close together share their days.

The newest, [9741037da](https://github.com/DbDataSync/DbDataKit/commit/9741037da9c3caf899800293cedd541cacdac31b) on 2026-12-07 02:25 UTC: CTRIMAGE-P19: answered by the owner: approved, apply the text to docs/architecture.md, the product-docs skill and CLAUDE...

| Measure | 14 days before | 2 days after |
| --- | --- | --- |
| New task rows | 298 | 5 |
| Of them follow-ups (answer, CI, task) | 46% | 80% |
| Proposals answered | 359 | 7 |
| Answered otherwise than built | 23% | 25% |
| Review pull requests | 104 | 0 |
| Hours from first push to merge (median) | 1.1 | – |
| CI rounds per review (mean) | 3.1 | – |
| Tasks per review (mean) | 1.8 | – |
| Hours a merge into next waits for main (median) | 6.3 | 20.2 |
| Promotion runs that failed | 8 | 2 |
| Tasks on main | 186 | 6 |
| Lead time in days (median) | 0.2 | 0.7 |

<details><summary>All 68 changes, newest first (before → after)</summary>

| Commit | Day | Change | Days after | New task rows | Of them follow-ups (answer, CI, task) | Proposals answered | Answered otherwise than built | Review pull requests | Hours from first push to merge (median) | CI rounds per review (mean) | Tasks per review (mean) | Hours a merge into next waits for main (median) | Promotion runs that failed | Tasks on main | Lead time in days (median) |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| [9741037da](https://github.com/DbDataSync/DbDataKit/commit/9741037da9c3caf899800293cedd541cacdac31b) | 2026-12-07 | CTRIMAGE-P19: answered by the owner: approved, apply the text to docs/architectu... | 2 | 298 → 5 | 46% → 80% | 359 → 7 | 23% → 25% | 104 → 0 | 1.1 → – | 3.1 → – | 1.8 → – | 6.3 → 20.2 | 8 → 2 | 186 → 6 | 0.2 → 0.7 |
| [1a5edd281](https://github.com/DbDataSync/DbDataKit/commit/1a5edd281b4a7a4bee8a820fcc7f5bf374ffb10a) | 2026-12-06 | Planning CONTAINERS: the owner's approvals; CLAUDE.md's text for PostgreSQL in c... | 2 | 299 → 5 | 46% → 80% | 361 → 11 | 23% → 14% | 106 → 0 | 1.1 → – | 3.1 → – | 1.8 → – | 6.3 → 20.2 | 8 → 2 | 188 → 6 | 0.2 → 0.7 |
| [b4063b48e](https://github.com/DbDataSync/DbDataKit/commit/b4063b48ea0365eee972e299ffdb4db5a83f2f49) | 2026-12-05 | Workers build the option they recommend when it fits within the task, with four ... | 3 | 256 → 50 | 51% → 24% | 332 → 46 | 24% → 21% | 105 → 7 | 1.1 → 1.1 | 3.2 → 2.6 | 1.6 → 4.1 | 15.4 → 1.7 | 8 → 2 | 179 → 29 | 0.3 → 0.1 |
| [e438835b7](https://github.com/DbDataSync/DbDataKit/commit/e438835b75ac22a3c693bb374f84026cbc0bf8f3) | 2026-12-05 | CLAUDE.md: the ODBC tests are named by their libraries, not "Kit" (approved by t... | 3 | 246 → 60 | 50% → 35% | 266 → 113 | 29% → 14% | 105 → 7 | 1.1 → 1.1 | 3.2 → 2.6 | 1.6 → 4.1 | 15.4 → 1.7 | 8 → 2 | 179 → 29 | 0.3 → 0.1 |
| [a57f08b55](https://github.com/DbDataSync/DbDataKit/commit/a57f08b553285e3355f6f67dd17299135932a884) | 2026-12-03 | Planning: a separate process outside the architecture's list is the owner's deci... | 5 | 236 → 97 | 39% → 57% | 160 → 234 | 49% → 16% | 89 → 26 | 1.1 → 0.9 | 3.2 → 2.8 | 1.6 → 2.7 | – → 10.1 | 0 → 10 | 153 → 68 | 0.3 → 0.3 |
| [a92ef81b6](https://github.com/DbDataSync/DbDataKit/commit/a92ef81b635fee7d51b2b567b990b6addf70b80e) | 2026-12-03 | Planning: workers check where the code is headed before changing it | 5 | 236 → 97 | 39% → 57% | 160 → 234 | 49% → 16% | 89 → 26 | 1.1 → 0.9 | 3.2 → 2.8 | 1.6 → 2.7 | – → 10.1 | 0 → 10 | 153 → 68 | 0.3 → 0.3 |
| [b99190afc](https://github.com/DbDataSync/DbDataKit/commit/b99190afc3ba19fcfd0cd444cbee5b8bb6acee6c) | 2026-12-03 | CI-31: CLAUDE.md and ROLES.md name scripts/checks.py and premerge_no_wip.py | 5 | 235 → 98 | 39% → 57% | 160 → 234 | 49% → 16% | 88 → 27 | 1.2 → 1.0 | 3.2 → 2.8 | 1.5 → 2.8 | – → 10.1 | 0 → 10 | 153 → 68 | 0.3 → 0.3 |
| [ec32ff373](https://github.com/DbDataSync/DbDataKit/commit/ec32ff373e502f087fc8d516b787479d165e6510) | 2026-12-03 | Planning: CLAUDE.md names the batch branch and the drafting worker's branch | 5 | 237 → 98 | 39% → 57% | 161 → 234 | 49% → 16% | 87 → 28 | 1.3 → 1.0 | 3.2 → 2.9 | 1.6 → 2.7 | – → 10.1 | 0 → 10 | 153 → 68 | 0.3 → 0.3 |
| [85548f6e6](https://github.com/DbDataSync/DbDataKit/commit/85548f6e6dae5acc7216a4ca3f3cd3d786550994) | 2026-12-03 | Planning: the reviewer merges ready branches in batches, a failure on next is fi... | 5 | 237 → 98 | 39% → 57% | 161 → 234 | 49% → 16% | 87 → 28 | 1.3 → 1.0 | 3.2 → 2.9 | 1.6 → 2.7 | – → 10.1 | 0 → 10 | 153 → 68 | 0.3 → 0.3 |
| [dd807cd77](https://github.com/DbDataSync/DbDataKit/commit/dd807cd77bed14a8eac7972cc1e402a88839e86d) | 2026-12-03 | CI-31: scripts/checks.py runs every check_*.py; check_no_wip.py is premerge_no_w... | 5 | 244 → 98 | 38% → 57% | 161 → 234 | 49% → 16% | 87 → 28 | 1.3 → 1.0 | 3.2 → 2.9 | 1.6 → 2.7 | – → 10.1 | 0 → 10 | 153 → 68 | 0.3 → 0.3 |
| [cd66e3f46](https://github.com/DbDataSync/DbDataKit/commit/cd66e3f4688c05ec78c5244781a0b3893d78a3f2) | 2026-12-03 | CI-31: check_module_references.py, the serving module reference rule before any ... | 5 | 245 → 98 | 38% → 57% | 165 → 234 | 51% → 16% | 87 → 28 | 1.3 → 1.0 | 3.2 → 2.9 | 1.6 → 2.7 | – → 10.1 | 0 → 10 | 153 → 68 | 0.3 → 0.3 |
| [fa2dc5707](https://github.com/DbDataSync/DbDataKit/commit/fa2dc5707cdd108920aa376182af447d3e57fccf) | 2026-12-03 | CLOUDDEV-7: the pointer from CLAUDE.md to docs/cloud-dev.md (approved by the own... | 6 | 259 → 103 | 35% → 57% | 169 → 234 | 53% → 16% | 80 → 35 | 1.5 → 0.8 | 3.3 → 2.7 | 1.6 → 2.4 | – → 10.1 | 0 → 10 | 115 → 106 | 0.1 → 0.6 |
| [c80d1bcfd](https://github.com/DbDataSync/DbDataKit/commit/c80d1bcfd21237f31388fdc531183fd188a40311) | 2026-12-02 | ROLES: a test failure is not rerun after CI's own retry; an infrastructure failu... | 6 | 255 → 107 | 34% → 59% | 169 → 234 | 53% → 16% | 63 → 52 | 1.7 → 0.8 | 3.6 → 2.6 | 1.6 → 2.1 | – → 10.1 | 0 → 10 | 115 → 106 | 0.1 → 0.6 |
| [811eaece6](https://github.com/DbDataSync/DbDataKit/commit/811eaece6a0775a7758bead721b2f85c6465b9ef) | 2026-12-02 | CI-P4 to CI-P12: answered by the owner | 6 | 254 → 108 | 34% → 59% | 164 → 239 | 53% → 17% | 63 → 52 | 1.7 → 0.8 | 3.6 → 2.6 | 1.6 → 2.1 | – → 10.1 | 0 → 10 | 115 → 106 | 0.1 → 0.6 |
| [72a500e4e](https://github.com/DbDataSync/DbDataKit/commit/72a500e4ef5ce7bb7f1b21403a0c4935c32db8b9) | 2026-12-02 | CLAUDE.md and the console's README: no Build, Sync or Store servers in the conso... | 7 | 281 → 112 | 33% → 58% | 163 → 249 | 52% → 19% | 60 → 58 | 2.3 → 0.8 | 3.5 → 2.7 | 1.6 → 2.0 | – → 10.1 | 0 → 10 | 119 → 107 | 0.1 → 0.6 |
| [7333798c1](https://github.com/DbDataSync/DbDataKit/commit/7333798c1eb16e0ca8e6384a484baeb94681a517) | 2026-12-01 | ROLES: every question to the owner carries its context (approved by the owner) | 7 | 305 → 122 | 28% → 61% | 139 → 273 | 51% → 20% | 54 → 64 | 2.5 → 0.8 | 3.4 → 2.9 | 1.7 → 1.9 | – → 10.1 | 0 → 10 | 119 → 107 | 0.1 → 0.6 |
| [c259754af](https://github.com/DbDataSync/DbDataKit/commit/c259754afe3f888351aa1d7f661d03afe9b8d6c3) | 2026-12-01 | CI-P3: answered by the owner: yes, check_apt_cache.py joins the check lists | 7 | 305 → 122 | 28% → 61% | 138 → 274 | 51% → 20% | 54 → 64 | 2.5 → 0.8 | 3.4 → 2.9 | 1.7 → 1.9 | – → 10.1 | 0 → 10 | 119 → 107 | 0.1 → 0.6 |
| [656f9d279](https://github.com/DbDataSync/DbDataKit/commit/656f9d279eb925f3426eb6406c52fdb129a38b89) | 2026-12-01 | CI-P6: answered by the owner: yes, with the backup/<topic> row for planning or d... | 7 | 304 → 123 | 28% → 62% | 136 → 276 | 51% → 20% | 54 → 64 | 2.5 → 0.8 | 3.4 → 2.9 | 1.7 → 1.9 | – → 10.1 | 0 → 10 | 119 → 107 | 0.1 → 0.6 |
| [9b2123a13](https://github.com/DbDataSync/DbDataKit/commit/9b2123a13eba068644e9565a539353444f7d5a9c) | 2026-12-01 | ROLES: task branches start from and merge next (CI-P7), approved by the owner | 8 | 304 → 123 | 28% → 62% | 128 → 284 | 51% → 21% | 54 → 64 | 2.5 → 0.8 | 3.4 → 2.9 | 1.7 → 1.9 | – → 10.1 | 0 → 10 | 119 → 107 | 0.1 → 0.6 |
| [8e65cf3fa](https://github.com/DbDataSync/DbDataKit/commit/8e65cf3faa53a1789ec493d007cf4c3cf7a3e0ba) | 2026-12-01 | CI-P4, CI-P7: answered by the owner: yes, as recommended | 8 | 304 → 123 | 28% → 62% | 126 → 286 | 51% → 21% | 54 → 64 | 2.5 → 0.8 | 3.4 → 2.9 | 1.7 → 1.9 | – → 10.1 | 0 → 10 | 119 → 107 | 0.1 → 0.6 |
| [ed300a6d0](https://github.com/DbDataSync/DbDataKit/commit/ed300a6d00ada89b58dddf4a0d87d7499572e901) | 2026-11-30 | CI-13: the next branch: CI for next, Merge main into next, check_branches.py, th... | 8 | 301 → 126 | 27% → 63% | 122 → 290 | 52% → 21% | 48 → 70 | 2.5 → 0.9 | 3.4 → 2.9 | 1.8 → 1.9 | – → 10.1 | 0 → 10 | 113 → 113 | 0.1 → 0.6 |
| [903167ad3](https://github.com/DbDataSync/DbDataKit/commit/903167ad39bf71892ece601ec58d611820bf7c6e) | 2026-11-30 | Agent workflow: two building workers by default, more sessions on other machines... | 8 | 301 → 126 | 27% → 63% | 122 → 290 | 52% → 21% | 47 → 71 | 2.5 → 1.0 | 3.4 → 2.9 | 1.8 → 1.9 | – → 10.1 | 0 → 10 | 112 → 114 | 0.1 → 0.6 |
| [3158f5407](https://github.com/DbDataSync/DbDataKit/commit/3158f54073bfe21795e339992cb58284aa0fc225) | 2026-11-30 | Reviewer brief and ROLES.md: the session makes the merge call; a planning-only m... | 8 | 301 → 126 | 27% → 63% | 122 → 290 | 52% → 21% | 47 → 71 | 2.5 → 1.0 | 3.4 → 2.9 | 1.8 → 1.9 | – → 10.1 | 0 → 10 | 112 → 114 | 0.1 → 0.6 |
| [e105005ef](https://github.com/DbDataSync/DbDataKit/commit/e105005efa8d2fa4949c41fd7b75fc696ea3bfd9) | 2026-11-30 | CLAUDE.md: the suite is in heavy development; compatibility is designed now and ... | 8 | 301 → 126 | 27% → 63% | 122 → 290 | 52% → 21% | 46 → 72 | 2.5 → 1.0 | 3.4 → 2.9 | 1.8 → 1.8 | – → 10.1 | 0 → 10 | 111 → 115 | 0.1 → 0.6 |
| [1c83fa929](https://github.com/DbDataSync/DbDataKit/commit/1c83fa9297de9bd2725743914d0a8f7d9c574808) | 2026-11-29 | CODECLEANUP-P4: answered by the owner: Warning is fine as long as it triggers an... | 10 | 268 → 159 | 25% → 58% | 93 → 319 | 64% → 21% | 38 → 80 | 1.5 → 1.0 | 3.6 → 2.9 | 1.9 → 1.8 | – → 10.1 | 0 → 10 | 99 → 127 | 0.1 → 0.6 |
| [285d36ef8](https://github.com/DbDataSync/DbDataKit/commit/285d36ef83564c90461f9c44a90539dffd9dd57e) | 2026-11-29 | CODECLEANUP: ROLES.md names the old-plan check; agent check lists run it | 10 | 267 → 160 | 25% → 59% | 93 → 319 | 64% → 21% | 38 → 80 | 1.5 → 1.0 | 3.6 → 2.9 | 1.9 → 1.8 | – → 10.1 | 0 → 10 | 99 → 127 | 0.1 → 0.6 |
| [faeed4929](https://github.com/DbDataSync/DbDataKit/commit/faeed4929f867944e5f7869b10690e6b3ed4f0b5) | 2026-11-28 | CODECLEANUP-6: check_old_plan_refs.py, a baseline of today's references to the d... | 10 | 266 → 161 | 25% → 59% | 93 → 319 | 64% → 21% | 38 → 80 | 1.5 → 1.0 | 3.6 → 2.9 | 1.9 → 1.8 | – → 10.1 | 0 → 10 | 98 → 128 | 0.1 → 0.6 |
| [6426c58d0](https://github.com/DbDataSync/DbDataKit/commit/6426c58d0b35bc5a06022fa8687a8eed8910cdf1) | 2026-11-28 | Planning: ROLES.md names the form a removal task uses for the adapter it removes | 10 | 265 → 162 | 25% → 59% | 93 → 319 | 64% → 21% | 38 → 80 | 1.5 → 1.0 | 3.6 → 2.9 | 1.9 → 1.8 | – → 10.1 | 0 → 10 | 97 → 129 | 0.1 → 0.6 |
| [73e58c293](https://github.com/DbDataSync/DbDataKit/commit/73e58c293c973316cc79ecba7e3bea9526324c51) | 2026-11-28 | CLAUDE.md and agent briefs: sandboxing principles for new code; SANDBOX names CI... | 10 | 259 → 168 | 24% → 60% | 87 → 325 | 71% → 21% | 38 → 80 | 1.5 → 1.0 | 3.6 → 2.9 | 1.9 → 1.8 | – → 10.1 | 0 → 10 | 96 → 130 | 0.1 → 0.5 |
| [fefed1b79](https://github.com/DbDataSync/DbDataKit/commit/fefed1b79b5075820a6aed0f15b6f40fcee76c33) | 2026-11-28 | CLAUDE.md and agent briefs: look for overlapping formats, libraries and screens ... | 10 | 256 → 171 | 23% → 59% | 87 → 325 | 71% → 21% | 38 → 80 | 1.5 → 1.0 | 3.6 → 2.9 | 1.9 → 1.8 | – → 10.1 | 0 → 10 | 93 → 133 | 0.1 → 0.5 |
| [851dfdea9](https://github.com/DbDataSync/DbDataKit/commit/851dfdea9f3c1c1a6a1c717664484afb4e44ab09) | 2026-11-28 | CI: ROLES.md describes the adapter marker of a task row | 10 | 246 → 181 | 24% → 56% | 87 → 325 | 71% → 21% | 37 → 81 | 1.6 → 1.1 | 3.6 → 2.9 | 1.9 → 1.8 | – → 10.1 | 0 → 10 | 92 → 134 | 0.1 → 0.5 |
| [4baef6ccc](https://github.com/DbDataSync/DbDataKit/commit/4baef6ccc334bafab8e14651c8223db350e7c0a1) | 2026-11-28 | CLAUDE.md: a task that adds an adapter names the task that removes it | 10 | 242 → 185 | 25% → 55% | 87 → 325 | 71% → 21% | 37 → 81 | 1.6 → 1.1 | 3.6 → 2.9 | 1.9 → 1.8 | – → 10.1 | 0 → 10 | 92 → 134 | 0.1 → 0.5 |
| [84b702e53](https://github.com/DbDataSync/DbDataKit/commit/84b702e53c8403c7e2db28153454aa67510893cd) | 2026-11-28 | Planning: CLI-2 and -3 cover every Workspace use of dbdatabuild and dbdatasync; ... | 10 | 242 → 185 | 25% → 55% | 86 → 326 | 73% → 21% | 35 → 83 | 1.6 → 1.1 | 3.6 → 2.9 | 1.9 → 1.8 | – → 10.1 | 0 → 10 | 89 → 137 | 0.1 → 0.5 |
| [9cb8d1ecb](https://github.com/DbDataSync/DbDataKit/commit/9cb8d1ecbed819557051c2b1690a08a5ae97612b) | 2026-11-28 | ROLES.md: plans | 10 | 242 → 185 | 25% → 55% | 86 → 326 | 73% → 21% | 35 → 83 | 1.6 → 1.1 | 3.6 → 2.9 | 1.9 → 1.8 | – → 10.1 | 0 → 10 | 89 → 137 | 0.1 → 0.5 |
| [67b8e056d](https://github.com/DbDataSync/DbDataKit/commit/67b8e056d2648b5b071ab62d2b52578e0dabcaea) | 2026-11-28 | ROLES.md: one subject, one place | 10 | 213 → 214 | 28% → 47% | 86 → 326 | 73% → 21% | 33 → 85 | 1.7 → 1.1 | 3.6 → 2.9 | 2.0 → 1.8 | – → 10.1 | 0 → 10 | 86 → 140 | 0.1 → 0.5 |
| [e6ff3d5b0](https://github.com/DbDataSync/DbDataKit/commit/e6ff3d5b086609bd0783d8c176d4fb501f547ccb) | 2026-11-28 | Planning: parked work moves to planning/PARKED.md | 10 | 182 → 245 | 33% → 41% | 86 → 326 | 73% → 21% | 33 → 85 | 1.7 → 1.1 | 3.6 → 2.9 | 2.0 → 1.8 | – → 10.1 | 0 → 10 | 86 → 140 | 0.1 → 0.5 |
| [172df0186](https://github.com/DbDataSync/DbDataKit/commit/172df018692acfd10e8af5649a2402be32fb2e9b) | 2026-11-28 | Planning: CI, a draft subject; reviewer reruns only listed flakes | 10 | 165 → 262 | 33% → 40% | 77 → 335 | 72% → 21% | 31 → 87 | 1.7 → 1.1 | 3.7 → 2.9 | 2.0 → 1.8 | – → 10.1 | 0 → 10 | 84 → 142 | 0.1 → 0.5 |
| [c9ce38985](https://github.com/DbDataSync/DbDataKit/commit/c9ce3898583fce83c52b344b69f44187f1ac8c59) | 2026-11-26 | CLAUDE.md, worker.md: the before-push checks include check_caught_exceptions.py ... | 12 | 164 → 263 | 34% → 40% | 77 → 335 | 72% → 21% | 30 → 88 | 2.0 → 1.1 | 3.8 → 2.9 | 2.1 → 1.8 | – → 10.1 | 0 → 10 | 81 → 145 | 0.1 → 0.5 |
| [59d9ed00c](https://github.com/DbDataSync/DbDataKit/commit/59d9ed00cc1432557cf7b48b9a75d7bdde37ca0c) | 2026-11-26 | Error handling standard: docs/error-handling.md and a CLAUDE.md rule | 12 | 160 → 267 | 32% → 41% | 73 → 339 | 72% → 21% | 29 → 89 | 2.3 → 1.1 | 3.9 → 2.9 | 2.1 → 1.7 | – → 10.1 | 0 → 10 | 79 → 147 | 0.1 → 0.5 |
| [3de99a4bb](https://github.com/DbDataSync/DbDataKit/commit/3de99a4bbba51f2e17a7008095ce0a0e3b720118) | 2026-11-26 | worker.md: read the safety-rule guidance; prod is a channel like any other | 13 | 159 → 268 | 33% → 41% | 70 → 342 | 71% → 21% | 27 → 91 | 1.7 → 1.1 | 3.9 → 2.9 | 2.1 → 1.8 | – → 10.1 | 0 → 10 | 72 → 154 | 0.1 → 0.4 |
| [02362d4af](https://github.com/DbDataSync/DbDataKit/commit/02362d4aff9ee0f0d42f5de931d7ae886087e4af) | 2026-11-23 | ROLES.md: the Task rows example names no real task (owner: "Yes, change that exa... | 14 | 124 → 298 | 15% → 46% | 46 → 355 | 77% → 23% | 14 → 104 | 2.8 → 1.1 | 3.4 → 3.1 | 1.9 → 1.8 | – → 6.3 | 0 → 8 | 34 → 186 | 0.3 → 0.2 |
| [d619141e9](https://github.com/DbDataSync/DbDataKit/commit/d619141e93d1a9be9107461ed2d6c83282506ee0) | 2026-11-21 | Agents start in worktrees of their own, answered by the owner: roles change appr... | 14 | 121 → 246 | 15% → 50% | 31 → 268 | 86% → 29% | 6 → 105 | 3.5 → 1.1 | 2.2 → 3.2 | 2.5 → 1.6 | – → 15.4 | 0 → 8 | 18 → 179 | 0.2 → 0.3 |
| [ae4de5dd3](https://github.com/DbDataSync/DbDataKit/commit/ae4de5dd33fc6dda9f555eb3bca56f96a41de6c4) | 2026-11-21 | Process: few branches, one per run of tasks, merge concurrent ones locally | 14 | 121 → 246 | 15% → 50% | 31 → 268 | 86% → 29% | 3 → 108 | 3.6 → 1.1 | 2.3 → 3.2 | 1.7 → 1.7 | – → 15.4 | 0 → 8 | 8 → 189 | 0.1 → 0.3 |
| [a34b167ea](https://github.com/DbDataSync/DbDataKit/commit/a34b167ea17bbf3a01bdb79f1019c68d426b8604) | 2026-11-21 | Process: after an answer, act and report; ask the next question only when blocke... | 14 | 121 → 246 | 15% → 50% | 31 → 268 | 86% → 29% | 3 → 108 | 3.6 → 1.1 | 2.3 → 3.2 | 1.7 → 1.7 | – → 15.4 | 0 → 8 | 8 → 189 | 0.1 → 0.3 |
| [1a39f20fe](https://github.com/DbDataSync/DbDataKit/commit/1a39f20feb0c7069993562d8b300e330906d4d1a) | 2026-11-21 | Process: one thread, hold results while a question is open, name items with thei... | 14 | 121 → 246 | 15% → 50% | 31 → 268 | 86% → 29% | 3 → 108 | 3.6 → 1.1 | 2.3 → 3.2 | 1.7 → 1.7 | – → 15.4 | 0 → 8 | 8 → 189 | 0.1 → 0.3 |
| [8fba2ab5b](https://github.com/DbDataSync/DbDataKit/commit/8fba2ab5bc1bca2ccc251197c450a247d2d207e5) | 2026-11-21 | Process: short replies, one question at a time, then move on | 14 | 120 → 247 | 14% → 50% | 29 → 270 | 86% → 29% | 3 → 108 | 3.6 → 1.1 | 2.3 → 3.2 | 1.7 → 1.7 | – → 15.4 | 0 → 8 | 8 → 189 | 0.1 → 0.3 |
| [70366699d](https://github.com/DbDataSync/DbDataKit/commit/70366699d5e5e2ae6c9abc95b5f015dcc04478c7) | 2026-11-21 | Process: re-check open questions and defaults before showing them and after each... | 14 | 120 → 247 | 14% → 50% | 29 → 270 | 86% → 29% | 3 → 107 | 3.6 → 1.1 | 2.3 → 3.2 | 1.7 → 1.7 | – → 16.7 | 0 → 8 | 8 → 184 | 0.1 → 0.3 |
| [10817e927](https://github.com/DbDataSync/DbDataKit/commit/10817e927e9ec2287180930a0ccf618479e7562d) | 2026-11-20 | ROLES and worker: a finished task's references are cleared in the same commit | 14 | 116 → 250 | 11% → 51% | 18 → 274 | 92% → 33% | 3 → 106 | 3.6 → 1.1 | 2.3 → 3.2 | 1.7 → 1.7 | – → 16.7 | 0 → 7 | 8 → 184 | 0.1 → 0.3 |
| [92557bdfa](https://github.com/DbDataSync/DbDataKit/commit/92557bdfac02815d1804b169f8459a085faf2205) | 2026-11-20 | ROLES and check_plans: task rows are in priority order only; a "Follows" in a ro... | 14 | 116 → 246 | 11% → 50% | 18 → 272 | 92% → 33% | 3 → 102 | 3.6 → 1.1 | 2.3 → 3.2 | 1.7 → 1.7 | – → 18.0 | 0 → 6 | 8 → 168 | 0.1 → 0.3 |
| [25a36589f](https://github.com/DbDataSync/DbDataKit/commit/25a36589f6cd9c1292a8c58c8bc85f82672198ec) | 2026-11-20 | Review dates: each doc and planning file carries the date of its last full revie... | 14 | 116 → 246 | 11% → 50% | 18 → 272 | 92% → 33% | 3 → 102 | 3.6 → 1.1 | 2.3 → 3.2 | 1.7 → 1.7 | – → 18.0 | 0 → 6 | 6 → 170 | 0.1 → 0.3 |
| [371aff3d5](https://github.com/DbDataSync/DbDataKit/commit/371aff3d58f099107627c6511a29d45b52b9c0d7) | 2026-11-20 | ROLES: an answer written into the tasks removes its proposal at once; answered p... | 14 | 116 → 246 | 11% → 50% | 18 → 272 | 92% → 33% | 3 → 102 | 3.6 → 1.1 | 2.3 → 3.2 | 1.7 → 1.7 | – → 18.0 | 0 → 6 | 6 → 170 | 0.1 → 0.3 |
| [b2cb98c2e](https://github.com/DbDataSync/DbDataKit/commit/b2cb98c2e590845fe5b6aed869be36e691bc4a27) | 2026-11-19 | CLAUDE.md and ROLES: the files only the owner changes, and how they are protecte... | 14 | 94 → 254 | 14% → 43% | 18 → 235 | 92% → 35% | 3 → 94 | 3.6 → 1.1 | 2.3 → 3.3 | 1.7 → 1.6 | – → – | 0 → 0 | 5 → 153 | 0.1 → 0.3 |
| [f313ac09c](https://github.com/DbDataSync/DbDataKit/commit/f313ac09cc3d1d29c62ec656295853d993f408ae) | 2026-11-19 | ROLES and CLAUDE.md: showing proposed text applies to docs and planning, not cod... | 14 | 94 → 254 | 14% → 43% | 18 → 235 | 92% → 35% | 3 → 94 | 3.6 → 1.1 | 2.3 → 3.3 | 1.7 → 1.6 | – → – | 0 → 0 | 5 → 153 | 0.1 → 0.3 |
| [5d9f96c10](https://github.com/DbDataSync/DbDataKit/commit/5d9f96c108171515f4c843f820f4c9cb91254fe3) | 2026-11-19 | ROLES and CLAUDE.md: how a session talks with the owner | 14 | 94 → 237 | 14% → 40% | 18 → 161 | 92% → 49% | 3 → 90 | 3.6 → 1.2 | 2.3 → 3.3 | 1.7 → 1.6 | – → – | 0 → 0 | 5 → 153 | 0.1 → 0.3 |
| [3a7b826a6](https://github.com/DbDataSync/DbDataKit/commit/3a7b826a6b1aa4b54f6b44312a8ed3b63fe74557) | 2026-11-19 | Planning: docs/architecture.md carries the planned and in-progress architecture ... | 14 | 94 → 236 | 14% → 39% | 18 → 160 | 92% → 49% | 3 → 88 | 3.6 → 1.2 | 2.3 → 3.2 | 1.7 → 1.5 | – → – | 0 → 0 | 5 → 153 | 0.1 → 0.3 |
| [d111f2087](https://github.com/DbDataSync/DbDataKit/commit/d111f208786ef362a853f058887171bc87643609) | 2026-11-19 | Planning: COMMANDLINES for review; docs say planned CLI removals plainly; the pr... | 14 | 85 → 244 | 14% → 38% | 17 → 161 | 92% → 49% | 3 → 87 | 3.6 → 1.3 | 2.3 → 3.2 | 1.7 → 1.6 | – → – | 0 → 0 | 5 → 153 | 0.1 → 0.3 |
| [823bf15bc](https://github.com/DbDataSync/DbDataKit/commit/823bf15bcfe481e1f929117f4255cef9cac010d2) | 2026-11-19 | Planning: a new request starts in planning; subjects AGENTACCESS and CLOUDDEV fo... | 14 | 65 → 260 | 17% → 35% | 9 → 169 | 80% → 53% | 3 → 87 | 3.6 → 1.3 | 2.3 → 3.2 | 1.7 → 1.6 | – → – | 0 → 0 | 5 → 153 | 0.1 → 0.3 |
| [c40b424af](https://github.com/DbDataSync/DbDataKit/commit/c40b424af8826671e07c1d7b0deaf3c3f06b96b0) | 2026-11-18 | CI paths: document which changes start which workflow and the reviewer's plannin... | 14 | 62 → 255 | 18% → 33% | 9 → 157 | 80% → 51% | 0 → 61 | – → 2.3 | – → 3.5 | – → 1.7 | – → – | 0 → 0 | 0 → 120 | – → 0.1 |
| [e497c0088](https://github.com/DbDataSync/DbDataKit/commit/e497c00883c1a5339835b8ad938a04c1c4f97f02) | 2026-11-18 | Planning: the reviewer and workers always work in a worktree of their own, never... | 14 | 61 → 256 | 18% → 33% | 6 → 157 | 50% → 52% | 0 → 61 | – → 2.3 | – → 3.5 | – → 1.7 | – → – | 0 → 0 | 0 → 120 | – → 0.1 |
| [4304a5f7a](https://github.com/DbDataSync/DbDataKit/commit/4304a5f7a5a88ad61873eda4fa5e3db73b7f7ebb) | 2026-11-18 | Planning: planning and documentation only changes go straight to main through th... | 14 | 55 → 262 | 9% → 35% | 1 → 162 | 0% → 53% | 0 → 61 | – → 2.3 | – → 3.5 | – → 1.7 | – → – | 0 → 0 | 0 → 120 | – → 0.1 |
| [48557d4bb](https://github.com/DbDataSync/DbDataKit/commit/48557d4bbdb0257071e91b2493f9ebb1128b0abc) | 2026-11-18 | Planning: where the old plans are (the cutover commit 127c80e8, the last old tre... | 14 | 38 → 279 | 11% → 33% | 0 → 163 | – → 52% | 0 → 60 | – → 2.3 | – → 3.5 | – → 1.6 | – → – | 0 → 0 | 0 → 120 | – → 0.1 |
| [4e71780e5](https://github.com/DbDataSync/DbDataKit/commit/4e71780e52730973713941b9fe3b1070e04c1057) | 2026-11-18 | Planning: nothing stays only on one machine: every commit is pushed when made, a... | 14 | 34 → 283 | 12% → 33% | 0 → 163 | – → 52% | 0 → 60 | – → 2.3 | – → 3.5 | – → 1.6 | – → – | 0 → 0 | 0 → 120 | – → 0.1 |
| [38bd7b220](https://github.com/DbDataSync/DbDataKit/commit/38bd7b2201d05bdacf0dd517291768103e15a4fb) | 2026-11-18 | Planning: ROLES covers the audit's process findings P4, P5 and P7 | 14 | 34 → 281 | 12% → 33% | 0 → 163 | – → 52% | 0 → 60 | – → 2.3 | – → 3.5 | – → 1.6 | – → – | 0 → 0 | 0 → 119 | – → 0.1 |
| [4fcc360c7](https://github.com/DbDataSync/DbDataKit/commit/4fcc360c723e37a1a870239400ad01d5ad9962b6) | 2026-11-18 | Planning: the working process: owner, sessions, workers and the reviewer; branch... | 14 | 16 → 297 | 0% → 32% | 0 → 159 | – → 54% | 0 → 60 | – → 2.3 | – → 3.5 | – → 1.6 | – → – | 0 → 0 | 0 → 119 | – → 0.1 |
| [e859eae30](https://github.com/DbDataSync/DbDataKit/commit/e859eae30ae95705aa58997d3c59f027d53fa509) | 2026-11-17 | Planning: CERTIFICATES follows the owner's notes (CA certificates on user-facing... | 14 | 16 → 297 | 0% → 32% | 0 → 159 | – → 54% | 0 → 60 | – → 2.3 | – → 3.5 | – → 1.6 | – → – | 0 → 0 | 0 → 119 | – → 0.1 |
| [16a785c33](https://github.com/DbDataSync/DbDataKit/commit/16a785c336b6c9a70bb98817ba25e59c9374e9b5) | 2026-11-17 | Planning: CODECLEANUP-6 to CODECLEANUP-11 remove the old plan and row references... | 14 | 10 → 303 | 0% → 31% | 0 → 157 | – → 53% | 0 → 60 | – → 2.3 | – → 3.5 | – → 1.6 | – → – | 0 → 0 | 0 → 119 | – → 0.1 |
| [6a4fe4301](https://github.com/DbDataSync/DbDataKit/commit/6a4fe43019445bd52bf090ce451eb7d2df91f2e4) | 2026-11-17 | Planning: CERTIFICATES restores the enterprise certificate work (AD CS, trust li... | 14 | 0 → 313 | – → 30% | 0 → 157 | – → 53% | 0 → 60 | – → 2.3 | – → 3.5 | – → 1.6 | – → – | 0 → 0 | 0 → 119 | – → 0.1 |
| [127c80e89](https://github.com/DbDataSync/DbDataKit/commit/127c80e89700f324624d8448c4da12d7999cd928) | 2026-11-17 | Planning: replace docs/plans with planning/ subjects, roles and the wip check | 14 | 0 → 313 | – → 30% | 0 → 157 | – → 53% | 0 → 60 | – → 2.3 | – → 3.5 | – → 1.6 | – → – | 0 → 0 | 0 → 119 | – → 0.1 |

</details>

GitHub API calls in this run: 121.

## Tests retried in the last 7 days

85 test(s), from 93 retry report(s). Flaky: passed on the retry. Failed: failed twice.

| Test | Suite | Flaky | Failed | Where | Last | First failure |
| --- | --- | --- | --- | --- | --- | --- |
| DbDataKit.Server.Tests.ConsoleDeployTests.A_build_is_staged_in_prod_as_Build_and_stage_asks_like_in_any_channel_and_nothing_is_served_or_checked | DbDataKit.Server.Tests | 12 | 1 | DbDataKit CI / console-test-windows-latest, DbDataKit CI / kit-test-windows-latest, Promotion / kit-test-windows-latest, Pull request / kit-test-windows-latest | [2026-12-05](https://github.com/DbDataSync/DbDataKit/actions/runs/47508552787) | Assert.Equal() Failure: Values differ Expected: Tuple (null, 1) Actual: Tuple (1, null) |
| DbDataKit.Hosting.Tests.OutboundHostTests.The_telemetry_endpoint_is_added_and_the_export_goes_through_the_gate | DbDataKit.Hosting.Tests | 9 | 0 | Promotion / shared-tests-test-windows-latest, Pull request / shared-tests-test-windows-latest, Shared CI / shared-tests-test-windows-latest | [2026-12-04](https://github.com/DbDataSync/DbDataKit/actions/runs/47272345843) | Assert.Single() Failure: The collection was empty |
| DbDataRunner.Tests.OwnershipApiTests.The_paired_client_a_build_server_uses_reads_changes_and_reports_and_a_viewer_pairing_is_refused_in_words(engine: "Postgres"... | DbDataRunner.Tests | 0 | 5 | Promotion / runner-engines, Pull request / runner-engines, Pull request / runner-state-mssql, Pull request / runner-state-sqlite, Pull request / runner-test | [2026-12-07](https://github.com/DbDataSync/DbDataKit/actions/runs/47867239273) | Assert.Equal() Failure: Collections differ ↓ (pos 0) Expected: <generated> [Tuple ("old", 2026-11-07T12:15:00.0000000+00:00, False)] Actual: IListSelectIterator... |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.Two_refreshes_with_parallel_at_once_lock_per_load_on_their_own_sessions(name: "sqlserver") | DbDataBuild.Tests.Conformance | 0 | 4 | Promotion / build-conformance-full, Pull request / build-conformance-apply-sqlserver | [2026-12-05](https://github.com/DbDataSync/DbDataKit/actions/runs/47463946897) | deploy failed (1): dbdatabuild connection deploy \| effect: Target writes (DDL and/or data, as the plan states) \| reads/writes: P⇒S \| lane: deploy \| connecti... |
| DbDataKit.Serving.Tests.ModuleReferenceRulesTests.A_module_project_reaches_data_only_through_the_serving_core(module: "Authoring.Server") | DbDataKit.Serving.Abstractions.Tests | 0 | 4 | Pull request / shared-tests-test-ubuntu-latest, Pull request / shared-tests-test-windows-latest, Shared CI / shared-tests-test-ubuntu-latest, Shared CI / shared... | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47025044417) | Assert.Empty() Failure: Collection was not empty Collection: [DbDataKit.Authoring.Server: project: references DbDataKit.Connections.DuckDb (DbDataKit.Authoring.... |
| DbDataKit.Serving.Tests.ModuleReferenceRulesTests.A_module_project_reaches_data_only_through_the_serving_core(module: "Views") | DbDataKit.Serving.Abstractions.Tests | 0 | 4 | Pull request / shared-tests-test-ubuntu-latest, Pull request / shared-tests-test-windows-latest, Shared CI / shared-tests-test-ubuntu-latest, Shared CI / shared... | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47025044417) | Assert.Empty() Failure: Collection was not empty Collection: [DbDataKit.Views: project: references DbDataKit.Connections.DuckDb (DbDataKit.Views -> DbDataKit.Se... |
| DbDataKit.Serving.Tests.ModuleReferenceRulesTests.A_module_project_reaches_data_only_through_the_serving_core(module: "Views.Hosting") | DbDataKit.Serving.Abstractions.Tests | 0 | 4 | Pull request / shared-tests-test-ubuntu-latest, Pull request / shared-tests-test-windows-latest, Shared CI / shared-tests-test-ubuntu-latest, Shared CI / shared... | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47025044417) | Assert.Empty() Failure: Collection was not empty Collection: [DbDataKit.Views.Hosting: project: references DbDataKit.Connections.DuckDb (DbDataKit.Views.Hosting... |
| DbDataRunner.Tests.OwnershipApiTests.The_paired_client_a_build_server_uses_reads_changes_and_reports_and_a_viewer_pairing_is_refused_in_words(engine: "MsSql") | DbDataRunner.Tests | 0 | 4 | Promotion / runner-engines, Pull request / runner-engines, Pull request / runner-state-mssql, Pull request / runner-state-sqlite | [2026-12-07](https://github.com/DbDataSync/DbDataKit/actions/runs/47867239273) | Assert.Equal() Failure: Collections differ ↓ (pos 0) Expected: <generated> [Tuple ("old", 2026-11-07T12:15:00.0000000+00:00, False)] Actual: IListSelectIterator... |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.Status_and_monitor_warn_when_a_plan_is_overdue_or_slow_and_name_the_slowest_load(name: "sqlserver") | DbDataBuild.Tests.Conformance | 0 | 3 | Promotion / build-conformance-full | [2026-12-04](https://github.com/DbDataSync/DbDataKit/actions/runs/47440847377) | Assert.Contains() Failure: Sub-string not found String: "dbdatabuild connection monitor \| effect"··· Not found: "SLOW: the last run of plan e took" |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.Two_refreshes_at_once_lock_per_load_and_on_busy_decides_what_the_second_does_and_a_deploy_is_kept_out(name: ... | DbDataBuild.Tests.Conformance | 0 | 3 | Promotion / build-conformance-full | [2026-12-04](https://github.com/DbDataSync/DbDataKit/actions/runs/47440847377) | Assert.Contains() Failure: Sub-string not found String: "dbdatabuild connection refresh \| effect"··· Not found: "skipped: marts.s_slow.default (busy)" |
| DbDataBuild.Tests.Conformance.FanInFanOutTemplateConformanceTests.Two_shop_systems_land_in_one_table_on_both_engines_and_the_report_built_on_both_agrees_with_th... | DbDataBuild.Tests.Conformance | 0 | 3 | Pull request / build-conformance-templates | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47051750294) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataRunner.Tests.OwnershipApiTests.The_paired_client_a_build_server_uses_reads_changes_and_reports_and_a_viewer_pairing_is_refused_in_words(engine: "Sqlite") | DbDataRunner.Tests | 0 | 3 | Promotion / runner-engines, Promotion / runner-test, Promotion / runner-windows-servers-2 | [2026-12-07](https://github.com/DbDataSync/DbDataKit/actions/runs/47839252503) | Assert.Equal() Failure: Collections differ ↓ (pos 0) Expected: <generated> [Tuple ("old", 2026-11-07T12:15:00.0000000+00:00, False)] Actual: IListSelectIterator... |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.A_second_apply_started_while_the_first_is_running_is_refused_and_both_leave_the_target_consistent(name: "sql... | DbDataBuild.Tests.Conformance | 0 | 2 | Promotion / build-conformance-full | [2026-12-04](https://github.com/DbDataSync/DbDataKit/actions/runs/47440847377) | an apply while another apply is running should have been refused: dbdatabuild connection deploy \| effect: Target writes (DDL and/or data, as the plan states) \... |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.An_apply_whose_connection_is_killed_mid_step_fails_cleanly_and_the_plan_resumes(name: "sqlserver") | DbDataBuild.Tests.Conformance | 0 | 2 | Promotion / build-conformance-full | [2026-12-04](https://github.com/DbDataSync/DbDataKit/actions/runs/47440847377) | Assert.NotEqual() Failure: Values are equal Expected: Not 0 Actual: 0 |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.The_first_Ctrl_C_stops_an_apply_after_the_step_that_is_running_and_the_plan_resumes(name: "sqlserver") | DbDataBuild.Tests.Conformance | 0 | 2 | Promotion / build-conformance-full | [2026-12-04](https://github.com/DbDataSync/DbDataKit/actions/runs/47440847377) | exit 0 dbdatabuild connection deploy \| effect: Target writes (DDL and/or data, as the plan states) \| reads/writes: P⇒S \| lane: deploy \| connection: sqlserve... |
| DbDataKit.Delivery.Tests.EmailChannelTests.A_server_that_does_not_offer_starttls_is_refused_for_a_starttls_channel_and_the_login_is_never_sent | DbDataKit.Delivery.Tests | 2 | 0 | Promotion / shared-tests-test-ubuntu-latest, Shared CI / shared-tests-test-ubuntu-latest | [2026-12-04](https://github.com/DbDataSync/DbDataKit/actions/runs/47286114273) | System.InvalidOperationException : Collection was modified; enumeration operation may not execute. |
| DbDataKit.Runner.Execution.Tests.SandboxedTaskTests.In_the_launchers_container_a_hosted_task_has_no_network_no_login_and_only_its_folders_and_reaches_its_slot_t... | DbDataKit.Runner.Execution.Tests | 0 | 2 | Sandbox wslc check (Windows Server 2025) / sandbox-wslc | [2026-12-04](https://github.com/DbDataSync/DbDataKit/actions/runs/47257522812) | Failed: TaskFailure { Kind = Permanent, Message = The sandbox launcher did not run the task: The relay in the container of the image dbdatakit-sandbox-dotnet:ci... |
| DbDataKit.Secrets.Windows.Tests.DpapiKeyProtectorTests.A_key_protected_for_the_machine_round_trips_through_a_key_ring | DbDataKit.Secrets.Windows.Tests | 2 | 0 | Pull request / shared-tests-test-windows-latest, Pull request / shared-tests-test-windows-latest-rest | [2026-12-05](https://github.com/DbDataSync/DbDataKit/actions/runs/47562428251) | DbDataKit.Secrets.Store.KeyPermissionException : The secret key directory 'C:\Users\runneradmin\AppData\Local\Temp\dbdata-secrets-gp2i5v5t.dco\keys' has an acce... |
| DbDataKit.Server.Servers.Tests.SyncOnRunnerLoadsTests.A_bulk_load_of_twenty_segments_whose_drain_process_is_killed_after_the_twelfth_is_finished_by_the_next_dra... | DbDataKit.Server.Servers.Tests | 2 | 0 | Pull request / console-servers, Pull request / kit-servers | [2026-12-05](https://github.com/DbDataSync/DbDataKit/actions/runs/47513775308) | Waited 120 s for the batch of 20 segments to be completed on the runner. 1.1 s: databases 12.2 s: runtime package installed 12.2 s: connections and replications... |
| DbDataKit.Server.Tests.ConsoleRunnerTests.A_call_that_is_not_a_row_of_the_table_is_refused_for_an_administrator_as_a_console_is_not_their_client(method: "POST",... | DbDataKit.Server.Tests | 0 | 2 | DbDataKit CI / kit-test-windows-latest, Pull request / kit-test-windows-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47183966145) | DbDataKit.Web.Trust.IncompatibleServerException : The service is draining for a restart or update, so changes are paused. |
| DbDataKit.Server.Tests.ServerStartupTests.A_listen_setting_that_is_a_list_makes_the_server_listen_on_every_address_of_it | DbDataKit.Server.Tests | 1 | 1 | Pull request / console-test-windows-latest, Pull request / kit-test-ubuntu-latest | [2026-12-07](https://github.com/DbDataSync/DbDataKit/actions/runs/47767374385) | the server stopped instead of serving |
| runner.spec.ts:38 › the console pairs with a runner, runs, pauses and resumes a task, shows a gone instance, and stages and activates a package version with a l... | DbDataKit.Server.Web.Tests | 0 | 2 | Pull request / kit-playwright | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47002100253) | Error: expect(locator).toContainText(expected) failed Locator: locator('[data-testid="runner-task"][data-task="sample/dev/tally"]').getByTestId('runner-task-las... |
| DbDataKit.Views.Tests.WidgetSchemaTests.Every_bad_widget_map_the_schema_can_express_is_invalid_under_it_and_the_others_are_valid_so_the_cases_say_so_honestly | DbDataKit.Views.Tests | 2 | 0 | Promotion / shared-tests-test-ubuntu-latest-rest, Shared CI / shared-tests-test-ubuntu-latest | [2026-12-05](https://github.com/DbDataSync/DbDataKit/actions/runs/47518848132) | widgets/bad/image-by-url.json is valid under the schema; the case says schema: true |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.A_plan_run_with_parallel_3_ends_with_the_same_data_and_states_as_one_at_a_time_and_the_independent_loads_ove... | DbDataBuild.Tests.Conformance | 1 | 0 | Promotion / build-conformance-full | [2026-12-04](https://github.com/DbDataSync/DbDataKit/actions/runs/47440847377) | parallel 3 took 00:00:01.2039473, one at a time 00:00:01.3526948 (pauses 00:00:01.1560000 in all) |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.A_refresh_on_the_runner_reports_the_models_it_loaded_as_the_runs_lineage(name: "sqlserver") | DbDataBuild.Tests.Conformance | 0 | 1 | Pull request / build-conformance-apply-sqlserver | [2026-12-05](https://github.com/DbDataSync/DbDataKit/actions/runs/47463946897) | Microsoft.Data.SqlClient.SqlException : A connection was successfully established with the server, but then an error occurred during the pre-login handshake. (p... |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.A_refresh_then_its_checks_a_failing_not_null_is_a_fail_with_sample_keys_and_a_block_and_fixing_the_data_clea... | DbDataBuild.Tests.Conformance | 1 | 0 | Pull request / build-conformance-apply | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47009576186) | refresh with checks failed (1): { "schema": "dbdatabuild.output/1", "command": "connection", "tool_version": "0.4.0", "exit_code": 1, "ok": false, "data": {}, "... |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.An_administrator_repairs_a_key_map_with_a_dry_run_first_and_every_applied_repair_is_recorded_with_who_and_wh... | DbDataBuild.Tests.Conformance | 1 | 0 | Pull request / build-conformance-apply-sqlserver | [2026-12-05](https://github.com/DbDataSync/DbDataKit/actions/runs/47457335443) | refresh after the reseed failed (1): dbdatabuild connection refresh \| effect: Target writes (data only) \| reads/writes: P⇒D \| lane: refresh \| connection: sq... |
| DbDataBuild.Tests.Conformance.TemplateConformanceTests.A_template_builds_on_the_engine_and_every_mart_matches_duckdb(name: "sqlserver", template: "chinook") | DbDataBuild.Tests.Conformance | 0 | 1 | Pull request / build-conformance-templates | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47051750294) | Microsoft.Data.SqlClient.SqlException : A connection was successfully established with the server, but then an error occurred during the pre-login handshake. (p... |
| DbDataBuild.Tests.Unit.CommandReferenceTests.The_command_reference_in_docs_is_the_one_generated_from_the_command_tree | DbDataBuild.Tests.Unit | 0 | 1 | Pull request / build-unit-ubuntu-latest | [2026-12-05](https://github.com/DbDataSync/DbDataKit/actions/runs/47513775308) | Assert.Equal() Failure: Strings differ ↓ (pos 44622) Expected: ···" to nothing) \|\n\| `--confirm-replace` `<te"··· Actual: ···" to nothing) \|\n\| `--project` ... |
| DbDataGateway.Tests.Config.AppsModuleTests.A_custom_page_is_served_at_its_address_to_the_people_with_a_role_and_its_rows_are_fetched_by_the_shell_as_the_person | DbDataGateway.Tests | 1 | 0 | Pull request / gateway-windows | [2026-12-04](https://github.com/DbDataSync/DbDataKit/actions/runs/47262080430) | Assert.Equal() Failure: Values differ Expected: Found Actual: InternalServerError |
| DbDataGateway.Tests.Config.ManagementTests.A_catalog_with_a_cache_section_is_published_in_format_2_and_refused_while_a_live_instance_reads_only_format_1 | DbDataGateway.Tests | 0 | 1 | Pull request / gateway-windows | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47058617630) | DbDataKit.Web.Trust.IncompatibleServerException : 127.0.0.1:62943 did not report a management API version, so it is not a server this console can manage. |
| DbDataGateway.Tests.Config.ViewsModuleTests.A_gateway_with_no_delivery_channels_enqueues_by_the_kind_the_console_stored_and_sends_nothing_itself | DbDataGateway.Tests | 1 | 0 | Pull request / gateway-windows | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47053153883) | Assert.Equal() Failure: Strings differ Expected: "sent" Actual: null |
| DbDataGateway.Tests.Config.ViewsModuleTests.Two_people_of_the_home_open_the_published_dashboard_and_the_one_without_the_data_sources_group_is_refused_in_words | DbDataGateway.Tests | 1 | 0 | DbDataGateway CI / gateway-windows | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47165456213) | Assert.Contains() Failure: Sub-string not found String: "The widget took longer than 30 seconds and was sto"··· Not found: "analysts" |
| DbDataGateway.Tests.Flight.HandshakeRaceTests.Many_handshakes_never_fail_with_cancelled | DbDataGateway.Tests | 0 | 1 | Pull request / gateway-windows | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47050376676) | Grpc.Core.RpcException : Status(StatusCode="Unknown", Detail="Bad gRPC response. HTTP status code: 409") |
| DbDataKit.Agents.Tests.AgentPublishingTests.A_promotion_with_the_model_slot_unbound_is_refused_naming_it_and_a_binding_lets_it_through(engine: "Postgres") | DbDataKit.Agents.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47060680138) | Npgsql.PostgresException : 57P01: terminating connection due to administrator command |
| DbDataKit.Agents.Tests.AgentPublishingTests.A_runner_target_takes_agents_and_skills_and_refuses_the_policy_and_a_newer_format_is_refused(engine: "Postgres") | DbDataKit.Agents.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47060680138) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Apps.Bundling.Tests.SandboxedBuildTests.In_the_launchers_container_a_build_cannot_read_the_servers_state_folder_or_connect_anywhere_and_says_so | DbDataKit.Apps.Bundling.Tests | 1 | 0 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-05](https://github.com/DbDataSync/DbDataKit/actions/runs/47457335443) | Assert.Contains() Failure: Sub-string not found String: "The sandbox launcher did not run the build: The co"··· Not found: "The bundler refused the source." |
| DbDataKit.Authoring.Tests.WorkspaceApiTests.A_file_too_big_or_not_text_is_refused_and_a_file_that_is_a_folder_is_named | DbDataKit.Authoring.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47048969314) | System.Threading.Tasks.TaskCanceledException : The operation was canceled. ---- System.Threading.Tasks.TaskCanceledException : The operation was canceled. -----... |
| DbDataKit.Config.Git.Tests.GitRemotePusherTests.With_the_remote_down_the_commit_succeeds_the_status_shows_the_failure_and_the_push_catches_up_when_it_returns | DbDataKit.Config.Git.Tests | 1 | 0 | Shared CI / shared-tests-test-windows-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47036869618) | Assert.True() Failure Expected: True Actual: False |
| DbDataKit.Delivery.Tests.DeliveryServiceTests.A_permanent_failure_parks_the_message_at_once_with_the_servers_words_and_a_throw_is_a_temporary_error(engine: "Pos... | DbDataKit.Delivery.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47058617630) | Npgsql.PostgresException : 57P01: terminating connection due to administrator command |
| DbDataKit.Delivery.Tests.DeliveryServiceTests.A_temporary_failure_is_retried_with_back_off_and_parked_after_the_limit(engine: "Postgres") | DbDataKit.Delivery.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47058617630) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Delivery.Tests.SubscriptionTests.A_removed_channel_is_a_problem_the_subscription_shows_and_a_good_run_clears_it(engine: "Postgres") | DbDataKit.Delivery.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47058617630) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Delivery.Tests.SubscriptionTests.A_render_that_fails_sends_nothing_tells_the_owner_and_the_subscription_tries_again_at_its_next_time(engine: "Postgres... | DbDataKit.Delivery.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47058617630) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Delivery.Tests.SubscriptionTests.A_subscriber_who_lost_access_gets_nothing_the_subscription_stops_and_says_why_to_them_and_the_owner(engine: "Postgres... | DbDataKit.Delivery.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47058617630) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Delivery.Tests.SubscriptionTests.The_inline_preview_is_stored_and_edited(engine: "Postgres") | DbDataKit.Delivery.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47058617630) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Delivery.Tests.SubscriptionTests.Two_runners_take_a_due_subscription_once_and_a_runner_that_was_down_takes_it_once(engine: "Postgres") | DbDataKit.Delivery.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47058617630) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Delivery.Tests.ViewsExportTaskTests.A_host_without_a_browser_fails_the_task_with_the_setting_named(engine: "Postgres") | DbDataKit.Delivery.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47058617630) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Delivery.Tests.ViewsExportTaskTests.A_subscriber_who_lost_access_is_a_result_and_a_failing_render_completes_with_failures(engine: "Postgres") | DbDataKit.Delivery.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47058617630) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Delivery.Tests.ViewsExportTaskTests.The_input_sends_one_subscription_now_and_an_unknown_one_fails_the_run(engine: "Postgres") | DbDataKit.Delivery.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47058617630) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Runner.Execution.Tests.TaskExecutorTests.A_process_that_crashes_after_its_end_message_keeps_the_outcome_it_reported(engine: "Postgres") | DbDataKit.Runner.Execution.Tests | 1 | 0 | Pull request / shared-tests-test-ubuntu-latest | [2026-12-02](https://github.com/DbDataSync/DbDataKit/actions/runs/46881591630) | Failed: ProcessExited The process exited with code 137 without sending the end message. (exit 137) [Information] Started sample/prod/crashes-after-end version 1... |
| DbDataKit.Runner.Tests.SchedulerTests.The_loop_runs_no_more_tasks_at_once_than_its_setting(engine: "Sqlite") | DbDataKit.Runner.Tests | 1 | 0 | Pull request / shared-tests-test-windows-latest-state | [2026-12-05](https://github.com/DbDataSync/DbDataKit/actions/runs/47453547347) | System.TimeoutException : Gave up waiting for 1 runs to have started. in flight: item 1 a Running, lease until 2026-10-24T12:01:30.0000000+00:00 in flight: item... |
| DbDataKit.Server.Servers.Tests.GroupJoinByTokenTests.Gateways_of_one_group_share_the_key_and_the_ports_and_Runners_of_one_group_share_the_key(engine: "mssql") | DbDataKit.Server.Servers.Tests | 0 | 1 | Pull request / kit-servers | [2026-12-04](https://github.com/DbDataSync/DbDataKit/actions/runs/47273548273) | The server exited with 2 before it answered at https://127.0.0.1:42203/health: The configuration is not valid (1 error(s)): error DBP-106 Gateway:flightsql:list... |
| DbDataKit.Server.Servers.Tests.GroupJoinByTokenTests.Gateways_of_one_group_share_the_key_and_the_ports_and_Runners_of_one_group_share_the_key(engine: "postgres"... | DbDataKit.Server.Servers.Tests | 0 | 1 | Pull request / kit-servers | [2026-12-04](https://github.com/DbDataSync/DbDataKit/actions/runs/47273548273) | The server exited with 2 before it answered at https://127.0.0.1:35739/health: The configuration is not valid (1 error(s)): error DBP-106 Gateway:flightsql:list... |
| DbDataKit.Server.Tests.AgentAdministersIdentityHomeTests.An_agent_administers_the_identity_home_as_the_person_and_each_change_waits_for_them | DbDataKit.Server.Tests | 0 | 1 | Pull request / kit-test-windows-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47058617630) | System.UnauthorizedAccessException : Access to the path 'b9388252c6effcc40c0469bb2be3de3968ca2a' is denied. |
| DbDataKit.Server.Tests.ConsoleConfigRepositoryTests.Reverting_a_commit_restores_the_file | DbDataKit.Server.Tests | 0 | 1 | Pull request / kit-test-windows-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47058617630) | Assert.Equal() Failure: Strings differ ↓ (pos 13) Expected: "connection: 2\nname: crm\nhost: a\n" Actual: "connection: 2\r\nname: crm\r\nhost: a\r\n" ↑ (pos 13) |
| DbDataKit.Server.Tests.ConsoleDeployTests.A_package_with_no_preflight_is_served_in_prod_as_before_and_the_deploy_says_nothing_was_checked | DbDataKit.Server.Tests | 0 | 1 | Pull request / kit-test-windows-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47159076675) | DbDataKit.Web.Trust.PairingFailedException : 127.0.0.1:57054 could not be reached for pairing (TaskCanceledException). ---- System.Threading.Tasks.TaskCanceledE... |
| DbDataKit.Server.Tests.ConsoleFederationTests.One_person_signs_in_to_two_consoles_and_is_the_same_user_in_both_servers_audit | DbDataKit.Server.Tests | 1 | 0 | Pull request / kit-test-windows-latest | [2026-12-02](https://github.com/DbDataSync/DbDataKit/actions/runs/46947360734) | Assert.NotNull() Failure: Value is null |
| DbDataKit.Server.Tests.ConsoleRunnerTests.A_viewer_of_the_console_is_refused_by_the_relay_on_every_route_above_reading(row: "GET api/v1/runs/{id}/answer") | DbDataKit.Server.Tests | 0 | 1 | DbDataKit CI / kit-test-windows-latest | [2026-12-05](https://github.com/DbDataSync/DbDataKit/actions/runs/47462302867) | DbDataKit.Web.Trust.IncompatibleServerException : The service is draining for a restart or update, so changes are paused. |
| DbDataKit.Server.Tests.ConsoleRunnerTests.Only_the_documented_management_calls_of_a_runner_are_relayed_even_for_an_administrator(method: "POST", path: "api/v1/t... | DbDataKit.Server.Tests | 0 | 1 | Pull request / kit-test-windows-latest | [2026-12-04](https://github.com/DbDataSync/DbDataKit/actions/runs/47377062048) | DbDataKit.Web.Trust.IncompatibleServerException : The service is draining for a restart or update, so changes are paused. |
| DbDataKit.Server.Tests.ConsoleRunnerTests.What_the_runner_lets_the_console_grant_limits_an_administrator_there | DbDataKit.Server.Tests | 0 | 1 | DbDataKit CI / kit-test-windows-latest | [2026-12-04](https://github.com/DbDataSync/DbDataKit/actions/runs/47309642447) | DbDataKit.Web.Trust.IncompatibleServerException : The service is draining for a restart or update, so changes are paused. |
| DbDataKit.Server.Tests.ServerStartupTests.A_clean_start_leaves_no_failure_file | DbDataKit.Server.Tests | 0 | 1 | Pull request / console-test-windows-latest | [2026-12-07](https://github.com/DbDataSync/DbDataKit/actions/runs/47767374385) | the server stopped instead of serving |
| DbDataKit.Server.Tests.ServerStartupTests.With_no_port_configured_the_server_takes_a_free_port_of_its_sub_block_and_keeps_it_after_a_restart | DbDataKit.Server.Tests | 0 | 1 | Pull request / console-test-windows-latest | [2026-12-07](https://github.com/DbDataSync/DbDataKit/actions/runs/47767374385) | the server stopped instead of serving |
| identity-home.spec.ts:89 › the serving layer signs a person in with no console running, and the administrator's console signs them in through it | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / kit-playwright | [2026-12-04](https://github.com/DbDataSync/DbDataKit/actions/runs/47273548273) | Error: https://localhost:8497/health/live did not answer. Output: The configuration is not valid (1 error(s)): error DBP-106 Gateway:flightsql:listen (server.ya... |
| join-by-command.spec.ts:39 › adding a server by the command the console makes › the command made on the screen joins a Runner, which is then listed ready, and a... | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-07](https://github.com/DbDataSync/DbDataKit/actions/runs/47767374385) | Error: expect(received).toBe(expected) // Object.is equality Expected: "dbdatarunner" Received: "dbdatakit-runner" |
| DbDataKit.Serving.FlightSql.Tests.ServerTests.A_client_may_ask_for_a_compression_and_the_rows_are_the_same(compression: "zstd") | DbDataKit.Serving.FlightSql.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest | [2026-12-02](https://github.com/DbDataSync/DbDataKit/actions/runs/46965181496) | Grpc.Core.RpcException : Status(StatusCode="Cancelled", Detail="Call canceled by the client.", DebugException="System.OperationCanceledException: The operation ... |
| DbDataKit.Views.Export.Tests.ExporterTests.A_page_that_says_it_cannot_be_drawn_is_refused_in_its_words | DbDataKit.Views.Export.Tests | 0 | 1 | Pull request / shared-views-export-windows-latest | [2026-12-05](https://github.com/DbDataSync/DbDataKit/actions/runs/47452913409) | Assert.Equal() Failure: Strings differ ↓ (pos 0) Expected: "page" Actual: "cancelled" ↑ (pos 0) |
| DbDataKit.Views.Export.Tests.ExporterTests.The_layouts_paper_is_the_pdfs_page_size | DbDataKit.Views.Export.Tests | 0 | 1 | Pull request / shared-views-export-windows-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47060680138) | DbDataKit.Views.Export.ExportException : the export was cancelled. ---- System.OperationCanceledException : The operation was canceled. |
| DbDataRunner.Tests.PublishApiTests.A_publisher_uploads_only_a_changed_file_stages_and_the_staged_version_runs_only_after_activation(engine: "Sqlite") | DbDataRunner.Tests | 0 | 1 | Pull request / runner-windows | [2026-12-02](https://github.com/DbDataSync/DbDataKit/actions/runs/46965181496) | DbDataKit.Runner.Client.RunnerClientException : The runner refused the file Cronos.dll (409): The service is draining for a restart or update, so changes are pa... |
| DbDataRunner.Tests.PublishApiTests.A_read_slot_a_channel_leaves_unbound_reads_prods_binding_and_a_write_slot_is_refused_naming_slot_and_channel | DbDataRunner.Tests | 0 | 1 | Pull request / runner-windows | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47029486757) | {"error":"The service is draining for a restart or update, so changes are paused."} |
| DbDataRunner.Tests.RunnerMetadataTests.A_channel_with_no_version_reads_any_slot_it_binds_while_another_channel_holds_a_version | DbDataRunner.Tests | 0 | 1 | Pull request / runner-windows | [2026-12-02](https://github.com/DbDataSync/DbDataKit/actions/runs/46963996778) | Assert.Equal() Failure: Values differ Expected: NotFound Actual: Conflict |
| DbDataRunner.Tests.RunnerMetadataTests.A_read_is_refused_for_a_slot_the_package_does_not_declare_a_call_that_names_no_person_and_the_generic_run_route | DbDataRunner.Tests | 1 | 0 | Pull request / runner-windows | [2026-12-02](https://github.com/DbDataSync/DbDataKit/actions/runs/46970859985) | DbDataKit.Web.Trust.PairingFailedException : 127.0.0.1:64544 could not be reached for pairing (TaskCanceledException). ---- System.Threading.Tasks.TaskCanceledE... |
| DbDataRunner.Tests.StagingServerTests.A_staged_publish_alone_is_not_scheduled_and_the_default_mode_of_an_integration_is_stage | DbDataRunner.Tests | 0 | 1 | Pull request / runner-windows | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47050376676) | DbDataKit.Web.Trust.IncompatibleServerException : The service is draining for a restart or update, so changes are paused. |
| DbDataSync.Drivers.ArrowFlightSql.Tests.FlightSqlIntegrationTests.A_Server_That_Cannot_Bind_Parameters_Falls_Back_To_Inline_Literals | DbDataSync.Drivers.ArrowFlightSql.Tests | 1 | 0 | Pull request / sync-dotnet | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47148100455) | System.InvalidOperationException : Failed to perform DoPut operation ---- Grpc.Core.RpcException : Status(StatusCode="Cancelled", Detail="", DebugException="Sys... |
| DbDataWorkspace.Tests.WorkspaceBuildEngineTests.The_engine_compiles_the_starter_on_a_copy_and_the_draft_is_untouched | DbDataWorkspace.Tests | 0 | 1 | Pull request / workspace-test-windows-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47139739726) | DbDataKit.Web.Trust.IncompatibleServerException : 127.0.0.1:62757 did not report a management API version, so it is not a server this console can manage. |
| DbDataWorkspace.Tests.WorkspaceBuildEngineTests.The_engine_lowers_one_model_of_the_starter_read_only | DbDataWorkspace.Tests | 0 | 1 | Pull request / workspace-test-windows-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47139739726) | DbDataKit.Web.Trust.IncompatibleServerException : 127.0.0.1:62761 did not report a management API version, so it is not a server this console can manage. |
| DbDataWorkspace.Tests.WorkspaceBuildEngineTests.The_engine_refuses_to_package_a_starter_with_nothing_compiled_and_packages_it_once_the_compiled_files_are_in_the... | DbDataWorkspace.Tests | 0 | 1 | Pull request / workspace-test-windows-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47139739726) | System.TimeoutException : the build did not finish |
| DbDataWorkspace.Tests.WorkspaceBuildEngineTests.The_engine_samples_the_starter_on_generated_rows | DbDataWorkspace.Tests | 0 | 1 | Pull request / workspace-test-windows-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47139739726) | DbDataKit.Web.Trust.IncompatibleServerException : 127.0.0.1:62765 did not report a management API version, so it is not a server this console can manage. |
| DbDataWorkspace.Tests.WorkspaceBuildKindTests.A_build_project_starts_as_the_starter_template_titled_for_it_and_its_draft_checks_sound | DbDataWorkspace.Tests | 0 | 1 | Pull request / workspace-test-windows-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47139739726) | DbDataKit.Web.Trust.IncompatibleServerException : 127.0.0.1:62724 did not report a management API version, so it is not a server this console can manage. |
| DbDataWorkspace.Tests.WorkspaceBuildKindTests.A_damaged_model_file_is_reported_with_its_code_file_and_line_by_the_tool_itself | DbDataWorkspace.Tests | 0 | 1 | Pull request / workspace-test-windows-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47139739726) | DbDataKit.Web.Trust.IncompatibleServerException : 127.0.0.1:62716 did not report a management API version, so it is not a server this console can manage. |
| DbDataWorkspace.Tests.WorkspaceBuildKindTests.The_check_runs_in_the_draft_and_writes_nothing_there | DbDataWorkspace.Tests | 0 | 1 | Pull request / workspace-test-windows-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47139739726) | DbDataKit.Web.Trust.IncompatibleServerException : 127.0.0.1:62732 did not report a management API version, so it is not a server this console can manage. |
| DbDataWorkspace.Tests.WorkspaceBuildLineageTests.The_real_program_gives_the_lineage_of_the_starter_template_whole_and_followed_to_the_raw_table | DbDataWorkspace.Tests | 0 | 1 | Pull request / workspace-test-windows-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47139739726) | DbDataKit.Web.Trust.IncompatibleServerException : 127.0.0.1:62505 did not report a management API version, so it is not a server this console can manage. |
| DbDataWorkspace.Tests.WorkspaceBuildVerbsTests.A_new_model_is_written_and_its_definition_updated_offline | DbDataWorkspace.Tests | 0 | 1 | Pull request / workspace-test-windows-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47139739726) | System.DllNotFoundException : Unable to load DLL 'polyglot_sql_ffi' or one of its dependencies: The specified module could not be found. (0x8007007E) |
| DbDataWorkspace.Tests.WorkspaceBuildVerbsTests.After_a_compile_the_loads_the_semantic_models_the_refresh_plans_and_the_plans_are_shown | DbDataWorkspace.Tests | 0 | 1 | Pull request / workspace-test-windows-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47139739726) | System.DllNotFoundException : Unable to load DLL 'polyglot_sql_ffi' or one of its dependencies: The specified module could not be found. (0x8007007E) |
| DbDataWorkspace.Tests.WorkspaceBuildVerbsTests.The_project_updates_offline_and_a_check_after_it_finds_nothing | DbDataWorkspace.Tests | 0 | 1 | Pull request / workspace-test-windows-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47139739726) | System.DllNotFoundException : Unable to load DLL 'polyglot_sql_ffi' or one of its dependencies: The specified module could not be found. (0x8007007E) |
| DbDataWorkspace.Tests.WorkspaceBuildVerbsTests.The_tests_are_listed_and_run_offline | DbDataWorkspace.Tests | 0 | 1 | Pull request / workspace-test-windows-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47139739726) | System.DllNotFoundException : Unable to load DLL 'polyglot_sql_ffi' or one of its dependencies: The specified module could not be found. (0x8007007E) |
