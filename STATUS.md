# Status

Written 2026-12-09 15:41 UTC from `next` at [3f972c92ac](https://github.com/DbDataSync/DbDataKit/commit/3f972c92ac15c812f3aaad5e6a8ce8870b73e9a7) (committed 2026-12-07 18:15 UTC). It counts on `next`, which holds all planning: planning pushed to `main` reaches it by the workflow "Merge main into next", and the task branches merge into it. A task is merged when its row has left its subject and a commit on `next` names it.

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
| [b4063b48e](https://github.com/DbDataSync/DbDataKit/commit/b4063b48ea0365eee972e299ffdb4db5a83f2f49) | 2026-12-05 | Workers build the option they recommend when it fits within the task, with four ... | 4 | 256 → 50 | 51% → 24% | 332 → 46 | 24% → 21% | 105 → 7 | 1.1 → 1.1 | 3.2 → 2.6 | 1.6 → 4.1 | 15.4 → 1.7 | 8 → 2 | 179 → 29 | 0.3 → 0.1 |
| [e438835b7](https://github.com/DbDataSync/DbDataKit/commit/e438835b75ac22a3c693bb374f84026cbc0bf8f3) | 2026-12-05 | CLAUDE.md: the ODBC tests are named by their libraries, not "Kit" (approved by t... | 4 | 246 → 60 | 50% → 35% | 266 → 113 | 29% → 14% | 105 → 7 | 1.1 → 1.1 | 3.2 → 2.6 | 1.6 → 4.1 | 15.4 → 1.7 | 8 → 2 | 179 → 29 | 0.3 → 0.1 |
| [a57f08b55](https://github.com/DbDataSync/DbDataKit/commit/a57f08b553285e3355f6f67dd17299135932a884) | 2026-12-03 | Planning: a separate process outside the architecture's list is the owner's deci... | 6 | 236 → 97 | 39% → 57% | 160 → 234 | 49% → 16% | 89 → 26 | 1.1 → 0.9 | 3.2 → 2.8 | 1.6 → 2.7 | – → 10.1 | 0 → 10 | 153 → 68 | 0.3 → 0.3 |
| [a92ef81b6](https://github.com/DbDataSync/DbDataKit/commit/a92ef81b635fee7d51b2b567b990b6addf70b80e) | 2026-12-03 | Planning: workers check where the code is headed before changing it | 6 | 236 → 97 | 39% → 57% | 160 → 234 | 49% → 16% | 89 → 26 | 1.1 → 0.9 | 3.2 → 2.8 | 1.6 → 2.7 | – → 10.1 | 0 → 10 | 153 → 68 | 0.3 → 0.3 |
| [b99190afc](https://github.com/DbDataSync/DbDataKit/commit/b99190afc3ba19fcfd0cd444cbee5b8bb6acee6c) | 2026-12-03 | CI-31: CLAUDE.md and ROLES.md name scripts/checks.py and premerge_no_wip.py | 6 | 235 → 98 | 39% → 57% | 160 → 234 | 49% → 16% | 88 → 27 | 1.2 → 1.0 | 3.2 → 2.8 | 1.5 → 2.8 | – → 10.1 | 0 → 10 | 153 → 68 | 0.3 → 0.3 |
| [ec32ff373](https://github.com/DbDataSync/DbDataKit/commit/ec32ff373e502f087fc8d516b787479d165e6510) | 2026-12-03 | Planning: CLAUDE.md names the batch branch and the drafting worker's branch | 6 | 237 → 98 | 39% → 57% | 161 → 234 | 49% → 16% | 87 → 28 | 1.3 → 1.0 | 3.2 → 2.9 | 1.6 → 2.7 | – → 10.1 | 0 → 10 | 153 → 68 | 0.3 → 0.3 |
| [85548f6e6](https://github.com/DbDataSync/DbDataKit/commit/85548f6e6dae5acc7216a4ca3f3cd3d786550994) | 2026-12-03 | Planning: the reviewer merges ready branches in batches, a failure on next is fi... | 6 | 237 → 98 | 39% → 57% | 161 → 234 | 49% → 16% | 87 → 28 | 1.3 → 1.0 | 3.2 → 2.9 | 1.6 → 2.7 | – → 10.1 | 0 → 10 | 153 → 68 | 0.3 → 0.3 |
| [dd807cd77](https://github.com/DbDataSync/DbDataKit/commit/dd807cd77bed14a8eac7972cc1e402a88839e86d) | 2026-12-03 | CI-31: scripts/checks.py runs every check_*.py; check_no_wip.py is premerge_no_w... | 6 | 244 → 98 | 38% → 57% | 161 → 234 | 49% → 16% | 87 → 28 | 1.3 → 1.0 | 3.2 → 2.9 | 1.6 → 2.7 | – → 10.1 | 0 → 10 | 153 → 68 | 0.3 → 0.3 |
| [cd66e3f46](https://github.com/DbDataSync/DbDataKit/commit/cd66e3f4688c05ec78c5244781a0b3893d78a3f2) | 2026-12-03 | CI-31: check_module_references.py, the serving module reference rule before any ... | 6 | 245 → 98 | 38% → 57% | 165 → 234 | 51% → 16% | 87 → 28 | 1.3 → 1.0 | 3.2 → 2.9 | 1.6 → 2.7 | – → 10.1 | 0 → 10 | 153 → 68 | 0.3 → 0.3 |
| [fa2dc5707](https://github.com/DbDataSync/DbDataKit/commit/fa2dc5707cdd108920aa376182af447d3e57fccf) | 2026-12-03 | CLOUDDEV-7: the pointer from CLAUDE.md to docs/cloud-dev.md (approved by the own... | 6 | 259 → 103 | 35% → 57% | 169 → 234 | 53% → 16% | 80 → 35 | 1.5 → 0.8 | 3.3 → 2.7 | 1.6 → 2.4 | – → 10.1 | 0 → 10 | 115 → 106 | 0.1 → 0.6 |
| [c80d1bcfd](https://github.com/DbDataSync/DbDataKit/commit/c80d1bcfd21237f31388fdc531183fd188a40311) | 2026-12-02 | ROLES: a test failure is not rerun after CI's own retry; an infrastructure failu... | 7 | 255 → 107 | 34% → 59% | 169 → 234 | 53% → 16% | 63 → 52 | 1.7 → 0.8 | 3.6 → 2.6 | 1.6 → 2.1 | – → 10.1 | 0 → 10 | 115 → 106 | 0.1 → 0.6 |
| [811eaece6](https://github.com/DbDataSync/DbDataKit/commit/811eaece6a0775a7758bead721b2f85c6465b9ef) | 2026-12-02 | CI-P4 to CI-P12: answered by the owner | 7 | 254 → 108 | 34% → 59% | 164 → 239 | 53% → 17% | 63 → 52 | 1.7 → 0.8 | 3.6 → 2.6 | 1.6 → 2.1 | – → 10.1 | 0 → 10 | 115 → 106 | 0.1 → 0.6 |
| [72a500e4e](https://github.com/DbDataSync/DbDataKit/commit/72a500e4ef5ce7bb7f1b21403a0c4935c32db8b9) | 2026-12-02 | CLAUDE.md and the console's README: no Build, Sync or Store servers in the conso... | 7 | 281 → 112 | 33% → 58% | 163 → 249 | 52% → 19% | 60 → 58 | 2.3 → 0.8 | 3.5 → 2.7 | 1.6 → 2.0 | – → 10.1 | 0 → 10 | 119 → 107 | 0.1 → 0.6 |
| [7333798c1](https://github.com/DbDataSync/DbDataKit/commit/7333798c1eb16e0ca8e6384a484baeb94681a517) | 2026-12-01 | ROLES: every question to the owner carries its context (approved by the owner) | 8 | 305 → 122 | 28% → 61% | 139 → 273 | 51% → 20% | 54 → 64 | 2.5 → 0.8 | 3.4 → 2.9 | 1.7 → 1.9 | – → 10.1 | 0 → 10 | 119 → 107 | 0.1 → 0.6 |
| [c259754af](https://github.com/DbDataSync/DbDataKit/commit/c259754afe3f888351aa1d7f661d03afe9b8d6c3) | 2026-12-01 | CI-P3: answered by the owner: yes, check_apt_cache.py joins the check lists | 8 | 305 → 122 | 28% → 61% | 138 → 274 | 51% → 20% | 54 → 64 | 2.5 → 0.8 | 3.4 → 2.9 | 1.7 → 1.9 | – → 10.1 | 0 → 10 | 119 → 107 | 0.1 → 0.6 |
| [656f9d279](https://github.com/DbDataSync/DbDataKit/commit/656f9d279eb925f3426eb6406c52fdb129a38b89) | 2026-12-01 | CI-P6: answered by the owner: yes, with the backup/<topic> row for planning or d... | 8 | 304 → 123 | 28% → 62% | 136 → 276 | 51% → 20% | 54 → 64 | 2.5 → 0.8 | 3.4 → 2.9 | 1.7 → 1.9 | – → 10.1 | 0 → 10 | 119 → 107 | 0.1 → 0.6 |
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
| [84b702e53](https://github.com/DbDataSync/DbDataKit/commit/84b702e53c8403c7e2db28153454aa67510893cd) | 2026-11-28 | Planning: CLI-2 and -3 cover every Workspace use of dbdatabuild and dbdatasync; ... | 11 | 242 → 185 | 25% → 55% | 86 → 326 | 73% → 21% | 35 → 83 | 1.6 → 1.1 | 3.6 → 2.9 | 1.9 → 1.8 | – → 10.1 | 0 → 10 | 89 → 137 | 0.1 → 0.5 |
| [9cb8d1ecb](https://github.com/DbDataSync/DbDataKit/commit/9cb8d1ecbed819557051c2b1690a08a5ae97612b) | 2026-11-28 | ROLES.md: plans | 11 | 242 → 185 | 25% → 55% | 86 → 326 | 73% → 21% | 35 → 83 | 1.6 → 1.1 | 3.6 → 2.9 | 1.9 → 1.8 | – → 10.1 | 0 → 10 | 89 → 137 | 0.1 → 0.5 |
| [67b8e056d](https://github.com/DbDataSync/DbDataKit/commit/67b8e056d2648b5b071ab62d2b52578e0dabcaea) | 2026-11-28 | ROLES.md: one subject, one place | 11 | 213 → 214 | 28% → 47% | 86 → 326 | 73% → 21% | 33 → 85 | 1.7 → 1.1 | 3.6 → 2.9 | 2.0 → 1.8 | – → 10.1 | 0 → 10 | 86 → 140 | 0.1 → 0.5 |
| [e6ff3d5b0](https://github.com/DbDataSync/DbDataKit/commit/e6ff3d5b086609bd0783d8c176d4fb501f547ccb) | 2026-11-28 | Planning: parked work moves to planning/PARKED.md | 11 | 182 → 245 | 33% → 41% | 86 → 326 | 73% → 21% | 33 → 85 | 1.7 → 1.1 | 3.6 → 2.9 | 2.0 → 1.8 | – → 10.1 | 0 → 10 | 86 → 140 | 0.1 → 0.5 |
| [172df0186](https://github.com/DbDataSync/DbDataKit/commit/172df018692acfd10e8af5649a2402be32fb2e9b) | 2026-11-28 | Planning: CI, a draft subject; reviewer reruns only listed flakes | 11 | 165 → 262 | 33% → 40% | 77 → 335 | 72% → 21% | 31 → 87 | 1.7 → 1.1 | 3.7 → 2.9 | 2.0 → 1.8 | – → 10.1 | 0 → 10 | 84 → 142 | 0.1 → 0.5 |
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

GitHub API calls in this run: 117.

## Tests retried in the last 7 days

The retry reports could not be read: Command '['gh', 'api', 'repos/DbDataSync/DbDataKit/actions/artifacts/15695388764/zip']' returned non-zero exit status 1.
