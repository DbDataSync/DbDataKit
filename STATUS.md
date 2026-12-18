# Status

Written 2026-12-18 01:09 UTC from `dev` at [b366c5302a](https://github.com/DbDataSync/DbDataKit/commit/b366c5302a6ff2ad94d3e896c8edff8e50924d2b) (committed 2026-12-18 01:08 UTC). It counts on `dev`, which holds all planning: sessions commit planning to it, and the task branches merge into it. A task is merged when its row has left its subject and a commit on `dev` names it.

Statuses: **merged**; **ready**, its branch `backup/<slug>-<n>` has no wip file left (waiting for the reviewer); **in progress**, its branch has one; **blocked**, a task it depends on is not merged; **not started**; **unknown**, in no subject and named by no commit.

## Totals

252 open tasks in 46 subjects: 2 ready, 4 in progress, 105 blocked, 141 not started. 0 open proposed decisions.

New task rows, by where they come from: this week 28 (owner 23, follow-up 0, new work 4, unknown 1); last week 22 (owner 13, follow-up 1, new work 7, unknown 1). Weeks start on Monday, UTC; "How the work goes" has every week.

## Plans

| Plan | Tasks | Merged | Ready | In progress | Blocked | Not started | Unknown |
| --- | --- | --- | --- | --- | --- | --- | --- |
| [CONTAINERS](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/plans/CONTAINERS.md) | 44 | 33 | 0 | 1 | 5 | 5 | 0 |
| [CIFLOW](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/plans/CIFLOW.md) | 11 | 11 | 0 | 0 | 0 | 0 | 0 |
| [AGENTDEV](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/plans/AGENTDEV.md) | 22 | 18 | 0 | 0 | 1 | 3 | 0 |
| [SEEDSANDSAMPLES](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/plans/SEEDSANDSAMPLES.md) | 14 | 11 | 0 | 0 | 3 | 0 | 0 |
| [SYNCDONE](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/plans/SYNCDONE.md) | 7 | 2 | 0 | 0 | 1 | 4 | 0 |

Each plan's tasks: `python3 -I scripts/plan_status.py <NAME> --base dev`, where ready counts as in progress.

## Subjects

In the order of the index. Open tasks are the rows of the subject's task table.

| Subject | Index status | Open tasks | Ready | In progress | Blocked | Not started | Open proposals |
| --- | --- | --- | --- | --- | --- | --- | --- |
| [CTRIMAGE](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/CTRIMAGE.md) | active | 3 | 0 | 0 | 1 | 2 | 0 |
| [CTRHOST](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/CTRHOST.md) | next | 5 | 0 | 1 | 2 | 2 | 0 |
| [CTRSANDBOX](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/CTRSANDBOX.md) | queued | 2 | 0 | 0 | 2 | 0 | 0 |
| [KERBEROS](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/KERBEROS.md) | queued | 2 | 0 | 0 | 0 | 2 | 0 |
| [ODBCPROXY](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/ODBCPROXY.md) | queued | 2 | 0 | 0 | 0 | 2 | 0 |
| [INSTALLER](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/INSTALLER.md) | active | 4 | 0 | 1 | 1 | 2 | 0 |
| [TRUSTZONES](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/TRUSTZONES.md) | next | 13 | 0 | 0 | 9 | 4 | 0 |
| [CERTIFICATES](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/CERTIFICATES.md) | active | 0 | 0 | 0 | 0 | 0 | 0 |
| [ALERTING](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/ALERTING.md) | queued | 6 | 0 | 0 | 4 | 2 | 0 |
| [DATAQUALITY](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/DATAQUALITY.md) | queued | 6 | 0 | 0 | 2 | 4 | 0 |
| [AUTHORING](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/AUTHORING.md) | queued | 13 | 0 | 0 | 2 | 11 | 0 |
| [SYNCAUTHORING](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/SYNCAUTHORING.md) | queued | 1 | 0 | 0 | 0 | 1 | 0 |
| [PAGEFORMAT](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/PAGEFORMAT.md) | queued | 16 | 0 | 0 | 12 | 4 | 0 |
| [PUBLISHING](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/PUBLISHING.md) | queued | 7 | 0 | 0 | 1 | 6 | 0 |
| [SUBSCRIPTIONS](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/SUBSCRIPTIONS.md) | queued | 3 | 0 | 0 | 3 | 0 | 0 |
| [REPORTCATALOGS](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/REPORTCATALOGS.md) | queued | 4 | 0 | 0 | 3 | 1 | 0 |
| [APPHOSTING](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/APPHOSTING.md) | queued | 7 | 0 | 0 | 3 | 4 | 0 |
| [BACKUPRESTORE](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/BACKUPRESTORE.md) | queued | 6 | 0 | 0 | 3 | 3 | 0 |
| [KNOWLEDGE](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/KNOWLEDGE.md) | queued | 11 | 0 | 0 | 10 | 1 | 0 |
| [CHANNELS](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/CHANNELS.md) | queued | 6 | 0 | 0 | 1 | 5 | 0 |
| [SEMANTICS](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/SEMANTICS.md) | queued | 8 | 0 | 0 | 1 | 7 | 0 |
| [MASTERDATA](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/MASTERDATA.md) | queued | 9 | 0 | 0 | 3 | 6 | 0 |
| [RUNNER](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/RUNNER.md) | queued | 6 | 0 | 0 | 0 | 6 | 0 |
| [CODECLEANUP](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/CODECLEANUP.md) | queued | 15 | 0 | 0 | 6 | 9 | 0 |
| [FABRICSERVING](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/FABRICSERVING.md) | open design | 0 | 0 | 0 | 0 | 0 | 0 |
| [AGENTTOOLS](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/AGENTTOOLS.md) | queued | 7 | 0 | 0 | 2 | 5 | 0 |
| [SAMPLEDATA](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/SAMPLEDATA.md) | queued | 5 | 0 | 0 | 3 | 2 | 0 |
| [CLI](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/CLI.md) | queued | 11 | 0 | 0 | 4 | 7 | 0 |
| [DOCSREVIEW](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/DOCSREVIEW.md) | queued | 6 | 0 | 0 | 3 | 3 | 0 |
| [WORKSPACEISOLATION](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/WORKSPACEISOLATION.md) | queued | 1 | 0 | 0 | 0 | 1 | 0 |
| [ERRORDETAILS](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/ERRORDETAILS.md) | queued | 9 | 0 | 0 | 5 | 4 | 0 |
| [PLUGINS](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/PLUGINS.md) | open design | 0 | 0 | 0 | 0 | 0 | 0 |
| [SANDBOX](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/SANDBOX.md) | active | 17 | 0 | 0 | 5 | 12 | 0 |
| [CI](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/CI.md) | queued | 7 | 0 | 1 | 0 | 6 | 0 |
| [SYNC](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/SYNC.md) | queued | 4 | 0 | 0 | 1 | 3 | 0 |
| [CONNECTIONS](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/CONNECTIONS.md) | queued | 1 | 0 | 0 | 1 | 0 | 0 |
| [INTEGRATIONS](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/INTEGRATIONS.md) | open design | 0 | 0 | 0 | 0 | 0 | 0 |
| [ACTIONS](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/ACTIONS.md) | queued | 4 | 0 | 0 | 4 | 0 | 0 |
| [AGENTS](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/AGENTS.md) | queued | 5 | 0 | 0 | 2 | 3 | 0 |
| [TESTING](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/TESTING.md) | queued | 6 | 0 | 0 | 1 | 5 | 0 |
| [BUILD](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/BUILD.md) | queued | 1 | 0 | 0 | 1 | 0 | 0 |
| [LINEAGE](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/LINEAGE.md) | queued | 1 | 0 | 0 | 0 | 1 | 0 |
| [SEEDS](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/SEEDS.md) | queued | 6 | 0 | 0 | 2 | 4 | 0 |
| [CONFIG](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/CONFIG.md) | needs review | 1 | 1 | 0 | 0 | 0 | 0 |
| [IDENTITY](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/IDENTITY.md) | needs review | 4 | 1 | 0 | 2 | 1 | 0 |
| [CODEQUALITY](https://github.com/DbDataSync/DbDataKit/blob/b366c5302a6ff2ad94d3e896c8edff8e50924d2b/planning/CODEQUALITY.md) | needs review | 1 | 0 | 1 | 0 | 0 | 0 |
| **Total** | | **252** | **2** | **4** | **105** | **141** | **0** |

## Trend

A task is opened on the day its row first appears in a subject and closed on the day it leaves it (merged, moved to another subject under a new id, or dropped). The rows of the first commit of `planning/` are the backlog it started with. Read from the first-parent history of `dev`, by the day each commit landed.

From 2026-11-17, the first commit of `planning/`, to 2026-12-18: one point per day (UTC).

```mermaid
xychart-beta
    title "Tasks opened (bars) and closed (line) per day"
    x-axis ["11-17", "11-18", "11-19", "11-20", "11-21", "11-22", "11-23", "11-24", "11-25", "11-26", "11-27", "11-28", "11-29", "11-30", "12-01", "12-02", "12-03", "12-04", "12-05", "12-06", "12-07", "12-08", "12-09", "12-10", "12-11", "12-12", "12-13", "12-14", "12-15", "12-16", "12-17", "12-18"]
    y-axis "Tasks" 0 --> 106
    bar [0, 61, 38, 13, 5, 2, 12, 14, 6, 9, 1, 106, 25, 18, 10, 17, 29, 12, 17, 40, 5, 0, 0, 9, 2, 2, 4, 4, 9, 14, 3, 0]
    line [0, 14, 3, 2, 13, 8, 21, 4, 7, 17, 3, 92, 16, 17, 5, 24, 20, 19, 22, 19, 5, 0, 0, 16, 4, 7, 2, 4, 21, 8, 9, 2]
```

```mermaid
xychart-beta
    title "Open tasks at the end of each day"
    x-axis ["11-17", "11-18", "11-19", "11-20", "11-21", "11-22", "11-23", "11-24", "11-25", "11-26", "11-27", "11-28", "11-29", "11-30", "12-01", "12-02", "12-03", "12-04", "12-05", "12-06", "12-07", "12-08", "12-09", "12-10", "12-11", "12-12", "12-13", "12-14", "12-15", "12-16", "12-17", "12-18"]
    y-axis "Open tasks" 0 --> 278
    line [169, 216, 251, 262, 254, 248, 239, 249, 248, 240, 238, 252, 261, 262, 267, 260, 269, 262, 257, 278, 278, 278, 278, 271, 269, 264, 266, 266, 254, 260, 254, 252]
```

<details><summary>The numbers</summary>

| Day | Opened | Closed | Open at the end of the day |
| --- | --- | --- | --- |
| 2026-12-18 | 0 | 2 | 252 |
| 2026-12-17 | 3 | 9 | 254 |
| 2026-12-16 | 14 | 8 | 260 |
| 2026-12-15 | 9 | 21 | 254 |
| 2026-12-14 | 4 | 4 | 266 |
| 2026-12-13 | 4 | 2 | 266 |
| 2026-12-12 | 2 | 7 | 264 |
| 2026-12-11 | 2 | 4 | 269 |
| 2026-12-10 | 9 | 16 | 271 |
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

Weekly, from the week of 2026-11-16 (weeks start on Monday, UTC), from the git history of `dev` and the GitHub API. Nothing here is filled in by hand. How each number is read: `scripts/status_measures.py`.

### Where new task rows come from

Each task row the first time it appears in a subject, by the commit that added it: **owner**, the message holds the owner's marker ("(approved by the owner)" or "answered by the owner"); **follow-up**, the message starts with another task's id; **new work**, a `Planning:` commit, one that starts with a subject's slug, or one that starts with the row's own id; **unknown**, anything else. The 169 rows of the first commit of `planning/` are the backlog it started with.

```mermaid
xychart-beta
    title "New task rows (bars) and follow-ups among them (line)"
    x-axis ["11-16", "11-23", "11-30", "12-07", "12-14"]
    y-axis "Rows" 0 --> 169
    bar [123, 169, 130, 22, 28]
    line [18, 48, 63, 14, 23]
```

| Week | New rows | Owner | Follow-up | New work | Unknown |
| --- | --- | --- | --- | --- | --- |
| 2026-12-14 | 28 | 23 | 0 | 4 | 1 |
| 2026-12-07 | 22 | 13 | 1 | 7 | 1 |
| 2026-11-30 | 130 | 57 | 6 | 49 | 18 |
| 2026-11-23 | 169 | 43 | 5 | 121 | 0 |
| 2026-11-16 | 123 | 17 | 1 | 104 | 1 |

### Answers that changed what was built

Each proposal an owner's answer names (a commit "<ids>: answered by the owner: <answer>"), the first time: **confirmed** when the answer says confirmed, as built, agreed or as it is, or names the option the proposal said was built; **changed** when it names another option or says something else; **unknown** when the commit gives no answer, or names an option and the proposal's built option cannot be read. The rate is changed against confirmed and changed.

```mermaid
xychart-beta
    title "Proposals answered (bars) and changed (line)"
    x-axis ["11-16", "11-23", "11-30", "12-07", "12-14"]
    y-axis "Proposals" 0 --> 307
    bar [40, 59, 307, 90, 55]
    line [21, 11, 54, 36, 7]
```

| Week | Answered | Confirmed | Changed | Unknown | Rate changed |
| --- | --- | --- | --- | --- | --- |
| 2026-12-14 | 55 | 39 | 7 | 9 | 15% |
| 2026-12-07 | 90 | 48 | 36 | 6 | 43% |
| 2026-11-30 | 307 | 203 | 54 | 50 | 21% |
| 2026-11-23 | 59 | 16 | 11 | 32 | 41% |
| 2026-11-16 | 40 | 4 | 21 | 15 | 84% |

### Review pull requests

Each merged pull request from a branch `work/*` (the reviewer's batches, into `dev` (named `next` before), and into `main` before it existed), in the week it merged: the hours from the first commit of its branch to the merge, the CI rounds it took (each head commit CI ran on for the pull request, plus each rerun; API) and the tasks it brought (the task ids that start its commits' messages).

```mermaid
xychart-beta
    title "Hours from a review branch's first commit to its merge (median)"
    x-axis ["11-16", "11-23", "11-30", "12-07", "12-14"]
    y-axis "Hours" 0 --> 2.8
    bar [2.8, 1.4, 1.0, 0.7, 0.8]
```

| Week | Reviews | Hours to merge (median) | CI rounds (mean) | Tasks per review (mean) |
| --- | --- | --- | --- | --- |
| 2026-12-14 | 6 | 0.8 | 1.7 | 1.3 |
| 2026-12-07 | 14 | 0.7 | 2.1 | 1.8 |
| 2026-11-30 | 79 | 1.0 | 2.9 | 1.8 |
| 2026-11-23 | 27 | 1.4 | 3.7 | 1.7 |
| 2026-11-16 | 12 | 2.8 | 3.0 | 2.1 |

### From dev to main

Each Promotion run on `test` (on `next` before `test` existed) that moved `main` (API), in the week it ended: the hours from the oldest merge of a pull request into `dev` (named `next` before) it brought to the run's end. The first run of the period is left out, since what it brought is not known. Failed: the Promotion runs that ended in failure, in the week they started.

```mermaid
xychart-beta
    title "Hours a merge into dev waits for main (median)"
    x-axis ["11-16", "11-23", "11-30", "12-07", "12-14"]
    y-axis "Hours" 0 --> 6.3
    bar [0, 0, 6.3, 1.4, 2.2]
```

| Week | Promotions | Wait in hours (median) | Failed runs |
| --- | --- | --- | --- |
| 2026-12-14 | 12 | 2.2 | 0 |
| 2026-12-07 | 10 | 1.4 | 8 |
| 2026-11-30 | 6 | 6.3 | 8 |
| 2026-11-23 | 0 | – | 0 |
| 2026-11-16 | 0 | – | 0 |

### Lead time of a task

Each task, in the week `main` first held it: the days from the first commit whose message starts with its id to that moment (the merge of a pull request into `main`, or the Promotion run that brought a merge into `dev`; API).

```mermaid
xychart-beta
    title "Days from a task's first commit to main (median)"
    x-axis ["11-16", "11-23", "11-30", "12-07", "12-14"]
    y-axis "Days" 0 --> 1
    bar [0.3, 0.1, 0.6, 0.2, 0.2]
```

| Week | Tasks on main | Lead time in days (median) |
| --- | --- | --- |
| 2026-12-14 | 46 | 0.2 |
| 2026-12-07 | 32 | 0.2 |
| 2026-11-30 | 119 | 0.6 |
| 2026-11-23 | 69 | 0.1 |
| 2026-11-16 | 32 | 0.3 |

### Flaky tests

From `docs/ci-flakes.md`: **found**, the entries added; **fixed**, the entries whose Fix cell first says "fix merged", with the days from the entry's First seen date to that commit (median); **open**, the entries listed and not fixed at the end of the week. **Commits** and **lines**: the commits whose message holds `Flaky test:` and the lines they changed. **Retried jobs**: the CI jobs that retried a test (their retry reports; the API keeps them for a limited time, so older weeks show –). **Reruns**: the reruns of the review pull requests' runs, which the reviewer starts only for a failure that matches a known flake (API).

```mermaid
xychart-beta
    title "Flaky tests found (bars) and fixed (line)"
    x-axis ["11-16", "11-23", "11-30", "12-07", "12-14"]
    y-axis "Tests" 0 --> 42
    bar [0, 18, 42, 5, 2]
    line [0, 13, 16, 6, 2]
```

| Week | Found | Fixed | Days open (median) | Open at the end | Commits | Lines | Retried jobs | Reruns |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 2026-12-14 | 2 | 2 | 7.1 | 28 | 5 | 795 | 64 | 0 |
| 2026-12-07 | 5 | 6 | 1.0 | 27 | 0 | 0 | 31 | 5 |
| 2026-11-30 | 42 | 16 | 1.4 | 28 | 0 | 0 | 83 | 15 |
| 2026-11-23 | 18 | 13 | 0.9 | 5 | 0 | 0 | 0 | 12 |
| 2026-11-16 | 0 | 0 | – | 0 | 0 | 0 | 0 | 8 |

### Changes of the working instructions

Each commit since the first week that changed `CLAUDE.md`, `planning/ROLES.md` or `.claude/agents/*.md`, with each measure for the 14 days before it and the 14 days after it (fewer when it is recent; the column says how many). Several changes close together share their days.

The newest, [a915c091e](https://github.com/DbDataSync/DbDataKit/commit/a915c091e20f96db34b6dd32dd66afcda03cd52b) on 2026-12-16 07:52 UTC: Rules: a worker merges its own ready task by its own pull request; the reviewer only combines several (approved by the o...

| Measure | 14 days before | 1 days after |
| --- | --- | --- |
| New task rows | 137 | 15 |
| Of them follow-ups (owner, task) | 53% | 100% |
| Proposals answered | 361 | 12 |
| Answered otherwise than built | 22% | 30% |
| Review pull requests | 71 | 0 |
| Hours from first push to merge (median) | 0.8 | – |
| CI rounds per review (mean) | 2.4 | – |
| Tasks per review (mean) | 2.0 | – |
| Hours a merge into dev waits for main (median) | 1.8 | 6.0 |
| Promotion runs that failed | 16 | 0 |
| Tasks on main | 156 | 22 |
| Lead time in days (median) | 0.3 | 0.3 |
| Flaky tests found | 41 | 1 |
| Flaky tests fixed | 21 | 0 |
| Lines changed by Flaky test: commits | 435 | 360 |
| CI jobs that retried a test | 140 | 37 |

<details><summary>All 81 changes, newest first (before → after)</summary>

| Commit | Day | Change | Days after | New task rows | Of them follow-ups (owner, task) | Proposals answered | Answered otherwise than built | Review pull requests | Hours from first push to merge (median) | CI rounds per review (mean) | Tasks per review (mean) | Hours a merge into dev waits for main (median) | Promotion runs that failed | Tasks on main | Lead time in days (median) | Flaky tests found | Flaky tests fixed | Lines changed by Flaky test: commits | CI jobs that retried a test |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| [a915c091e](https://github.com/DbDataSync/DbDataKit/commit/a915c091e20f96db34b6dd32dd66afcda03cd52b) | 2026-12-16 | Rules: a worker merges its own ready task by its own pull request; the reviewer ... | 1 | 137 → 15 | 53% → 100% | 361 → 12 | 22% → 30% | 71 → 0 | 0.8 → – | 2.4 → – | 2.0 → – | 1.8 → 6.0 | 16 → 0 | 156 → 22 | 0.3 → 0.3 | 41 → 1 | 21 → 0 | 435 → 360 | 140 → 37 |
| [89a358e67](https://github.com/DbDataSync/DbDataKit/commit/89a358e673e615f2a912c2b41eeb6a2d03d6b072) | 2026-12-15 | Architecture and CLAUDE.md: the ODBC proxy and console-started upgrades (approve... | 2 | 143 → 16 | 52% → 100% | 380 → 13 | 24% → 27% | 78 → 0 | 0.8 → – | 2.5 → – | 1.9 → – | 1.8 → 6.0 | 16 → 0 | 156 → 23 | 0.3 → 0.3 | 43 → 1 | 21 → 0 | 435 → 360 | 141 → 37 |
| [d0c11979e](https://github.com/DbDataSync/DbDataKit/commit/d0c11979e820be1cd5e78f58caf988e0e78c77da) | 2026-12-15 | Branches: strict follow-up and wording checks; rule wording matches CLAUDE.md an... | 2 | 150 → 16 | 54% → 100% | 389 → 21 | 25% → 16% | 83 → 1 | 0.8 → 0.8 | 2.7 → 1.0 | 1.9 → 2.0 | 1.6 → 6.0 | 16 → 0 | 145 → 34 | 0.3 → 0.3 | 44 → 1 | 21 → 0 | 157 → 638 | 119 → 59 |
| [22c6738fa](https://github.com/DbDataSync/DbDataKit/commit/22c6738faf526111ea5731ac50d2a31619360b5c) | 2026-12-15 | Rules: dev is the one working branch, test is under the full run, main is stable... | 2 | 150 → 16 | 54% → 100% | 389 → 21 | 25% → 16% | 83 → 1 | 0.8 → 0.8 | 2.7 → 1.0 | 1.9 → 2.0 | 1.6 → 6.0 | 16 → 0 | 145 → 34 | 0.3 → 0.3 | 44 → 1 | 21 → 0 | 0 → 795 | 119 → 59 |
| [c913f0a19](https://github.com/DbDataSync/DbDataKit/commit/c913f0a19f85a3469b8677194ed8182f3882b727) | 2026-12-15 | Reviewer: a single ready branch goes into next by its own pull request; several ... | 2 | 152 → 16 | 55% → 100% | 394 → 22 | 25% → 15% | 82 → 2 | 0.8 → 1.0 | 2.7 → 2.0 | 1.9 → 1.5 | 1.6 → 6.0 | 16 → 0 | 145 → 34 | 0.3 → 0.3 | 44 → 1 | 21 → 0 | 0 → 795 | 119 → 59 |
| [acc927808](https://github.com/DbDataSync/DbDataKit/commit/acc927808f1ece8afdee4f57a5daf218fdcfe569) | 2026-12-15 | Workers decide and build: the last lines that still spoke of reporting every def... | 2 | 152 → 16 | 55% → 100% | 398 → 22 | 26% → 15% | 82 → 2 | 0.8 → 1.0 | 2.7 → 2.0 | 1.9 → 1.5 | 1.6 → 6.0 | 16 → 0 | 145 → 34 | 0.3 → 0.3 | 44 → 1 | 21 → 0 | 0 → 795 | 119 → 59 |
| [87ce1568c](https://github.com/DbDataSync/DbDataKit/commit/87ce1568c6ac1522777fffa8ce5b402303f98cf7) | 2026-12-15 | Workers decide and build what they recommend; only significant choices reach the... | 2 | 152 → 16 | 55% → 100% | 398 → 22 | 26% → 15% | 82 → 2 | 0.8 → 1.0 | 2.7 → 2.0 | 1.9 → 1.5 | 1.6 → 6.0 | 16 → 0 | 145 → 34 | 0.3 → 0.3 | 44 → 1 | 21 → 0 | 0 → 795 | 119 → 59 |
| [a13da4815](https://github.com/DbDataSync/DbDataKit/commit/a13da4815a974b5ef27e1ee481b8b35f59e266b6) | 2026-12-15 | CONNECTIONS-P1 to P5: answered by the owner: as built | 2 | 152 → 16 | 55% → 100% | 393 → 27 | 26% → 12% | 82 → 2 | 0.8 → 1.0 | 2.7 → 2.0 | 1.9 → 1.5 | 1.6 → 6.0 | 16 → 0 | 145 → 34 | 0.3 → 0.3 | 44 → 1 | 21 → 0 | 0 → 795 | 119 → 59 |
| [f7499c39e](https://github.com/DbDataSync/DbDataKit/commit/f7499c39ecfeb7a34ed90d4130ce3a5046a0bab3) | 2026-12-15 | CLOUDDEV-P27, P28: answered by the owner: (b) and (a) | 2 | 151 → 17 | 55% → 94% | 392 → 29 | 26% → 12% | 82 → 2 | 0.8 → 1.0 | 2.7 → 2.0 | 1.9 → 1.5 | 1.6 → 6.0 | 16 → 0 | 145 → 34 | 0.3 → 0.3 | 44 → 1 | 21 → 0 | 0 → 795 | 119 → 59 |
| [cb747edb2](https://github.com/DbDataSync/DbDataKit/commit/cb747edb2f0a6f25c737dbdb8b187c430e5bb0dc) | 2026-12-14 | Code standards: each fact is defined once (docs/code-standards.md), with pointer... | 3 | 143 → 25 | 54% → 88% | 378 → 47 | 27% → 8% | 83 → 2 | 0.8 → 1.0 | 2.7 → 2.0 | 1.9 → 1.5 | 1.8 → 3.6 | 16 → 0 | 137 → 42 | 0.4 → 0.2 | 43 → 2 | 19 → 2 | 0 → 795 | 118 → 60 |
| [17252de49](https://github.com/DbDataSync/DbDataKit/commit/17252de49241cc006a9a53048d7603086fbb3720) | 2026-12-14 | ROLES: the plan example names made-up task ids | 3 | 151 → 28 | 51% → 82% | 397 → 55 | 26% → 15% | 91 → 6 | 1.0 → 0.8 | 2.8 → 1.7 | 1.8 → 1.3 | 2.2 → 2.2 | 16 → 0 | 148 → 46 | 0.4 → 0.2 | 45 → 2 | 22 → 2 | 0 → 795 | 114 → 64 |
| [d57e4ef4c](https://github.com/DbDataSync/DbDataKit/commit/d57e4ef4c0eb78b1e78e0cc8793b4a70c7cd3cfe) | 2026-12-13 | CTRHOST-12: CLAUDE.md names the host service and the sandbox launcher | 4 | 154 → 28 | 50% → 82% | 397 → 55 | 26% → 15% | 93 → 7 | 1.0 → 0.8 | 2.8 → 1.6 | 1.8 → 1.3 | 2.6 → 2.2 | 16 → 0 | 150 → 48 | 0.5 → 0.2 | 49 → 2 | 24 → 2 | 0 → 795 | 113 → 65 |
| [759c31e2f](https://github.com/DbDataSync/DbDataKit/commit/759c31e2f8ff605570c1c7a636c09a60f58a2118) | 2026-12-12 | CTRIMAGE-P39: answered by the owner: keep it as built, and make the CLAUDE.md ch... | 5 | 269 → 33 | 30% → 85% | 379 → 93 | 21% → 37% | 96 → 11 | 1.1 → 0.8 | 2.8 → 1.6 | 1.8 → 1.3 | 3.3 → 1.9 | 15 → 1 | 158 → 56 | 0.4 → 0.1 | 59 → 2 | 30 → 2 | 0 → 795 | 111 → 67 |
| [9741037da](https://github.com/DbDataSync/DbDataKit/commit/9741037da9c3caf899800293cedd541cacdac31b) | 2026-12-07 | CTRIMAGE-P19: answered by the owner: approved, apply the text to docs/architectu... | 10 | 298 → 50 | 37% → 74% | 364 → 141 | 22% → 34% | 104 → 20 | 1.1 → 0.8 | 3.1 → 2.0 | 1.8 → 1.6 | 6.3 → 2.0 | 8 → 8 | 186 → 78 | 0.2 → 0.2 | 60 → 7 | 29 → 8 | 0 → 795 | 83 → 95 |
| [1a5edd281](https://github.com/DbDataSync/DbDataKit/commit/1a5edd281b4a7a4bee8a820fcc7f5bf374ffb10a) | 2026-12-06 | Planning CONTAINERS: the owner's approvals; CLAUDE.md's text for PostgreSQL in c... | 11 | 299 → 50 | 37% → 74% | 366 → 145 | 23% → 33% | 106 → 20 | 1.1 → 0.8 | 3.1 → 2.0 | 1.8 → 1.6 | 6.3 → 2.0 | 8 → 8 | 188 → 78 | 0.2 → 0.2 | 60 → 7 | 29 → 8 | 0 → 795 | 83 → 95 |
| [b4063b48e](https://github.com/DbDataSync/DbDataKit/commit/b4063b48ea0365eee972e299ffdb4db5a83f2f49) | 2026-12-05 | Workers build the option they recommend when it fits within the task, with four ... | 12 | 256 → 95 | 40% → 47% | 332 → 185 | 24% → 30% | 105 → 27 | 1.1 → 0.8 | 3.2 → 2.1 | 1.6 → 2.3 | 15.4 → 1.9 | 8 → 8 | 179 → 101 | 0.3 → 0.1 | 36 → 31 | 24 → 13 | 0 → 795 | 77 → 101 |
| [e438835b7](https://github.com/DbDataSync/DbDataKit/commit/e438835b75ac22a3c693bb374f84026cbc0bf8f3) | 2026-12-05 | CLAUDE.md: the ODBC tests are named by their libraries, not "Kit" (approved by t... | 12 | 246 → 105 | 38% → 51% | 266 → 252 | 29% → 24% | 105 → 27 | 1.1 → 0.8 | 3.2 → 2.1 | 1.6 → 2.3 | 15.4 → 1.9 | 8 → 8 | 179 → 101 | 0.3 → 0.1 | 36 → 31 | 24 → 13 | 0 → 795 | 77 → 101 |
| [a57f08b55](https://github.com/DbDataSync/DbDataKit/commit/a57f08b553285e3355f6f67dd17299135932a884) | 2026-12-03 | Planning: a separate process outside the architecture's list is the owner's deci... | 14 | 236 → 140 | 30% → 58% | 160 → 373 | 49% → 22% | 89 → 46 | 1.1 → 0.8 | 3.2 → 2.5 | 1.6 → 2.2 | – → 1.9 | 0 → 16 | 153 → 136 | 0.3 → 0.2 | 28 → 39 | 18 → 19 | 0 → 795 | 24 → 129 |
| [a92ef81b6](https://github.com/DbDataSync/DbDataKit/commit/a92ef81b635fee7d51b2b567b990b6addf70b80e) | 2026-12-03 | Planning: workers check where the code is headed before changing it | 14 | 236 → 140 | 30% → 58% | 160 → 373 | 49% → 22% | 89 → 46 | 1.1 → 0.8 | 3.2 → 2.5 | 1.6 → 2.2 | – → 1.9 | 0 → 16 | 153 → 136 | 0.3 → 0.2 | 28 → 39 | 18 → 19 | 0 → 795 | 23 → 130 |
| [b99190afc](https://github.com/DbDataSync/DbDataKit/commit/b99190afc3ba19fcfd0cd444cbee5b8bb6acee6c) | 2026-12-03 | CI-31: CLAUDE.md and ROLES.md name scripts/checks.py and premerge_no_wip.py | 14 | 235 → 141 | 29% → 58% | 160 → 373 | 49% → 22% | 88 → 47 | 1.2 → 0.8 | 3.2 → 2.5 | 1.5 → 2.3 | – → 1.9 | 0 → 16 | 153 → 136 | 0.3 → 0.2 | 28 → 39 | 18 → 19 | 0 → 795 | 21 → 132 |
| [ec32ff373](https://github.com/DbDataSync/DbDataKit/commit/ec32ff373e502f087fc8d516b787479d165e6510) | 2026-12-03 | Planning: CLAUDE.md names the batch branch and the drafting worker's branch | 14 | 237 → 141 | 30% → 58% | 161 → 373 | 49% → 22% | 87 → 48 | 1.3 → 0.8 | 3.2 → 2.5 | 1.6 → 2.3 | – → 1.9 | 0 → 16 | 153 → 136 | 0.3 → 0.2 | 28 → 39 | 18 → 19 | 0 → 795 | 21 → 132 |
| [85548f6e6](https://github.com/DbDataSync/DbDataKit/commit/85548f6e6dae5acc7216a4ca3f3cd3d786550994) | 2026-12-03 | Planning: the reviewer merges ready branches in batches, a failure on next is fi... | 14 | 237 → 141 | 30% → 58% | 161 → 373 | 49% → 22% | 87 → 48 | 1.3 → 0.8 | 3.2 → 2.5 | 1.6 → 2.3 | – → 1.9 | 0 → 16 | 153 → 136 | 0.3 → 0.2 | 28 → 39 | 18 → 19 | 0 → 795 | 21 → 132 |
| [dd807cd77](https://github.com/DbDataSync/DbDataKit/commit/dd807cd77bed14a8eac7972cc1e402a88839e86d) | 2026-12-03 | CI-31: scripts/checks.py runs every check_*.py; check_no_wip.py is premerge_no_w... | 14 | 244 → 141 | 29% → 58% | 161 → 373 | 49% → 22% | 87 → 48 | 1.3 → 0.8 | 3.2 → 2.5 | 1.6 → 2.3 | – → 1.9 | 0 → 16 | 153 → 136 | 0.3 → 0.2 | 28 → 39 | 18 → 19 | 0 → 795 | 21 → 132 |
| [cd66e3f46](https://github.com/DbDataSync/DbDataKit/commit/cd66e3f4688c05ec78c5244781a0b3893d78a3f2) | 2026-12-03 | CI-31: check_module_references.py, the serving module reference rule before any ... | 14 | 245 → 141 | 29% → 58% | 165 → 373 | 51% → 22% | 87 → 48 | 1.3 → 0.8 | 3.2 → 2.5 | 1.6 → 2.3 | – → 1.9 | 0 → 16 | 153 → 136 | 0.3 → 0.2 | 28 → 39 | 18 → 19 | 0 → 795 | 20 → 133 |
| [fa2dc5707](https://github.com/DbDataSync/DbDataKit/commit/fa2dc5707cdd108920aa376182af447d3e57fccf) | 2026-12-03 | CLOUDDEV-7: the pointer from CLAUDE.md to docs/cloud-dev.md (approved by the own... | 14 | 259 → 146 | 26% → 58% | 169 → 372 | 53% → 22% | 80 → 55 | 1.5 → 0.8 | 3.3 → 2.5 | 1.6 → 2.1 | – → 1.8 | 0 → 16 | 115 → 173 | 0.1 → 0.3 | 28 → 39 | 18 → 19 | 0 → 795 | 13 → 138 |
| [c80d1bcfd](https://github.com/DbDataSync/DbDataKit/commit/c80d1bcfd21237f31388fdc531183fd188a40311) | 2026-12-02 | ROLES: a test failure is not rerun after CI's own retry; an infrastructure failu... | 14 | 255 → 137 | 26% → 53% | 169 → 361 | 53% → 22% | 63 → 72 | 1.7 → 0.8 | 3.6 → 2.4 | 1.6 → 2.0 | – → 1.8 | 0 → 16 | 115 → 156 | 0.1 → 0.3 | 24 → 42 | 16 → 21 | 0 → 435 | 1 → 140 |
| [811eaece6](https://github.com/DbDataSync/DbDataKit/commit/811eaece6a0775a7758bead721b2f85c6465b9ef) | 2026-12-02 | CI-P4 to CI-P12: answered by the owner | 14 | 254 → 138 | 26% → 54% | 164 → 366 | 53% → 23% | 63 → 72 | 1.7 → 0.8 | 3.6 → 2.4 | 1.6 → 2.0 | – → 1.8 | 0 → 16 | 115 → 156 | 0.1 → 0.3 | 24 → 42 | 16 → 21 | 0 → 435 | 1 → 140 |
| [72a500e4e](https://github.com/DbDataSync/DbDataKit/commit/72a500e4ef5ce7bb7f1b21403a0c4935c32db8b9) | 2026-12-02 | CLAUDE.md and the console's README: no Build, Sync or Store servers in the conso... | 14 | 281 → 141 | 26% → 52% | 163 → 375 | 52% → 24% | 60 → 78 | 2.3 → 0.8 | 3.5 → 2.5 | 1.6 → 1.9 | – → 1.8 | 0 → 16 | 119 → 156 | 0.1 → 0.3 | 23 → 43 | 16 → 21 | 0 → 435 | 0 → 141 |
| [7333798c1](https://github.com/DbDataSync/DbDataKit/commit/7333798c1eb16e0ca8e6384a484baeb94681a517) | 2026-12-01 | ROLES: every question to the owner carries its context (approved by the owner) | 14 | 305 → 151 | 22% → 54% | 139 → 391 | 51% → 25% | 54 → 83 | 2.5 → 0.8 | 3.4 → 2.7 | 1.7 → 1.9 | – → 1.6 | 0 → 16 | 119 → 145 | 0.1 → 0.3 | 22 → 44 | 16 → 21 | 0 → 0 | 0 → 119 |
| [c259754af](https://github.com/DbDataSync/DbDataKit/commit/c259754afe3f888351aa1d7f661d03afe9b8d6c3) | 2026-12-01 | CI-P3: answered by the owner: yes, check_apt_cache.py joins the check lists | 14 | 305 → 151 | 22% → 54% | 138 → 391 | 51% → 25% | 54 → 83 | 2.5 → 0.8 | 3.4 → 2.7 | 1.7 → 1.9 | – → 1.6 | 0 → 16 | 119 → 145 | 0.1 → 0.3 | 22 → 44 | 16 → 21 | 0 → 0 | 0 → 119 |
| [656f9d279](https://github.com/DbDataSync/DbDataKit/commit/656f9d279eb925f3426eb6406c52fdb129a38b89) | 2026-12-01 | CI-P6: answered by the owner: yes, with the backup/<topic> row for planning or d... | 14 | 304 → 152 | 22% → 55% | 136 → 393 | 51% → 25% | 54 → 83 | 2.5 → 0.8 | 3.4 → 2.7 | 1.7 → 1.9 | – → 1.6 | 0 → 16 | 119 → 145 | 0.1 → 0.3 | 22 → 44 | 16 → 21 | 0 → 0 | 0 → 119 |
| [9b2123a13](https://github.com/DbDataSync/DbDataKit/commit/9b2123a13eba068644e9565a539353444f7d5a9c) | 2026-12-01 | ROLES: task branches start from and merge next (CI-P7), approved by the owner | 14 | 304 → 149 | 22% → 54% | 128 → 391 | 51% → 26% | 54 → 82 | 2.5 → 0.8 | 3.4 → 2.7 | 1.7 → 1.9 | – → 1.8 | 0 → 16 | 119 → 144 | 0.1 → 0.3 | 22 → 44 | 16 → 19 | 0 → 0 | 0 → 119 |
| [8e65cf3fa](https://github.com/DbDataSync/DbDataKit/commit/8e65cf3faa53a1789ec493d007cf4c3cf7a3e0ba) | 2026-12-01 | CI-P4, CI-P7: answered by the owner: yes, as recommended | 14 | 304 → 149 | 22% → 54% | 126 → 393 | 51% → 26% | 54 → 82 | 2.5 → 0.8 | 3.4 → 2.7 | 1.7 → 1.9 | – → 1.8 | 0 → 16 | 119 → 144 | 0.1 → 0.3 | 22 → 44 | 16 → 19 | 0 → 0 | 0 → 119 |
| [ed300a6d0](https://github.com/DbDataSync/DbDataKit/commit/ed300a6d00ada89b58dddf4a0d87d7499572e901) | 2026-11-30 | CI-13: the next branch: CI for next, Merge main into next, check_branches.py, th... | 14 | 301 → 143 | 22% → 53% | 122 → 378 | 52% → 27% | 48 → 88 | 2.5 → 0.8 | 3.4 → 2.7 | 1.8 → 1.8 | – → 1.8 | 0 → 16 | 113 → 143 | 0.1 → 0.5 | 20 → 45 | 16 → 19 | 0 → 0 | 0 → 115 |
| [903167ad3](https://github.com/DbDataSync/DbDataKit/commit/903167ad39bf71892ece601ec58d611820bf7c6e) | 2026-11-30 | Agent workflow: two building workers by default, more sessions on other machines... | 14 | 301 → 143 | 22% → 53% | 122 → 378 | 52% → 27% | 47 → 89 | 2.5 → 0.8 | 3.4 → 2.7 | 1.8 → 1.8 | – → 1.8 | 0 → 16 | 112 → 144 | 0.1 → 0.4 | 20 → 45 | 16 → 19 | 0 → 0 | 0 → 115 |
| [3158f5407](https://github.com/DbDataSync/DbDataKit/commit/3158f54073bfe21795e339992cb58284aa0fc225) | 2026-11-30 | Reviewer brief and ROLES.md: the session makes the merge call; a planning-only m... | 14 | 301 → 143 | 22% → 53% | 122 → 378 | 52% → 27% | 47 → 89 | 2.5 → 0.8 | 3.4 → 2.7 | 1.8 → 1.8 | – → 1.8 | 0 → 16 | 112 → 144 | 0.1 → 0.4 | 20 → 45 | 16 → 19 | 0 → 0 | 0 → 115 |
| [e105005ef](https://github.com/DbDataSync/DbDataKit/commit/e105005efa8d2fa4949c41fd7b75fc696ea3bfd9) | 2026-11-30 | CLAUDE.md: the suite is in heavy development; compatibility is designed now and ... | 14 | 301 → 143 | 22% → 53% | 122 → 378 | 52% → 27% | 46 → 90 | 2.5 → 0.8 | 3.4 → 2.7 | 1.8 → 1.8 | – → 1.8 | 0 → 16 | 111 → 145 | 0.1 → 0.4 | 20 → 45 | 16 → 19 | 0 → 0 | 0 → 115 |
| [1c83fa929](https://github.com/DbDataSync/DbDataKit/commit/1c83fa9297de9bd2725743914d0a8f7d9c574808) | 2026-11-29 | CODECLEANUP-P4: answered by the owner: Warning is fine as long as it triggers an... | 14 | 268 → 172 | 24% → 44% | 93 → 385 | 64% → 25% | 38 → 93 | 1.5 → 1.0 | 3.6 → 2.8 | 1.9 → 1.8 | – → 2.6 | 0 → 16 | 99 → 151 | 0.1 → 0.5 | 16 → 49 | 7 → 28 | 0 → 0 | 0 → 113 |
| [285d36ef8](https://github.com/DbDataSync/DbDataKit/commit/285d36ef83564c90461f9c44a90539dffd9dd57e) | 2026-11-29 | CODECLEANUP: ROLES.md names the old-plan check; agent check lists run it | 14 | 267 → 173 | 24% → 44% | 93 → 385 | 64% → 25% | 38 → 93 | 1.5 → 1.0 | 3.6 → 2.8 | 1.9 → 1.8 | – → 2.9 | 0 → 16 | 99 → 148 | 0.1 → 0.5 | 9 → 56 | 5 → 30 | 0 → 0 | 0 → 113 |
| [faeed4929](https://github.com/DbDataSync/DbDataKit/commit/faeed4929f867944e5f7869b10690e6b3ed4f0b5) | 2026-11-28 | CODECLEANUP-6: check_old_plan_refs.py, a baseline of today's references to the d... | 14 | 266 → 173 | 23% → 44% | 93 → 383 | 64% → 25% | 38 → 93 | 1.5 → 1.0 | 3.6 → 2.8 | 1.9 → 1.8 | – → 2.9 | 0 → 16 | 98 → 149 | 0.1 → 0.5 | 9 → 56 | 5 → 30 | 0 → 0 | 0 → 112 |
| [6426c58d0](https://github.com/DbDataSync/DbDataKit/commit/6426c58d0b35bc5a06022fa8687a8eed8910cdf1) | 2026-11-28 | Planning: ROLES.md names the form a removal task uses for the adapter it removes | 14 | 265 → 174 | 23% → 44% | 93 → 383 | 64% → 25% | 38 → 92 | 1.5 → 1.0 | 3.6 → 2.8 | 1.9 → 1.8 | – → 3.3 | 0 → 16 | 97 → 149 | 0.1 → 0.5 | 9 → 56 | 5 → 30 | 0 → 0 | 0 → 112 |
| [73e58c293](https://github.com/DbDataSync/DbDataKit/commit/73e58c293c973316cc79ecba7e3bea9526324c51) | 2026-11-28 | CLAUDE.md and agent briefs: sandboxing principles for new code; SANDBOX names CI... | 14 | 259 → 180 | 22% → 45% | 87 → 389 | 71% → 24% | 38 → 92 | 1.5 → 1.0 | 3.6 → 2.8 | 1.9 → 1.8 | – → 3.3 | 0 → 16 | 96 → 150 | 0.1 → 0.5 | 9 → 56 | 5 → 30 | 0 → 0 | 0 → 112 |
| [fefed1b79](https://github.com/DbDataSync/DbDataKit/commit/fefed1b79b5075820a6aed0f15b6f40fcee76c33) | 2026-11-28 | CLAUDE.md and agent briefs: look for overlapping formats, libraries and screens ... | 14 | 256 → 183 | 22% → 44% | 87 → 389 | 71% → 24% | 38 → 92 | 1.5 → 1.0 | 3.6 → 2.8 | 1.9 → 1.8 | – → 3.3 | 0 → 16 | 93 → 153 | 0.1 → 0.4 | 9 → 56 | 5 → 30 | 0 → 0 | 0 → 111 |
| [851dfdea9](https://github.com/DbDataSync/DbDataKit/commit/851dfdea9f3c1c1a6a1c717664484afb4e44ab09) | 2026-11-28 | CI: ROLES.md describes the adapter marker of a task row | 14 | 246 → 193 | 23% → 42% | 87 → 372 | 71% → 21% | 37 → 93 | 1.6 → 1.0 | 3.6 → 2.8 | 1.9 → 1.8 | – → 4.7 | 0 → 16 | 92 → 153 | 0.1 → 0.4 | 8 → 57 | 5 → 30 | 0 → 0 | 0 → 111 |
| [4baef6ccc](https://github.com/DbDataSync/DbDataKit/commit/4baef6ccc334bafab8e14651c8223db350e7c0a1) | 2026-11-28 | CLAUDE.md: a task that adds an adapter names the task that removes it | 14 | 242 → 197 | 24% → 41% | 87 → 372 | 71% → 21% | 37 → 93 | 1.6 → 1.0 | 3.6 → 2.8 | 1.9 → 1.8 | – → 4.7 | 0 → 16 | 92 → 153 | 0.1 → 0.4 | 8 → 57 | 5 → 30 | 0 → 0 | 0 → 111 |
| [84b702e53](https://github.com/DbDataSync/DbDataKit/commit/84b702e53c8403c7e2db28153454aa67510893cd) | 2026-11-28 | Planning: CLI-2 and -3 cover every Workspace use of dbdatabuild and dbdatasync; ... | 14 | 242 → 197 | 24% → 41% | 86 → 373 | 73% → 21% | 35 → 93 | 1.6 → 1.0 | 3.6 → 2.9 | 1.9 → 1.8 | – → 3.3 | 0 → 16 | 89 → 153 | 0.1 → 0.4 | 6 → 59 | 5 → 30 | 0 → 0 | 0 → 111 |
| [9cb8d1ecb](https://github.com/DbDataSync/DbDataKit/commit/9cb8d1ecbed819557051c2b1690a08a5ae97612b) | 2026-11-28 | ROLES.md: plans | 14 | 242 → 197 | 24% → 41% | 86 → 373 | 73% → 21% | 35 → 93 | 1.6 → 1.0 | 3.6 → 2.9 | 1.9 → 1.8 | – → 3.3 | 0 → 16 | 89 → 153 | 0.1 → 0.4 | 6 → 59 | 5 → 30 | 0 → 0 | 0 → 111 |
| [67b8e056d](https://github.com/DbDataSync/DbDataKit/commit/67b8e056d2648b5b071ab62d2b52578e0dabcaea) | 2026-11-28 | ROLES.md: one subject, one place | 14 | 213 → 226 | 27% → 36% | 86 → 373 | 73% → 21% | 33 → 95 | 1.7 → 1.1 | 3.6 → 2.9 | 2.0 → 1.8 | – → 3.3 | 0 → 16 | 86 → 156 | 0.1 → 0.4 | 6 → 59 | 5 → 30 | 0 → 0 | 0 → 111 |
| [e6ff3d5b0](https://github.com/DbDataSync/DbDataKit/commit/e6ff3d5b086609bd0783d8c176d4fb501f547ccb) | 2026-11-28 | Planning: parked work moves to planning/PARKED.md | 14 | 182 → 257 | 31% → 32% | 86 → 373 | 73% → 21% | 33 → 95 | 1.7 → 1.1 | 3.6 → 2.9 | 2.0 → 1.8 | – → 3.3 | 0 → 16 | 86 → 156 | 0.1 → 0.4 | 6 → 59 | 5 → 30 | 0 → 0 | 0 → 111 |
| [172df0186](https://github.com/DbDataSync/DbDataKit/commit/172df018692acfd10e8af5649a2402be32fb2e9b) | 2026-11-28 | Planning: CI, a draft subject; reviewer reruns only listed flakes | 14 | 165 → 273 | 33% → 30% | 77 → 378 | 72% → 21% | 31 → 96 | 1.7 → 1.1 | 3.7 → 2.8 | 2.0 → 1.8 | – → 3.3 | 0 → 15 | 84 → 158 | 0.1 → 0.4 | 0 → 65 | 0 → 35 | 0 → 0 | 0 → 111 |
| [c9ce38985](https://github.com/DbDataSync/DbDataKit/commit/c9ce3898583fce83c52b344b69f44187f1ac8c59) | 2026-11-26 | CLAUDE.md, worker.md: the before-push checks include check_caught_exceptions.py ... | 14 | 164 → 272 | 34% → 29% | 77 → 375 | 72% → 21% | 30 → 96 | 2.0 → 1.1 | 3.8 → 2.8 | 2.1 → 1.8 | – → 6.1 | 0 → 15 | 81 → 158 | 0.1 → 0.4 | 0 → 63 | 0 → 30 | 0 → 0 | 0 → 110 |
| [59d9ed00c](https://github.com/DbDataSync/DbDataKit/commit/59d9ed00cc1432557cf7b48b9a75d7bdde37ca0c) | 2026-11-26 | Error handling standard: docs/error-handling.md and a CLAUDE.md rule | 14 | 160 → 270 | 32% → 30% | 73 → 371 | 72% → 19% | 29 → 92 | 2.3 → 1.1 | 3.9 → 2.8 | 2.1 → 1.7 | – → 6.7 | 0 → 12 | 79 → 152 | 0.1 → 0.4 | 0 → 61 | 0 → 30 | 0 → 0 | 0 → 106 |
| [3de99a4bb](https://github.com/DbDataSync/DbDataKit/commit/3de99a4bbba51f2e17a7008095ce0a0e3b720118) | 2026-11-26 | worker.md: read the safety-rule guidance; prod is a channel like any other | 14 | 159 → 268 | 33% → 30% | 70 → 347 | 71% → 21% | 27 → 91 | 1.7 → 1.1 | 3.9 → 2.9 | 2.1 → 1.8 | – → 10.1 | 0 → 10 | 72 → 154 | 0.1 → 0.4 | 0 → 60 | 0 → 29 | 0 → 0 | 0 → 93 |
| [02362d4af](https://github.com/DbDataSync/DbDataKit/commit/02362d4aff9ee0f0d42f5de931d7ae886087e4af) | 2026-11-23 | ROLES.md: the Task rows example names no real task (owner: "Yes, change that exa... | 14 | 124 → 298 | 15% → 37% | 46 → 360 | 77% → 23% | 14 → 104 | 2.8 → 1.1 | 3.4 → 3.1 | 1.9 → 1.8 | – → 6.3 | 0 → 8 | 34 → 186 | 0.3 → 0.2 | 0 → 60 | 0 → 29 | 0 → 0 | 0 → 83 |
| [d619141e9](https://github.com/DbDataSync/DbDataKit/commit/d619141e93d1a9be9107461ed2d6c83282506ee0) | 2026-11-21 | Agents start in worktrees of their own, answered by the owner: roles change appr... | 14 | 121 → 246 | 15% → 38% | 31 → 268 | 86% → 29% | 6 → 105 | 3.5 → 1.1 | 2.2 → 3.2 | 2.5 → 1.6 | – → 15.4 | 0 → 8 | 18 → 179 | 0.2 → 0.3 | 0 → 36 | 0 → 24 | 0 → 0 | 0 → 77 |
| [ae4de5dd3](https://github.com/DbDataSync/DbDataKit/commit/ae4de5dd33fc6dda9f555eb3bca56f96a41de6c4) | 2026-11-21 | Process: few branches, one per run of tasks, merge concurrent ones locally | 14 | 121 → 246 | 15% → 38% | 31 → 268 | 86% → 29% | 3 → 108 | 3.6 → 1.1 | 2.3 → 3.2 | 1.7 → 1.7 | – → 15.4 | 0 → 8 | 8 → 189 | 0.1 → 0.3 | 0 → 36 | 0 → 24 | 0 → 0 | 0 → 77 |
| [a34b167ea](https://github.com/DbDataSync/DbDataKit/commit/a34b167ea17bbf3a01bdb79f1019c68d426b8604) | 2026-11-21 | Process: after an answer, act and report; ask the next question only when blocke... | 14 | 121 → 246 | 15% → 38% | 31 → 268 | 86% → 29% | 3 → 108 | 3.6 → 1.1 | 2.3 → 3.2 | 1.7 → 1.7 | – → 15.4 | 0 → 8 | 8 → 189 | 0.1 → 0.3 | 0 → 36 | 0 → 24 | 0 → 0 | 0 → 77 |
| [1a39f20fe](https://github.com/DbDataSync/DbDataKit/commit/1a39f20feb0c7069993562d8b300e330906d4d1a) | 2026-11-21 | Process: one thread, hold results while a question is open, name items with thei... | 14 | 121 → 246 | 15% → 38% | 31 → 268 | 86% → 29% | 3 → 108 | 3.6 → 1.1 | 2.3 → 3.2 | 1.7 → 1.7 | – → 15.4 | 0 → 8 | 8 → 189 | 0.1 → 0.3 | 0 → 36 | 0 → 24 | 0 → 0 | 0 → 77 |
| [8fba2ab5b](https://github.com/DbDataSync/DbDataKit/commit/8fba2ab5bc1bca2ccc251197c450a247d2d207e5) | 2026-11-21 | Process: short replies, one question at a time, then move on | 14 | 120 → 247 | 14% → 38% | 29 → 270 | 86% → 29% | 3 → 108 | 3.6 → 1.1 | 2.3 → 3.2 | 1.7 → 1.7 | – → 15.4 | 0 → 8 | 8 → 189 | 0.1 → 0.3 | 0 → 36 | 0 → 24 | 0 → 0 | 0 → 77 |
| [70366699d](https://github.com/DbDataSync/DbDataKit/commit/70366699d5e5e2ae6c9abc95b5f015dcc04478c7) | 2026-11-21 | Process: re-check open questions and defaults before showing them and after each... | 14 | 120 → 247 | 14% → 38% | 29 → 270 | 86% → 29% | 3 → 107 | 3.6 → 1.1 | 2.3 → 3.2 | 1.7 → 1.7 | – → 16.7 | 0 → 8 | 8 → 184 | 0.1 → 0.3 | 0 → 36 | 0 → 24 | 0 → 0 | 0 → 77 |
| [10817e927](https://github.com/DbDataSync/DbDataKit/commit/10817e927e9ec2287180930a0ccf618479e7562d) | 2026-11-20 | ROLES and worker: a finished task's references are cleared in the same commit | 14 | 116 → 250 | 11% → 40% | 18 → 274 | 92% → 33% | 3 → 106 | 3.6 → 1.1 | 2.3 → 3.2 | 1.7 → 1.7 | – → 16.7 | 0 → 7 | 8 → 184 | 0.1 → 0.3 | 0 → 32 | 0 → 21 | 0 → 0 | 0 → 68 |
| [92557bdfa](https://github.com/DbDataSync/DbDataKit/commit/92557bdfac02815d1804b169f8459a085faf2205) | 2026-11-20 | ROLES and check_plans: task rows are in priority order only; a "Follows" in a ro... | 14 | 116 → 246 | 11% → 40% | 18 → 272 | 92% → 33% | 3 → 102 | 3.6 → 1.1 | 2.3 → 3.2 | 1.7 → 1.7 | – → 18.0 | 0 → 6 | 8 → 168 | 0.1 → 0.3 | 0 → 30 | 0 → 21 | 0 → 0 | 0 → 58 |
| [25a36589f](https://github.com/DbDataSync/DbDataKit/commit/25a36589f6cd9c1292a8c58c8bc85f82672198ec) | 2026-11-20 | Review dates: each doc and planning file carries the date of its last full revie... | 14 | 116 → 246 | 11% → 40% | 18 → 272 | 92% → 33% | 3 → 102 | 3.6 → 1.1 | 2.3 → 3.2 | 1.7 → 1.7 | – → 18.0 | 0 → 6 | 6 → 170 | 0.1 → 0.3 | 0 → 30 | 0 → 21 | 0 → 0 | 0 → 56 |
| [371aff3d5](https://github.com/DbDataSync/DbDataKit/commit/371aff3d58f099107627c6511a29d45b52b9c0d7) | 2026-11-20 | ROLES: an answer written into the tasks removes its proposal at once; answered p... | 14 | 116 → 246 | 11% → 40% | 18 → 272 | 92% → 33% | 3 → 102 | 3.6 → 1.1 | 2.3 → 3.2 | 1.7 → 1.7 | – → 18.0 | 0 → 6 | 6 → 170 | 0.1 → 0.3 | 0 → 30 | 0 → 21 | 0 → 0 | 0 → 53 |
| [b2cb98c2e](https://github.com/DbDataSync/DbDataKit/commit/b2cb98c2e590845fe5b6aed869be36e691bc4a27) | 2026-11-19 | CLAUDE.md and ROLES: the files only the owner changes, and how they are protecte... | 14 | 94 → 254 | 14% → 34% | 18 → 235 | 92% → 35% | 3 → 94 | 3.6 → 1.1 | 2.3 → 3.3 | 1.7 → 1.6 | – → – | 0 → 0 | 5 → 153 | 0.1 → 0.3 | 0 → 28 | 0 → 18 | 0 → 0 | – → 44 |
| [f313ac09c](https://github.com/DbDataSync/DbDataKit/commit/f313ac09cc3d1d29c62ec656295853d993f408ae) | 2026-11-19 | ROLES and CLAUDE.md: showing proposed text applies to docs and planning, not cod... | 14 | 94 → 254 | 14% → 34% | 18 → 235 | 92% → 35% | 3 → 94 | 3.6 → 1.1 | 2.3 → 3.3 | 1.7 → 1.6 | – → – | 0 → 0 | 5 → 153 | 0.1 → 0.3 | 0 → 28 | 0 → 18 | 0 → 0 | – → 44 |
| [5d9f96c10](https://github.com/DbDataSync/DbDataKit/commit/5d9f96c108171515f4c843f820f4c9cb91254fe3) | 2026-11-19 | ROLES and CLAUDE.md: how a session talks with the owner | 14 | 94 → 237 | 14% → 30% | 18 → 161 | 92% → 49% | 3 → 90 | 3.6 → 1.2 | 2.3 → 3.3 | 1.7 → 1.6 | – → – | 0 → 0 | 5 → 153 | 0.1 → 0.3 | 0 → 28 | 0 → 18 | 0 → 0 | – → 39 |
| [3a7b826a6](https://github.com/DbDataSync/DbDataKit/commit/3a7b826a6b1aa4b54f6b44312a8ed3b63fe74557) | 2026-11-19 | Planning: docs/architecture.md carries the planned and in-progress architecture ... | 14 | 94 → 236 | 14% → 30% | 18 → 160 | 92% → 49% | 3 → 88 | 3.6 → 1.2 | 2.3 → 3.2 | 1.7 → 1.5 | – → – | 0 → 0 | 5 → 153 | 0.1 → 0.3 | 0 → 28 | 0 → 18 | 0 → 0 | – → 22 |
| [d111f2087](https://github.com/DbDataSync/DbDataKit/commit/d111f208786ef362a853f058887171bc87643609) | 2026-11-19 | Planning: COMMANDLINES for review; docs say planned CLI removals plainly; the pr... | 14 | 85 → 244 | 14% → 29% | 17 → 161 | 92% → 49% | 3 → 87 | 3.6 → 1.3 | 2.3 → 3.2 | 1.7 → 1.6 | – → – | 0 → 0 | 5 → 153 | 0.1 → 0.3 | 0 → 28 | 0 → 18 | 0 → 0 | – → 21 |
| [823bf15bc](https://github.com/DbDataSync/DbDataKit/commit/823bf15bcfe481e1f929117f4255cef9cac010d2) | 2026-11-19 | Planning: a new request starts in planning; subjects AGENTACCESS and CLOUDDEV fo... | 14 | 65 → 260 | 17% → 26% | 9 → 169 | 80% → 53% | 3 → 87 | 3.6 → 1.3 | 2.3 → 3.2 | 1.7 → 1.6 | – → – | 0 → 0 | 5 → 153 | 0.1 → 0.3 | 0 → 28 | 0 → 18 | 0 → 0 | – → 16 |
| [c40b424af](https://github.com/DbDataSync/DbDataKit/commit/c40b424af8826671e07c1d7b0deaf3c3f06b96b0) | 2026-11-18 | CI paths: document which changes start which workflow and the reviewer's plannin... | 14 | 62 → 255 | 18% → 26% | 9 → 157 | 80% → 51% | 0 → 61 | – → 2.3 | – → 3.5 | – → 1.7 | – → – | 0 → 0 | 0 → 120 | – → 0.1 | 0 → 23 | 0 → 16 | 0 → 0 | – → 0 |
| [e497c0088](https://github.com/DbDataSync/DbDataKit/commit/e497c00883c1a5339835b8ad938a04c1c4f97f02) | 2026-11-18 | Planning: the reviewer and workers always work in a worktree of their own, never... | 14 | 61 → 256 | 18% → 26% | 6 → 157 | 50% → 52% | 0 → 61 | – → 2.3 | – → 3.5 | – → 1.7 | – → – | 0 → 0 | 0 → 120 | – → 0.1 | 0 → 23 | 0 → 16 | 0 → 0 | – → 0 |
| [4304a5f7a](https://github.com/DbDataSync/DbDataKit/commit/4304a5f7a5a88ad61873eda4fa5e3db73b7f7ebb) | 2026-11-18 | Planning: planning and documentation only changes go straight to main through th... | 14 | 55 → 262 | 9% → 27% | 1 → 162 | 0% → 53% | 0 → 61 | – → 2.3 | – → 3.5 | – → 1.7 | – → – | 0 → 0 | 0 → 120 | – → 0.1 | 0 → 23 | 0 → 16 | 0 → 0 | – → 0 |
| [48557d4bb](https://github.com/DbDataSync/DbDataKit/commit/48557d4bbdb0257071e91b2493f9ebb1128b0abc) | 2026-11-18 | Planning: where the old plans are (the cutover commit 127c80e8, the last old tre... | 14 | 38 → 279 | 11% → 26% | 0 → 163 | – → 52% | 0 → 60 | – → 2.3 | – → 3.5 | – → 1.6 | – → – | 0 → 0 | 0 → 120 | – → 0.1 | 0 → 23 | 0 → 16 | 0 → 0 | – → 0 |
| [4e71780e5](https://github.com/DbDataSync/DbDataKit/commit/4e71780e52730973713941b9fe3b1070e04c1057) | 2026-11-18 | Planning: nothing stays only on one machine: every commit is pushed when made, a... | 14 | 34 → 283 | 12% → 26% | 0 → 163 | – → 52% | 0 → 60 | – → 2.3 | – → 3.5 | – → 1.6 | – → – | 0 → 0 | 0 → 120 | – → 0.1 | 0 → 23 | 0 → 16 | 0 → 0 | – → 0 |
| [38bd7b220](https://github.com/DbDataSync/DbDataKit/commit/38bd7b2201d05bdacf0dd517291768103e15a4fb) | 2026-11-18 | Planning: ROLES covers the audit's process findings P4, P5 and P7 | 14 | 34 → 281 | 12% → 26% | 0 → 163 | – → 52% | 0 → 60 | – → 2.3 | – → 3.5 | – → 1.6 | – → – | 0 → 0 | 0 → 119 | – → 0.1 | 0 → 23 | 0 → 16 | 0 → 0 | – → 0 |
| [4fcc360c7](https://github.com/DbDataSync/DbDataKit/commit/4fcc360c723e37a1a870239400ad01d5ad9962b6) | 2026-11-18 | Planning: the working process: owner, sessions, workers and the reviewer; branch... | 14 | 16 → 297 | 0% → 25% | 0 → 159 | – → 54% | 0 → 60 | – → 2.3 | – → 3.5 | – → 1.6 | – → – | 0 → 0 | 0 → 119 | – → 0.1 | 0 → 23 | 0 → 16 | 0 → 0 | – → 0 |
| [e859eae30](https://github.com/DbDataSync/DbDataKit/commit/e859eae30ae95705aa58997d3c59f027d53fa509) | 2026-11-17 | Planning: CERTIFICATES follows the owner's notes (CA certificates on user-facing... | 14 | 16 → 297 | 0% → 25% | 0 → 159 | – → 54% | 0 → 60 | – → 2.3 | – → 3.5 | – → 1.6 | – → – | 0 → 0 | 0 → 119 | – → 0.1 | 0 → 23 | 0 → 16 | 0 → 0 | – → 0 |
| [16a785c33](https://github.com/DbDataSync/DbDataKit/commit/16a785c336b6c9a70bb98817ba25e59c9374e9b5) | 2026-11-17 | Planning: CODECLEANUP-6 to CODECLEANUP-11 remove the old plan and row references... | 14 | 10 → 303 | 0% → 25% | 0 → 157 | – → 53% | 0 → 60 | – → 2.3 | – → 3.5 | – → 1.6 | – → – | 0 → 0 | 0 → 119 | – → 0.1 | 0 → 23 | 0 → 16 | 0 → 0 | – → 0 |
| [6a4fe4301](https://github.com/DbDataSync/DbDataKit/commit/6a4fe43019445bd52bf090ce451eb7d2df91f2e4) | 2026-11-17 | Planning: CERTIFICATES restores the enterprise certificate work (AD CS, trust li... | 14 | 0 → 313 | – → 24% | 0 → 157 | – → 53% | 0 → 60 | – → 2.3 | – → 3.5 | – → 1.6 | – → – | 0 → 0 | 0 → 119 | – → 0.1 | 0 → 23 | 0 → 16 | 0 → 0 | – → 0 |
| [127c80e89](https://github.com/DbDataSync/DbDataKit/commit/127c80e89700f324624d8448c4da12d7999cd928) | 2026-11-17 | Planning: replace docs/plans with planning/ subjects, roles and the wip check | 14 | 0 → 313 | – → 24% | 0 → 157 | – → 53% | 0 → 60 | – → 2.3 | – → 3.5 | – → 1.6 | – → – | 0 → 0 | 0 → 119 | – → 0.1 | 0 → 23 | 0 → 16 | 0 → 0 | – → 0 |

</details>

GitHub API calls in this run: 174.

## Tests retried in the last 7 days

111 test(s), from 67 retry report(s). Flaky: passed on the retry. Failed: failed twice.

| Test | Suite | Flaky | Failed | Where | Last | First failure |
| --- | --- | --- | --- | --- | --- | --- |
| DbDataKit.Host.Tests.HostEndpointsTests.The_host_opens_a_connection_into_the_runner_s_container_to_the_socket_of_its_runs_and_into_no_container_without_an_endpo... | DbDataKit.Host.Tests | 5 | 0 | Promotion / shared-tests-test-windows-latest-rest, Pull request / shared-tests-test-windows-latest-rest | [2026-12-16](https://github.com/DbDataSync/DbDataKit/actions/runs/49785902574) | System.InvalidOperationException : Writing is not allowed after writer was completed. |
| DbDataKit.Recovery.Tests.RecoveryKeysTests.The_docs_carry_each_kind_s_texts_word_for_word | DbDataKit.Recovery.Tests | 0 | 4 | Pull request / shared-tests-test-ubuntu-latest-rest, Pull request / shared-tests-test-windows-latest-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50182278967) | Assert.Equal() Failure: Strings differ Expected: null Actual: "`sudo dbdatakit key rotate` makes a new master key"··· |
| DbDataKit.Jobs.Outbound.Tests.OutboundTests.The_rows_of_a_DbDataStore_entity_are_pushed_once_and_a_changed_row_goes_again(engine: "postgres") | DbDataKit.Jobs.Outbound.Tests | 0 | 3 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50096430600) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Views.Tests.WidgetSchemaTests.Every_bad_widget_map_the_schema_can_express_is_invalid_under_it_and_the_others_are_valid_so_the_cases_say_so_honestly | DbDataKit.Views.Tests | 3 | 0 | Promotion / shared-tests-test-ubuntu-latest-rest, Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50182278967) | widgets/bad/image-by-url.json is valid under the schema; the case says schema: true |
| DbDataKit.Apps.Bundling.Tests.SandboxedBuildTests.In_the_launchers_container_a_build_from_the_store_succeeds_and_says_it_was_sandboxed | DbDataKit.Apps.Bundling.Tests | 2 | 0 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-16](https://github.com/DbDataSync/DbDataKit/actions/runs/49789641746) | The sandbox launcher did not run the build: The container platform could not read the container's output (409): {"message":"can not get logs from container whic... |
| DbDataKit.Host.Tests.HostEndpointsTests.Each_container_is_given_its_own_key_through_its_endpoint_and_refused_another_s | DbDataKit.Host.Tests | 1 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-16](https://github.com/DbDataSync/DbDataKit/actions/runs/49780446045) | System.InvalidOperationException : Writing is not allowed after writer was completed. |
| DbDataKit.Host.Tests.HostUpgradeDockerTests.On_PostgreSQL_an_upgrade_keeps_a_copy_of_the_state_and_a_rollback_starts_the_old_image_on_it | DbDataKit.Host.Tests | 0 | 2 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-14](https://github.com/DbDataSync/DbDataKit/actions/runs/49417550667) | System.PlatformNotSupportedException : Unix file modes are not supported on this platform. |
| DbDataKit.Host.Tests.HostUpgradeDockerTests.On_SQL_Server_an_upgrade_keeps_a_snapshot_of_the_state_and_a_rollback_starts_the_old_image_on_it | DbDataKit.Host.Tests | 0 | 2 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-14](https://github.com/DbDataSync/DbDataKit/actions/runs/49417550667) | System.PlatformNotSupportedException : Unix file modes are not supported on this platform. |
| DbDataKit.Identity.Tests.DirectoryAttributeTests.A_mapping_that_cannot_be_made_is_refused_naming_why(engine: "postgres") | DbDataKit.Identity.Tests | 0 | 2 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50178886692) | Npgsql.PostgresException : 57P01: terminating connection due to administrator command |
| DbDataKit.Jobs.Landing.Tests.LandingTests.A_batch_lands_in_a_staging_table_and_landing_it_again_under_the_same_key_changes_nothing(engine: "postgres") | DbDataKit.Jobs.Landing.Tests | 0 | 2 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-15](https://github.com/DbDataSync/DbDataKit/actions/runs/49510150606) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Jobs.Landing.Tests.LandingTests.A_csv_lands_with_its_text_coerced_to_the_columns_and_a_bad_record_is_refused_with_nothing_written(engine: "postgres") | DbDataKit.Jobs.Landing.Tests | 0 | 2 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-15](https://github.com/DbDataSync/DbDataKit/actions/runs/49510150606) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Jobs.Landing.Tests.LandingTests.Collect_lands_the_good_records_and_keeps_where_the_bad_ones_were_and_replace_lands_a_batch_anew(engine: "postgres") | DbDataKit.Jobs.Landing.Tests | 0 | 2 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-15](https://github.com/DbDataSync/DbDataKit/actions/runs/49510150606) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Jobs.Landing.Tests.StoreLandingTests.A_batch_that_breaks_a_rule_is_refused_with_the_rule_and_the_landing_stops_at_the_last_good_point(engine: "postgre... | DbDataKit.Jobs.Landing.Tests | 0 | 2 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-15](https://github.com/DbDataSync/DbDataKit/actions/runs/49510150606) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Jobs.Landing.Tests.StoreLandingTests.Records_land_through_the_write_path_and_landing_them_again_changes_nothing(engine: "postgres") | DbDataKit.Jobs.Landing.Tests | 0 | 2 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-15](https://github.com/DbDataSync/DbDataKit/actions/runs/49510150606) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Jobs.Landing.Tests.StoreLandingTests.The_rows_of_a_file_land_and_a_value_of_the_wrong_type_is_a_rule_of_the_Store(engine: "postgres") | DbDataKit.Jobs.Landing.Tests | 0 | 2 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-15](https://github.com/DbDataSync/DbDataKit/actions/runs/49510150606) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Server.Servers.Tests.GroupJoinByTokenTests.Gateways_of_one_group_share_the_key_and_the_ports_and_Runners_of_one_group_share_the_key(engine: "postgres"... | DbDataKit.Server.Servers.Tests | 0 | 2 | Pull request / console-servers | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50078831265) | 502 {"error":"runnervm5g69j did not answer."} |
| DbDataKit.Server.Servers.Tests.GroupJoinByTokenTests.Gateways_of_one_group_share_the_key_and_the_ports_and_Runners_of_one_group_share_the_key(engine: "sqlserver... | DbDataKit.Server.Servers.Tests | 0 | 2 | Pull request / console-servers | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50078831265) | 502 {"error":"runnervm5g69j did not answer."} |
| DbDataKit.Server.Servers.Tests.SyncScriptTestOnRunnerTests.Test_of_a_script_compiles_and_runs_it_on_the_Runner_and_answers_its_cases_and_the_Workspace_server_st... | DbDataKit.Server.Servers.Tests | 2 | 0 | Promotion / console-servers | [2026-12-15](https://github.com/DbDataSync/DbDataKit/actions/runs/49579320942) | `package install /tmp/ddk-script-test-223d7fb9/runtime/package.yaml /tmp/ddk-script-test-223d7fb9/runtime/files --channel dev --repo /tmp/ddk-script-test-223d7f... |
| DbDataKit.Server.Tests.ConsoleOperationsTests.Every_operation_of_the_console_passes_the_audit_of_operations | DbDataKit.Server.Tests | 0 | 2 | Pull request / console-test-ubuntu-latest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/49942920186) | Assert.Empty() Failure: Collection was not empty Collection: ["dbdatakit group-key take: its handler checks a rol"···] |
| navigation.spec.ts:33 › an administrator finds every page in its group by its name, each lit when open; the navigation collapses and a viewer sees only theirs | DbDataKit.Server.Web.Tests | 0 | 2 | Pull request / console-playwright | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50121886554) | Error: expect(received).toEqual(expected) // deep equality - Expected - 0 + Received + 1 @@ -41,10 +41,11 @@ Array [ "Servers", Array [ "All servers", "Add a se... |
| DbDataRunner.Tests.GroupTests.Two_runners_on_one_database_are_a_group_a_silent_one_loses_its_item_and_does_not_finish_it_when_it_returns(engine: "postgres") | DbDataRunner.Tests | 2 | 0 | Promotion / runner-windows-servers-1, Pull request / runner-windows-servers-1 | [2026-12-18](https://github.com/DbDataSync/DbDataKit/actions/runs/50192995053) | System.TimeoutException : Waited 60 seconds for the second runner to take the item once the lease ran out. The server said: Information: Runner 01a28697-7cac-72... |
| DbDataBuild.Tests.Conformance.CopyConformanceTests.A_missing_origin_login_stops_the_apply_at_that_origins_transfer_and_a_value_that_cannot_be_held_stops_the_cop... | DbDataBuild.Tests.Conformance | 0 | 1 | Pull request / build-conformance-apply-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50178886692) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataBuild.Tests.Conformance.CopyConformanceTests.Max_parallel_on_an_origin_keeps_the_copies_that_run_together_to_that_many_sessions_there | DbDataBuild.Tests.Conformance | 0 | 1 | Pull request / build-conformance-apply-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50178886692) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataBuild.Tests.Conformance.CopyConformanceTests.One_application_on_several_systems_lands_in_one_table_one_origin_at_a_time | DbDataBuild.Tests.Conformance | 0 | 1 | Pull request / build-conformance-apply-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50178886692) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataGateway.Tests.Config.ConfigStartupTests.A_literal_secret_with_RequireReferencedSecrets_also_exits_with_code_2 | DbDataGateway.Tests | 0 | 1 | Pull request / gateway-linux | [2026-12-16](https://github.com/DbDataSync/DbDataKit/actions/runs/49921183385) | Assert.Equal() Failure: Values differ Expected: 2 Actual: 1 |
| DbDataGateway.Tests.Config.ListenerPinningTests.A_written_address_is_not_moved_and_only_the_listeners_without_one_are_chosen | DbDataGateway.Tests | 0 | 1 | Pull request / gateway-windows | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50096430600) | the gateway stopped instead of serving: |
| DbDataGateway.Tests.Config.ViewsModuleTests.A_gateway_with_no_delivery_channels_enqueues_by_the_kind_the_console_stored_and_sends_nothing_itself | DbDataGateway.Tests | 1 | 0 | DbDataGateway CI / gateway-windows | [2026-12-14](https://github.com/DbDataSync/DbDataKit/actions/runs/49266924575) | Assert.Equal() Failure: Strings differ Expected: "sent" Actual: null |
| DbDataGateway.Tests.Flight.TlsKeyProtectionTests.A_password_file_of_an_earlier_version_is_moved_into_the_secret_store_and_deleted | DbDataGateway.Tests | 0 | 1 | Pull request / gateway-windows | [2026-12-15](https://github.com/DbDataSync/DbDataKit/actions/runs/49513932230) | System.ArgumentException : At least one identity is required. (Parameter 'identities') |
| DbDataGateway.Tests.Hosting.CliGrammarTests.The_checked_in_output_schema_is_current | DbDataGateway.Tests | 0 | 1 | Pull request / gateway-linux | [2026-12-15](https://github.com/DbDataSync/DbDataKit/actions/runs/49465146815) | Assert.Equal() Failure: Strings differ ↓ (pos 51944) Expected: ···" "const": "server pair"\n },\n "··· Actual: ···" "const": "server id"\n },\n "··· ↑ (pos 5194... |
| DbDataGateway.Tests.Hosting.CliGrammarTests.The_server_noun_has_run_and_the_secret_noun_has_protect_and_no_password_hash | DbDataGateway.Tests | 0 | 1 | Pull request / gateway-linux | [2026-12-15](https://github.com/DbDataSync/DbDataKit/actions/runs/49465146815) | Assert.Equal() Failure: Collections differ Expected: <generated> ["run", "pair", "clients", "unpair"] Actual: IListSelectIterator<Verb, string> ["run", "pair", ... |
| DbDataKit.Apps.Tests.AppViewsRouteTests.A_dashboard_of_the_app_is_read_by_its_file_as_text_with_a_version | DbDataKit.Apps.Host.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-15](https://github.com/DbDataSync/DbDataKit/actions/runs/49499824139) | Npgsql.PostgresException : 57P01: terminating connection due to administrator command |
| DbDataKit.Config.Git.Tests.ConfigFileReplaceTests.A_file_held_open_by_a_reader_is_replaced_once_the_reader_lets_go | DbDataKit.Config.Git.Tests | 1 | 0 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50165965958) | System.UnauthorizedAccessException : Access to the path is denied. |
| DbDataKit.Config.Git.Tests.GitRemotePusherTests.The_credential_is_presented_to_a_remote_that_requires_it_and_appears_nowhere_a_wrong_one_is_a_visible_failure | DbDataKit.Config.Git.Tests | 1 | 0 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50107016104) | The push failed: The remote refused the git credential 'dbdatakit:test:git:config' (user 'oauth2'): the token is wrong, has expired or been revoked, or is not a... |
| DbDataKit.Config.Git.Tests.GitRemotePusherTests.With_the_remote_down_the_commit_succeeds_the_status_shows_the_failure_and_the_push_catches_up_when_it_returns | DbDataKit.Config.Git.Tests | 1 | 0 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50107016104) | Assert.True() Failure Expected: True Actual: False |
| DbDataKit.Connections.Postgres.Tests.PostgresTests.Live_read_only_session_blocks_writes_when_a_server_is_configured | DbDataKit.Connections.Postgres.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-15](https://github.com/DbDataSync/DbDataKit/actions/runs/49508894934) | DbDataKit.Connections.ConnectionFailureException : The server could not be reached. [postgres socket-10061] ---- Npgsql.NpgsqlException : Failed to connect to 1... |
| DbDataKit.Host.Tests.HostEndpointsTests.A_host_that_stops_while_a_connection_into_a_container_ends_stops_cleanly | DbDataKit.Host.Tests | 1 | 0 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50141528726) | System.Threading.Tasks.TaskCanceledException : A task was canceled. |
| DbDataKit.Host.Tests.HostEndpointsTests.A_relay_that_ends_is_started_again_and_a_new_container_gets_a_relay_of_its_own | DbDataKit.Host.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-12](https://github.com/DbDataSync/DbDataKit/actions/runs/49037363941) | System.ArgumentException : The host endpoint 'unix:C:\Users\runneradmin\AppData\Local\Temp\he-mtrtkwem.3vl\c1.sock' is not a Unix socket; it is written `unix:/<... |
| DbDataKit.Host.Tests.ServiceHostDockerTests.The_host_starts_the_four_services_each_with_the_host_s_options_and_only_its_own_folder_volume_and_networks | DbDataKit.Host.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-12](https://github.com/DbDataSync/DbDataKit/actions/runs/49025343375) | Assert.Equal() Failure: Values differ Expected: 0 Actual: 1 |
| DbDataKit.Identity.Tests.DirectoryAttributeTests.A_group_maps_to_an_attribute_and_a_person_in_it_holds_the_value_in_the_token(engine: "postgres") | DbDataKit.Identity.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50096430600) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Identity.Tests.DirectoryAttributeTests.A_person_with_no_mapped_group_has_no_claim_and_a_token_a_client_reads_as_before(engine: "postgres") | DbDataKit.Identity.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50096430600) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Identity.Tests.DirectoryAttributeTests.Leaving_a_group_or_removing_the_mapping_removes_the_value(engine: "postgres") | DbDataKit.Identity.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50096430600) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Identity.Tests.DirectoryAttributeTests.The_admin_api_lists_adds_and_removes_attribute_mappings(engine: "postgres") | DbDataKit.Identity.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50096430600) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Identity.Tests.OpenIdFlowTests.A_refresh_is_refused_for_a_disabled_user_another_client_an_unknown_token_and_an_expired_family | DbDataKit.Identity.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50096430600) | System.Text.Json.JsonException : The input does not contain any JSON tokens. Expected the input to start with a valid JSON token, when isFinalBlock is true. Pat... |
| DbDataKit.Identity.Tests.OpenIdFlowTests.Signing_in_through_the_provider_gives_the_homes_user_id_and_roles | DbDataKit.Identity.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50096430600) | Npgsql.NpgsqlException : Exception while reading from stream ---- System.IO.IOException : Unable to read data from the transport connection: Connection reset by... |
| DbDataKit.Identity.Tests.UpstreamSignInTests.A_person_signs_in_at_the_home_through_entra_and_is_the_homes_user_with_the_mapped_roles_in_the_token_a_console_read... | DbDataKit.Identity.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50096430600) | Npgsql.NpgsqlException : Exception while reading from stream ---- System.IO.IOException : Unable to read data from the transport connection: Connection reset by... |
| DbDataKit.Identity.Tests.UpstreamSignInTests.A_sign_in_the_tenant_refuses_or_that_was_not_started_here_or_is_signed_with_another_key_signs_nobody_in | DbDataKit.Identity.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50096430600) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Identity.Tests.UpstreamSignInTests.The_sign_in_page_offers_each_upstream_that_is_configured_and_no_other | DbDataKit.Identity.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50096430600) | Npgsql.PostgresException : 57P01: terminating connection due to administrator command |
| DbDataKit.Jobs.Tests.SampleJobTests.A_checkpoint_moved_by_another_run_stops_this_one_at_the_commit_point(engine: "postgres") | DbDataKit.Jobs.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50096430600) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Jobs.Tests.SampleJobTests.A_complete_payload_of_a_step_that_never_completed_is_adopted_without_the_body_or_the_check(engine: "postgres") | DbDataKit.Jobs.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50096430600) | Npgsql.PostgresException : 57P01: terminating connection due to administrator command |
| DbDataKit.Jobs.Tests.SampleJobTests.A_completed_chain_answers_every_step_from_memory(engine: "postgres") | DbDataKit.Jobs.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50096430600) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Jobs.Tests.SampleJobTests.A_conflict_at_the_final_commit_stops_the_run_and_writes_nothing(engine: "postgres") | DbDataKit.Jobs.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50096430600) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Jobs.Tests.SampleJobTests.A_step_inside_a_step_is_refused_naming_both(engine: "postgres") | DbDataKit.Jobs.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50096430600) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Jobs.Tests.SampleJobTests.An_incomplete_payload_is_not_adopted_and_the_recovery_choice_applies(engine: "postgres") | DbDataKit.Jobs.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50096430600) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Jobs.Tests.SampleJobTests.Repeatable_runs_the_body_again_after_a_crash(engine: "postgres") | DbDataKit.Jobs.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50096430600) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Jobs.Tests.SampleJobsOverTheProtocolTests.A_complete_payload_of_a_step_that_never_completed_is_adopted_without_the_body_or_the_check(engine: "postgres... | DbDataKit.Jobs.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50096430600) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Jobs.Tests.SampleJobsOverTheProtocolTests.A_completed_chain_answers_every_step_from_memory(engine: "postgres") | DbDataKit.Jobs.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50096430600) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Jobs.Tests.SampleJobsOverTheProtocolTests.A_completed_chain_answers_every_step_from_memory(engine: "sqlserver") | DbDataKit.Jobs.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50096430600) | Microsoft.Data.SqlClient.SqlException : A connection was successfully established with the server, but then an error occurred during the pre-login handshake. (p... |
| DbDataKit.Jobs.Tests.SampleJobsOverTheProtocolTests.A_step_inside_a_step_is_refused_naming_both(engine: "postgres") | DbDataKit.Jobs.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50096430600) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Jobs.Tests.SampleJobsOverTheProtocolTests.A_unit_that_throws_does_not_stop_the_others_unless_the_options_say_so(engine: "postgres") | DbDataKit.Jobs.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50096430600) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Jobs.Tests.SampleJobsOverTheProtocolTests.A_value_over_the_cap_fails_the_step_and_says_to_declare_a_streaming_step(engine: "postgres") | DbDataKit.Jobs.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50096430600) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Jobs.Tests.SampleJobsOverTheProtocolTests.A_value_over_the_cap_fails_the_step_and_says_to_declare_a_streaming_step(engine: "sqlserver") | DbDataKit.Jobs.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50096430600) | Microsoft.Data.SqlClient.SqlException : A connection was successfully established with the server, but then an error occurred during the pre-login handshake. (p... |
| DbDataKit.Jobs.Tests.SampleJobsOverTheProtocolTests.Failures_are_classified_through_the_run_model(engine: "postgres") | DbDataKit.Jobs.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50096430600) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Kerberos.Tests.MemoryBackedStorageTests.A_folder_is_on_the_mount_with_the_longest_matching_mount_point(path: "/dev/shm", type: "tmpfs") | DbDataKit.Kerberos.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-16](https://github.com/DbDataSync/DbDataKit/actions/runs/49874167674) | Assert.Equal() Failure: Strings differ Expected: "tmpfs" Actual: null |
| DbDataKit.Kerberos.Tests.MemoryBackedStorageTests.A_folder_is_on_the_mount_with_the_longest_matching_mount_point(path: "/dev/shm/dbdatakit-kerberos-1", type: "t... | DbDataKit.Kerberos.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-16](https://github.com/DbDataSync/DbDataKit/actions/runs/49874167674) | Assert.Equal() Failure: Strings differ Expected: "tmpfs" Actual: null |
| DbDataKit.Kerberos.Tests.MemoryBackedStorageTests.A_folder_is_on_the_mount_with_the_longest_matching_mount_point(path: "/dev/shmother", type: "ext4") | DbDataKit.Kerberos.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-16](https://github.com/DbDataSync/DbDataKit/actions/runs/49874167674) | Assert.Equal() Failure: Strings differ Expected: "ext4" Actual: null |
| DbDataKit.Kerberos.Tests.MemoryBackedStorageTests.A_folder_is_on_the_mount_with_the_longest_matching_mount_point(path: "/mnt/with space/x", type: "ramfs") | DbDataKit.Kerberos.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-16](https://github.com/DbDataSync/DbDataKit/actions/runs/49874167674) | Assert.Equal() Failure: Strings differ Expected: "ramfs" Actual: null |
| DbDataKit.Kerberos.Tests.MemoryBackedStorageTests.A_folder_is_on_the_mount_with_the_longest_matching_mount_point(path: "/run/data/keys", type: "ext4") | DbDataKit.Kerberos.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-16](https://github.com/DbDataSync/DbDataKit/actions/runs/49874167674) | Assert.Equal() Failure: Strings differ Expected: "ext4" Actual: null |
| DbDataKit.Kerberos.Tests.MemoryBackedStorageTests.A_folder_is_on_the_mount_with_the_longest_matching_mount_point(path: "/run/user/1000", type: "tmpfs") | DbDataKit.Kerberos.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-16](https://github.com/DbDataSync/DbDataKit/actions/runs/49874167674) | Assert.Equal() Failure: Strings differ Expected: "tmpfs" Actual: null |
| DbDataKit.Kerberos.Tests.MemoryBackedStorageTests.A_folder_is_on_the_mount_with_the_longest_matching_mount_point(path: "/var/lib/dbdatakit", type: "ext4") | DbDataKit.Kerberos.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-16](https://github.com/DbDataSync/DbDataKit/actions/runs/49874167674) | Assert.Equal() Failure: Strings differ Expected: "ext4" Actual: null |
| DbDataKit.Runner.Tests.StagingTests.A_change_the_rules_cannot_make_and_a_stored_value_that_does_not_convert_fail_staging_naming_the_value(engine: "postgres") | DbDataKit.Runner.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-state | [2026-12-15](https://github.com/DbDataSync/DbDataKit/actions/runs/49510150606) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Runner.Tests.StagingTests.A_run_in_flight_finishes_first_then_the_migration_applies_once_then_the_next_run_is_on_the_new_version(engine: "postgres") | DbDataKit.Runner.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-state | [2026-12-15](https://github.com/DbDataSync/DbDataKit/actions/runs/49510150606) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Runner.Tests.StagingTests.A_version_with_an_unbound_connection_slot_fails_staging_naming_the_slot_and_the_channel_and_binding_it_lets_it_stage(engine:... | DbDataKit.Runner.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-state | [2026-12-15](https://github.com/DbDataSync/DbDataKit/actions/runs/49510150606) | Npgsql.PostgresException : 57P01: terminating connection due to administrator command |
| DbDataKit.Runner.Tests.StagingTests.After_the_longest_wait_the_activation_is_not_applied_names_the_busy_task_releases_the_hold_and_goes_through_when_the_run_is_... | DbDataKit.Runner.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-state | [2026-12-15](https://github.com/DbDataSync/DbDataKit/actions/runs/49510150606) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| DbDataKit.Secrets.Store.Tests.HostKeyProtectorTests.A_key_ring_wrapped_with_the_host_key_opens_again_with_the_same_key_and_never_holds_it | DbDataKit.Secrets.Store.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-12](https://github.com/DbDataSync/DbDataKit/actions/runs/49037363941) | System.ArgumentException : The host endpoint 'unix:C:\Users\runneradmin\AppData\Local\Temp\hk-xd3xzkji.aks\host.sock' is not a Unix socket; it is written `unix:... |
| DbDataKit.Secrets.Store.Tests.HostKeyProtectorTests.A_refusal_from_the_host_is_thrown_at_once_with_its_reason | DbDataKit.Secrets.Store.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-12](https://github.com/DbDataSync/DbDataKit/actions/runs/49037363941) | Assert.Throws() Failure: Exception type was not an exact match Expected: typeof(System.InvalidOperationException) Actual: typeof(System.ArgumentException) ---- ... |
| DbDataKit.Secrets.Store.Tests.HostKeyProtectorTests.A_ring_another_protection_wrote_is_refused_naming_both_kinds | DbDataKit.Secrets.Store.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-12](https://github.com/DbDataSync/DbDataKit/actions/runs/49037363941) | Assert.Throws() Failure: Exception type was not an exact match Expected: typeof(System.IO.InvalidDataException) Actual: typeof(System.ArgumentException) ---- Sy... |
| DbDataKit.Secrets.Store.Tests.HostKeyProtectorTests.An_endpoint_that_is_not_there_yet_is_waited_for_and_one_that_never_comes_fails_naming_it | DbDataKit.Secrets.Store.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-12](https://github.com/DbDataSync/DbDataKit/actions/runs/49037363941) | System.ArgumentException : The host endpoint 'unix:C:\Users\runneradmin\AppData\Local\Temp\hk-wminastv.qhz\late.sock' is not a Unix socket; it is written `unix:... |
| DbDataKit.Secrets.Store.Tests.HostKeyProtectorTests.Another_key_or_another_purpose_cannot_open_the_ring_and_says_where_the_file_comes_from | DbDataKit.Secrets.Store.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-12](https://github.com/DbDataSync/DbDataKit/actions/runs/49037363941) | System.ArgumentException : The host endpoint 'unix:C:\Users\runneradmin\AppData\Local\Temp\hk-madx02fi.34k\host.sock' is not a Unix socket; it is written `unix:... |
| DbDataKit.Secrets.Windows.Tests.DpapiKeyProtectorTests.A_key_protected_for_the_machine_round_trips_through_a_key_ring | DbDataKit.Secrets.Windows.Tests | 1 | 0 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50178886692) | DbDataKit.Secrets.Store.KeyPermissionException : The secret key directory 'C:\Users\runneradmin\AppData\Local\Temp\dbdata-secrets-vezrrjcj.bdg\keys' has an acce... |
| DbDataKit.Server.Servers.Tests.AgentOperatesRunnerAndGatewayTests.An_agent_publishes_a_package_to_dev_runs_it_and_adds_a_data_source_each_change_approved_by_the... | DbDataKit.Server.Servers.Tests | 0 | 1 | Pull request / console-servers | [2026-12-18](https://github.com/DbDataSync/DbDataKit/actions/runs/50186672159) | The server exited with 2 before it answered at https://127.0.0.1:20441/health: The start failed at the folder step: --channels is no longer read: the runner's c... |
| DbDataKit.Server.Servers.Tests.ChannelConnectionOnRunnerTests.The_console_puts_a_copy_on_a_runner_and_binds_the_write_slot_of_test_as_the_person_and_the_runner_... | DbDataKit.Server.Servers.Tests | 0 | 1 | Pull request / console-servers | [2026-12-18](https://github.com/DbDataSync/DbDataKit/actions/runs/50186672159) | The server exited with 2 before it answered at https://127.0.0.1:20442/health: The start failed at the folder step: --channels is no longer read: the runner's c... |
| DbDataKit.Server.Servers.Tests.ConfigCopiesOnServersTests.A_change_committed_in_the_console_reaches_a_Runner_and_a_Gateway_and_each_starts_from_its_copy_while_t... | DbDataKit.Server.Servers.Tests | 1 | 0 | Pull request / console-servers | [2026-12-18](https://github.com/DbDataSync/DbDataKit/actions/runs/50193284127) | Assert.Equal() Failure: Strings differ ↓ (pos 0) Expected: "277b4b59ea96550d84de4f9bfab99b3b39c06f40" Actual: "efa171f281594e795c73d1c7e11c47c260e2939f" ↑ (pos ... |
| DbDataKit.Server.Servers.Tests.DevelopmentSetUpOnRunnerTests.Set_up_for_dev_from_a_draft_puts_the_copy_with_the_user_on_the_runner_and_binds_the_slot_and_the_lo... | DbDataKit.Server.Servers.Tests | 0 | 1 | Pull request / console-servers | [2026-12-18](https://github.com/DbDataSync/DbDataKit/actions/runs/50186672159) | The server exited with 2 before it answered at https://127.0.0.1:20464/health: The start failed at the folder step: --channels is no longer read: the runner's c... |
| DbDataKit.Server.Servers.Tests.DraftReadBeforePublishTests.A_never_published_draft_is_listed_in_every_channel_and_after_set_up_for_dev_refresh_reads_its_tables_... | DbDataKit.Server.Servers.Tests | 0 | 1 | Pull request / console-servers | [2026-12-18](https://github.com/DbDataSync/DbDataKit/actions/runs/50186672159) | The server exited with 2 before it answered at https://127.0.0.1:20443/health: The start failed at the folder step: --channels is no longer read: the runner's c... |
| DbDataKit.Server.Servers.Tests.StoreDeployOnRunnerTests.A_models_tables_are_deployed_by_a_runner_task_dry_run_first_then_created_then_expanded_and_a_removal_is_... | DbDataKit.Server.Servers.Tests | 1 | 0 | Pull request / console-servers | [2026-12-15](https://github.com/DbDataSync/DbDataKit/actions/runs/49524825103) | System.Net.Sockets.SocketException : Transport endpoint is not connected |
| DbDataKit.Server.Servers.Tests.SyncLibraryValidateOnRunnerTests.Validate_of_a_library_runs_on_the_Runner_in_dev_with_the_bound_login_and_writes_and_drops_a_scra... | DbDataKit.Server.Servers.Tests | 1 | 0 | Pull request / console-servers | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50076792757) | `package install /tmp/ddk-library-validate-57ecc396/runtime/package.yaml /tmp/ddk-library-validate-57ecc396/runtime/files --channel dev --repo /tmp/ddk-library-... |
| DbDataKit.Server.Servers.Tests.SyncOnRunnerTests.Replications_written_as_files_and_published_are_run_paused_resynced_and_provisioned_on_the_runner_with_no_Sync_... | DbDataKit.Server.Servers.Tests | 1 | 0 | Pull request / console-servers | [2026-12-16](https://github.com/DbDataSync/DbDataKit/actions/runs/49780446045) | Waited 120 s for inc: 270 rows in the target (an initial load after the resync). 1.0 s: databases 10.7 s: runtime package installed 10.7 s: connections and repl... |
| DbDataKit.Server.Tests.ConsoleHostServicesTests.An_administrator_asks_the_host_for_a_release_and_sees_where_its_upgrades_stand | DbDataKit.Server.Tests | 0 | 1 | Pull request / console-test-ubuntu-latest | [2026-12-16](https://github.com/DbDataSync/DbDataKit/actions/runs/49751389931) | Assert.Contains() Failure: Sub-string not found String: "The images of release 2026.12.20.900 do not match "··· Not found: "is not on this machine after the pul... |
| DbDataKit.Server.Tests.RunnerRelayTableTests.Every_route_of_the_Runner_is_relayed_or_named_as_not_relayed | DbDataKit.Server.Tests | 0 | 1 | Pull request / console-test-ubuntu-latest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50107016104) | The console's relay does not pass these routes of the Runner; add each to ServerProducts.RunnerRoutes with the role the runner asks, or name it in NotRelayed wi... |
| DbDataKit.Server.Tests.WorkspaceRelayTableTests.Every_route_of_the_Workspace_server_is_relayed_or_named_as_not_relayed | DbDataKit.Server.Tests | 0 | 1 | Pull request / console-test-ubuntu-latest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50107016104) | The console's relay does not pass these routes of the Workspace server; add each to ServerProducts.WorkspaceRoutes with the role it needs, or name it in NotRela... |
| first-run.spec.ts:23 › first run: invitation, passkey, sign-in, users, servers | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-16](https://github.com/DbDataSync/DbDataKit/actions/runs/49916960184) | Error: expect(locator).toBeVisible() failed Locator: getByTestId('commits-table').locator('[data-testid^="commit-"]').first() Expected: visible Timeout: 5000ms ... |
| module-docs.spec.ts:13 › the docs of every module are listed, and a module's page opens in the console with its pictures and its links | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50124151903) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| DbDataKit.State.Tests.StateSnapshotImporterTests.A_populated_state_round_trips_between_every_pair_of_engines(sourceEngine: "sqlserver", targetEngine: "postgres"... | DbDataKit.State.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-state | [2026-12-15](https://github.com/DbDataSync/DbDataKit/actions/runs/49507237161) | Microsoft.Data.SqlClient.SqlException : Execution Timeout Expired. The timeout period elapsed prior to completion of the operation or the server is not respondi... |
| DbDataKit.State.Tests.StateSnapshotPayloadTests.A_two_hundred_mebibyte_payload_is_exported_holding_a_few_chunks_in_memory(engine: "postgres") | DbDataKit.State.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-state | [2026-12-15](https://github.com/DbDataSync/DbDataKit/actions/runs/49507237161) | Npgsql.PostgresException : 57P01: terminating connection due to administrator command |
| DbDataKit.Views.Hosting.Tests.CustomViewExportTests.A_custom_page_is_the_top_level_document_and_paginates_with_the_rows_embedded_as_json | DbDataKit.Views.Hosting.Tests | 1 | 0 | Promotion / shared-views-export-windows-latest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50092110602) | DbDataKit.Views.Export.ExportException : the export took longer than 60 s (views.export.deadline_seconds) and was stopped. ---- System.OperationCanceledExceptio... |
| DbDataRunner.Tests.RunnerOutboundTests.A_listed_Gateway_is_told_and_the_same_Gateway_at_an_unlisted_address_is_refused_and_audited | DbDataRunner.Tests | 1 | 0 | Pull request / runner-state-sqlserver | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50162310195) | System.InvalidOperationException : Collection was modified; enumeration operation may not execute. |
| DbDataSync.Cli.Tests.PackagePublishOnRealRunnerTests.AChangeToOneReplicationRepublishesOnlyItsFiles_AndTheSameSetAgainSendsNothing | DbDataSync.Cli.Tests | 1 | 0 | Promotion / sync-dotnet-windows | [2026-12-16](https://github.com/DbDataSync/DbDataKit/actions/runs/49825337098) | System.TimeoutException : Waited 120 seconds for sales-set on prod to be at version 1: head DefinitionHead { Kind = integration, Name = sales-set, Channel = pro... |
| DbDataSync.Drivers.Loader.Tests.DriverLibrariesPartTests.TheIkvmRuntimeOfAJdbcDriverIsRestoredIntoThePartAndLoadsFromAReadOnlyView | DbDataSync.Drivers.Loader.Tests | 1 | 0 | DbDataSync CI / sync-dotnet-integration-rest | [2026-12-13](https://github.com/DbDataSync/DbDataKit/actions/runs/49147978537) | System.InvalidOperationException : library 'ikvm' cannot be restored for linux-x64: https://api.nuget.org/v3/index.json listed IKVM.8.16.1 but would not serve i... |
| DbDataSync.TaskRunner.Tests.RunExecutorIntegrationTests.AMappingWithProvisioningOff_NeverCreatesTheTargetItInspectedFor | DbDataSync.TaskRunner.Tests | 0 | 1 | Pull request / sync-dotnet-integration-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50178886692) | Microsoft.Data.SqlClient.SqlException : A connection was successfully established with the server, but then an error occurred during the pre-login handshake. (p... |
| DbDataSync.TaskRunner.Tests.RunExecutorIntegrationTests.AMappingWithProvisioningOff_RecoversAnEmptyCacheFromATargetAlreadyInShape | DbDataSync.TaskRunner.Tests | 0 | 1 | Pull request / sync-dotnet-integration-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50178886692) | Microsoft.Data.SqlClient.SqlException : A connection was successfully established with the server, but then an error occurred during the pre-login handshake. (p... |
| DbDataSync.TaskRunner.Tests.RunExecutorIntegrationTests.AWorkerRunningARun_RecordsEnqueueClaimStartAndEnd_InThatOrder | DbDataSync.TaskRunner.Tests | 0 | 1 | Pull request / sync-dotnet-integration-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50178886692) | Microsoft.Data.SqlClient.SqlException : A connection was successfully established with the server, but then an error occurred during the pre-login handshake. (p... |
| DbDataSync.TaskRunner.Tests.RunExecutorIntegrationTests.ReconcileDeletes_RemovesAbsentKeys_ButNeverUpdatesOrTouchesTheWatermark | DbDataSync.TaskRunner.Tests | 0 | 1 | Pull request / sync-dotnet-integration-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50178886692) | Microsoft.Data.SqlClient.SqlException : A connection was successfully established with the server, but then an error occurred during the pre-login handshake. (p... |
| DbDataSync.TaskRunner.Tests.RunExecutorIntegrationTests.TheProvisionedShape_IsOnDiskForTheNextPassToRead | DbDataSync.TaskRunner.Tests | 0 | 1 | Pull request / sync-dotnet-integration-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50178886692) | Microsoft.Data.SqlClient.SqlException : A connection was successfully established with the server, but then an error occurred during the pre-login handshake. (p... |
| DbDataSync.TaskRunner.Tests.RunExecutorTests.ExecuteWorkerAsync_ABusyBulkLoadLane_DoesNotBlockChangeProcessing | DbDataSync.TaskRunner.Tests | 1 | 0 | Pull request / sync-dotnet-windows | [2026-12-18](https://github.com/DbDataSync/DbDataKit/actions/runs/50192995053) | System.OperationCanceledException : The operation was canceled. |
| DbDataSync.TaskRunner.Tests.Scd2NaturalKeyIntegrationTests.AMappingsExplicitNaturalKey_IsUsedInsteadOfTheDerivableOne | DbDataSync.TaskRunner.Tests | 0 | 1 | Pull request / sync-dotnet-integration-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50178886692) | Microsoft.Data.SqlClient.SqlException : A connection was successfully established with the server, but then an error occurred during the pre-login handshake. (p... |
| DbDataSync.TaskRunner.Tests.Scd2NaturalKeyIntegrationTests.AMappingsExplicitNaturalKey_VersionsByTheColumnsItNames | DbDataSync.TaskRunner.Tests | 0 | 1 | Pull request / sync-dotnet-integration-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50178886692) | Microsoft.Data.SqlClient.SqlException : A connection was successfully established with the server, but then an error occurred during the pre-login handshake. (p... |
| DbDataSync.TaskRunner.Tests.Scd2NaturalKeyIntegrationTests.ReconcileDeletes_ASegmentedSweep_OnlyClosesWithinItsOwnRange | DbDataSync.TaskRunner.Tests | 0 | 1 | Pull request / sync-dotnet-integration-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50178886692) | Microsoft.Data.SqlClient.SqlException : A connection was successfully established with the server, but then an error occurred during the pre-login handshake. (p... |
| DbDataSync.TaskRunner.Tests.Scd2NaturalKeyIntegrationTests.ReconcileDeletes_ClosesExactlyTheDeletedKeysOpenVersion_AndLeavesOthersOpen | DbDataSync.TaskRunner.Tests | 0 | 1 | Pull request / sync-dotnet-integration-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50178886692) | Microsoft.Data.SqlClient.SqlException : A connection was successfully established with the server, but then an error occurred during the pre-login handshake. (p... |
| DbDataSync.TaskRunner.Tests.Scd2NaturalKeyIntegrationTests.ReconcileDeletes_ExceedingTheDefaultGuardsRatio_FailsAndClosesNothing | DbDataSync.TaskRunner.Tests | 0 | 1 | Pull request / sync-dotnet-integration-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50178886692) | Microsoft.Data.SqlClient.SqlException : A connection was successfully established with the server, but then an error occurred during the pre-login handshake. (p... |
| DbDataSync.TaskRunner.Tests.Scd2NaturalKeyIntegrationTests.ReconcileDeletes_WithAnOverrideGuard_ClosesEverythingWithoutRefusing | DbDataSync.TaskRunner.Tests | 0 | 1 | Pull request / sync-dotnet-integration-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50178886692) | Microsoft.Data.SqlClient.SqlException : A connection was successfully established with the server, but then an error occurred during the pre-login handshake. (p... |
| DbDataSync.TaskRunner.Tests.Scd2NaturalKeyIntegrationTests.TwoMappingsUnderOneScd2Replication_EachVersionByItsOwnDerivedKey | DbDataSync.TaskRunner.Tests | 0 | 1 | Pull request / sync-dotnet-integration-rest | [2026-12-17](https://github.com/DbDataSync/DbDataKit/actions/runs/50178886692) | Microsoft.Data.SqlClient.SqlException : A connection was successfully established with the server, but then an error occurred during the pre-login handshake. (p... |
