# Status

Written 2026-12-15 04:02 UTC from `next` at [3105b80932](https://github.com/DbDataSync/DbDataKit/commit/3105b8093229c8ef3e88c9e562112be16af6968f) (committed 2026-12-15 03:58 UTC). It counts on `next`, which holds all planning: planning pushed to `main` reaches it by the workflow "Merge main into next", and the task branches merge into it. A task is merged when its row has left its subject and a commit on `next` names it.

Statuses: **merged**; **ready**, its branch `backup/<slug>-<n>` has no wip file left (waiting for the reviewer); **in progress**, its branch has one; **blocked**, a task it depends on is not merged; **not started**; **unknown**, in no subject and named by no commit.

## Totals

267 open tasks in 44 subjects: 7 ready, 3 in progress, 109 blocked, 148 not started. 2 open proposed decisions.

## Plans

| Plan | Tasks | Merged | Ready | In progress | Blocked | Not started | Unknown |
| --- | --- | --- | --- | --- | --- | --- | --- |
| [CONTAINERS](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/plans/CONTAINERS.md) | 44 | 26 | 1 | 1 | 12 | 4 | 0 |
| [CIFLOW](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/plans/CIFLOW.md) | 11 | 11 | 0 | 0 | 0 | 0 | 0 |
| [AGENTDEV](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/plans/AGENTDEV.md) | 22 | 18 | 0 | 0 | 1 | 3 | 0 |
| [SEEDSANDSAMPLES](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/plans/SEEDSANDSAMPLES.md) | 14 | 11 | 0 | 0 | 3 | 0 | 0 |
| [SYNCDONE](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/plans/SYNCDONE.md) | 7 | 2 | 0 | 0 | 1 | 4 | 0 |

Each plan's tasks: `python3 -I scripts/plan_status.py <NAME> --base next`, where ready counts as in progress.

## Subjects

In the order of the index. Open tasks are the rows of the subject's task table.

| Subject | Index status | Open tasks | Ready | In progress | Blocked | Not started | Open proposals |
| --- | --- | --- | --- | --- | --- | --- | --- |
| [CTRIMAGE](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/CTRIMAGE.md) | active | 3 | 0 | 1 | 1 | 1 | 0 |
| [CTRHOST](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/CTRHOST.md) | next | 15 | 3 | 1 | 2 | 9 | 0 |
| [CTRSANDBOX](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/CTRSANDBOX.md) | queued | 2 | 0 | 0 | 2 | 0 | 0 |
| [KERBEROS](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/KERBEROS.md) | queued | 3 | 0 | 0 | 3 | 0 | 0 |
| [ODBCPROXY](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/ODBCPROXY.md) | queued | 5 | 1 | 0 | 4 | 0 | 0 |
| [INSTALLER](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/INSTALLER.md) | active | 5 | 0 | 0 | 2 | 3 | 0 |
| [TRUSTZONES](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/TRUSTZONES.md) | next | 13 | 0 | 0 | 8 | 5 | 0 |
| [CERTIFICATES](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/CERTIFICATES.md) | open design | 0 | 0 | 0 | 0 | 0 | 0 |
| [ALERTING](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/ALERTING.md) | queued | 6 | 0 | 0 | 4 | 2 | 0 |
| [DATAQUALITY](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/DATAQUALITY.md) | queued | 6 | 0 | 0 | 2 | 4 | 0 |
| [AUTHORING](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/AUTHORING.md) | queued | 13 | 0 | 0 | 2 | 11 | 0 |
| [SYNCAUTHORING](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/SYNCAUTHORING.md) | queued | 1 | 0 | 0 | 0 | 1 | 0 |
| [PAGEFORMAT](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/PAGEFORMAT.md) | queued | 16 | 0 | 0 | 12 | 4 | 0 |
| [PUBLISHING](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/PUBLISHING.md) | queued | 7 | 0 | 0 | 1 | 6 | 0 |
| [SUBSCRIPTIONS](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/SUBSCRIPTIONS.md) | queued | 3 | 0 | 0 | 3 | 0 | 0 |
| [REPORTCATALOGS](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/REPORTCATALOGS.md) | queued | 4 | 0 | 0 | 3 | 1 | 0 |
| [APPHOSTING](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/APPHOSTING.md) | queued | 7 | 0 | 0 | 3 | 4 | 0 |
| [BACKUPRESTORE](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/BACKUPRESTORE.md) | queued | 6 | 0 | 0 | 3 | 3 | 0 |
| [KNOWLEDGE](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/KNOWLEDGE.md) | queued | 11 | 0 | 0 | 10 | 1 | 0 |
| [CHANNELS](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/CHANNELS.md) | queued | 6 | 0 | 0 | 1 | 5 | 0 |
| [SEMANTICS](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/SEMANTICS.md) | queued | 8 | 0 | 0 | 1 | 7 | 0 |
| [MASTERDATA](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/MASTERDATA.md) | queued | 9 | 0 | 0 | 3 | 6 | 0 |
| [RUNNER](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/RUNNER.md) | queued | 6 | 0 | 0 | 0 | 6 | 0 |
| [CODECLEANUP](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/CODECLEANUP.md) | queued | 15 | 0 | 0 | 6 | 9 | 0 |
| [FABRICSERVING](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/FABRICSERVING.md) | open design | 0 | 0 | 0 | 0 | 0 | 0 |
| [AGENTTOOLS](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/AGENTTOOLS.md) | queued | 8 | 0 | 0 | 2 | 6 | 0 |
| [CLOUDDEV](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/CLOUDDEV.md) | active | 1 | 1 | 0 | 0 | 0 | 0 |
| [SAMPLEDATA](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/SAMPLEDATA.md) | queued | 5 | 0 | 0 | 3 | 2 | 0 |
| [CLI](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/CLI.md) | queued | 11 | 0 | 0 | 4 | 7 | 0 |
| [DOCSREVIEW](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/DOCSREVIEW.md) | queued | 6 | 0 | 0 | 3 | 3 | 0 |
| [WORKSPACEISOLATION](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/WORKSPACEISOLATION.md) | queued | 1 | 0 | 0 | 0 | 1 | 0 |
| [ERRORDETAILS](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/ERRORDETAILS.md) | queued | 9 | 0 | 0 | 5 | 4 | 0 |
| [PLUGINS](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/PLUGINS.md) | open design | 0 | 0 | 0 | 0 | 0 | 0 |
| [SANDBOX](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/SANDBOX.md) | active | 17 | 0 | 0 | 5 | 12 | 0 |
| [CI](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/CI.md) | queued | 9 | 2 | 1 | 0 | 6 | 2 |
| [SYNC](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/SYNC.md) | queued | 4 | 0 | 0 | 1 | 3 | 0 |
| [CONNECTIONS](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/CONNECTIONS.md) | queued | 3 | 0 | 0 | 0 | 3 | 0 |
| [INTEGRATIONS](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/INTEGRATIONS.md) | open design | 0 | 0 | 0 | 0 | 0 | 0 |
| [ACTIONS](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/ACTIONS.md) | queued | 4 | 0 | 0 | 4 | 0 | 0 |
| [AGENTS](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/AGENTS.md) | queued | 5 | 0 | 0 | 2 | 3 | 0 |
| [TESTING](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/TESTING.md) | queued | 6 | 0 | 0 | 1 | 5 | 0 |
| [BUILD](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/BUILD.md) | queued | 1 | 0 | 0 | 1 | 0 | 0 |
| [LINEAGE](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/LINEAGE.md) | queued | 1 | 0 | 0 | 0 | 1 | 0 |
| [SEEDS](https://github.com/DbDataSync/DbDataKit/blob/3105b8093229c8ef3e88c9e562112be16af6968f/planning/SEEDS.md) | queued | 6 | 0 | 0 | 2 | 4 | 0 |
| **Total** | | **267** | **7** | **3** | **109** | **148** | **2** |

## Trend

A task is opened on the day its row first appears in a subject and closed on the day it leaves it (merged, moved to another subject under a new id, or dropped). The rows of the first commit of `planning/` are the backlog it started with. Read from the first-parent history of `next`, by the day each commit landed.

From 2026-11-17, the first commit of `planning/`, to 2026-12-15: one point per day (UTC).

```mermaid
xychart-beta
    title "Tasks opened (bars) and closed (line) per day"
    x-axis ["11-17", "11-18", "11-19", "11-20", "11-21", "11-22", "11-23", "11-24", "11-25", "11-26", "11-27", "11-28", "11-29", "11-30", "12-01", "12-02", "12-03", "12-04", "12-05", "12-06", "12-07", "12-08", "12-09", "12-10", "12-11", "12-12", "12-13", "12-14", "12-15"]
    y-axis "Tasks" 0 --> 106
    bar [0, 61, 38, 13, 5, 2, 12, 14, 6, 9, 1, 106, 25, 18, 10, 17, 29, 12, 17, 40, 5, 0, 0, 9, 2, 2, 4, 4, 8]
    line [0, 14, 3, 2, 13, 8, 21, 4, 7, 17, 3, 92, 16, 17, 5, 24, 20, 19, 22, 19, 5, 0, 0, 16, 4, 7, 2, 4, 7]
```

```mermaid
xychart-beta
    title "Open tasks at the end of each day"
    x-axis ["11-17", "11-18", "11-19", "11-20", "11-21", "11-22", "11-23", "11-24", "11-25", "11-26", "11-27", "11-28", "11-29", "11-30", "12-01", "12-02", "12-03", "12-04", "12-05", "12-06", "12-07", "12-08", "12-09", "12-10", "12-11", "12-12", "12-13", "12-14", "12-15"]
    y-axis "Open tasks" 0 --> 278
    line [169, 216, 251, 262, 254, 248, 239, 249, 248, 240, 238, 252, 261, 262, 267, 260, 269, 262, 257, 278, 278, 278, 278, 271, 269, 264, 266, 266, 267]
```

<details><summary>The numbers</summary>

| Day | Opened | Closed | Open at the end of the day |
| --- | --- | --- | --- |
| 2026-12-15 | 8 | 7 | 267 |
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

Weekly, from the week of 2026-11-16 (weeks start on Monday, UTC), from the git history of `next` and the GitHub API. Nothing here is filled in by hand. How each number is read: `scripts/status_measures.py`.

### Where new task rows come from

Each task row the first time it appears in a subject, by the commit that added it: **answer**, an owner's answer ("answered by the owner"); **CI**, a row of CI added by a commit about a flake or CI, or naming `docs/ci-flakes.md`; **follow-up**, the commit's message starts with a task id; **new work**, a `Planning:` commit or one that starts with a subject's slug; **unknown**, anything else. The 169 rows of the first commit of `planning/` are the backlog it started with.

```mermaid
xychart-beta
    title "New task rows (bars) and follow-ups among them (line)"
    x-axis ["11-16", "11-23", "11-30", "12-07", "12-14"]
    y-axis "Rows" 0 --> 169
    bar [123, 169, 130, 22, 12]
    line [18, 55, 84, 18, 8]
```

| Week | New rows | Answer | CI | Follow-up | New work | Unknown |
| --- | --- | --- | --- | --- | --- | --- |
| 2026-12-14 | 12 | 7 | 1 | 0 | 3 | 1 |
| 2026-12-07 | 22 | 13 | 5 | 0 | 3 | 1 |
| 2026-11-30 | 130 | 57 | 23 | 4 | 31 | 15 |
| 2026-11-23 | 169 | 43 | 7 | 5 | 114 | 0 |
| 2026-11-16 | 123 | 17 | 0 | 1 | 104 | 1 |

### Answers that changed what was built

Each proposal an owner's answer names (a commit "<ids>: answered by the owner: <answer>"), the first time: **confirmed** when the answer says confirmed, as built, agreed or as it is, or names the option the proposal said was built; **changed** when it names another option or says something else; **unknown** when the commit gives no answer, or names an option and the proposal's built option cannot be read. The rate is changed against confirmed and changed.

```mermaid
xychart-beta
    title "Proposals answered (bars) and changed (line)"
    x-axis ["11-16", "11-23", "11-30", "12-07", "12-14"]
    y-axis "Proposals" 0 --> 307
    bar [40, 59, 307, 90, 33]
    line [21, 11, 54, 36, 4]
```

| Week | Answered | Confirmed | Changed | Unknown | Rate changed |
| --- | --- | --- | --- | --- | --- |
| 2026-12-14 | 33 | 22 | 4 | 7 | 15% |
| 2026-12-07 | 90 | 48 | 36 | 6 | 43% |
| 2026-11-30 | 307 | 203 | 54 | 50 | 21% |
| 2026-11-23 | 59 | 16 | 11 | 32 | 41% |
| 2026-11-16 | 40 | 4 | 21 | 15 | 84% |

### Review pull requests

Each merged pull request from a branch `work/*` (the reviewer's batches, into `next`, and into `main` before `next` existed), in the week it merged: the hours from the first commit of its branch to the merge, the CI rounds it took (each head commit CI ran on for the pull request, plus each rerun; API) and the tasks it brought (the task ids that start its commits' messages).

```mermaid
xychart-beta
    title "Hours from a review branch's first commit to its merge (median)"
    x-axis ["11-16", "11-23", "11-30", "12-07", "12-14"]
    y-axis "Hours" 0 --> 2.8
    bar [2.8, 1.4, 1.0, 0.7, 0.8]
```

| Week | Reviews | Hours to merge (median) | CI rounds (mean) | Tasks per review (mean) |
| --- | --- | --- | --- | --- |
| 2026-12-14 | 5 | 0.8 | 1.8 | 1.2 |
| 2026-12-07 | 14 | 0.7 | 2.1 | 1.8 |
| 2026-11-30 | 79 | 1.0 | 2.9 | 1.8 |
| 2026-11-23 | 27 | 1.4 | 3.7 | 1.7 |
| 2026-11-16 | 12 | 2.8 | 3.0 | 2.1 |

### From next to main

Each Promotion run on `next` that moved `main` (API), in the week it ended: the hours from the oldest merge of a pull request into `next` it brought to the run's end. The first run of the period is left out, since what it brought is not known. Failed: the Promotion runs on `next` that ended in failure, in the week they started.

```mermaid
xychart-beta
    title "Hours a merge into next waits for main (median)"
    x-axis ["11-16", "11-23", "11-30", "12-07", "12-14"]
    y-axis "Hours" 0 --> 6.3
    bar [0, 0, 6.3, 1.4, 1.2]
```

| Week | Promotions | Wait in hours (median) | Failed runs |
| --- | --- | --- | --- |
| 2026-12-14 | 4 | 1.2 | 0 |
| 2026-12-07 | 10 | 1.4 | 8 |
| 2026-11-30 | 6 | 6.3 | 8 |
| 2026-11-23 | 0 | – | 0 |
| 2026-11-16 | 0 | – | 0 |

### Lead time of a task

Each task, in the week `main` first held it: the days from the first commit whose message starts with its id to that moment (the merge of a pull request into `main`, or the Promotion run that brought a merge into `next`; API).

```mermaid
xychart-beta
    title "Days from a task's first commit to main (median)"
    x-axis ["11-16", "11-23", "11-30", "12-07", "12-14"]
    y-axis "Days" 0 --> 1
    bar [0.3, 0.1, 0.6, 0.2, 0.1]
```

| Week | Tasks on main | Lead time in days (median) |
| --- | --- | --- |
| 2026-12-14 | 12 | 0.1 |
| 2026-12-07 | 32 | 0.2 |
| 2026-11-30 | 119 | 0.6 |
| 2026-11-23 | 69 | 0.1 |
| 2026-11-16 | 32 | 0.3 |

### Changes of the working instructions

Each commit since the first week that changed `CLAUDE.md`, `planning/ROLES.md` or `.claude/agents/*.md`, with each measure for the 14 days before it and the 14 days after it (fewer when it is recent; the column says how many). Several changes close together share their days.

The newest, [c913f0a19](https://github.com/DbDataSync/DbDataKit/commit/c913f0a19f85a3469b8677194ed8182f3882b727) on 2026-12-15 03:52 UTC: Reviewer: a single ready branch goes into next by its own pull request; several pull requests may be open at once; answe...

| Measure | 14 days before | 0 days after |
| --- | --- | --- |
| New task rows | 152 | 0 |
| Of them follow-ups (answer, CI, task) | 64% | – |
| Proposals answered | 394 | 0 |
| Answered otherwise than built | 25% | – |
| Review pull requests | 82 | 1 |
| Hours from first push to merge (median) | 0.8 | 1.1 |
| CI rounds per review (mean) | 2.7 | 3.0 |
| Tasks per review (mean) | 1.9 | 1.0 |
| Hours a merge into next waits for main (median) | 1.6 | – |
| Promotion runs that failed | 16 | 0 |
| Tasks on main | 145 | 0 |
| Lead time in days (median) | 0.3 | – |

<details><summary>All 77 changes, newest first (before → after)</summary>

| Commit | Day | Change | Days after | New task rows | Of them follow-ups (answer, CI, task) | Proposals answered | Answered otherwise than built | Review pull requests | Hours from first push to merge (median) | CI rounds per review (mean) | Tasks per review (mean) | Hours a merge into next waits for main (median) | Promotion runs that failed | Tasks on main | Lead time in days (median) |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| [c913f0a19](https://github.com/DbDataSync/DbDataKit/commit/c913f0a19f85a3469b8677194ed8182f3882b727) | 2026-12-15 | Reviewer: a single ready branch goes into next by its own pull request; several ... | 0 | 152 → 0 | 64% → – | 394 → 0 | 25% → – | 82 → 1 | 0.8 → 1.1 | 2.7 → 3.0 | 1.9 → 1.0 | 1.6 → – | 16 → 0 | 145 → 0 | 0.3 → – |
| [acc927808](https://github.com/DbDataSync/DbDataKit/commit/acc927808f1ece8afdee4f57a5daf218fdcfe569) | 2026-12-15 | Workers decide and build: the last lines that still spoke of reporting every def... | 0 | 152 → 0 | 64% → – | 398 → 0 | 26% → – | 82 → 1 | 0.8 → 1.1 | 2.7 → 3.0 | 1.9 → 1.0 | 1.6 → – | 16 → 0 | 145 → 0 | 0.3 → – |
| [87ce1568c](https://github.com/DbDataSync/DbDataKit/commit/87ce1568c6ac1522777fffa8ce5b402303f98cf7) | 2026-12-15 | Workers decide and build what they recommend; only significant choices reach the... | 0 | 152 → 0 | 64% → – | 398 → 0 | 26% → – | 82 → 1 | 0.8 → 1.1 | 2.7 → 3.0 | 1.9 → 1.0 | 1.6 → – | 16 → 0 | 145 → 0 | 0.3 → – |
| [a13da4815](https://github.com/DbDataSync/DbDataKit/commit/a13da4815a974b5ef27e1ee481b8b35f59e266b6) | 2026-12-15 | CONNECTIONS-P1 to P5: answered by the owner: as built | 0 | 152 → 0 | 64% → – | 393 → 5 | 26% → 0% | 82 → 1 | 0.8 → 1.1 | 2.7 → 3.0 | 1.9 → 1.0 | 1.6 → – | 16 → 0 | 145 → 0 | 0.3 → – |
| [f7499c39e](https://github.com/DbDataSync/DbDataKit/commit/f7499c39ecfeb7a34ed90d4130ce3a5046a0bab3) | 2026-12-15 | CLOUDDEV-P27, P28: answered by the owner: (b) and (a) | 0 | 151 → 1 | 65% → 0% | 392 → 7 | 26% → 0% | 82 → 1 | 0.8 → 1.1 | 2.7 → 3.0 | 1.9 → 1.0 | 1.6 → – | 16 → 0 | 145 → 0 | 0.3 → – |
| [cb747edb2](https://github.com/DbDataSync/DbDataKit/commit/cb747edb2f0a6f25c737dbdb8b187c430e5bb0dc) | 2026-12-14 | Code standards: each fact is defined once (docs/code-standards.md), with pointer... | 0 | 143 → 9 | 64% → 78% | 378 → 25 | 27% → 0% | 83 → 1 | 0.8 → 1.1 | 2.7 → 3.0 | 1.9 → 1.0 | 1.8 → 0.9 | 16 → 0 | 137 → 8 | 0.4 → 0.1 |
| [17252de49](https://github.com/DbDataSync/DbDataKit/commit/17252de49241cc006a9a53048d7603086fbb3720) | 2026-12-14 | ROLES: the plan example names made-up task ids | 0 | 151 → 12 | 67% → 67% | 397 → 33 | 26% → 15% | 91 → 5 | 1.0 → 0.8 | 2.8 → 1.8 | 1.8 → 1.2 | 2.2 → 1.2 | 16 → 0 | 148 → 12 | 0.4 → 0.1 |
| [d57e4ef4c](https://github.com/DbDataSync/DbDataKit/commit/d57e4ef4c0eb78b1e78e0cc8793b4a70c7cd3cfe) | 2026-12-13 | CTRHOST-12: CLAUDE.md names the host service and the sandbox launcher | 1 | 154 → 12 | 68% → 67% | 397 → 33 | 26% → 15% | 93 → 6 | 1.0 → 0.8 | 2.8 → 1.7 | 1.8 → 1.2 | 2.6 → 1.0 | 16 → 0 | 150 → 14 | 0.5 → 0.1 |
| [759c31e2f](https://github.com/DbDataSync/DbDataKit/commit/759c31e2f8ff605570c1c7a636c09a60f58a2118) | 2026-12-12 | CTRIMAGE-P39: answered by the owner: keep it as built, and make the CLAUDE.md ch... | 2 | 269 → 17 | 41% → 76% | 379 → 71 | 21% → 44% | 96 → 10 | 1.1 → 0.7 | 2.8 → 1.7 | 1.8 → 1.2 | 3.3 → 1.0 | 15 → 1 | 158 → 22 | 0.4 → 0.1 |
| [9741037da](https://github.com/DbDataSync/DbDataKit/commit/9741037da9c3caf899800293cedd541cacdac31b) | 2026-12-07 | CTRIMAGE-P19: answered by the owner: approved, apply the text to docs/architectu... | 8 | 298 → 34 | 46% → 76% | 364 → 119 | 22% → 37% | 104 → 19 | 1.1 → 0.7 | 3.1 → 2.1 | 1.8 → 1.6 | 6.3 → 1.2 | 8 → 8 | 186 → 44 | 0.2 → 0.1 |
| [1a5edd281](https://github.com/DbDataSync/DbDataKit/commit/1a5edd281b4a7a4bee8a820fcc7f5bf374ffb10a) | 2026-12-06 | Planning CONTAINERS: the owner's approvals; CLAUDE.md's text for PostgreSQL in c... | 8 | 299 → 34 | 46% → 76% | 366 → 123 | 23% → 36% | 106 → 19 | 1.1 → 0.7 | 3.1 → 2.1 | 1.8 → 1.6 | 6.3 → 1.2 | 8 → 8 | 188 → 44 | 0.2 → 0.1 |
| [b4063b48e](https://github.com/DbDataSync/DbDataKit/commit/b4063b48ea0365eee972e299ffdb4db5a83f2f49) | 2026-12-05 | Workers build the option they recommend when it fits within the task, with four ... | 9 | 256 → 79 | 51% → 43% | 332 → 163 | 24% → 32% | 105 → 26 | 1.1 → 0.8 | 3.2 → 2.2 | 1.6 → 2.3 | 15.4 → 1.0 | 8 → 8 | 179 → 67 | 0.3 → 0.1 |
| [e438835b7](https://github.com/DbDataSync/DbDataKit/commit/e438835b75ac22a3c693bb374f84026cbc0bf8f3) | 2026-12-05 | CLAUDE.md: the ODBC tests are named by their libraries, not "Kit" (approved by t... | 9 | 246 → 89 | 50% → 48% | 266 → 230 | 29% → 25% | 105 → 26 | 1.1 → 0.8 | 3.2 → 2.2 | 1.6 → 2.3 | 15.4 → 1.0 | 8 → 8 | 179 → 67 | 0.3 → 0.1 |
| [a57f08b55](https://github.com/DbDataSync/DbDataKit/commit/a57f08b553285e3355f6f67dd17299135932a884) | 2026-12-03 | Planning: a separate process outside the architecture's list is the owner's deci... | 11 | 236 → 126 | 39% → 61% | 160 → 351 | 49% → 23% | 89 → 45 | 1.1 → 0.8 | 3.2 → 2.5 | 1.6 → 2.2 | – → 1.6 | 0 → 16 | 153 → 106 | 0.3 → 0.2 |
| [a92ef81b6](https://github.com/DbDataSync/DbDataKit/commit/a92ef81b635fee7d51b2b567b990b6addf70b80e) | 2026-12-03 | Planning: workers check where the code is headed before changing it | 11 | 236 → 126 | 39% → 61% | 160 → 351 | 49% → 23% | 89 → 45 | 1.1 → 0.8 | 3.2 → 2.5 | 1.6 → 2.2 | – → 1.6 | 0 → 16 | 153 → 106 | 0.3 → 0.2 |
| [b99190afc](https://github.com/DbDataSync/DbDataKit/commit/b99190afc3ba19fcfd0cd444cbee5b8bb6acee6c) | 2026-12-03 | CI-31: CLAUDE.md and ROLES.md name scripts/checks.py and premerge_no_wip.py | 11 | 235 → 127 | 39% → 61% | 160 → 351 | 49% → 23% | 88 → 46 | 1.2 → 0.8 | 3.2 → 2.5 | 1.5 → 2.3 | – → 1.6 | 0 → 16 | 153 → 106 | 0.3 → 0.2 |
| [ec32ff373](https://github.com/DbDataSync/DbDataKit/commit/ec32ff373e502f087fc8d516b787479d165e6510) | 2026-12-03 | Planning: CLAUDE.md names the batch branch and the drafting worker's branch | 11 | 237 → 127 | 39% → 61% | 161 → 351 | 49% → 23% | 87 → 47 | 1.3 → 0.8 | 3.2 → 2.5 | 1.6 → 2.3 | – → 1.6 | 0 → 16 | 153 → 106 | 0.3 → 0.2 |
| [85548f6e6](https://github.com/DbDataSync/DbDataKit/commit/85548f6e6dae5acc7216a4ca3f3cd3d786550994) | 2026-12-03 | Planning: the reviewer merges ready branches in batches, a failure on next is fi... | 11 | 237 → 127 | 39% → 61% | 161 → 351 | 49% → 23% | 87 → 47 | 1.3 → 0.8 | 3.2 → 2.5 | 1.6 → 2.3 | – → 1.6 | 0 → 16 | 153 → 106 | 0.3 → 0.2 |
| [dd807cd77](https://github.com/DbDataSync/DbDataKit/commit/dd807cd77bed14a8eac7972cc1e402a88839e86d) | 2026-12-03 | CI-31: scripts/checks.py runs every check_*.py; check_no_wip.py is premerge_no_w... | 11 | 244 → 127 | 38% → 61% | 161 → 351 | 49% → 23% | 87 → 47 | 1.3 → 0.8 | 3.2 → 2.5 | 1.6 → 2.3 | – → 1.6 | 0 → 16 | 153 → 106 | 0.3 → 0.2 |
| [cd66e3f46](https://github.com/DbDataSync/DbDataKit/commit/cd66e3f4688c05ec78c5244781a0b3893d78a3f2) | 2026-12-03 | CI-31: check_module_references.py, the serving module reference rule before any ... | 12 | 245 → 127 | 38% → 61% | 165 → 351 | 51% → 23% | 87 → 47 | 1.3 → 0.8 | 3.2 → 2.5 | 1.6 → 2.3 | – → 1.6 | 0 → 16 | 153 → 106 | 0.3 → 0.2 |
| [fa2dc5707](https://github.com/DbDataSync/DbDataKit/commit/fa2dc5707cdd108920aa376182af447d3e57fccf) | 2026-12-03 | CLOUDDEV-7: the pointer from CLAUDE.md to docs/cloud-dev.md (approved by the own... | 12 | 259 → 132 | 35% → 61% | 169 → 351 | 53% → 23% | 80 → 54 | 1.5 → 0.8 | 3.3 → 2.5 | 1.6 → 2.1 | – → 1.6 | 0 → 16 | 115 → 144 | 0.1 → 0.3 |
| [c80d1bcfd](https://github.com/DbDataSync/DbDataKit/commit/c80d1bcfd21237f31388fdc531183fd188a40311) | 2026-12-02 | ROLES: a test failure is not rerun after CI's own retry; an infrastructure failu... | 12 | 255 → 136 | 34% → 62% | 169 → 351 | 53% → 23% | 63 → 71 | 1.7 → 0.8 | 3.6 → 2.4 | 1.6 → 2.0 | – → 1.6 | 0 → 16 | 115 → 144 | 0.1 → 0.3 |
| [811eaece6](https://github.com/DbDataSync/DbDataKit/commit/811eaece6a0775a7758bead721b2f85c6465b9ef) | 2026-12-02 | CI-P4 to CI-P12: answered by the owner | 12 | 254 → 137 | 34% → 63% | 164 → 356 | 53% → 23% | 63 → 71 | 1.7 → 0.8 | 3.6 → 2.4 | 1.6 → 2.0 | – → 1.6 | 0 → 16 | 115 → 144 | 0.1 → 0.3 |
| [72a500e4e](https://github.com/DbDataSync/DbDataKit/commit/72a500e4ef5ce7bb7f1b21403a0c4935c32db8b9) | 2026-12-02 | CLAUDE.md and the console's README: no Build, Sync or Store servers in the conso... | 13 | 281 → 141 | 33% → 62% | 163 → 366 | 52% → 24% | 60 → 77 | 2.3 → 0.8 | 3.5 → 2.6 | 1.6 → 1.9 | – → 1.6 | 0 → 16 | 119 → 145 | 0.1 → 0.3 |
| [7333798c1](https://github.com/DbDataSync/DbDataKit/commit/7333798c1eb16e0ca8e6384a484baeb94681a517) | 2026-12-01 | ROLES: every question to the owner carries its context (approved by the owner) | 13 | 305 → 151 | 28% → 64% | 139 → 390 | 51% → 25% | 54 → 83 | 2.5 → 0.8 | 3.4 → 2.7 | 1.7 → 1.9 | – → 1.6 | 0 → 16 | 119 → 145 | 0.1 → 0.3 |
| [c259754af](https://github.com/DbDataSync/DbDataKit/commit/c259754afe3f888351aa1d7f661d03afe9b8d6c3) | 2026-12-01 | CI-P3: answered by the owner: yes, check_apt_cache.py joins the check lists | 13 | 305 → 151 | 28% → 64% | 138 → 391 | 51% → 25% | 54 → 83 | 2.5 → 0.8 | 3.4 → 2.7 | 1.7 → 1.9 | – → 1.6 | 0 → 16 | 119 → 145 | 0.1 → 0.3 |
| [656f9d279](https://github.com/DbDataSync/DbDataKit/commit/656f9d279eb925f3426eb6406c52fdb129a38b89) | 2026-12-01 | CI-P6: answered by the owner: yes, with the backup/<topic> row for planning or d... | 13 | 304 → 152 | 28% → 64% | 136 → 393 | 51% → 25% | 54 → 83 | 2.5 → 0.8 | 3.4 → 2.7 | 1.7 → 1.9 | – → 1.6 | 0 → 16 | 119 → 145 | 0.1 → 0.3 |
| [9b2123a13](https://github.com/DbDataSync/DbDataKit/commit/9b2123a13eba068644e9565a539353444f7d5a9c) | 2026-12-01 | ROLES: task branches start from and merge next (CI-P7), approved by the owner | 14 | 304 → 149 | 28% → 64% | 128 → 391 | 51% → 26% | 54 → 82 | 2.5 → 0.8 | 3.4 → 2.7 | 1.7 → 1.9 | – → 1.8 | 0 → 16 | 119 → 144 | 0.1 → 0.3 |
| [8e65cf3fa](https://github.com/DbDataSync/DbDataKit/commit/8e65cf3faa53a1789ec493d007cf4c3cf7a3e0ba) | 2026-12-01 | CI-P4, CI-P7: answered by the owner: yes, as recommended | 14 | 304 → 149 | 28% → 64% | 126 → 393 | 51% → 26% | 54 → 82 | 2.5 → 0.8 | 3.4 → 2.7 | 1.7 → 1.9 | – → 1.8 | 0 → 16 | 119 → 144 | 0.1 → 0.3 |
| [ed300a6d0](https://github.com/DbDataSync/DbDataKit/commit/ed300a6d00ada89b58dddf4a0d87d7499572e901) | 2026-11-30 | CI-13: the next branch: CI for next, Merge main into next, check_branches.py, th... | 14 | 301 → 143 | 27% → 65% | 122 → 378 | 52% → 27% | 48 → 88 | 2.5 → 0.8 | 3.4 → 2.7 | 1.8 → 1.8 | – → 1.8 | 0 → 16 | 113 → 143 | 0.1 → 0.5 |
| [903167ad3](https://github.com/DbDataSync/DbDataKit/commit/903167ad39bf71892ece601ec58d611820bf7c6e) | 2026-11-30 | Agent workflow: two building workers by default, more sessions on other machines... | 14 | 301 → 143 | 27% → 65% | 122 → 378 | 52% → 27% | 47 → 89 | 2.5 → 0.8 | 3.4 → 2.7 | 1.8 → 1.8 | – → 1.8 | 0 → 16 | 112 → 144 | 0.1 → 0.4 |
| [3158f5407](https://github.com/DbDataSync/DbDataKit/commit/3158f54073bfe21795e339992cb58284aa0fc225) | 2026-11-30 | Reviewer brief and ROLES.md: the session makes the merge call; a planning-only m... | 14 | 301 → 143 | 27% → 65% | 122 → 378 | 52% → 27% | 47 → 89 | 2.5 → 0.8 | 3.4 → 2.7 | 1.8 → 1.8 | – → 1.8 | 0 → 16 | 112 → 144 | 0.1 → 0.4 |
| [e105005ef](https://github.com/DbDataSync/DbDataKit/commit/e105005efa8d2fa4949c41fd7b75fc696ea3bfd9) | 2026-11-30 | CLAUDE.md: the suite is in heavy development; compatibility is designed now and ... | 14 | 301 → 143 | 27% → 65% | 122 → 378 | 52% → 27% | 46 → 90 | 2.5 → 0.8 | 3.4 → 2.7 | 1.8 → 1.8 | – → 1.8 | 0 → 16 | 111 → 145 | 0.1 → 0.4 |
| [1c83fa929](https://github.com/DbDataSync/DbDataKit/commit/1c83fa9297de9bd2725743914d0a8f7d9c574808) | 2026-11-29 | CODECLEANUP-P4: answered by the owner: Warning is fine as long as it triggers an... | 14 | 268 → 172 | 25% → 60% | 93 → 385 | 64% → 25% | 38 → 93 | 1.5 → 1.0 | 3.6 → 2.8 | 1.9 → 1.8 | – → 2.6 | 0 → 16 | 99 → 151 | 0.1 → 0.5 |
| [285d36ef8](https://github.com/DbDataSync/DbDataKit/commit/285d36ef83564c90461f9c44a90539dffd9dd57e) | 2026-11-29 | CODECLEANUP: ROLES.md names the old-plan check; agent check lists run it | 14 | 267 → 173 | 25% → 60% | 93 → 385 | 64% → 25% | 38 → 93 | 1.5 → 1.0 | 3.6 → 2.8 | 1.9 → 1.8 | – → 2.9 | 0 → 16 | 99 → 148 | 0.1 → 0.5 |
| [faeed4929](https://github.com/DbDataSync/DbDataKit/commit/faeed4929f867944e5f7869b10690e6b3ed4f0b5) | 2026-11-28 | CODECLEANUP-6: check_old_plan_refs.py, a baseline of today's references to the d... | 14 | 266 → 173 | 25% → 60% | 93 → 383 | 64% → 25% | 38 → 93 | 1.5 → 1.0 | 3.6 → 2.8 | 1.9 → 1.8 | – → 2.9 | 0 → 16 | 98 → 149 | 0.1 → 0.5 |
| [6426c58d0](https://github.com/DbDataSync/DbDataKit/commit/6426c58d0b35bc5a06022fa8687a8eed8910cdf1) | 2026-11-28 | Planning: ROLES.md names the form a removal task uses for the adapter it removes | 14 | 265 → 174 | 25% → 60% | 93 → 383 | 64% → 25% | 38 → 92 | 1.5 → 1.0 | 3.6 → 2.8 | 1.9 → 1.8 | – → 3.3 | 0 → 16 | 97 → 149 | 0.1 → 0.5 |
| [73e58c293](https://github.com/DbDataSync/DbDataKit/commit/73e58c293c973316cc79ecba7e3bea9526324c51) | 2026-11-28 | CLAUDE.md and agent briefs: sandboxing principles for new code; SANDBOX names CI... | 14 | 259 → 180 | 24% → 61% | 87 → 389 | 71% → 24% | 38 → 92 | 1.5 → 1.0 | 3.6 → 2.8 | 1.9 → 1.8 | – → 3.3 | 0 → 16 | 96 → 150 | 0.1 → 0.5 |
| [fefed1b79](https://github.com/DbDataSync/DbDataKit/commit/fefed1b79b5075820a6aed0f15b6f40fcee76c33) | 2026-11-28 | CLAUDE.md and agent briefs: look for overlapping formats, libraries and screens ... | 14 | 256 → 183 | 23% → 60% | 87 → 389 | 71% → 24% | 38 → 92 | 1.5 → 1.0 | 3.6 → 2.8 | 1.9 → 1.8 | – → 3.3 | 0 → 16 | 93 → 153 | 0.1 → 0.4 |
| [851dfdea9](https://github.com/DbDataSync/DbDataKit/commit/851dfdea9f3c1c1a6a1c717664484afb4e44ab09) | 2026-11-28 | CI: ROLES.md describes the adapter marker of a task row | 14 | 246 → 193 | 24% → 57% | 87 → 372 | 71% → 21% | 37 → 93 | 1.6 → 1.0 | 3.6 → 2.8 | 1.9 → 1.8 | – → 4.7 | 0 → 16 | 92 → 153 | 0.1 → 0.4 |
| [4baef6ccc](https://github.com/DbDataSync/DbDataKit/commit/4baef6ccc334bafab8e14651c8223db350e7c0a1) | 2026-11-28 | CLAUDE.md: a task that adds an adapter names the task that removes it | 14 | 242 → 197 | 25% → 56% | 87 → 372 | 71% → 21% | 37 → 93 | 1.6 → 1.0 | 3.6 → 2.8 | 1.9 → 1.8 | – → 4.7 | 0 → 16 | 92 → 153 | 0.1 → 0.4 |
| [84b702e53](https://github.com/DbDataSync/DbDataKit/commit/84b702e53c8403c7e2db28153454aa67510893cd) | 2026-11-28 | Planning: CLI-2 and -3 cover every Workspace use of dbdatabuild and dbdatasync; ... | 14 | 242 → 197 | 25% → 56% | 86 → 373 | 73% → 21% | 35 → 93 | 1.6 → 1.0 | 3.6 → 2.9 | 1.9 → 1.8 | – → 3.3 | 0 → 16 | 89 → 153 | 0.1 → 0.4 |
| [9cb8d1ecb](https://github.com/DbDataSync/DbDataKit/commit/9cb8d1ecbed819557051c2b1690a08a5ae97612b) | 2026-11-28 | ROLES.md: plans | 14 | 242 → 197 | 25% → 56% | 86 → 373 | 73% → 21% | 35 → 93 | 1.6 → 1.0 | 3.6 → 2.9 | 1.9 → 1.8 | – → 3.3 | 0 → 16 | 89 → 153 | 0.1 → 0.4 |
| [67b8e056d](https://github.com/DbDataSync/DbDataKit/commit/67b8e056d2648b5b071ab62d2b52578e0dabcaea) | 2026-11-28 | ROLES.md: one subject, one place | 14 | 213 → 226 | 28% → 49% | 86 → 373 | 73% → 21% | 33 → 95 | 1.7 → 1.1 | 3.6 → 2.9 | 2.0 → 1.8 | – → 3.3 | 0 → 16 | 86 → 156 | 0.1 → 0.4 |
| [e6ff3d5b0](https://github.com/DbDataSync/DbDataKit/commit/e6ff3d5b086609bd0783d8c176d4fb501f547ccb) | 2026-11-28 | Planning: parked work moves to planning/PARKED.md | 14 | 182 → 257 | 33% → 43% | 86 → 373 | 73% → 21% | 33 → 95 | 1.7 → 1.1 | 3.6 → 2.9 | 2.0 → 1.8 | – → 3.3 | 0 → 16 | 86 → 156 | 0.1 → 0.4 |
| [172df0186](https://github.com/DbDataSync/DbDataKit/commit/172df018692acfd10e8af5649a2402be32fb2e9b) | 2026-11-28 | Planning: CI, a draft subject; reviewer reruns only listed flakes | 14 | 165 → 273 | 33% → 42% | 77 → 378 | 72% → 21% | 31 → 96 | 1.7 → 1.1 | 3.7 → 2.8 | 2.0 → 1.8 | – → 3.3 | 0 → 15 | 84 → 158 | 0.1 → 0.4 |
| [c9ce38985](https://github.com/DbDataSync/DbDataKit/commit/c9ce3898583fce83c52b344b69f44187f1ac8c59) | 2026-11-26 | CLAUDE.md, worker.md: the before-push checks include check_caught_exceptions.py ... | 14 | 164 → 272 | 34% → 41% | 77 → 375 | 72% → 21% | 30 → 96 | 2.0 → 1.1 | 3.8 → 2.8 | 2.1 → 1.8 | – → 6.1 | 0 → 15 | 81 → 158 | 0.1 → 0.4 |
| [59d9ed00c](https://github.com/DbDataSync/DbDataKit/commit/59d9ed00cc1432557cf7b48b9a75d7bdde37ca0c) | 2026-11-26 | Error handling standard: docs/error-handling.md and a CLAUDE.md rule | 14 | 160 → 270 | 32% → 41% | 73 → 371 | 72% → 19% | 29 → 92 | 2.3 → 1.1 | 3.9 → 2.8 | 2.1 → 1.7 | – → 6.7 | 0 → 12 | 79 → 152 | 0.1 → 0.4 |
| [3de99a4bb](https://github.com/DbDataSync/DbDataKit/commit/3de99a4bbba51f2e17a7008095ce0a0e3b720118) | 2026-11-26 | worker.md: read the safety-rule guidance; prod is a channel like any other | 14 | 159 → 268 | 33% → 41% | 70 → 347 | 71% → 21% | 27 → 91 | 1.7 → 1.1 | 3.9 → 2.9 | 2.1 → 1.8 | – → 10.1 | 0 → 10 | 72 → 154 | 0.1 → 0.4 |
| [02362d4af](https://github.com/DbDataSync/DbDataKit/commit/02362d4aff9ee0f0d42f5de931d7ae886087e4af) | 2026-11-23 | ROLES.md: the Task rows example names no real task (owner: "Yes, change that exa... | 14 | 124 → 298 | 15% → 46% | 46 → 360 | 77% → 23% | 14 → 104 | 2.8 → 1.1 | 3.4 → 3.1 | 1.9 → 1.8 | – → 6.3 | 0 → 8 | 34 → 186 | 0.3 → 0.2 |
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

GitHub API calls in this run: 137.

## Tests retried in the last 7 days

100 test(s), from 26 retry report(s). Flaky: passed on the retry. Failed: failed twice.

| Test | Suite | Flaky | Failed | Where | Last | First failure |
| --- | --- | --- | --- | --- | --- | --- |
| DbDataGateway.Tests.Config.ViewsModuleTests.A_gateway_with_no_delivery_channels_enqueues_by_the_kind_the_console_stored_and_sends_nothing_itself | DbDataGateway.Tests | 3 | 0 | DbDataGateway CI / gateway-windows, Pull request / gateway-windows | [2026-12-14](https://github.com/DbDataSync/DbDataKit/actions/runs/49266924575) | Assert.Equal() Failure: Strings differ Expected: "sent" Actual: null |
| DbDataBuild.Tests.Conformance.BuildRuntimePackageTests.A_definition_runs_from_read_only_views_and_the_engine_unpacks_into_the_runtimes_directory_under_the_cache... | DbDataBuild.Tests.Conformance | 0 | 2 | Pull request / build-runtime-package-linux-x64, Pull request / build-runtime-package-win-x64 | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | DbDataKit.State.ServiceStateEngineException : No state engine is named for the Runner: its state is on SQL Server or PostgreSQL. Name the database in the state:... |
| DbDataBuild.Tests.Conformance.ProjectPublishOnRunnerTests.A_published_task_is_the_runners_to_schedule_from_the_first_activation_and_no_owner_is_recorded | DbDataBuild.Tests.Conformance | 0 | 2 | Pull request / build-runtime-package-linux-x64, Pull request / build-runtime-package-win-x64 | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | DbDataKit.State.ServiceStateEngineException : No state engine is named for the Runner: its state is on SQL Server or PostgreSQL. Name the database in the state:... |
| DbDataBuild.Tests.Conformance.ProjectPublishOnRunnerTests.A_version_whose_slots_are_not_bound_in_the_channel_is_refused_naming_the_slot_and_the_channel | DbDataBuild.Tests.Conformance | 0 | 2 | Pull request / build-runtime-package-linux-x64, Pull request / build-runtime-package-win-x64 | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | DbDataKit.State.ServiceStateEngineException : No state engine is named for the Runner: its state is on SQL Server or PostgreSQL. Name the database in the state:... |
| DbDataBuild.Tests.Conformance.ProjectPublishOnRunnerTests.Promotion_moves_the_stored_version_to_another_channel_and_binds_that_channels_own_connections | DbDataBuild.Tests.Conformance | 0 | 2 | Pull request / build-runtime-package-linux-x64, Pull request / build-runtime-package-win-x64 | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | DbDataKit.State.ServiceStateEngineException : No state engine is named for the Runner: its state is on SQL Server or PostgreSQL. Name the database in the state:... |
| DbDataBuild.Tests.Conformance.ProjectPublishOnRunnerTests.Publishing_the_same_project_twice_sends_no_file_the_second_time_and_the_version_stays | DbDataBuild.Tests.Conformance | 0 | 2 | Pull request / build-runtime-package-linux-x64, Pull request / build-runtime-package-win-x64 | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | DbDataKit.State.ServiceStateEngineException : No state engine is named for the Runner: its state is on SQL Server or PostgreSQL. Name the database in the state:... |
| DbDataBuild.Tests.Conformance.ProjectPublishOnRunnerTests.Staging_on_two_runners_ends_with_the_version_ready_on_both_and_the_channel_active | DbDataBuild.Tests.Conformance | 0 | 2 | Pull request / build-runtime-package-linux-x64, Pull request / build-runtime-package-win-x64 | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | DbDataKit.State.ServiceStateEngineException : No state engine is named for the Runner: its state is on SQL Server or PostgreSQL. Name the database in the state:... |
| DbDataKit.Host.Tests.HostUpgradeDockerTests.On_PostgreSQL_an_upgrade_keeps_a_copy_of_the_state_and_a_rollback_starts_the_old_image_on_it | DbDataKit.Host.Tests | 0 | 2 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-14](https://github.com/DbDataSync/DbDataKit/actions/runs/49417550667) | System.PlatformNotSupportedException : Unix file modes are not supported on this platform. |
| DbDataKit.Host.Tests.HostUpgradeDockerTests.On_SQL_Server_an_upgrade_keeps_a_snapshot_of_the_state_and_a_rollback_starts_the_old_image_on_it | DbDataKit.Host.Tests | 0 | 2 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-14](https://github.com/DbDataSync/DbDataKit/actions/runs/49417550667) | System.PlatformNotSupportedException : Unix file modes are not supported on this platform. |
| DbDataKit.Server.Tests.ConsoleDeployTests.A_package_with_no_preflight_is_served_in_prod_as_before_and_the_deploy_says_nothing_was_checked | DbDataKit.Server.Tests | 0 | 2 | Pull request / console-test-windows-latest | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48546803102) | DbDataKit.Web.Trust.PairingFailedException : 127.0.0.1:57302 did not answer as a DbDataKit server (TaskCanceledException). ---- System.Threading.Tasks.TaskCance... |
| DbDataKit.Server.Tests.ConsoleStateConnectionsTests.The_preflight_refuses_the_servers_own_database_and_a_target_that_is_not_empty | DbDataKit.Server.Tests | 0 | 2 | Pull request / console-test-windows-latest | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48546803102) | System.Threading.Tasks.TaskCanceledException : A task was canceled. |
| upgrades.spec.ts:40 › the Servers page and the Upgrades screen show what is available, and a server started by hand is told how to upgrade | DbDataKit.Server.Web.Tests | 0 | 2 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48588661910) | Error: expect(locator).toContainText(expected) failed Locator: getByTestId('upgrades-versions-dbdatarunner') Expected substring: "2099.1.1.1200" Timeout: 5000ms... |
| DbDataSync.Cli.Tests.PackagePublishOnRealRunnerTests.AChangeToOneReplicationRepublishesOnlyItsFiles_AndTheSameSetAgainSendsNothing | DbDataSync.Cli.Tests | 0 | 2 | Pull request / sync-dotnet, Pull request / sync-dotnet-windows | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | DbDataKit.State.ServiceStateEngineException : No state engine is named for the Runner: its state is on SQL Server or PostgreSQL. Name the database in the state:... |
| DbDataSync.Cli.Tests.PackagePublishOnRealRunnerTests.ARepositoryWithALibraryItsLockAndACsxScriptStagesWithTheLockedClosureInTheVersion | DbDataSync.Cli.Tests | 1 | 1 | Promotion / sync-dotnet-windows, Pull request / sync-dotnet | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48601971789) | 127.0.0.1:50332 did not answer as a DbDataKit server (TaskCanceledException). |
| DbDataSync.Cli.Tests.PackagePublishOnRealRunnerTests.ASlotNobodyBoundRefusesTheVersionNamingTheSlotsAndTheChannel_AndNothingIsStaged | DbDataSync.Cli.Tests | 0 | 2 | Pull request / sync-dotnet, Pull request / sync-dotnet-windows | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | DbDataKit.State.ServiceStateEngineException : No state engine is named for the Runner: its state is on SQL Server or PostgreSQL. Name the database in the state:... |
| DbDataSync.Cli.Tests.PackagePublishOnRealRunnerTests.ThreeReplicationsStage_AreReadyOnTheRunner_AndTheManifestDeclaresTheCheckpointThatTheMigrationPlannerReads | DbDataSync.Cli.Tests | 0 | 2 | Pull request / sync-dotnet, Pull request / sync-dotnet-windows | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | DbDataKit.State.ServiceStateEngineException : No state engine is named for the Runner: its state is on SQL Server or PostgreSQL. Name the database in the state:... |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.A_plan_a_person_made_is_applied_by_the_published_operations_package_on_a_real_runner_and_the_tracking_tables... | DbDataBuild.Tests.Conformance | 0 | 1 | Pull request / build-conformance-apply-rest | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | DbDataKit.State.ServiceStateEngineException : No state engine is named for the Runner: its state is on SQL Server or PostgreSQL. Name the database in the state:... |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.A_plan_a_person_made_is_applied_by_the_published_operations_package_on_a_real_runner_and_the_tracking_tables... | DbDataBuild.Tests.Conformance | 0 | 1 | Pull request / build-conformance-apply-sqlserver | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | DbDataKit.State.ServiceStateEngineException : No state engine is named for the Runner: its state is on SQL Server or PostgreSQL. Name the database in the state:... |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.A_refresh_plan_runs_as_a_runner_task_on_its_schedule_and_by_run_now_and_leaves_the_rows_the_command_leaves(n... | DbDataBuild.Tests.Conformance | 0 | 1 | Pull request / build-conformance-apply-rest | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | DbDataKit.State.ServiceStateEngineException : No state engine is named for the Runner: its state is on SQL Server or PostgreSQL. Name the database in the state:... |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.A_refresh_plan_runs_as_a_runner_task_on_its_schedule_and_by_run_now_and_leaves_the_rows_the_command_leaves(n... | DbDataBuild.Tests.Conformance | 0 | 1 | Pull request / build-conformance-apply-sqlserver | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | DbDataKit.State.ServiceStateEngineException : No state engine is named for the Runner: its state is on SQL Server or PostgreSQL. Name the database in the state:... |
| DbDataGateway.Tests.Config.GatewayStateSettingsTests.The_environment_beats_the_file_and_the_flag_beats_the_environment_and_state_show_names_each(engine: "postgr... | DbDataGateway.Tests | 0 | 1 | Pull request / gateway-windows | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | System.Security.Cryptography.CryptographicException : Key not valid for use in specified state. |
| DbDataGateway.Tests.Config.GroupStateTests.A_semantic_package_a_build_server_deploys_once_through_one_instance_is_served_by_every_instance(engine: "postgres") | DbDataGateway.Tests | 0 | 1 | Pull request / gateway-windows | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | PUT /api/v1/semantic-models/sales_catalog: BadRequest {"error":"Data source 'sales-ro' (for source 'sqlserver_sales') did not answer a test query.","valid":fals... |
| DbDataGateway.Tests.Config.GroupStateTests.An_app_reads_and_writes_the_groups_published_model_through_the_apps_host_with_no_store_module_or_store_server(engine:... | DbDataGateway.Tests | 0 | 1 | Pull request / gateway-windows | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | {"error":"The database of the data source \u0027mdm\u0027 could not be reached."} |
| DbDataGateway.Tests.Config.GroupStateTests.The_store_module_reads_and_writes_master_data_through_any_instance_with_no_store_server_running(engine: "postgres") | DbDataGateway.Tests | 0 | 1 | Pull request / gateway-windows | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | {"error":"The database of the data source \u0027mdm\u0027 could not be reached."} |
| DbDataGateway.Tests.Hosting.CliGrammarTests.The_state_verbs_read_the_gateways_state_and_create_nothing | DbDataGateway.Tests | 0 | 1 | Pull request / gateway-windows | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Assert.Contains() Failure: Sub-string not found String: "State database of the gateway\n engine Postg"··· Not found: "not created yet" |
| DbDataKit.Apps.Bundling.Tests.SandboxedBuildTests.In_the_launchers_container_a_build_from_the_store_succeeds_and_says_it_was_sandboxed | DbDataKit.Apps.Bundling.Tests | 1 | 0 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-14](https://github.com/DbDataSync/DbDataKit/actions/runs/49417550667) | The sandbox launcher did not run the build: The container platform could not read the container's output (409): {"message":"can not get logs from container whic... |
| DbDataKit.Delivery.Tests.EmailChannelTests.A_server_that_does_not_offer_starttls_is_refused_for_a_starttls_channel_and_the_login_is_never_sent | DbDataKit.Delivery.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48533855719) | System.InvalidOperationException : Collection was modified; enumeration operation may not execute. |
| DbDataKit.Host.Tests.HostEndpointsTests.A_relay_that_ends_is_started_again_and_a_new_container_gets_a_relay_of_its_own | DbDataKit.Host.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-12](https://github.com/DbDataSync/DbDataKit/actions/runs/49037363941) | System.ArgumentException : The host endpoint 'unix:C:\Users\runneradmin\AppData\Local\Temp\he-mtrtkwem.3vl\c1.sock' is not a Unix socket; it is written `unix:/<... |
| DbDataKit.Host.Tests.HostEndpointsTests.Each_container_is_given_its_own_key_through_its_endpoint_and_refused_another_s | DbDataKit.Host.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-12](https://github.com/DbDataSync/DbDataKit/actions/runs/49037363941) | System.ArgumentException : The host endpoint 'unix:C:\Users\runneradmin\AppData\Local\Temp\he-i1m4xytx.dgt\c1.sock' is not a Unix socket; it is written `unix:/<... |
| DbDataKit.Host.Tests.ServiceHostDockerTests.The_host_starts_the_four_services_each_with_the_host_s_options_and_only_its_own_folder_volume_and_networks | DbDataKit.Host.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-12](https://github.com/DbDataSync/DbDataKit/actions/runs/49025343375) | Assert.Equal() Failure: Values differ Expected: 0 Actual: 1 |
| DbDataKit.Secrets.Store.Tests.HostKeyProtectorTests.A_key_ring_wrapped_with_the_host_key_opens_again_with_the_same_key_and_never_holds_it | DbDataKit.Secrets.Store.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-12](https://github.com/DbDataSync/DbDataKit/actions/runs/49037363941) | System.ArgumentException : The host endpoint 'unix:C:\Users\runneradmin\AppData\Local\Temp\hk-xd3xzkji.aks\host.sock' is not a Unix socket; it is written `unix:... |
| DbDataKit.Secrets.Store.Tests.HostKeyProtectorTests.A_refusal_from_the_host_is_thrown_at_once_with_its_reason | DbDataKit.Secrets.Store.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-12](https://github.com/DbDataSync/DbDataKit/actions/runs/49037363941) | Assert.Throws() Failure: Exception type was not an exact match Expected: typeof(System.InvalidOperationException) Actual: typeof(System.ArgumentException) ---- ... |
| DbDataKit.Secrets.Store.Tests.HostKeyProtectorTests.A_ring_another_protection_wrote_is_refused_naming_both_kinds | DbDataKit.Secrets.Store.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-12](https://github.com/DbDataSync/DbDataKit/actions/runs/49037363941) | Assert.Throws() Failure: Exception type was not an exact match Expected: typeof(System.IO.InvalidDataException) Actual: typeof(System.ArgumentException) ---- Sy... |
| DbDataKit.Secrets.Store.Tests.HostKeyProtectorTests.An_endpoint_that_is_not_there_yet_is_waited_for_and_one_that_never_comes_fails_naming_it | DbDataKit.Secrets.Store.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-12](https://github.com/DbDataSync/DbDataKit/actions/runs/49037363941) | System.ArgumentException : The host endpoint 'unix:C:\Users\runneradmin\AppData\Local\Temp\hk-wminastv.qhz\late.sock' is not a Unix socket; it is written `unix:... |
| DbDataKit.Secrets.Store.Tests.HostKeyProtectorTests.Another_key_or_another_purpose_cannot_open_the_ring_and_says_where_the_file_comes_from | DbDataKit.Secrets.Store.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-12](https://github.com/DbDataSync/DbDataKit/actions/runs/49037363941) | System.ArgumentException : The host endpoint 'unix:C:\Users\runneradmin\AppData\Local\Temp\hk-madx02fi.34k\host.sock' is not a Unix socket; it is written `unix:... |
| DbDataKit.Server.Servers.Tests.SyncScriptTestOnRunnerTests.Test_of_a_script_compiles_and_runs_it_on_the_Runner_and_answers_its_cases_and_the_Workspace_server_st... | DbDataKit.Server.Servers.Tests | 1 | 0 | Promotion / console-servers | [2026-12-15](https://github.com/DbDataSync/DbDataKit/actions/runs/49428211821) | `package install /tmp/ddk-script-test-38c6f09a/runtime/package.yaml /tmp/ddk-script-test-38c6f09a/runtime/files --channel dev --repo /tmp/ddk-script-test-38c6f0... |
| DbDataKit.Server.Tests.ConsoleBindingCompareTests.Publish_reaches_a_gateway_by_the_shared_route_as_the_signed_in_person_and_is_audited_and_an_only_there_binding... | DbDataKit.Server.Tests | 0 | 1 | Pull request / console-test-windows-latest | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Assert.Equal() Failure: Values differ Expected: OK Actual: NotFound |
| DbDataKit.Server.Tests.ConsoleCatalogGatewayReadTests.A_refresh_from_a_gateway_reads_the_data_source_as_the_person_through_the_console_while_the_workspace_serve... | DbDataKit.Server.Tests | 0 | 1 | Pull request / console-test-windows-latest | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | DbDataKit.Web.Trust.IncompatibleServerException : The service is draining for a restart or update, so changes are paused. |
| DbDataKit.Server.Tests.ConsoleCatalogGatewayReadTests.An_answer_that_looks_like_a_secret_is_refused_and_a_server_that_is_not_a_gateway_or_a_project_it_does_not_... | DbDataKit.Server.Tests | 0 | 1 | Pull request / console-test-windows-latest | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48546803102) | DbDataKit.Web.Trust.PairingFailedException : 127.0.0.1:53136 did not answer as a DbDataKit server (TaskCanceledException). ---- System.Threading.Tasks.TaskCance... |
| DbDataKit.Server.Tests.ConsoleCatalogGatewayReadTests.The_connections_name_is_the_data_source_when_none_is_given_and_a_data_source_made_by_hand_is_read_only_onc... | DbDataKit.Server.Tests | 0 | 1 | Pull request / console-test-windows-latest | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48546803102) | System.Threading.Tasks.TaskCanceledException : A task was canceled. |
| DbDataKit.Server.Tests.ConsoleDeployTests.Deploying_a_build_to_prod_runs_its_preflight_on_the_staged_version_before_activating_it_and_an_error_stops_activation_... | DbDataKit.Server.Tests | 0 | 1 | Pull request / console-test-windows-latest | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48546803102) | DbDataKit.Web.Trust.IncompatibleServerException : The service is draining for a restart or update, so changes are paused. |
| DbDataKit.Server.Tests.ConsoleKnowledgeSuggestionsTests.A_suggestion_waits_for_the_index_then_is_written_by_anyone_seen_by_its_person_and_withdrawn_by_them | DbDataKit.Server.Tests | 1 | 0 | Pull request / console-test-ubuntu-latest | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48667867911) | Assert.True() Failure Expected: True Actual: False |
| DbDataKit.Server.Tests.ConsoleLinkTests.A_runner_is_linked_to_a_gateway_through_its_own_route_with_a_code_the_gateway_made_for_it_and_no_code_is_typed | DbDataKit.Server.Tests | 0 | 1 | Pull request / console-test-windows-latest | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48546803102) | System.Threading.Tasks.TaskCanceledException : A task was canceled. |
| DbDataKit.Server.Tests.ConsoleWorkspaceTests.Each_route_of_a_draft_passes_for_the_role_it_needs_and_a_viewer_is_refused_at_the_relay_or_by_the_operation_on_the_... | DbDataKit.Server.Tests | 0 | 1 | Pull request / console-test-windows-latest | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Assert.Equal() Failure: Values differ Expected: Forbidden Actual: Conflict |
| DbDataKit.Server.Tests.IdentityHostTests.A_home_moved_without_its_key_ring_cannot_read_its_signing_keys_and_says_so_instead_of_signing_with_nothing | DbDataKit.Server.Tests | 0 | 1 | Pull request / console-test-windows-latest | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Assert.IsAssignableFrom() Failure: Value is an incompatible type Expected: typeof(System.Security.Cryptography.CryptographicException) Actual: typeof(DbDataKit.... |
| DbDataKit.Server.Tests.IdentityHostTests.The_homes_state_directory_moves_and_the_console_its_session_its_refresh_token_and_the_tokens_keep_working | DbDataKit.Server.Tests | 0 | 1 | Pull request / console-test-windows-latest | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | DbDataKit.Secrets.Store.KeyPermissionException : The secret key file 'C:\Users\runneradmin\AppData\Local\Temp\ddk-idhost-4d24c61e\elsewhere\home-2\secrets\keys\... |
| users-audit.spec.ts:6 › the Audit page lists the administrator's own redemption and narrows by what was done | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| views-actions.spec.ts:6 › a click on a status icon opens the shell's popup in the declaration's words and reports what the Store answered | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| views-apps-addresses.spec.ts:106 › a subdomain is added in the instance editor and routes by name, a name that is not the instance's is refused in the Gateway's... | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| views-catalog.spec.ts:6 › the Catalog tab browses two catalogs, opens an item with parameters in a frame or as a link, and exports in a format it offers | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| views-custom.spec.ts:6 › the editor names no placeholder for a custom widget and shows the component a document names | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| views-dashboards.spec.ts:7 › the Views page opens a dashboard from fixtures: it fits, switches layout, resolves only what changed, refuses a bad file, scrolls a... | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| views-downloads.spec.ts:6 › the Views page downloads the Excel of a layout and a chart's picture through the relay | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| views-editor-axis.spec.ts:13 › the widget editor formats a table column as currency with a sample, aligns and sizes it | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| views-editor-axis.spec.ts:8 › the widget editor builds a nested axis, sets a format and a sort per level, refuses a fourth level and a column beside it | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| views-editor-entries.spec.ts:7 › the widget editor repeats a measure under an alias with its own filter, shows an attribute as icons in a matrix and edits a fie... | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| views-editor-layouts.spec.ts:7 › the editor lays out a dashboard: drag, resize, snap, refuse, mark, select, save | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| views-editor-links.spec.ts:7 › the widget editor adds a form link shown as a dialog, locks a prefilled field, follows it on a click and formats a chart channel | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| views-editor-preview.spec.ts:7 › the report editor previews its unsaved draft through the views module, and says what the module refuses | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| views-editor-query.spec.ts:7 › the widget editor adds a filter and a sort to a chart and refuses an operator the type does not take | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| views-editor-report.spec.ts:7 › the editor builds a report: page, running text, sections, blocks, options, preview, save | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| views-editor-wells.spec.ts:7 › the widget editor fills wells from the catalog, shows the derived request and refuses a wrong field | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| views-editor.spec.ts:7 › the Views page edits a dashboard: build, break, save, reload, conflict, YAML, duplicate, delete | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| views-embed.spec.ts:6 › the editor adds an embedded report, shows it as a link and refuses an address that is not https | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| views-interact.spec.ts:7 › a dashboard cross-filters, drills and returns, refreshes and shows as a kiosk | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| views-mine.spec.ts:8 › the Views page keeps a person's own dashboards: pin, edit, share, history and restore, promote, and another person sees only what is shar... | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| views-published.spec.ts:8 › the Views page opens published dashboards from a Gateway through the relay, per person, and falls back to the fixtures | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| views-sort-print.spec.ts:12 › the report preview offers a print preview only where the host can make a PDF | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| views-sort-print.spec.ts:7 › a viewer sorts a table by its header, and the sort is not stored | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| views-versions.spec.ts:7 › the versions of a published dashboard are listed, an earlier one is served and drawn, a stale change is refused in the Gateway's word... | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| workspace-adopt.spec.ts:10 › a model goes onto a data source made by hand only after the person confirms it by name | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| workspace-authoring-reads.spec.ts:67 › a build draft with no binding offers Set up for development, which binds dev; Refresh then fills the Catalog tab and Test... | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| workspace-authoring.spec.ts:144 › a project of each kind is made in the Workspace, edited with the kind's own check beside it, fixed and published | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| workspace-build-forms.spec.ts:23 › the files of a Build project are edited as forms: a model, a new model by kind, a connection with grants and policy | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| workspace-catalog-refresh.spec.ts:81 › Refresh of a table on the Catalog tab shows "1 column added", and accepted the cache is an unsaved edit recorded as read ... | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| workspace-deploy.spec.ts:12 › a Sync build is staged on a Runner's dev channel with its slot bound, through the console, and the Runner's version is shown | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| workspace-diagnostic-links.spec.ts:10 › a diagnostic code in a build project's check opens its section of Build's docs | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| workspace-files.spec.ts:28 › a person makes a workspace, edits a file, reads the diff, commits, is told the server's words for a push and merges | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| workspace-preflight.spec.ts:12 › a Build package served in prod waits for its preflight: an error keeps it staged until confirmed, and Re-check on the Runs tab ... | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| workspace-publish.spec.ts:132 › an app is made from the template, a spec edited, built, previewed, committed, merged and published, and the instance on the Gate... | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| workspace-rows-paste.spec.ts:113 › pasted rows whose key exists update those rows in the same write, and a row changed meanwhile is refused naming its key | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| workspace-rows-paste.spec.ts:92 › rows pasted from a spreadsheet into an entity grid are checked, fixed and added in one write | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| workspace-rows.spec.ts:54 › the Rows tab offers the console's Gateway that serves the model and edits a row there, with the Workspace server's target list gone | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| workspace-runs.spec.ts:12 › a Sync build published through the console has its setup applied, a replication run and a connection tested, all through the console | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| workspace-seeds.spec.ts:19 › a seed is added on the Seeds tab, previewed, and the dry run of the deploy shows the rows it would insert | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| workspace-store-sample.spec.ts:34 › Sample shows each entity of a two-entity model, and the same seed shows the same rows | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| workspace-table-file.spec.ts:25 › a table file takes three rows pasted from a spreadsheet, flags a bad date, and saves once it is fixed | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| workspaces.spec.ts:28 › the console pairs with a Workspace server, makes a workspace, reads its history, makes a project and abandons the workspace | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| x-approvals-mcp.spec.ts:10 › an agent's step waiting on a Gateway is listed as an agent step, approved with a note, refused in the Gateway's words once, and den... | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| x-bindings-compare.spec.ts:14 › the console compares its bindings with a Gateway, adopts one value and publishes another, and lists every posture choice once | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| x-bindings-runner.spec.ts:11 › a runner slot is bound to a console connection, its copy is compared with the console file and sent again, and production in a de... | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| x-bindings.spec.ts:18 › every slot of every kind is bound per release channel in one place: a model fallback is reordered, a delivery channel is tested through ... | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| x-delivery-connections.spec.ts:8 › a webhook is started from a template, its pasted address is split and only the template is shown | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| x-gateway-access.spec.ts:14 › the access rules screen shows the rules and their tables, the reads-only warning, why a row is or is not seen, the coverage and th... | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| x-inventory-runner.spec.ts:13 › the runner rows say where each connection goes, how the runner holds it against the console file and who uses it, and an unused ... | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| x-outside-connections.spec.ts:18 › an API connection is started from a template, a key written as itself is refused with its line, the file is saved and the typ... | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| x-outside-report-catalog.spec.ts:14 › a report server connection starts with the Windows sign-in, keeps its password as a secret, and changes to the integrated ... | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48520341956) | Error: Command failed: dotnet exec /home/runner/work/DbDataKit/DbDataKit/DbDataKit/src/DbDataKit.Server/bin/Debug/net10.0/dbdatakit-console.dll user invite --em... |
| DbDataKit.Views.Export.Tests.SvgExportTests.The_svg_of_the_named_chart_is_taken_standalone_and_another_chart_is_not_mixed_in | DbDataKit.Views.Export.Tests | 1 | 0 | Promotion / shared-views-export-windows-latest | [2026-12-11](https://github.com/DbDataSync/DbDataKit/actions/runs/48674922917) | DbDataKit.Views.Export.ExportException : the export took longer than 60 s (views.export.deadline_seconds) and was stopped. ---- System.OperationCanceledExceptio... |
| DbDataKit.Views.Hosting.Tests.CustomViewExportTests.A_custom_page_is_the_top_level_document_and_paginates_with_the_rows_embedded_as_json | DbDataKit.Views.Hosting.Tests | 1 | 0 | Promotion / shared-views-export-windows-latest | [2026-12-10](https://github.com/DbDataSync/DbDataKit/actions/runs/48647852914) | DbDataKit.Views.Export.ExportException : the export took longer than 60 s (views.export.deadline_seconds) and was stopped. ---- System.OperationCanceledExceptio... |
| DbDataSync.Drivers.Loader.Tests.DriverLibrariesPartTests.TheIkvmRuntimeOfAJdbcDriverIsRestoredIntoThePartAndLoadsFromAReadOnlyView | DbDataSync.Drivers.Loader.Tests | 1 | 0 | DbDataSync CI / sync-dotnet-integration-rest | [2026-12-13](https://github.com/DbDataSync/DbDataKit/actions/runs/49147978537) | System.InvalidOperationException : library 'ikvm' cannot be restored for linux-x64: https://api.nuget.org/v3/index.json listed IKVM.8.16.1 but would not serve i... |
