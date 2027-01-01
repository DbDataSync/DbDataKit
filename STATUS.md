# Status

Written 2027-01-01 07:36 UTC from `dev` at [1700005e6d](https://github.com/DbDataSync/DbDataKit/commit/1700005e6d434b1c8c49121eeee4a6541ebe460d) (committed 2027-01-01 07:35 UTC). It counts on `dev`, which holds all planning: sessions commit planning to it, and the task branches merge into it. A task is merged when its row has left its subject and a commit on `dev` names it.

Statuses: **merged**; **ready**, its branch `backup/<slug>-<n>` has no wip file left (waiting for the reviewer); **in progress**, its branch has one; **blocked**, a task it depends on is not merged; **not started**; **unknown**, in no subject and named by no commit.

## Totals

160 open tasks in 50 subjects: 3 ready, 0 in progress, 54 blocked, 103 not started. 2 open proposed decisions. 0 open CI failures. `main` has not moved for 0.4 days.

New task rows, by where they come from: this week 29 (owner 23, follow-up 1, new work 5, unknown 0); last week 52 (owner 48, follow-up 2, new work 1, unknown 1). Weeks start on Monday, UTC; "How the work goes" has every week.

## CI of the integrated code

The open rows of `docs/ci-failures.md` (the failed jobs of the push runs on `dev`, the tier 5 runs on `test`, the dependency pull requests and the Pin updates runs), and when the newest green tier 5 run moved `main`. While a failure on `dev` is more than a day old (a failed run of Pin updates excepted), or `main` has not moved for two days, workers merge only fixes (`docs/agent-workflow.md`, "What CI runs for a branch").

- 0 open CI failures in [`docs/ci-failures.md`](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/docs/ci-failures.md), 0 of them with a fix merged and waiting for a green run.
- `main` last moved 2026-12-31 22:01 UTC, 0.4 days ago, to cd03b3cc94 at the end of a green tier 5 run on `test`.

## Plans

| Plan | Tasks | Merged | Ready | In progress | Blocked | Not started | Unknown |
| --- | --- | --- | --- | --- | --- | --- | --- |
| [CONTAINERS](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/plans/CONTAINERS.md) | 42 | 41 | 0 | 0 | 0 | 1 | 0 |
| [CIFLOW](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/plans/CIFLOW.md) | 11 | 11 | 0 | 0 | 0 | 0 | 0 |
| [AGENTDEV](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/plans/AGENTDEV.md) | 22 | 19 | 0 | 0 | 0 | 3 | 0 |
| [SEEDSANDSAMPLES](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/plans/SEEDSANDSAMPLES.md) | 14 | 11 | 0 | 0 | 1 | 2 | 0 |
| [SYNCDONE](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/plans/SYNCDONE.md) | 7 | 2 | 0 | 0 | 1 | 4 | 0 |

Each plan's tasks: `python3 -I scripts/plan_status.py <NAME> --base dev`, where ready counts as in progress.

## Subjects

In the order of the index. Open tasks are the rows of the subject's task table.

| Subject | Index status | Open tasks | Ready | In progress | Blocked | Not started | Open proposals |
| --- | --- | --- | --- | --- | --- | --- | --- |
| [TRUST](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/TRUST.md) | ready | 2 | 0 | 0 | 0 | 2 | 0 |
| [OPENBAO](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/OPENBAO.md) | ready | 3 | 0 | 0 | 2 | 1 | 0 |
| [CTRIMAGE](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/CTRIMAGE.md) | active | 1 | 0 | 0 | 0 | 1 | 0 |
| [CTRHOST](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/CTRHOST.md) | next | 2 | 0 | 0 | 1 | 1 | 0 |
| [CTRSANDBOX](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/CTRSANDBOX.md) | queued | 0 | 0 | 0 | 0 | 0 | 0 |
| [KERBEROS](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/KERBEROS.md) | queued | 0 | 0 | 0 | 0 | 0 | 0 |
| [ODBCPROXY](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/ODBCPROXY.md) | queued | 0 | 0 | 0 | 0 | 0 | 0 |
| [TRUSTZONES](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/TRUSTZONES.md) | next | 3 | 0 | 0 | 0 | 3 | 0 |
| [CERTIFICATES](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/CERTIFICATES.md) | active | 0 | 0 | 0 | 0 | 0 | 0 |
| [ALERTING](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/ALERTING.md) | queued | 2 | 0 | 0 | 0 | 2 | 0 |
| [DATAQUALITY](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/DATAQUALITY.md) | queued | 6 | 0 | 0 | 2 | 4 | 0 |
| [AUTHORING](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/AUTHORING.md) | queued | 0 | 0 | 0 | 0 | 0 | 0 |
| [SYNCAUTHORING](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/SYNCAUTHORING.md) | queued | 1 | 0 | 0 | 0 | 1 | 0 |
| [PAGEFORMAT](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/PAGEFORMAT.md) | queued | 15 | 0 | 0 | 6 | 9 | 0 |
| [PUBLISHING](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/PUBLISHING.md) | queued | 7 | 0 | 0 | 2 | 5 | 0 |
| [SUBSCRIPTIONS](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/SUBSCRIPTIONS.md) | queued | 3 | 0 | 0 | 3 | 0 | 0 |
| [REPORTCATALOGS](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/REPORTCATALOGS.md) | queued | 3 | 0 | 0 | 3 | 0 | 0 |
| [APPHOSTING](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/APPHOSTING.md) | queued | 2 | 0 | 0 | 0 | 2 | 0 |
| [BACKUPRESTORE](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/BACKUPRESTORE.md) | queued | 6 | 0 | 0 | 4 | 2 | 0 |
| [KNOWLEDGE](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/KNOWLEDGE.md) | queued | 11 | 0 | 0 | 7 | 4 | 0 |
| [CHANNELS](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/CHANNELS.md) | queued | 1 | 0 | 0 | 0 | 1 | 0 |
| [SEMANTICS](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/SEMANTICS.md) | queued | 7 | 0 | 0 | 0 | 7 | 0 |
| [MASTERDATA](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/MASTERDATA.md) | queued | 8 | 0 | 0 | 2 | 6 | 0 |
| [RUNNER](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/RUNNER.md) | queued | 3 | 0 | 0 | 0 | 3 | 0 |
| [CODECLEANUP](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/CODECLEANUP.md) | queued | 6 | 0 | 0 | 1 | 5 | 0 |
| [FABRICSERVING](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/FABRICSERVING.md) | open design | 0 | 0 | 0 | 0 | 0 | 0 |
| [AGENTTOOLS](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/AGENTTOOLS.md) | queued | 7 | 0 | 0 | 1 | 6 | 0 |
| [SAMPLEDATA](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/SAMPLEDATA.md) | queued | 5 | 1 | 0 | 1 | 3 | 0 |
| [CLI](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/CLI.md) | queued | 5 | 0 | 0 | 3 | 2 | 0 |
| [DOCSREVIEW](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/DOCSREVIEW.md) | queued | 6 | 0 | 0 | 3 | 3 | 0 |
| [WORKSPACEISOLATION](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/WORKSPACEISOLATION.md) | queued | 1 | 0 | 0 | 0 | 1 | 0 |
| [SANDBOX](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/SANDBOX.md) | active | 4 | 0 | 0 | 3 | 1 | 0 |
| [CI](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/CI.md) | queued | 6 | 0 | 0 | 0 | 6 | 0 |
| [SYNC](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/SYNC.md) | queued | 4 | 0 | 0 | 1 | 3 | 0 |
| [CONNECTIONS](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/CONNECTIONS.md) | queued | 0 | 0 | 0 | 0 | 0 | 0 |
| [INTEGRATIONS](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/INTEGRATIONS.md) | open design | 0 | 0 | 0 | 0 | 0 | 0 |
| [ACTIONS](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/ACTIONS.md) | queued | 3 | 0 | 0 | 2 | 1 | 1 |
| [AGENTS](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/AGENTS.md) | queued | 3 | 0 | 0 | 0 | 3 | 0 |
| [TESTING](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/TESTING.md) | queued | 6 | 0 | 0 | 1 | 5 | 0 |
| [BUILD](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/BUILD.md) | queued | 1 | 0 | 0 | 1 | 0 | 0 |
| [LINEAGE](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/LINEAGE.md) | queued | 1 | 0 | 0 | 0 | 1 | 0 |
| [SEEDS](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/SEEDS.md) | queued | 6 | 0 | 0 | 1 | 5 | 0 |
| [CONFIG](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/CONFIG.md) | needs review | 0 | 0 | 0 | 0 | 0 | 0 |
| [IDENTITY](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/IDENTITY.md) | needs review | 0 | 0 | 0 | 0 | 0 | 1 |
| [CODEQUALITY](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/CODEQUALITY.md) | needs review | 1 | 0 | 0 | 0 | 1 | 0 |
| [DEADCODE](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/DEADCODE.md) | queued | 0 | 0 | 0 | 0 | 0 | 0 |
| [SECURITYREVIEW](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/SECURITYREVIEW.md) | queued | 2 | 0 | 0 | 1 | 1 | 0 |
| [NAMING](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/NAMING.md) | queued | 2 | 0 | 0 | 1 | 1 | 0 |
| [WINDOWSVM](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/WINDOWSVM.md) | queued | 2 | 0 | 0 | 1 | 1 | 0 |
| [RELEASES](https://github.com/DbDataSync/DbDataKit/blob/1700005e6d434b1c8c49121eeee4a6541ebe460d/planning/RELEASES.md) | open design | 3 | 2 | 0 | 1 | 0 | 0 |
| **Total** | | **160** | **3** | **0** | **54** | **103** | **2** |

## Trend

A task is opened on the day its row first appears in a subject and closed on the day it leaves it (merged, moved to another subject under a new id, or dropped). The rows of the first commit of `planning/` are the backlog it started with. Read from the first-parent history of `dev`, by the day each commit landed.

From 2026-11-17, the first commit of `planning/`, to 2027-01-01: one point per day (UTC).

```mermaid
xychart-beta
    title "Tasks opened (bars) and closed (line) per day"
    x-axis ["11-17", "11-18", "11-19", "11-20", "11-21", "11-22", "11-23", "11-24", "11-25", "11-26", "11-27", "11-28", "11-29", "11-30", "12-01", "12-02", "12-03", "12-04", "12-05", "12-06", "12-07", "12-08", "12-09", "12-10", "12-11", "12-12", "12-13", "12-14", "12-15", "12-16", "12-17", "12-18", "12-19", "12-20", "12-21", "12-22", "12-23", "12-24", "12-25", "12-26", "12-27", "12-28", "12-29", "12-30", "12-31", "01-01"]
    y-axis "Tasks" 0 --> 106
    bar [0, 61, 38, 13, 5, 2, 12, 14, 6, 9, 1, 106, 25, 18, 10, 17, 29, 12, 17, 40, 5, 0, 0, 9, 2, 2, 4, 4, 9, 14, 3, 2, 2, 5, 3, 22, 6, 20, 0, 2, 4, 17, 9, 1, 0, 5]
    line [0, 14, 3, 2, 13, 8, 21, 4, 7, 17, 3, 92, 16, 17, 5, 24, 20, 19, 22, 19, 5, 0, 0, 16, 4, 7, 2, 4, 21, 8, 9, 9, 4, 4, 2, 27, 29, 42, 1, 10, 16, 13, 23, 10, 0, 2]
```

```mermaid
xychart-beta
    title "Open tasks at the end of each day"
    x-axis ["11-17", "11-18", "11-19", "11-20", "11-21", "11-22", "11-23", "11-24", "11-25", "11-26", "11-27", "11-28", "11-29", "11-30", "12-01", "12-02", "12-03", "12-04", "12-05", "12-06", "12-07", "12-08", "12-09", "12-10", "12-11", "12-12", "12-13", "12-14", "12-15", "12-16", "12-17", "12-18", "12-19", "12-20", "12-21", "12-22", "12-23", "12-24", "12-25", "12-26", "12-27", "12-28", "12-29", "12-30", "12-31", "01-01"]
    y-axis "Open tasks" 0 --> 278
    line [169, 216, 251, 262, 254, 248, 239, 249, 248, 240, 238, 252, 261, 262, 267, 260, 269, 262, 257, 278, 278, 278, 278, 271, 269, 264, 266, 266, 254, 260, 254, 247, 245, 246, 247, 242, 219, 197, 196, 188, 176, 180, 166, 157, 157, 160]
```

<details><summary>The numbers</summary>

| Day | Opened | Closed | Open at the end of the day |
| --- | --- | --- | --- |
| 2027-01-01 | 5 | 2 | 160 |
| 2026-12-31 | 0 | 0 | 157 |
| 2026-12-30 | 1 | 10 | 157 |
| 2026-12-29 | 9 | 23 | 166 |
| 2026-12-28 | 17 | 13 | 180 |
| 2026-12-27 | 4 | 16 | 176 |
| 2026-12-26 | 2 | 10 | 188 |
| 2026-12-25 | 0 | 1 | 196 |
| 2026-12-24 | 20 | 42 | 197 |
| 2026-12-23 | 6 | 29 | 219 |
| 2026-12-22 | 22 | 27 | 242 |
| 2026-12-21 | 3 | 2 | 247 |
| 2026-12-20 | 5 | 4 | 246 |
| 2026-12-19 | 2 | 4 | 245 |
| 2026-12-18 | 2 | 9 | 247 |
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
    x-axis ["11-16", "11-23", "11-30", "12-07", "12-14", "12-21", "12-28"]
    y-axis "Rows" 0 --> 169
    bar [123, 169, 130, 22, 37, 52, 29]
    line [18, 48, 63, 14, 32, 50, 24]
```

| Week | New rows | Owner | Follow-up | New work | Unknown |
| --- | --- | --- | --- | --- | --- |
| 2026-12-28 | 29 | 23 | 1 | 5 | 0 |
| 2026-12-21 | 52 | 48 | 2 | 1 | 1 |
| 2026-12-14 | 37 | 31 | 1 | 4 | 1 |
| 2026-12-07 | 22 | 13 | 1 | 7 | 1 |
| 2026-11-30 | 130 | 57 | 6 | 49 | 18 |
| 2026-11-23 | 169 | 43 | 5 | 121 | 0 |
| 2026-11-16 | 123 | 17 | 1 | 104 | 1 |

### Answers that changed what was built

Each proposal an owner's answer names (a commit "<ids>: answered by the owner: <answer>"), the first time: **confirmed** when the answer says confirmed, as built, agreed or as it is, or names the option the proposal said was built; **changed** when it names another option or says something else; **unknown** when the commit gives no answer, or names an option and the proposal's built option cannot be read. The rate is changed against confirmed and changed.

```mermaid
xychart-beta
    title "Proposals answered (bars) and changed (line)"
    x-axis ["11-16", "11-23", "11-30", "12-07", "12-14", "12-21", "12-28"]
    y-axis "Proposals" 0 --> 307
    bar [40, 59, 307, 90, 71, 31, 7]
    line [21, 11, 54, 36, 8, 3, 0]
```

| Week | Answered | Confirmed | Changed | Unknown | Rate changed |
| --- | --- | --- | --- | --- | --- |
| 2026-12-28 | 7 | 0 | 0 | 7 | – |
| 2026-12-21 | 31 | 9 | 3 | 19 | 25% |
| 2026-12-14 | 71 | 49 | 8 | 14 | 14% |
| 2026-12-07 | 90 | 48 | 36 | 6 | 43% |
| 2026-11-30 | 307 | 203 | 54 | 50 | 21% |
| 2026-11-23 | 59 | 16 | 11 | 32 | 41% |
| 2026-11-16 | 40 | 4 | 21 | 15 | 84% |

### Review pull requests

Each merged pull request from a branch `work/*` (the reviewer's batches, into `dev` (named `next` before), and into `main` before it existed), in the week it merged: the hours from the first commit of its branch to the merge, the CI rounds it took (each head commit CI ran on for the pull request, plus each rerun; API) and the tasks it brought (the task ids that start its commits' messages).

```mermaid
xychart-beta
    title "Hours from a review branch's first commit to its merge (median)"
    x-axis ["11-16", "11-23", "11-30", "12-07", "12-14", "12-21", "12-28"]
    y-axis "Hours" 0 --> 2.8
    bar [2.8, 1.4, 1.0, 0.7, 0.8, 0, 0]
```

| Week | Reviews | Hours to merge (median) | CI rounds (mean) | Tasks per review (mean) |
| --- | --- | --- | --- | --- |
| 2026-12-28 | 0 | – | – | – |
| 2026-12-21 | 0 | – | – | – |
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
    x-axis ["11-16", "11-23", "11-30", "12-07", "12-14", "12-21", "12-28"]
    y-axis "Hours" 0 --> 9.1
    bar [0, 0, 6.3, 1.4, 5.5, 9.1, 9.1]
```

| Week | Promotions | Wait in hours (median) | Failed runs |
| --- | --- | --- | --- |
| 2026-12-28 | 7 | 9.1 | 2 |
| 2026-12-21 | 13 | 9.1 | 7 |
| 2026-12-14 | 22 | 5.5 | 1 |
| 2026-12-07 | 10 | 1.4 | 8 |
| 2026-11-30 | 6 | 6.3 | 8 |
| 2026-11-23 | 0 | – | 0 |
| 2026-11-16 | 0 | – | 0 |

### Lead time of a task

Each task, in the week `main` first held it: the days from the first commit whose message starts with its id to that moment (the merge of a pull request into `main`, or the Promotion run that brought a merge into `dev`; API).

```mermaid
xychart-beta
    title "Days from a task's first commit to main (median)"
    x-axis ["11-16", "11-23", "11-30", "12-07", "12-14", "12-21", "12-28"]
    y-axis "Days" 0 --> 1
    bar [0.3, 0.1, 0.6, 0.2, 0.3, 0.3, 0.4]
```

| Week | Tasks on main | Lead time in days (median) |
| --- | --- | --- |
| 2026-12-28 | 40 | 0.4 |
| 2026-12-21 | 109 | 0.3 |
| 2026-12-14 | 65 | 0.3 |
| 2026-12-07 | 32 | 0.2 |
| 2026-11-30 | 119 | 0.6 |
| 2026-11-23 | 69 | 0.1 |
| 2026-11-16 | 32 | 0.3 |

### Flaky tests

From `docs/ci-flakes.md`: **found**, the entries added; **fixed**, the entries whose Fix cell first says "fix merged", with the days from the entry's First seen date to that commit (median); **open**, the entries listed and not fixed at the end of the week. **Commits** and **lines**: the commits whose message holds `Flaky test:` and the lines they changed. **Retried jobs**: the CI jobs that retried a test (their retry reports; the API keeps them for a limited time, so older weeks show –). **Reruns**: the reruns of the review pull requests' runs, which the reviewer starts only for a failure that matches a known flake (API).

```mermaid
xychart-beta
    title "Flaky tests found (bars) and fixed (line)"
    x-axis ["11-16", "11-23", "11-30", "12-07", "12-14", "12-21", "12-28"]
    y-axis "Tests" 0 --> 42
    bar [0, 18, 42, 5, 4, 22, 4]
    line [0, 13, 16, 6, 2, 15, 2]
```

| Week | Found | Fixed | Days open (median) | Open at the end | Commits | Lines | Retried jobs | Reruns |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 2026-12-28 | 4 | 2 | 0.7 | 21 | 4 | 178 | 87 | 0 |
| 2026-12-21 | 22 | 15 | 20.2 | 20 | 18 | 703 | 338 | 0 |
| 2026-12-14 | 4 | 2 | 7.1 | 30 | 6 | 801 | 163 | 0 |
| 2026-12-07 | 5 | 6 | 1.0 | 27 | 0 | 0 | 31 | 5 |
| 2026-11-30 | 42 | 16 | 1.4 | 28 | 0 | 0 | 24 | 15 |
| 2026-11-23 | 18 | 13 | 0.9 | 5 | 0 | 0 | – | 12 |
| 2026-11-16 | 0 | 0 | – | 0 | 0 | 0 | – | 8 |

### Changes of the working instructions

Each commit since the first week that changed `CLAUDE.md`, `planning/ROLES.md` or `.claude/agents/*.md`, with each measure for the 14 days before it and the 14 days after it (fewer when it is recent; the column says how many). Several changes close together share their days.

The newest, [8c9e8e3db](https://github.com/DbDataSync/DbDataKit/commit/8c9e8e3db9b7edbe8569d044ae48372a6eaf92dd) on 2026-12-29 06:56 UTC: ROLES, CLAUDE.md: pull requests of Dependabot and Pin updates, who merges them, and their branches; their failures hold ...

| Measure | 14 days before | 3 days after |
| --- | --- | --- |
| New task rows | 94 | 12 |
| Of them follow-ups (owner, task) | 93% | 100% |
| Proposals answered | 66 | 5 |
| Answered otherwise than built | 18% | – |
| Review pull requests | 0 | 0 |
| Hours from first push to merge (median) | – | – |
| CI rounds per review (mean) | – | – |
| Tasks per review (mean) | – | – |
| Hours a merge into dev waits for main (median) | 7.6 | 7.2 |
| Promotion runs that failed | 8 | 2 |
| Tasks on main | 174 | 27 |
| Lead time in days (median) | 0.3 | 0.4 |
| Flaky tests found | 27 | 2 |
| Flaky tests fixed | 15 | 2 |
| Lines changed by Flaky test: commits | 1090 | 157 |
| CI jobs that retried a test | 511 | 69 |

<details><summary>All 106 changes, newest first (before → after)</summary>

| Commit | Day | Change | Days after | New task rows | Of them follow-ups (owner, task) | Proposals answered | Answered otherwise than built | Review pull requests | Hours from first push to merge (median) | CI rounds per review (mean) | Tasks per review (mean) | Hours a merge into dev waits for main (median) | Promotion runs that failed | Tasks on main | Lead time in days (median) | Flaky tests found | Flaky tests fixed | Lines changed by Flaky test: commits | CI jobs that retried a test |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| [8c9e8e3db](https://github.com/DbDataSync/DbDataKit/commit/8c9e8e3db9b7edbe8569d044ae48372a6eaf92dd) | 2026-12-29 | ROLES, CLAUDE.md: pull requests of Dependabot and Pin updates, who merges them, ... | 3 | 94 → 12 | 93% → 100% | 66 → 5 | 18% → – | 0 → 0 | – → – | – → – | – → – | 7.6 → 7.2 | 8 → 2 | 174 → 27 | 0.3 → 0.4 | 27 → 2 | 15 → 2 | 1090 → 157 | 511 → 69 |
| [c69e409e8](https://github.com/DbDataSync/DbDataKit/commit/c69e409e8b166ee735bfb69947ff4dad6f795e3f) | 2026-12-27 | Docs: what a documentation change runs in CI (plan review of #825) | 4 | 91 → 30 | 92% → 83% | 106 → 10 | 22% → 100% | 7 → 0 | 0.8 → – | 1.6 → – | 1.3 → – | 6.8 → 9.1 | 8 → 2 | 171 → 45 | 0.3 → 0.4 | 24 → 6 | 16 → 3 | 1370 → 312 | 489 → 100 |
| [a25dbe20c](https://github.com/DbDataSync/DbDataKit/commit/a25dbe20c3ace555675270ecedb96ef5ccdd2549) | 2026-12-27 | CI-FIX-5: say what a change to a document a test reads runs, everywhere | 4 | 91 → 30 | 92% → 83% | 106 → 10 | 22% → 100% | 7 → 0 | 0.8 → – | 1.6 → – | 1.3 → – | 6.8 → 9.1 | 8 → 2 | 171 → 45 | 0.3 → 0.4 | 24 → 6 | 16 → 3 | 1370 → 312 | 489 → 100 |
| [f5fb7dd80](https://github.com/DbDataSync/DbDataKit/commit/f5fb7dd80e0ef07e3963eb2860af3dd3c76c5aad) | 2026-12-24 | ROLES: a worker's merged docs and planning are plan-reviewed too; architecture: ... | 7 | 95 → 34 | 92% → 85% | 135 → 19 | 34% → 20% | 13 → 0 | 0.8 → – | 1.8 → – | 1.5 → – | 5.0 → 9.1 | 7 → 4 | 136 → 91 | 0.2 → 0.4 | 18 → 15 | 18 → 6 | 1144 → 538 | 358 → 235 |
| [a1e840b95](https://github.com/DbDataSync/DbDataKit/commit/a1e840b9570687ad9a8ae7366c2882ca4fa139af) | 2026-12-24 | architecture: part becomes service or configuration folder; ROLES: the stale-tex... | 7 | 95 → 34 | 92% → 85% | 133 → 21 | 35% → 14% | 13 → 0 | 0.8 → – | 1.8 → – | 1.5 → – | 5.0 → 9.1 | 7 → 4 | 136 → 91 | 0.2 → 0.4 | 18 → 15 | 18 → 6 | 1144 → 538 | 356 → 237 |
| [2391cb7fb](https://github.com/DbDataSync/DbDataKit/commit/2391cb7fb55d5e29aff4e45dba68e8e03e38c751) | 2026-12-24 | DOCSREVIEW-10: scripts/stale_text.py lists the text that names what a range of c... | 7 | 95 → 34 | 92% → 85% | 139 → 21 | 38% → 14% | 13 → 0 | 0.8 → – | 1.8 → – | 1.5 → – | 5.2 → 9.1 | 7 → 4 | 144 → 91 | 0.2 → 0.4 | 18 → 15 | 18 → 6 | 1144 → 538 | 356 → 237 |
| [d30072373](https://github.com/DbDataSync/DbDataKit/commit/d30072373ecccf144e439c1533c54fc5bfed1845) | 2026-12-24 | Terms: service group fixed for the ODBC proxy; writing skill: decisions rule sco... | 7 | 89 → 40 | 91% → 88% | 139 → 21 | 38% → 14% | 15 → 0 | 0.7 → – | 1.7 → – | 1.4 → – | 5.2 → 9.1 | 7 → 4 | 139 → 96 | 0.2 → 0.4 | 17 → 16 | 18 → 6 | 1101 → 581 | 357 → 237 |
| [0079f161f](https://github.com/DbDataSync/DbDataKit/commit/0079f161f73902a346a8981a0ba1bee37237d1b9) | 2026-12-24 | The product-docs skill becomes the writing skill, for every text in the reposito... | 7 | 89 → 40 | 91% → 88% | 139 → 21 | 38% → 14% | 15 → 0 | 0.7 → – | 1.7 → – | 1.4 → – | 5.2 → 9.1 | 6 → 5 | 139 → 96 | 0.2 → 0.4 | 17 → 16 | 18 → 6 | 1101 → 581 | 357 → 237 |
| [840418a73](https://github.com/DbDataSync/DbDataKit/commit/840418a7384b45eaa8552a85d994860b8ac30c32) | 2026-12-24 | Terms: group and instance, a server's folder of the configuration repository; pr... | 7 | 89 → 42 | 90% → 86% | 140 → 21 | 39% → 14% | 16 → 0 | 0.7 → – | 1.7 → – | 1.6 → – | 5.2 → 9.1 | 7 → 5 | 139 → 96 | 0.2 → 0.4 | 18 → 16 | 18 → 6 | 1101 → 581 | 358 → 237 |
| [17896ec62](https://github.com/DbDataSync/DbDataKit/commit/17896ec62b8944477b3e655a6960259edf7e90c8) | 2026-12-24 | plan-reviewer: review fixes (every rule cited, the missing CLAUDE.md and planned... | 7 | 89 → 42 | 90% → 86% | 140 → 21 | 39% → 14% | 17 → 0 | 0.7 → – | 1.9 → – | 1.6 → – | 5.2 → 9.1 | 8 → 5 | 139 → 96 | 0.2 → 0.4 | 18 → 16 | 18 → 6 | 1101 → 581 | 357 → 238 |
| [c8bffe0ca](https://github.com/DbDataSync/DbDataKit/commit/c8bffe0ca29205a1a7b2d7e5e2794cf18e28ced4) | 2026-12-24 | plan-reviewer: a read-only agent that checks each applied batch of planning and ... | 7 | 89 → 42 | 90% → 86% | 140 → 21 | 39% → 14% | 17 → 0 | 0.7 → – | 1.9 → – | 1.6 → – | 5.2 → 9.1 | 8 → 5 | 139 → 96 | 0.2 → 0.4 | 18 → 16 | 18 → 6 | 1101 → 581 | 357 → 238 |
| [99c0f8872](https://github.com/DbDataSync/DbDataKit/commit/99c0f88724fa051007e0c4a9200a52f13760bbe6) | 2026-12-24 | ROLES: a read-only review checks each applied batch of planning and docs (approv... | 7 | 89 → 42 | 90% → 86% | 140 → 21 | 39% → 14% | 17 → 0 | 0.7 → – | 1.9 → – | 1.6 → – | 5.2 → 9.1 | 9 → 5 | 138 → 97 | 0.2 → 0.4 | 17 → 17 | 18 → 6 | 1101 → 581 | 356 → 239 |
| [18a33d506](https://github.com/DbDataSync/DbDataKit/commit/18a33d50639fadcbe9b0695fb319b3aca188d0e5) | 2026-12-24 | SANDBOX-25: polyglot-sql's pin, fetch script and folder move to the root of the ... | 8 | 92 → 42 | 88% → 86% | 151 → 22 | 36% → 14% | 20 → 0 | 0.8 → – | 2.0 → – | 1.6 → – | 5.0 → 9.1 | 10 → 6 | 142 → 98 | 0.2 → 0.4 | 17 → 18 | 19 → 6 | 1064 → 618 | 327 → 282 |
| [c78864066](https://github.com/DbDataSync/DbDataKit/commit/c78864066fcb919ae9a6a528f5d47d146b468943) | 2026-12-24 | CLAUDE.md and architecture.md: the host runs the signer, which holds the suite's... | 8 | 93 → 42 | 87% → 86% | 166 → 22 | 32% → 14% | 20 → 0 | 0.8 → – | 2.0 → – | 1.6 → – | 5.0 → 9.1 | 10 → 6 | 123 → 117 | 0.1 → 0.4 | 17 → 18 | 19 → 6 | 1064 → 618 | 320 → 289 |
| [8972984ab](https://github.com/DbDataSync/DbDataKit/commit/8972984ab4b98e69e54e9486ced4ed6c58c8d1e4) | 2026-12-24 | ROLES.md: the session reads ci_failures.py twice a day, records each failure in ... | 8 | 93 → 42 | 87% → 86% | 166 → 22 | 32% → 14% | 20 → 0 | 0.8 → – | 2.0 → – | 1.6 → – | 5.0 → 9.1 | 10 → 6 | 122 → 118 | 0.1 → 0.4 | 17 → 18 | 19 → 6 | 1022 → 660 | 318 → 291 |
| [7ad2e8f00](https://github.com/DbDataSync/DbDataKit/commit/7ad2e8f002020d5e775f8bc37600e52d076fc0e3) | 2026-12-24 | worker.md, reviewer.md, agent-batches and agent-workflow.md follow the merge rul... | 8 | 93 → 42 | 87% → 86% | 166 → 22 | 32% → 14% | 20 → 0 | 0.8 → – | 2.0 → – | 1.6 → – | 5.0 → 9.1 | 10 → 6 | 122 → 118 | 0.1 → 0.4 | 17 → 18 | 19 → 6 | 1022 → 660 | 318 → 291 |
| [f32419228](https://github.com/DbDataSync/DbDataKit/commit/f324192286a2e41d94c4580b3439d12d46cc21a2) | 2026-12-24 | ROLES.md: a worker and the reviewer merge on the local tiers and the premerge ch... | 8 | 93 → 42 | 87% → 86% | 166 → 22 | 32% → 14% | 20 → 0 | 0.8 → – | 2.0 → – | 1.6 → – | 5.0 → 9.1 | 10 → 6 | 122 → 118 | 0.1 → 0.4 | 17 → 18 | 19 → 6 | 1022 → 660 | 318 → 291 |
| [76a078092](https://github.com/DbDataSync/DbDataKit/commit/76a0780920c3745acdcae4ecf5a6b69891e0cd21) | 2026-12-24 | CLAUDE.md: a worker merges on its local tiers and the premerge checks, waiting f... | 8 | 93 → 42 | 87% → 86% | 166 → 22 | 32% → 14% | 20 → 0 | 0.8 → – | 2.0 → – | 1.6 → – | 5.0 → 9.1 | 10 → 6 | 122 → 118 | 0.1 → 0.4 | 17 → 18 | 19 → 6 | 1022 → 660 | 318 → 291 |
| [878e91614](https://github.com/DbDataSync/DbDataKit/commit/878e9161427a32a4eed4e916067e1d3e3524ca09) | 2026-12-24 | CI-46: one tier numbering (1 to 6) across the CI docs, merge rule as CLAUDE.md s... | 8 | 88 → 47 | 86% → 87% | 166 → 22 | 32% → 14% | 20 → 0 | 0.8 → – | 2.0 → – | 1.6 → – | 5.0 → 9.1 | 10 → 6 | 122 → 118 | 0.1 → 0.4 | 17 → 18 | 19 → 6 | 1022 → 660 | 316 → 293 |
| [af15fa508](https://github.com/DbDataSync/DbDataKit/commit/af15fa5084cdcd2221410eccc05ac24c6ff4f887) | 2026-12-24 | Review of the owner's answers of 2026-12-23: SANDBOX and INTEGRATIONS say the te... | 8 | 88 → 47 | 86% → 87% | 166 → 22 | 32% → 14% | 20 → 0 | 0.8 → – | 2.0 → – | 1.6 → – | 5.0 → 9.1 | 10 → 6 | 122 → 118 | 0.1 → 0.4 | 17 → 18 | 19 → 6 | 1022 → 660 | 316 → 293 |
| [323c014bf](https://github.com/DbDataSync/DbDataKit/commit/323c014bffc15e7bce1966a13c5e3698296917a1) | 2026-12-24 | CI-46: the list of open CI failures, its check and reader, the status page's CI ... | 8 | 88 → 47 | 86% → 87% | 166 → 22 | 32% → 14% | 20 → 0 | 0.8 → – | 2.0 → – | 1.6 → – | 5.0 → 9.1 | 10 → 6 | 122 → 118 | 0.1 → 0.4 | 17 → 18 | 19 → 6 | 1022 → 660 | 315 → 294 |
| [0cfc4476f](https://github.com/DbDataSync/DbDataKit/commit/0cfc4476f504841ffb0ca3de15d5f96a11c729b1) | 2026-12-23 | Merging pull requests: no new CI run after merging dev into a green change; merg... | 8 | 84 → 51 | 86% → 88% | 166 → 22 | 32% → 14% | 20 → 0 | 0.8 → – | 2.0 → – | 1.6 → – | 5.0 → 9.1 | 10 → 6 | 122 → 118 | 0.1 → 0.4 | 16 → 19 | 18 → 7 | 1022 → 660 | 297 → 312 |
| [e26b363ce](https://github.com/DbDataSync/DbDataKit/commit/e26b363ced87cda987af70949852cda93440c879) | 2026-12-23 | CLAUDE.md: the Gateway row no longer owns the 32-bit ODBC worker, deleted by CI-... | 8 | 84 → 51 | 86% → 88% | 166 → 22 | 32% → 14% | 20 → 0 | 0.8 → – | 2.0 → – | 1.6 → – | 5.0 → 9.1 | 10 → 6 | 122 → 118 | 0.1 → 0.4 | 16 → 19 | 18 → 7 | 1022 → 660 | 297 → 312 |
| [14ff654c4](https://github.com/DbDataSync/DbDataKit/commit/14ff654c4fd64dcba967436387ced55dece80cc7) | 2026-12-22 | CLAUDE.md, ROLES.md, the product-docs skill and architecture.md follow the plann... | 9 | 79 → 56 | 85% → 89% | 157 → 31 | 32% → 22% | 20 → 0 | 0.8 → – | 2.0 → – | 1.6 → – | 5.0 → 9.1 | 8 → 8 | 102 → 138 | 0.2 → 0.4 | 10 → 25 | 8 → 17 | 804 → 878 | 226 → 383 |
| [5e715913f](https://github.com/DbDataSync/DbDataKit/commit/5e715913ff204b088d406bd3ae0675dc9cea7f5e) | 2026-12-18 | Architecture and CLAUDE.md: sign-in through the identity home, as built | 14 | 110 → 86 | 50% → 92% | 263 → 52 | 23% → 19% | 33 → 0 | 0.8 → – | 2.3 → – | 2.2 → – | 2.2 → 7.4 | 10 → 10 | 126 → 164 | 0.2 → 0.4 | 38 → 27 | 16 → 17 | 801 → 881 | 130 → 513 |
| [a915c091e](https://github.com/DbDataSync/DbDataKit/commit/a915c091e20f96db34b6dd32dd66afcda03cd52b) | 2026-12-16 | Rules: a worker merges its own ready task by its own pull request; the reviewer ... | 14 | 137 → 100 | 53% → 93% | 361 → 66 | 22% → 21% | 71 → 0 | 0.8 → – | 2.4 → – | 2.0 → – | 1.8 → 7.6 | 16 → 9 | 156 → 188 | 0.3 → 0.3 | 41 → 29 | 21 → 17 | 435 → 1247 | 82 → 554 |
| [89a358e67](https://github.com/DbDataSync/DbDataKit/commit/89a358e673e615f2a912c2b41eeb6a2d03d6b072) | 2026-12-15 | Architecture and CLAUDE.md: the ODBC proxy and console-started upgrades (approve... | 14 | 143 → 101 | 52% → 93% | 380 → 66 | 24% → 21% | 78 → 0 | 0.8 → – | 2.5 → – | 1.9 → – | 1.8 → 7.7 | 16 → 9 | 156 → 186 | 0.3 → 0.3 | 43 → 29 | 21 → 16 | 435 → 1095 | 82 → 546 |
| [d0c11979e](https://github.com/DbDataSync/DbDataKit/commit/d0c11979e820be1cd5e78f58caf988e0e78c77da) | 2026-12-15 | Branches: strict follow-up and wording checks; rule wording matches CLAUDE.md an... | 14 | 150 → 91 | 54% → 92% | 389 → 70 | 25% → 17% | 83 → 1 | 0.8 → 0.8 | 2.7 → 1.0 | 1.9 → 2.0 | 1.6 → 7.4 | 16 → 8 | 145 → 172 | 0.3 → 0.3 | 44 → 26 | 21 → 15 | 157 → 1368 | 60 → 512 |
| [22c6738fa](https://github.com/DbDataSync/DbDataKit/commit/22c6738faf526111ea5731ac50d2a31619360b5c) | 2026-12-15 | Rules: dev is the one working branch, test is under the full run, main is stable... | 14 | 150 → 91 | 54% → 92% | 389 → 70 | 25% → 17% | 83 → 1 | 0.8 → 0.8 | 2.7 → 1.0 | 1.9 → 2.0 | 1.6 → 7.4 | 16 → 8 | 145 → 172 | 0.3 → 0.3 | 44 → 26 | 21 → 15 | 0 → 1525 | 60 → 512 |
| [c913f0a19](https://github.com/DbDataSync/DbDataKit/commit/c913f0a19f85a3469b8677194ed8182f3882b727) | 2026-12-15 | Reviewer: a single ready branch goes into next by its own pull request; several ... | 14 | 152 → 91 | 55% → 92% | 394 → 71 | 25% → 16% | 82 → 2 | 0.8 → 1.0 | 2.7 → 2.0 | 1.9 → 1.5 | 1.6 → 7.4 | 16 → 8 | 145 → 172 | 0.3 → 0.3 | 44 → 26 | 21 → 15 | 0 → 1525 | 60 → 512 |
| [acc927808](https://github.com/DbDataSync/DbDataKit/commit/acc927808f1ece8afdee4f57a5daf218fdcfe569) | 2026-12-15 | Workers decide and build: the last lines that still spoke of reporting every def... | 14 | 152 → 91 | 55% → 92% | 398 → 71 | 26% → 16% | 82 → 2 | 0.8 → 1.0 | 2.7 → 2.0 | 1.9 → 1.5 | 1.6 → 7.4 | 16 → 8 | 145 → 172 | 0.3 → 0.3 | 44 → 26 | 21 → 15 | 0 → 1525 | 60 → 512 |
| [87ce1568c](https://github.com/DbDataSync/DbDataKit/commit/87ce1568c6ac1522777fffa8ce5b402303f98cf7) | 2026-12-15 | Workers decide and build what they recommend; only significant choices reach the... | 14 | 152 → 91 | 55% → 92% | 398 → 71 | 26% → 16% | 82 → 2 | 0.8 → 1.0 | 2.7 → 2.0 | 1.9 → 1.5 | 1.6 → 7.4 | 16 → 8 | 145 → 172 | 0.3 → 0.3 | 44 → 26 | 21 → 15 | 0 → 1525 | 60 → 512 |
| [a13da4815](https://github.com/DbDataSync/DbDataKit/commit/a13da4815a974b5ef27e1ee481b8b35f59e266b6) | 2026-12-15 | CONNECTIONS-P1 to P5: answered by the owner: as built | 14 | 152 → 91 | 55% → 92% | 393 → 76 | 26% → 15% | 82 → 2 | 0.8 → 1.0 | 2.7 → 2.0 | 1.9 → 1.5 | 1.6 → 7.4 | 16 → 8 | 145 → 172 | 0.3 → 0.3 | 44 → 26 | 21 → 15 | 0 → 1525 | 60 → 512 |
| [f7499c39e](https://github.com/DbDataSync/DbDataKit/commit/f7499c39ecfeb7a34ed90d4130ce3a5046a0bab3) | 2026-12-15 | CLOUDDEV-P27, P28: answered by the owner: (b) and (a) | 14 | 151 → 92 | 55% → 91% | 392 → 78 | 26% → 15% | 82 → 2 | 0.8 → 1.0 | 2.7 → 2.0 | 1.9 → 1.5 | 1.6 → 7.4 | 16 → 8 | 145 → 172 | 0.3 → 0.3 | 44 → 26 | 21 → 15 | 0 → 1525 | 60 → 512 |
| [cb747edb2](https://github.com/DbDataSync/DbDataKit/commit/cb747edb2f0a6f25c737dbdb8b187c430e5bb0dc) | 2026-12-14 | Code standards: each fact is defined once (docs/code-standards.md), with pointer... | 14 | 143 → 100 | 54% → 90% | 378 → 96 | 27% → 11% | 83 → 2 | 0.8 → 1.0 | 2.7 → 2.0 | 1.9 → 1.5 | 1.8 → 7.2 | 16 → 8 | 137 → 180 | 0.4 → 0.3 | 43 → 27 | 19 → 17 | 0 → 1525 | 59 → 511 |
| [17252de49](https://github.com/DbDataSync/DbDataKit/commit/17252de49241cc006a9a53048d7603086fbb3720) | 2026-12-14 | ROLES: the plan example names made-up task ids | 14 | 151 → 93 | 51% → 88% | 397 → 103 | 26% → 16% | 91 → 6 | 1.0 → 0.8 | 2.8 → 1.7 | 1.8 → 1.3 | 2.2 → 6.9 | 16 → 8 | 148 → 175 | 0.4 → 0.3 | 45 → 27 | 22 → 17 | 0 → 1525 | 55 → 507 |
| [d57e4ef4c](https://github.com/DbDataSync/DbDataKit/commit/d57e4ef4c0eb78b1e78e0cc8793b4a70c7cd3cfe) | 2026-12-13 | CTRHOST-12: CLAUDE.md names the host service and the sandbox launcher | 14 | 154 → 89 | 50% → 92% | 397 → 101 | 26% → 16% | 93 → 7 | 1.0 → 0.8 | 2.8 → 1.6 | 1.8 → 1.3 | 2.6 → 6.9 | 16 → 8 | 150 → 174 | 0.5 → 0.3 | 49 → 25 | 24 → 17 | 0 → 1504 | 54 → 500 |
| [759c31e2f](https://github.com/DbDataSync/DbDataKit/commit/759c31e2f8ff605570c1c7a636c09a60f58a2118) | 2026-12-12 | CTRIMAGE-P39: answered by the owner: keep it as built, and make the CLAUDE.md ch... | 14 | 269 → 90 | 30% → 92% | 379 → 132 | 21% → 32% | 96 → 11 | 1.1 → 0.8 | 2.8 → 1.6 | 1.8 → 1.3 | 3.3 → 5.6 | 15 → 9 | 158 → 162 | 0.4 → 0.3 | 59 → 20 | 30 → 16 | 0 → 1301 | 52 → 408 |
| [9741037da](https://github.com/DbDataSync/DbDataKit/commit/9741037da9c3caf899800293cedd541cacdac31b) | 2026-12-07 | CTRIMAGE-P19: answered by the owner: approved, apply the text to docs/architectu... | 14 | 298 → 59 | 37% → 78% | 364 → 157 | 22% → 32% | 104 → 20 | 1.1 → 0.8 | 3.1 → 2.0 | 1.8 → 1.6 | 6.3 → 4.2 | 8 → 9 | 186 → 97 | 0.2 → 0.2 | 60 → 9 | 29 → 8 | 0 → 801 | 24 → 194 |
| [1a5edd281](https://github.com/DbDataSync/DbDataKit/commit/1a5edd281b4a7a4bee8a820fcc7f5bf374ffb10a) | 2026-12-06 | Planning CONTAINERS: the owner's approvals; CLAUDE.md's text for PostgreSQL in c... | 14 | 299 → 59 | 37% → 78% | 366 → 161 | 23% → 31% | 106 → 20 | 1.1 → 0.8 | 3.1 → 2.0 | 1.8 → 1.6 | 6.3 → 4.2 | 8 → 9 | 188 → 97 | 0.2 → 0.2 | 60 → 9 | 29 → 8 | 0 → 801 | 24 → 194 |
| [b4063b48e](https://github.com/DbDataSync/DbDataKit/commit/b4063b48ea0365eee972e299ffdb4db5a83f2f49) | 2026-12-05 | Workers build the option they recommend when it fits within the task, with four ... | 14 | 256 → 99 | 40% → 49% | 332 → 190 | 24% → 30% | 105 → 27 | 1.1 → 0.8 | 3.2 → 2.1 | 1.6 → 2.3 | 15.4 → 2.3 | 8 → 9 | 179 → 113 | 0.3 → 0.1 | 36 → 33 | 24 → 13 | 0 → 801 | 18 → 140 |
| [e438835b7](https://github.com/DbDataSync/DbDataKit/commit/e438835b75ac22a3c693bb374f84026cbc0bf8f3) | 2026-12-05 | CLAUDE.md: the ODBC tests are named by their libraries, not "Kit" (approved by t... | 14 | 246 → 107 | 38% → 52% | 266 → 257 | 29% → 24% | 105 → 27 | 1.1 → 0.8 | 3.2 → 2.1 | 1.6 → 2.3 | 15.4 → 2.3 | 8 → 9 | 179 → 113 | 0.3 → 0.1 | 36 → 33 | 24 → 13 | 0 → 801 | 18 → 134 |
| [a57f08b55](https://github.com/DbDataSync/DbDataKit/commit/a57f08b553285e3355f6f67dd17299135932a884) | 2026-12-03 | Planning: a separate process outside the architecture's list is the owner's deci... | 14 | 236 → 140 | 30% → 58% | 160 → 373 | 49% → 22% | 89 → 46 | 1.1 → 0.8 | 3.2 → 2.5 | 1.6 → 2.2 | – → 1.9 | 0 → 16 | 153 → 136 | 0.3 → 0.2 | 28 → 39 | 18 → 19 | 0 → 795 | – → 94 |
| [a92ef81b6](https://github.com/DbDataSync/DbDataKit/commit/a92ef81b635fee7d51b2b567b990b6addf70b80e) | 2026-12-03 | Planning: workers check where the code is headed before changing it | 14 | 236 → 140 | 30% → 58% | 160 → 373 | 49% → 22% | 89 → 46 | 1.1 → 0.8 | 3.2 → 2.5 | 1.6 → 2.2 | – → 1.9 | 0 → 16 | 153 → 136 | 0.3 → 0.2 | 28 → 39 | 18 → 19 | 0 → 795 | – → 94 |
| [b99190afc](https://github.com/DbDataSync/DbDataKit/commit/b99190afc3ba19fcfd0cd444cbee5b8bb6acee6c) | 2026-12-03 | CI-31: CLAUDE.md and ROLES.md name scripts/checks.py and premerge_no_wip.py | 14 | 235 → 141 | 29% → 58% | 160 → 373 | 49% → 22% | 88 → 47 | 1.2 → 0.8 | 3.2 → 2.5 | 1.5 → 2.3 | – → 1.9 | 0 → 16 | 153 → 136 | 0.3 → 0.2 | 28 → 39 | 18 → 19 | 0 → 795 | – → 94 |
| [ec32ff373](https://github.com/DbDataSync/DbDataKit/commit/ec32ff373e502f087fc8d516b787479d165e6510) | 2026-12-03 | Planning: CLAUDE.md names the batch branch and the drafting worker's branch | 14 | 237 → 141 | 30% → 58% | 161 → 373 | 49% → 22% | 87 → 48 | 1.3 → 0.8 | 3.2 → 2.5 | 1.6 → 2.3 | – → 1.9 | 0 → 16 | 153 → 136 | 0.3 → 0.2 | 28 → 39 | 18 → 19 | 0 → 795 | – → 94 |
| [85548f6e6](https://github.com/DbDataSync/DbDataKit/commit/85548f6e6dae5acc7216a4ca3f3cd3d786550994) | 2026-12-03 | Planning: the reviewer merges ready branches in batches, a failure on next is fi... | 14 | 237 → 141 | 30% → 58% | 161 → 373 | 49% → 22% | 87 → 48 | 1.3 → 0.8 | 3.2 → 2.5 | 1.6 → 2.3 | – → 1.9 | 0 → 16 | 153 → 136 | 0.3 → 0.2 | 28 → 39 | 18 → 19 | 0 → 795 | – → 94 |
| [dd807cd77](https://github.com/DbDataSync/DbDataKit/commit/dd807cd77bed14a8eac7972cc1e402a88839e86d) | 2026-12-03 | CI-31: scripts/checks.py runs every check_*.py; check_no_wip.py is premerge_no_w... | 14 | 244 → 141 | 29% → 58% | 161 → 373 | 49% → 22% | 87 → 48 | 1.3 → 0.8 | 3.2 → 2.5 | 1.6 → 2.3 | – → 1.9 | 0 → 16 | 153 → 136 | 0.3 → 0.2 | 28 → 39 | 18 → 19 | 0 → 795 | – → 94 |
| [cd66e3f46](https://github.com/DbDataSync/DbDataKit/commit/cd66e3f4688c05ec78c5244781a0b3893d78a3f2) | 2026-12-03 | CI-31: check_module_references.py, the serving module reference rule before any ... | 14 | 245 → 141 | 29% → 58% | 165 → 373 | 51% → 22% | 87 → 48 | 1.3 → 0.8 | 3.2 → 2.5 | 1.6 → 2.3 | – → 1.9 | 0 → 16 | 153 → 136 | 0.3 → 0.2 | 28 → 39 | 18 → 19 | 0 → 795 | – → 94 |
| [fa2dc5707](https://github.com/DbDataSync/DbDataKit/commit/fa2dc5707cdd108920aa376182af447d3e57fccf) | 2026-12-03 | CLOUDDEV-7: the pointer from CLAUDE.md to docs/cloud-dev.md (approved by the own... | 14 | 259 → 146 | 26% → 58% | 169 → 372 | 53% → 22% | 80 → 55 | 1.5 → 0.8 | 3.3 → 2.5 | 1.6 → 2.1 | – → 1.8 | 0 → 16 | 115 → 173 | 0.1 → 0.3 | 28 → 39 | 18 → 19 | 0 → 795 | – → 92 |
| [c80d1bcfd](https://github.com/DbDataSync/DbDataKit/commit/c80d1bcfd21237f31388fdc531183fd188a40311) | 2026-12-02 | ROLES: a test failure is not rerun after CI's own retry; an infrastructure failu... | 14 | 255 → 137 | 26% → 53% | 169 → 361 | 53% → 22% | 63 → 72 | 1.7 → 0.8 | 3.6 → 2.4 | 1.6 → 2.0 | – → 1.8 | 0 → 16 | 115 → 156 | 0.1 → 0.3 | 24 → 42 | 16 → 21 | 0 → 435 | – → 82 |
| [811eaece6](https://github.com/DbDataSync/DbDataKit/commit/811eaece6a0775a7758bead721b2f85c6465b9ef) | 2026-12-02 | CI-P4 to CI-P12: answered by the owner | 14 | 254 → 138 | 26% → 54% | 164 → 366 | 53% → 23% | 63 → 72 | 1.7 → 0.8 | 3.6 → 2.4 | 1.6 → 2.0 | – → 1.8 | 0 → 16 | 115 → 156 | 0.1 → 0.3 | 24 → 42 | 16 → 21 | 0 → 435 | – → 82 |
| [72a500e4e](https://github.com/DbDataSync/DbDataKit/commit/72a500e4ef5ce7bb7f1b21403a0c4935c32db8b9) | 2026-12-02 | CLAUDE.md and the console's README: no Build, Sync or Store servers in the conso... | 14 | 281 → 141 | 26% → 52% | 163 → 375 | 52% → 24% | 60 → 78 | 2.3 → 0.8 | 3.5 → 2.5 | 1.6 → 1.9 | – → 1.8 | 0 → 16 | 119 → 156 | 0.1 → 0.3 | 23 → 43 | 16 → 21 | 0 → 435 | – → 82 |
| [7333798c1](https://github.com/DbDataSync/DbDataKit/commit/7333798c1eb16e0ca8e6384a484baeb94681a517) | 2026-12-01 | ROLES: every question to the owner carries its context (approved by the owner) | 14 | 305 → 151 | 22% → 54% | 139 → 391 | 51% → 25% | 54 → 83 | 2.5 → 0.8 | 3.4 → 2.7 | 1.7 → 1.9 | – → 1.6 | 0 → 16 | 119 → 145 | 0.1 → 0.3 | 22 → 44 | 16 → 21 | 0 → 0 | – → 60 |
| [c259754af](https://github.com/DbDataSync/DbDataKit/commit/c259754afe3f888351aa1d7f661d03afe9b8d6c3) | 2026-12-01 | CI-P3: answered by the owner: yes, check_apt_cache.py joins the check lists | 14 | 305 → 151 | 22% → 54% | 138 → 391 | 51% → 25% | 54 → 83 | 2.5 → 0.8 | 3.4 → 2.7 | 1.7 → 1.9 | – → 1.6 | 0 → 16 | 119 → 145 | 0.1 → 0.3 | 22 → 44 | 16 → 21 | 0 → 0 | – → 60 |
| [656f9d279](https://github.com/DbDataSync/DbDataKit/commit/656f9d279eb925f3426eb6406c52fdb129a38b89) | 2026-12-01 | CI-P6: answered by the owner: yes, with the backup/<topic> row for planning or d... | 14 | 304 → 152 | 22% → 55% | 136 → 393 | 51% → 25% | 54 → 83 | 2.5 → 0.8 | 3.4 → 2.7 | 1.7 → 1.9 | – → 1.6 | 0 → 16 | 119 → 145 | 0.1 → 0.3 | 22 → 44 | 16 → 21 | 0 → 0 | – → 60 |
| [9b2123a13](https://github.com/DbDataSync/DbDataKit/commit/9b2123a13eba068644e9565a539353444f7d5a9c) | 2026-12-01 | ROLES: task branches start from and merge next (CI-P7), approved by the owner | 14 | 304 → 149 | 22% → 54% | 128 → 391 | 51% → 26% | 54 → 82 | 2.5 → 0.8 | 3.4 → 2.7 | 1.7 → 1.9 | – → 1.8 | 0 → 16 | 119 → 144 | 0.1 → 0.3 | 22 → 44 | 16 → 19 | 0 → 0 | – → 60 |
| [8e65cf3fa](https://github.com/DbDataSync/DbDataKit/commit/8e65cf3faa53a1789ec493d007cf4c3cf7a3e0ba) | 2026-12-01 | CI-P4, CI-P7: answered by the owner: yes, as recommended | 14 | 304 → 149 | 22% → 54% | 126 → 393 | 51% → 26% | 54 → 82 | 2.5 → 0.8 | 3.4 → 2.7 | 1.7 → 1.9 | – → 1.8 | 0 → 16 | 119 → 144 | 0.1 → 0.3 | 22 → 44 | 16 → 19 | 0 → 0 | – → 60 |
| [ed300a6d0](https://github.com/DbDataSync/DbDataKit/commit/ed300a6d00ada89b58dddf4a0d87d7499572e901) | 2026-11-30 | CI-13: the next branch: CI for next, Merge main into next, check_branches.py, th... | 14 | 301 → 143 | 22% → 53% | 122 → 378 | 52% → 27% | 48 → 88 | 2.5 → 0.8 | 3.4 → 2.7 | 1.8 → 1.8 | – → 1.8 | 0 → 16 | 113 → 143 | 0.1 → 0.5 | 20 → 45 | 16 → 19 | 0 → 0 | – → 56 |
| [903167ad3](https://github.com/DbDataSync/DbDataKit/commit/903167ad39bf71892ece601ec58d611820bf7c6e) | 2026-11-30 | Agent workflow: two building workers by default, more sessions on other machines... | 14 | 301 → 143 | 22% → 53% | 122 → 378 | 52% → 27% | 47 → 89 | 2.5 → 0.8 | 3.4 → 2.7 | 1.8 → 1.8 | – → 1.8 | 0 → 16 | 112 → 144 | 0.1 → 0.4 | 20 → 45 | 16 → 19 | 0 → 0 | – → 56 |
| [3158f5407](https://github.com/DbDataSync/DbDataKit/commit/3158f54073bfe21795e339992cb58284aa0fc225) | 2026-11-30 | Reviewer brief and ROLES.md: the session makes the merge call; a planning-only m... | 14 | 301 → 143 | 22% → 53% | 122 → 378 | 52% → 27% | 47 → 89 | 2.5 → 0.8 | 3.4 → 2.7 | 1.8 → 1.8 | – → 1.8 | 0 → 16 | 112 → 144 | 0.1 → 0.4 | 20 → 45 | 16 → 19 | 0 → 0 | – → 56 |
| [e105005ef](https://github.com/DbDataSync/DbDataKit/commit/e105005efa8d2fa4949c41fd7b75fc696ea3bfd9) | 2026-11-30 | CLAUDE.md: the suite is in heavy development; compatibility is designed now and ... | 14 | 301 → 143 | 22% → 53% | 122 → 378 | 52% → 27% | 46 → 90 | 2.5 → 0.8 | 3.4 → 2.7 | 1.8 → 1.8 | – → 1.8 | 0 → 16 | 111 → 145 | 0.1 → 0.4 | 20 → 45 | 16 → 19 | 0 → 0 | – → 56 |
| [1c83fa929](https://github.com/DbDataSync/DbDataKit/commit/1c83fa9297de9bd2725743914d0a8f7d9c574808) | 2026-11-29 | CODECLEANUP-P4: answered by the owner: Warning is fine as long as it triggers an... | 14 | 268 → 172 | 24% → 44% | 93 → 385 | 64% → 25% | 38 → 93 | 1.5 → 1.0 | 3.6 → 2.8 | 1.9 → 1.8 | – → 2.6 | 0 → 16 | 99 → 151 | 0.1 → 0.5 | 16 → 49 | 7 → 28 | 0 → 0 | – → 54 |
| [285d36ef8](https://github.com/DbDataSync/DbDataKit/commit/285d36ef83564c90461f9c44a90539dffd9dd57e) | 2026-11-29 | CODECLEANUP: ROLES.md names the old-plan check; agent check lists run it | 14 | 267 → 173 | 24% → 44% | 93 → 385 | 64% → 25% | 38 → 93 | 1.5 → 1.0 | 3.6 → 2.8 | 1.9 → 1.8 | – → 2.9 | 0 → 16 | 99 → 148 | 0.1 → 0.5 | 9 → 56 | 5 → 30 | 0 → 0 | – → 54 |
| [faeed4929](https://github.com/DbDataSync/DbDataKit/commit/faeed4929f867944e5f7869b10690e6b3ed4f0b5) | 2026-11-28 | CODECLEANUP-6: check_old_plan_refs.py, a baseline of today's references to the d... | 14 | 266 → 173 | 23% → 44% | 93 → 383 | 64% → 25% | 38 → 93 | 1.5 → 1.0 | 3.6 → 2.8 | 1.9 → 1.8 | – → 2.9 | 0 → 16 | 98 → 149 | 0.1 → 0.5 | 9 → 56 | 5 → 30 | 0 → 0 | – → 53 |
| [6426c58d0](https://github.com/DbDataSync/DbDataKit/commit/6426c58d0b35bc5a06022fa8687a8eed8910cdf1) | 2026-11-28 | Planning: ROLES.md names the form a removal task uses for the adapter it removes | 14 | 265 → 174 | 23% → 44% | 93 → 383 | 64% → 25% | 38 → 92 | 1.5 → 1.0 | 3.6 → 2.8 | 1.9 → 1.8 | – → 3.3 | 0 → 16 | 97 → 149 | 0.1 → 0.5 | 9 → 56 | 5 → 30 | 0 → 0 | – → 53 |
| [73e58c293](https://github.com/DbDataSync/DbDataKit/commit/73e58c293c973316cc79ecba7e3bea9526324c51) | 2026-11-28 | CLAUDE.md and agent briefs: sandboxing principles for new code; SANDBOX names CI... | 14 | 259 → 180 | 22% → 45% | 87 → 389 | 71% → 24% | 38 → 92 | 1.5 → 1.0 | 3.6 → 2.8 | 1.9 → 1.8 | – → 3.3 | 0 → 16 | 96 → 150 | 0.1 → 0.5 | 9 → 56 | 5 → 30 | 0 → 0 | – → 53 |
| [fefed1b79](https://github.com/DbDataSync/DbDataKit/commit/fefed1b79b5075820a6aed0f15b6f40fcee76c33) | 2026-11-28 | CLAUDE.md and agent briefs: look for overlapping formats, libraries and screens ... | 14 | 256 → 183 | 22% → 44% | 87 → 389 | 71% → 24% | 38 → 92 | 1.5 → 1.0 | 3.6 → 2.8 | 1.9 → 1.8 | – → 3.3 | 0 → 16 | 93 → 153 | 0.1 → 0.4 | 9 → 56 | 5 → 30 | 0 → 0 | – → 52 |
| [851dfdea9](https://github.com/DbDataSync/DbDataKit/commit/851dfdea9f3c1c1a6a1c717664484afb4e44ab09) | 2026-11-28 | CI: ROLES.md describes the adapter marker of a task row | 14 | 246 → 193 | 23% → 42% | 87 → 372 | 71% → 21% | 37 → 93 | 1.6 → 1.0 | 3.6 → 2.8 | 1.9 → 1.8 | – → 4.7 | 0 → 16 | 92 → 153 | 0.1 → 0.4 | 8 → 57 | 5 → 30 | 0 → 0 | – → 52 |
| [4baef6ccc](https://github.com/DbDataSync/DbDataKit/commit/4baef6ccc334bafab8e14651c8223db350e7c0a1) | 2026-11-28 | CLAUDE.md: a task that adds an adapter names the task that removes it | 14 | 242 → 197 | 24% → 41% | 87 → 372 | 71% → 21% | 37 → 93 | 1.6 → 1.0 | 3.6 → 2.8 | 1.9 → 1.8 | – → 4.7 | 0 → 16 | 92 → 153 | 0.1 → 0.4 | 8 → 57 | 5 → 30 | 0 → 0 | – → 52 |
| [84b702e53](https://github.com/DbDataSync/DbDataKit/commit/84b702e53c8403c7e2db28153454aa67510893cd) | 2026-11-28 | Planning: CLI-2 and -3 cover every Workspace use of dbdatabuild and dbdatasync; ... | 14 | 242 → 197 | 24% → 41% | 86 → 373 | 73% → 21% | 35 → 93 | 1.6 → 1.0 | 3.6 → 2.9 | 1.9 → 1.8 | – → 3.3 | 0 → 16 | 89 → 153 | 0.1 → 0.4 | 6 → 59 | 5 → 30 | 0 → 0 | – → 52 |
| [9cb8d1ecb](https://github.com/DbDataSync/DbDataKit/commit/9cb8d1ecbed819557051c2b1690a08a5ae97612b) | 2026-11-28 | ROLES.md: plans | 14 | 242 → 197 | 24% → 41% | 86 → 373 | 73% → 21% | 35 → 93 | 1.6 → 1.0 | 3.6 → 2.9 | 1.9 → 1.8 | – → 3.3 | 0 → 16 | 89 → 153 | 0.1 → 0.4 | 6 → 59 | 5 → 30 | 0 → 0 | – → 52 |
| [67b8e056d](https://github.com/DbDataSync/DbDataKit/commit/67b8e056d2648b5b071ab62d2b52578e0dabcaea) | 2026-11-28 | ROLES.md: one subject, one place | 14 | 213 → 226 | 27% → 36% | 86 → 373 | 73% → 21% | 33 → 95 | 1.7 → 1.1 | 3.6 → 2.9 | 2.0 → 1.8 | – → 3.3 | 0 → 16 | 86 → 156 | 0.1 → 0.4 | 6 → 59 | 5 → 30 | 0 → 0 | – → 52 |
| [e6ff3d5b0](https://github.com/DbDataSync/DbDataKit/commit/e6ff3d5b086609bd0783d8c176d4fb501f547ccb) | 2026-11-28 | Planning: parked work moves to planning/PARKED.md | 14 | 182 → 257 | 31% → 32% | 86 → 373 | 73% → 21% | 33 → 95 | 1.7 → 1.1 | 3.6 → 2.9 | 2.0 → 1.8 | – → 3.3 | 0 → 16 | 86 → 156 | 0.1 → 0.4 | 6 → 59 | 5 → 30 | 0 → 0 | – → 52 |
| [172df0186](https://github.com/DbDataSync/DbDataKit/commit/172df018692acfd10e8af5649a2402be32fb2e9b) | 2026-11-28 | Planning: CI, a draft subject; reviewer reruns only listed flakes | 14 | 165 → 273 | 33% → 30% | 77 → 378 | 72% → 21% | 31 → 96 | 1.7 → 1.1 | 3.7 → 2.8 | 2.0 → 1.8 | – → 3.3 | 0 → 15 | 84 → 158 | 0.1 → 0.4 | 0 → 65 | 0 → 35 | 0 → 0 | – → 52 |
| [c9ce38985](https://github.com/DbDataSync/DbDataKit/commit/c9ce3898583fce83c52b344b69f44187f1ac8c59) | 2026-11-26 | CLAUDE.md, worker.md: the before-push checks include check_caught_exceptions.py ... | 14 | 164 → 272 | 34% → 29% | 77 → 375 | 72% → 21% | 30 → 96 | 2.0 → 1.1 | 3.8 → 2.8 | 2.1 → 1.8 | – → 6.1 | 0 → 15 | 81 → 158 | 0.1 → 0.4 | 0 → 63 | 0 → 30 | 0 → 0 | – → 51 |
| [59d9ed00c](https://github.com/DbDataSync/DbDataKit/commit/59d9ed00cc1432557cf7b48b9a75d7bdde37ca0c) | 2026-11-26 | Error handling standard: docs/error-handling.md and a CLAUDE.md rule | 14 | 160 → 270 | 32% → 30% | 73 → 371 | 72% → 19% | 29 → 92 | 2.3 → 1.1 | 3.9 → 2.8 | 2.1 → 1.7 | – → 6.7 | 0 → 12 | 79 → 152 | 0.1 → 0.4 | 0 → 61 | 0 → 30 | 0 → 0 | – → 47 |
| [3de99a4bb](https://github.com/DbDataSync/DbDataKit/commit/3de99a4bbba51f2e17a7008095ce0a0e3b720118) | 2026-11-26 | worker.md: read the safety-rule guidance; prod is a channel like any other | 14 | 159 → 268 | 33% → 30% | 70 → 347 | 71% → 21% | 27 → 91 | 1.7 → 1.1 | 3.9 → 2.9 | 2.1 → 1.8 | – → 10.1 | 0 → 10 | 72 → 154 | 0.1 → 0.4 | 0 → 60 | 0 → 29 | 0 → 0 | – → 34 |
| [02362d4af](https://github.com/DbDataSync/DbDataKit/commit/02362d4aff9ee0f0d42f5de931d7ae886087e4af) | 2026-11-23 | ROLES.md: the Task rows example names no real task (owner: "Yes, change that exa... | 14 | 124 → 298 | 15% → 37% | 46 → 360 | 77% → 23% | 14 → 104 | 2.8 → 1.1 | 3.4 → 3.1 | 1.9 → 1.8 | – → 6.3 | 0 → 8 | 34 → 186 | 0.3 → 0.2 | 0 → 60 | 0 → 29 | 0 → 0 | – → 24 |
| [d619141e9](https://github.com/DbDataSync/DbDataKit/commit/d619141e93d1a9be9107461ed2d6c83282506ee0) | 2026-11-21 | Agents start in worktrees of their own, answered by the owner: roles change appr... | 14 | 121 → 246 | 15% → 38% | 31 → 268 | 86% → 29% | 6 → 105 | 3.5 → 1.1 | 2.2 → 3.2 | 2.5 → 1.6 | – → 15.4 | 0 → 8 | 18 → 179 | 0.2 → 0.3 | 0 → 36 | 0 → 24 | 0 → 0 | – → 18 |
| [ae4de5dd3](https://github.com/DbDataSync/DbDataKit/commit/ae4de5dd33fc6dda9f555eb3bca56f96a41de6c4) | 2026-11-21 | Process: few branches, one per run of tasks, merge concurrent ones locally | 14 | 121 → 246 | 15% → 38% | 31 → 268 | 86% → 29% | 3 → 108 | 3.6 → 1.1 | 2.3 → 3.2 | 1.7 → 1.7 | – → 15.4 | 0 → 8 | 8 → 189 | 0.1 → 0.3 | 0 → 36 | 0 → 24 | 0 → 0 | – → 18 |
| [a34b167ea](https://github.com/DbDataSync/DbDataKit/commit/a34b167ea17bbf3a01bdb79f1019c68d426b8604) | 2026-11-21 | Process: after an answer, act and report; ask the next question only when blocke... | 14 | 121 → 246 | 15% → 38% | 31 → 268 | 86% → 29% | 3 → 108 | 3.6 → 1.1 | 2.3 → 3.2 | 1.7 → 1.7 | – → 15.4 | 0 → 8 | 8 → 189 | 0.1 → 0.3 | 0 → 36 | 0 → 24 | 0 → 0 | – → 18 |
| [1a39f20fe](https://github.com/DbDataSync/DbDataKit/commit/1a39f20feb0c7069993562d8b300e330906d4d1a) | 2026-11-21 | Process: one thread, hold results while a question is open, name items with thei... | 14 | 121 → 246 | 15% → 38% | 31 → 268 | 86% → 29% | 3 → 108 | 3.6 → 1.1 | 2.3 → 3.2 | 1.7 → 1.7 | – → 15.4 | 0 → 8 | 8 → 189 | 0.1 → 0.3 | 0 → 36 | 0 → 24 | 0 → 0 | – → 18 |
| [8fba2ab5b](https://github.com/DbDataSync/DbDataKit/commit/8fba2ab5bc1bca2ccc251197c450a247d2d207e5) | 2026-11-21 | Process: short replies, one question at a time, then move on | 14 | 120 → 247 | 14% → 38% | 29 → 270 | 86% → 29% | 3 → 108 | 3.6 → 1.1 | 2.3 → 3.2 | 1.7 → 1.7 | – → 15.4 | 0 → 8 | 8 → 189 | 0.1 → 0.3 | 0 → 36 | 0 → 24 | 0 → 0 | – → 18 |
| [70366699d](https://github.com/DbDataSync/DbDataKit/commit/70366699d5e5e2ae6c9abc95b5f015dcc04478c7) | 2026-11-21 | Process: re-check open questions and defaults before showing them and after each... | 14 | 120 → 247 | 14% → 38% | 29 → 270 | 86% → 29% | 3 → 107 | 3.6 → 1.1 | 2.3 → 3.2 | 1.7 → 1.7 | – → 16.7 | 0 → 8 | 8 → 184 | 0.1 → 0.3 | 0 → 36 | 0 → 24 | 0 → 0 | – → 18 |
| [10817e927](https://github.com/DbDataSync/DbDataKit/commit/10817e927e9ec2287180930a0ccf618479e7562d) | 2026-11-20 | ROLES and worker: a finished task's references are cleared in the same commit | 14 | 116 → 250 | 11% → 40% | 18 → 274 | 92% → 33% | 3 → 106 | 3.6 → 1.1 | 2.3 → 3.2 | 1.7 → 1.7 | – → 16.7 | 0 → 7 | 8 → 184 | 0.1 → 0.3 | 0 → 32 | 0 → 21 | 0 → 0 | – → 9 |
| [92557bdfa](https://github.com/DbDataSync/DbDataKit/commit/92557bdfac02815d1804b169f8459a085faf2205) | 2026-11-20 | ROLES and check_plans: task rows are in priority order only; a "Follows" in a ro... | 14 | 116 → 246 | 11% → 40% | 18 → 272 | 92% → 33% | 3 → 102 | 3.6 → 1.1 | 2.3 → 3.2 | 1.7 → 1.7 | – → 18.0 | 0 → 6 | 8 → 168 | 0.1 → 0.3 | 0 → 30 | 0 → 21 | 0 → 0 | – → – |
| [25a36589f](https://github.com/DbDataSync/DbDataKit/commit/25a36589f6cd9c1292a8c58c8bc85f82672198ec) | 2026-11-20 | Review dates: each doc and planning file carries the date of its last full revie... | 14 | 116 → 246 | 11% → 40% | 18 → 272 | 92% → 33% | 3 → 102 | 3.6 → 1.1 | 2.3 → 3.2 | 1.7 → 1.7 | – → 18.0 | 0 → 6 | 6 → 170 | 0.1 → 0.3 | 0 → 30 | 0 → 21 | 0 → 0 | – → – |
| [371aff3d5](https://github.com/DbDataSync/DbDataKit/commit/371aff3d58f099107627c6511a29d45b52b9c0d7) | 2026-11-20 | ROLES: an answer written into the tasks removes its proposal at once; answered p... | 14 | 116 → 246 | 11% → 40% | 18 → 272 | 92% → 33% | 3 → 102 | 3.6 → 1.1 | 2.3 → 3.2 | 1.7 → 1.7 | – → 18.0 | 0 → 6 | 6 → 170 | 0.1 → 0.3 | 0 → 30 | 0 → 21 | 0 → 0 | – → – |
| [b2cb98c2e](https://github.com/DbDataSync/DbDataKit/commit/b2cb98c2e590845fe5b6aed869be36e691bc4a27) | 2026-11-19 | CLAUDE.md and ROLES: the files only the owner changes, and how they are protecte... | 14 | 94 → 254 | 14% → 34% | 18 → 235 | 92% → 35% | 3 → 94 | 3.6 → 1.1 | 2.3 → 3.3 | 1.7 → 1.6 | – → – | 0 → 0 | 5 → 153 | 0.1 → 0.3 | 0 → 28 | 0 → 18 | 0 → 0 | – → – |
| [f313ac09c](https://github.com/DbDataSync/DbDataKit/commit/f313ac09cc3d1d29c62ec656295853d993f408ae) | 2026-11-19 | ROLES and CLAUDE.md: showing proposed text applies to docs and planning, not cod... | 14 | 94 → 254 | 14% → 34% | 18 → 235 | 92% → 35% | 3 → 94 | 3.6 → 1.1 | 2.3 → 3.3 | 1.7 → 1.6 | – → – | 0 → 0 | 5 → 153 | 0.1 → 0.3 | 0 → 28 | 0 → 18 | 0 → 0 | – → – |
| [5d9f96c10](https://github.com/DbDataSync/DbDataKit/commit/5d9f96c108171515f4c843f820f4c9cb91254fe3) | 2026-11-19 | ROLES and CLAUDE.md: how a session talks with the owner | 14 | 94 → 237 | 14% → 30% | 18 → 161 | 92% → 49% | 3 → 90 | 3.6 → 1.2 | 2.3 → 3.3 | 1.7 → 1.6 | – → – | 0 → 0 | 5 → 153 | 0.1 → 0.3 | 0 → 28 | 0 → 18 | 0 → 0 | – → – |
| [3a7b826a6](https://github.com/DbDataSync/DbDataKit/commit/3a7b826a6b1aa4b54f6b44312a8ed3b63fe74557) | 2026-11-19 | Planning: docs/architecture.md carries the planned and in-progress architecture ... | 14 | 94 → 236 | 14% → 30% | 18 → 160 | 92% → 49% | 3 → 88 | 3.6 → 1.2 | 2.3 → 3.2 | 1.7 → 1.5 | – → – | 0 → 0 | 5 → 153 | 0.1 → 0.3 | 0 → 28 | 0 → 18 | 0 → 0 | – → – |
| [d111f2087](https://github.com/DbDataSync/DbDataKit/commit/d111f208786ef362a853f058887171bc87643609) | 2026-11-19 | Planning: COMMANDLINES for review; docs say planned CLI removals plainly; the pr... | 14 | 85 → 244 | 14% → 29% | 17 → 161 | 92% → 49% | 3 → 87 | 3.6 → 1.3 | 2.3 → 3.2 | 1.7 → 1.6 | – → – | 0 → 0 | 5 → 153 | 0.1 → 0.3 | 0 → 28 | 0 → 18 | 0 → 0 | – → – |
| [823bf15bc](https://github.com/DbDataSync/DbDataKit/commit/823bf15bcfe481e1f929117f4255cef9cac010d2) | 2026-11-19 | Planning: a new request starts in planning; subjects AGENTACCESS and CLOUDDEV fo... | 14 | 65 → 260 | 17% → 26% | 9 → 169 | 80% → 53% | 3 → 87 | 3.6 → 1.3 | 2.3 → 3.2 | 1.7 → 1.6 | – → – | 0 → 0 | 5 → 153 | 0.1 → 0.3 | 0 → 28 | 0 → 18 | 0 → 0 | – → – |
| [c40b424af](https://github.com/DbDataSync/DbDataKit/commit/c40b424af8826671e07c1d7b0deaf3c3f06b96b0) | 2026-11-18 | CI paths: document which changes start which workflow and the reviewer's plannin... | 14 | 62 → 255 | 18% → 26% | 9 → 157 | 80% → 51% | 0 → 61 | – → 2.3 | – → 3.5 | – → 1.7 | – → – | 0 → 0 | 0 → 120 | – → 0.1 | 0 → 23 | 0 → 16 | 0 → 0 | – → – |
| [e497c0088](https://github.com/DbDataSync/DbDataKit/commit/e497c00883c1a5339835b8ad938a04c1c4f97f02) | 2026-11-18 | Planning: the reviewer and workers always work in a worktree of their own, never... | 14 | 61 → 256 | 18% → 26% | 6 → 157 | 50% → 52% | 0 → 61 | – → 2.3 | – → 3.5 | – → 1.7 | – → – | 0 → 0 | 0 → 120 | – → 0.1 | 0 → 23 | 0 → 16 | 0 → 0 | – → – |
| [4304a5f7a](https://github.com/DbDataSync/DbDataKit/commit/4304a5f7a5a88ad61873eda4fa5e3db73b7f7ebb) | 2026-11-18 | Planning: planning and documentation only changes go straight to main through th... | 14 | 55 → 262 | 9% → 27% | 1 → 162 | 0% → 53% | 0 → 61 | – → 2.3 | – → 3.5 | – → 1.7 | – → – | 0 → 0 | 0 → 120 | – → 0.1 | 0 → 23 | 0 → 16 | 0 → 0 | – → – |
| [48557d4bb](https://github.com/DbDataSync/DbDataKit/commit/48557d4bbdb0257071e91b2493f9ebb1128b0abc) | 2026-11-18 | Planning: where the old plans are (the cutover commit 127c80e8, the last old tre... | 14 | 38 → 279 | 11% → 26% | 0 → 163 | – → 52% | 0 → 60 | – → 2.3 | – → 3.5 | – → 1.6 | – → – | 0 → 0 | 0 → 120 | – → 0.1 | 0 → 23 | 0 → 16 | 0 → 0 | – → – |
| [4e71780e5](https://github.com/DbDataSync/DbDataKit/commit/4e71780e52730973713941b9fe3b1070e04c1057) | 2026-11-18 | Planning: nothing stays only on one machine: every commit is pushed when made, a... | 14 | 34 → 283 | 12% → 26% | 0 → 163 | – → 52% | 0 → 60 | – → 2.3 | – → 3.5 | – → 1.6 | – → – | 0 → 0 | 0 → 120 | – → 0.1 | 0 → 23 | 0 → 16 | 0 → 0 | – → – |
| [38bd7b220](https://github.com/DbDataSync/DbDataKit/commit/38bd7b2201d05bdacf0dd517291768103e15a4fb) | 2026-11-18 | Planning: ROLES covers the audit's process findings P4, P5 and P7 | 14 | 34 → 281 | 12% → 26% | 0 → 163 | – → 52% | 0 → 60 | – → 2.3 | – → 3.5 | – → 1.6 | – → – | 0 → 0 | 0 → 119 | – → 0.1 | 0 → 23 | 0 → 16 | 0 → 0 | – → – |
| [4fcc360c7](https://github.com/DbDataSync/DbDataKit/commit/4fcc360c723e37a1a870239400ad01d5ad9962b6) | 2026-11-18 | Planning: the working process: owner, sessions, workers and the reviewer; branch... | 14 | 16 → 297 | 0% → 25% | 0 → 159 | – → 54% | 0 → 60 | – → 2.3 | – → 3.5 | – → 1.6 | – → – | 0 → 0 | 0 → 119 | – → 0.1 | 0 → 23 | 0 → 16 | 0 → 0 | – → – |
| [e859eae30](https://github.com/DbDataSync/DbDataKit/commit/e859eae30ae95705aa58997d3c59f027d53fa509) | 2026-11-17 | Planning: CERTIFICATES follows the owner's notes (CA certificates on user-facing... | 14 | 16 → 297 | 0% → 25% | 0 → 159 | – → 54% | 0 → 60 | – → 2.3 | – → 3.5 | – → 1.6 | – → – | 0 → 0 | 0 → 119 | – → 0.1 | 0 → 23 | 0 → 16 | 0 → 0 | – → – |
| [16a785c33](https://github.com/DbDataSync/DbDataKit/commit/16a785c336b6c9a70bb98817ba25e59c9374e9b5) | 2026-11-17 | Planning: CODECLEANUP-6 to CODECLEANUP-11 remove the old plan and row references... | 14 | 10 → 303 | 0% → 25% | 0 → 157 | – → 53% | 0 → 60 | – → 2.3 | – → 3.5 | – → 1.6 | – → – | 0 → 0 | 0 → 119 | – → 0.1 | 0 → 23 | 0 → 16 | 0 → 0 | – → – |
| [6a4fe4301](https://github.com/DbDataSync/DbDataKit/commit/6a4fe43019445bd52bf090ce451eb7d2df91f2e4) | 2026-11-17 | Planning: CERTIFICATES restores the enterprise certificate work (AD CS, trust li... | 14 | 0 → 313 | – → 24% | 0 → 157 | – → 53% | 0 → 60 | – → 2.3 | – → 3.5 | – → 1.6 | – → – | 0 → 0 | 0 → 119 | – → 0.1 | 0 → 23 | 0 → 16 | 0 → 0 | – → – |
| [127c80e89](https://github.com/DbDataSync/DbDataKit/commit/127c80e89700f324624d8448c4da12d7999cd928) | 2026-11-17 | Planning: replace docs/plans with planning/ subjects, roles and the wip check | 14 | 0 → 313 | – → 24% | 0 → 157 | – → 53% | 0 → 60 | – → 2.3 | – → 3.5 | – → 1.6 | – → – | 0 → 0 | 0 → 119 | – → 0.1 | 0 → 23 | 0 → 16 | 0 → 0 | – → – |

</details>

GitHub API calls in this run: 170.

## Tests retried in the last 7 days

105 test(s), from 197 retry report(s). Flaky: passed on the retry. Failed: failed twice.

| Test | Suite | Flaky | Failed | Where | Last | First failure |
| --- | --- | --- | --- | --- | --- | --- |
| DbDataKit.Hosting.Tests.TelemetryHostTests.Off_registers_nothing_and_no_request_is_traced | DbDataKit.Hosting.Tests | 78 | 0 | Promotion / shared-tests-test-ubuntu-latest-rest, Pull request / shared-tests-test-ubuntu-latest-rest | [2027-01-01](https://github.com/DbDataSync/DbDataKit/actions/runs/53084819013) | Assert.False() Failure Expected: False Actual: True |
| DbDataKit.Recovery.Tests.RecoveryFilesTests.The_backup_doc_holds_the_list_word_for_word | DbDataKit.Recovery.Tests | 0 | 13 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52486968930) | Assert.Equal() Failure: Collections differ at index 109 ↓ (pos 237) Expected: ···" again; the copy starts at the log's current file."··· Actual: ···" again; the... |
| DbDataKit.Server.Servers.Tests.ConfigCopiesOnServersTests.A_change_committed_in_the_console_reaches_a_Runner_and_a_Gateway_and_each_starts_from_its_copy_while_t... | DbDataKit.Server.Servers.Tests | 10 | 0 | Promotion / console-servers, Pull request / console-servers | [2026-12-31](https://github.com/DbDataSync/DbDataKit/actions/runs/53041761786) | Assert.Equal() Failure: Strings differ Expected: "conflict" Actual: null |
| DbDataKit.Host.Tests.GatewayNetworkDockerTests.Two_services_reach_only_the_names_addresses_and_machine_ports_on_their_own_lists | DbDataKit.Host.Tests | 0 | 8 | Pull request / shared-tests-podman-gateway | [2026-12-26](https://github.com/DbDataSync/DbDataKit/actions/runs/52023566783) | {"outbound":{"service":"workspace","changed":true,"applied":false,"note":"The egress sidecar is not running yet; it applies the list when the host starts it."}}... |
| DbDataKit.Server.Servers.Tests.CatalogReadFromRunnerTests.A_read_in_dev_answers_the_connection_recorded_as_read_from_dev_for_the_person_and_a_column_added_is_in... | DbDataKit.Server.Servers.Tests | 0 | 8 | Pull request / console-servers | [2026-12-27](https://github.com/DbDataSync/DbDataKit/actions/runs/52043940347) | Assert.Equal() Failure: Values differ Expected: Forbidden Actual: OK |
| DbDataKit.State.Tests.DefinitionFormatTests.The_migrations_are_appended_and_the_one_that_drops_the_bindings_is_not_compatible_with_the_version_before | DbDataKit.State.Tests | 0 | 8 | Pull request / shared-state-older-engines, Pull request / shared-tests-test-ubuntu-latest-state | [2026-12-27](https://github.com/DbDataSync/DbDataKit/actions/runs/52035962110) | Assert.Equal() Failure: Values differ Expected: 8 Actual: 9 |
| DbDataKit.Host.Tests.HostVaultClusterDockerTests.A_node_the_policy_no_longer_places_stays_while_its_removal_would_leave_no_majority_answering_and_a_placed_node_... | DbDataKit.Host.Tests | 4 | 3 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-30](https://github.com/DbDataSync/DbDataKit/actions/runs/52648026923) | Assert.Equal() Failure: Collections differ ↓ (pos 0) Expected: <generated> ["n3.test"] Actual: List<string> [] |
| first-run.spec.ts:25 › first run: invitation, passkey, sign-in, users, servers | DbDataKit.Server.Web.Tests | 0 | 7 | Pull request / console-playwright | [2026-12-27](https://github.com/DbDataSync/DbDataKit/actions/runs/52036798186) | Error: expect(locator).toHaveCount(expected) failed Locator: locator('[data-testid="monitoring-row"]:not([data-state="ok"]):not([data-state="warning"])') Expect... |
| DbDataKit.Host.Tests.HostVaultNodePolicyDockerTests.A_node_s_sign_in_reads_the_cluster_s_health_takes_a_snapshot_and_ends_itself_and_is_refused_secrets_and_rule... | DbDataKit.Host.Tests | 6 | 0 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-27](https://github.com/DbDataSync/DbDataKit/actions/runs/52065278377) | System.Net.Http.HttpRequestException : Response status code does not indicate success: 400 (Bad Request). |
| DbDataGateway.Tests.Serving.GatewayTaskActionsTests.A_request_the_Runner_group_does_not_take_in_time_expires_is_never_sent_and_is_audited(engine: "sqlserver") | DbDataGateway.Tests | 4 | 1 | Pull request / gateway-linux | [2026-12-27](https://github.com/DbDataSync/DbDataKit/actions/runs/52026379410) | Assert.Equal() Failure: Values differ Expected: Started Actual: Failed |
| DbDataKit.Host.Tests.HostVaultClusterDockerTests.A_node_the_policy_no_longer_places_is_removed_from_the_cluster_at_the_reconciler_s_next_pass | DbDataKit.Host.Tests | 4 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52482557794) | System.NullReferenceException : Object reference not set to an instance of an object. |
| DbDataKit.Logs.Tests.LogBookTests.Entries_and_details_older_than_the_period_are_gone | DbDataKit.Logs.Tests | 0 | 4 | Promotion / shared-tests-test-ubuntu-latest-rest, Promotion / shared-tests-test-windows-latest-rest | [2026-12-25](https://github.com/DbDataSync/DbDataKit/actions/runs/51808942200) | Assert.Null() Failure: Value is not null Expected: null Actual: FailureDetail { Id = 3bf8621e268f40d48878f5c0a48d8648, At = 12/25/2026 15:53:12 +00:00, Where = ... |
| DbDataKit.Host.Tests.HostAppArmorTests.On_podman_without_apparmor_and_on_docker_a_service_container_has_no_apparmor_option | DbDataKit.Host.Tests | 2 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest, Pull request / shared-tests-test-windows-latest-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52498116853) | System.ArgumentOutOfRangeException : The path 'C:\Users\runneradmin\AppData\Local\Temp\dkt-9132-mn1xenut.42k\dkt-5424-2ao43il0.lsh\dbdatakit-host-apparmor-lpd2a... |
| DbDataKit.Host.Tests.HostEndpointsTests.A_host_that_stops_while_a_connection_into_a_container_ends_stops_cleanly | DbDataKit.Host.Tests | 2 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest, Pull request / shared-tests-test-windows-latest-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52498116853) | System.Threading.Tasks.TaskCanceledException : A task was canceled. |
| DbDataKit.Host.Tests.HostVaultNodeDockerTests.A_node_from_the_release_s_image_answers_over_TLS_keeps_a_secret_and_unseals_itself_after_a_restart | DbDataKit.Host.Tests | 3 | 0 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52569695079) | System.Net.Http.HttpRequestException : Response status code does not indicate success: 400 (Bad Request). |
| DbDataKit.Server.Servers.Tests.ConsoleJoinsRunnerGroupTests.The_first_instance_joins_with_the_groups_key_and_a_second_holds_the_same_key(engine: "sqlserver") | DbDataKit.Server.Servers.Tests | 3 | 0 | Pull request / console-servers | [2026-12-27](https://github.com/DbDataSync/DbDataKit/actions/runs/52043940347) | Assert.Equal() Failure: Strings differ Expected: "1+phs8dJi98/kTRhNiwSA4a4cwhYP2Y2RNGQ6d52OY4=" Actual: null |
| DbDataRunner.Tests.ServerStartupTests.A_folder_every_account_can_write_fails_the_folder_step_naming_the_switch_and_starts_with_a_warning_when_it_is_skipped | DbDataRunner.Tests | 0 | 3 | Pull request / runner-engines, Pull request / runner-state-sqlserver, Pull request / runner-test | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52478740237) | Assert.Contains() Failure: Sub-string not found String: "Warning: dbdatakit-runner skips the folder permiss"··· Not found: "(startup.skip_folder_permissions_che... |
| DbDataRunner.Tests.ServerStartupTests.A_port_another_listener_holds_fails_the_ports_step_and_the_failure_file_says_why | DbDataRunner.Tests | 0 | 3 | Pull request / runner-engines, Pull request / runner-state-sqlserver, Pull request / runner-test | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52478740237) | Assert.Contains() Failure: Sub-string not found String: "Information: Runner 01a2c0ea-2c25-705e-8b6e-65ca6a"··· Not found: "/tmp/dbdr-start-D2i8jI/logs/dbdataki... |
| DbDataBuild.Tests.Unit.PlanLowererTests.Every_corpus_construct_lowers_to_an_equal_query_or_is_refused_with_a_reason | DbDataBuild.Tests.Unit | 2 | 0 | Promotion / build-unit, Pull request / build-unit | [2026-12-27](https://github.com/DbDataSync/DbDataKit/actions/runs/52072036554) | Assert.Empty() Failure: Collection was not empty Collection: ["missing_datetime_postgres: 12/26/2026 07:04:41,12/"···] |
| DbDataKit.Host.Tests.HostAppArmorTests.On_podman_with_apparmor_a_service_container_runs_under_the_host_s_profile | DbDataKit.Host.Tests | 1 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest, Pull request / shared-tests-test-windows-latest-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52498116853) | System.ArgumentOutOfRangeException : The path 'C:\Users\runneradmin\AppData\Local\Temp\dkt-9132-mn1xenut.42k\dkt-5424-2ao43il0.lsh\dbdatakit-host-apparmor-y03gs... |
| DbDataKit.Host.Tests.HostContainerTests.The_machine_s_command_runs_in_the_running_host_and_otherwise_in_a_one_off_container_of_the_recorded_image | DbDataKit.Host.Tests | 2 | 0 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-28](https://github.com/DbDataSync/DbDataKit/actions/runs/52204930344) | System.ComponentModel.Win32Exception : An error occurred trying to start process '/tmp/dbdatakit-wrapper-hQUTjG/dbdatakit' with working directory '/home/runner/... |
| DbDataKit.Recovery.Tests.RecoveryKeysTests.The_docs_carry_each_kind_s_texts_word_for_word | DbDataKit.Recovery.Tests | 0 | 2 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-27](https://github.com/DbDataSync/DbDataKit/actions/runs/52036798186) | Assert.Equal() Failure: Strings differ ↓ (pos 75) Expected: ···"ay's management API, or `dbdatakit-gateway access "··· Actual: ···"ay's management API, or `sudo... |
| DbDataKit.Server.Servers.Tests.StoreDeployOnRunnerTests.A_models_tables_are_deployed_by_a_runner_task_dry_run_first_then_created_then_expanded_and_a_removal_is_... | DbDataKit.Server.Servers.Tests | 2 | 0 | Promotion / console-servers, Pull request / console-servers | [2026-12-30](https://github.com/DbDataSync/DbDataKit/actions/runs/52673105935) | Conflict: {"error":"runnervmee2he: model-sales/dev/deploy is queued or running already."} |
| gateway-trust.spec.ts:8 › the publisher keys the policy names are listed per kind, a replaced one says so, and signatures are required or optional per kind and ... | DbDataKit.Server.Web.Tests | 0 | 2 | Pull request / console-playwright | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52549534198) | Error: expect(locator).toHaveCount(expected) failed Locator: getByTestId('trust-store') Expected: 9 Received: 8 Timeout: 5000ms Call log: - Expect "toHaveCount"... |
| releases.spec.ts:11 › a release is drafted with the kind picker, approved, started, stopped at a failing item, resumed and finished, and another draft is abando... | DbDataKit.Server.Web.Tests | 0 | 2 | Pull request / console-playwright | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52549534198) | Test timeout of 90000ms exceeded. |
| DbDataKit.State.Tests.StateMoveServiceTests.A_module_whose_later_migration_drops_a_table_is_moved_and_the_dropped_table_is_neither_read_nor_made(from: "postgres... | DbDataKit.State.Engines.Tests | 0 | 2 | Pull request / shared-tests-test-ubuntu-latest-state | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52524854750) | Assert.Equal() Failure: Values differ Expected: 2 Actual: 3 |
| DbDataKit.State.Tests.StateMoveServiceTests.A_module_whose_later_migration_drops_a_table_is_moved_and_the_dropped_table_is_neither_read_nor_made(from: "postgres... | DbDataKit.State.Engines.Tests | 0 | 2 | Pull request / shared-tests-test-ubuntu-latest-state | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52524854750) | Assert.Equal() Failure: Values differ Expected: 2 Actual: 3 |
| DbDataKit.State.Tests.StateMoveServiceTests.A_module_whose_later_migration_drops_a_table_is_moved_and_the_dropped_table_is_neither_read_nor_made(from: "postgres... | DbDataKit.State.Engines.Tests | 0 | 2 | Pull request / shared-tests-test-ubuntu-latest-state | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52524854750) | Assert.Equal() Failure: Values differ Expected: 2 Actual: 3 |
| DbDataKit.State.Tests.StateMoveServiceTests.A_module_whose_later_migration_drops_a_table_is_moved_and_the_dropped_table_is_neither_read_nor_made(from: "sqlite",... | DbDataKit.State.Engines.Tests | 0 | 2 | Pull request / shared-tests-test-ubuntu-latest-state | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52524854750) | Assert.Equal() Failure: Values differ Expected: 2 Actual: 3 |
| DbDataKit.State.Tests.StateMoveServiceTests.A_module_whose_later_migration_drops_a_table_is_moved_and_the_dropped_table_is_neither_read_nor_made(from: "sqlite",... | DbDataKit.State.Engines.Tests | 0 | 2 | Pull request / shared-tests-test-ubuntu-latest-state | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52524854750) | Assert.Equal() Failure: Values differ Expected: 2 Actual: 3 |
| DbDataKit.State.Tests.StateMoveServiceTests.A_module_whose_later_migration_drops_a_table_is_moved_and_the_dropped_table_is_neither_read_nor_made(from: "sqlite",... | DbDataKit.State.Engines.Tests | 0 | 2 | Pull request / shared-tests-test-ubuntu-latest-state | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52524854750) | Assert.Equal() Failure: Values differ Expected: 2 Actual: 3 |
| DbDataKit.State.Tests.StateMoveServiceTests.A_module_whose_later_migration_drops_a_table_is_moved_and_the_dropped_table_is_neither_read_nor_made(from: "sqlserve... | DbDataKit.State.Engines.Tests | 0 | 2 | Pull request / shared-tests-test-ubuntu-latest-state | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52524854750) | Assert.Equal() Failure: Values differ Expected: 2 Actual: 3 |
| DbDataKit.State.Tests.StateMoveServiceTests.A_module_whose_later_migration_drops_a_table_is_moved_and_the_dropped_table_is_neither_read_nor_made(from: "sqlserve... | DbDataKit.State.Engines.Tests | 0 | 2 | Pull request / shared-tests-test-ubuntu-latest-state | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52524854750) | Assert.Equal() Failure: Values differ Expected: 2 Actual: 3 |
| DbDataKit.State.Tests.StateMoveServiceTests.A_module_whose_later_migration_drops_a_table_is_moved_and_the_dropped_table_is_neither_read_nor_made(from: "sqlserve... | DbDataKit.State.Engines.Tests | 0 | 2 | Pull request / shared-tests-test-ubuntu-latest-state | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52524854750) | Assert.Equal() Failure: Values differ Expected: 2 Actual: 3 |
| DbDataRunner.Tests.RunRecordingApiTests.The_task_run_operation_answers_400_as_the_route_does_for_an_input_named_as_the_runners_own_and_a_recorded_run_in_prod_st... | DbDataRunner.Tests | 2 | 0 | Pull request / runner-engines, Pull request / runner-test | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52565768014) | Assert.Equal() Failure: Values differ Expected: Accepted Actual: Conflict |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.A_data_bearing_engine_error_never_reaches_output_files_or_tracking_tables(name: "postgres") | DbDataBuild.Tests.Conformance | 0 | 1 | Pull request / build-conformance-apply-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52554851414) | `connection` output does not satisfy output.schema.json: /data/dry_run: : All values fail against the false schema /data/plan_id: : All values fail against the ... |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.A_data_bearing_engine_error_never_reaches_output_files_or_tracking_tables(name: "sqlserver") | DbDataBuild.Tests.Conformance | 0 | 1 | Pull request / build-conformance-apply-sqlserver | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52554851414) | `connection` output does not satisfy output.schema.json: /data/dry_run: : All values fail against the false schema /data/plan_id: : All values fail against the ... |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.A_deploy_shows_the_inputs_it_computed_and_stops_when_one_moved_until_the_deployer_approves_or_gives_the_valu... | DbDataBuild.Tests.Conformance | 0 | 1 | Pull request / build-conformance-apply-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52554851414) | `connection` output does not satisfy output.schema.json: /data/dry_run: : All values fail against the false schema /data/plan_id: : All values fail against the ... |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.A_deploy_shows_the_inputs_it_computed_and_stops_when_one_moved_until_the_deployer_approves_or_gives_the_valu... | DbDataBuild.Tests.Conformance | 0 | 1 | Pull request / build-conformance-apply-sqlserver | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52554851414) | `connection` output does not satisfy output.schema.json: /data/dry_run: : All values fail against the false schema /data/plan_id: : All values fail against the ... |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.A_plan_runs_its_members_a_selection_runs_part_of_it_and_a_load_named_directly_takes_inputs_from_the_command(... | DbDataBuild.Tests.Conformance | 1 | 0 | Pull request / build-conformance-apply-sqlserver | [2026-12-26](https://github.com/DbDataSync/DbDataKit/actions/runs/51924112532) | refresh json failed (1): { "schema": "dbdatabuild.output/1", "command": "connection", "tool_version": "0.4.0", "exit_code": 1, "ok": false, "data": {}, "diagnos... |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.Every_database_command_prints_json_that_satisfies_the_output_schema(name: "postgres") | DbDataBuild.Tests.Conformance | 0 | 1 | Pull request / build-conformance-apply-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52554851414) | `connection` output does not satisfy output.schema.json: /data/dry_run: : All values fail against the false schema /data/plan_id: : All values fail against the ... |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.Every_database_command_prints_json_that_satisfies_the_output_schema(name: "sqlserver") | DbDataBuild.Tests.Conformance | 0 | 1 | Pull request / build-conformance-apply-sqlserver | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52554851414) | `connection` output does not satisfy output.schema.json: /data/dry_run: : All values fail against the false schema /data/plan_id: : All values fail against the ... |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.The_database_commands_speak_json_with_their_data(name: "postgres") | DbDataBuild.Tests.Conformance | 0 | 1 | Pull request / build-conformance-apply-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52554851414) | `connection` output does not satisfy output.schema.json: /data/dry_run: : All values fail against the false schema /data/plan_id: : All values fail against the ... |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.The_database_commands_speak_json_with_their_data(name: "sqlserver") | DbDataBuild.Tests.Conformance | 0 | 1 | Pull request / build-conformance-apply-sqlserver | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52554851414) | `connection` output does not satisfy output.schema.json: /data/dry_run: : All values fail against the false schema /data/plan_id: : All values fail against the ... |
| DbDataGateway.Tests.Config.ConfigStartupTests.A_folder_every_account_can_write_fails_the_folder_step_naming_the_switch_and_starts_with_a_warning_when_it_is_skip... | DbDataGateway.Tests | 0 | 1 | Pull request / gateway-linux | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52478740237) | Assert.Contains() Failure: Sub-string not found String: "Startup of dbdatakit-gateway 1.0.0 failed at the f"··· Not found: "--skip-folder-permissions-check or s... |
| DbDataGateway.Tests.Config.ConfigStartupTests.A_port_another_listener_holds_fails_the_ports_step_and_the_failure_file_names_the_port_and_the_excluded_ranges | DbDataGateway.Tests | 0 | 1 | Pull request / gateway-linux | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52478740237) | Assert.Contains() Failure: Sub-string not found String: "Information: State database ready (postgres).\nErro"··· Not found: "/tmp/dbgateway-cfg-075e6e47fb704509... |
| DbDataGateway.Tests.Config.GatewayHousekeepingTests.The_gateway_runs_retention_and_a_snapshot_of_its_state_on_its_interval_and_records_each_run(engine: "postgre... | DbDataGateway.Tests | 1 | 0 | Pull request / gateway-linux | [2026-12-25](https://github.com/DbDataSync/DbDataKit/actions/runs/51746923827) | Assert.All() Failure: 1 out of 2 items in the collection did not pass. [1]: Item: "/tmp/dbgateway-housekeeping-3b203261/backups/state"··· Error: Assert.True() F... |
| DbDataGateway.Tests.Serving.ServingKindsTests.The_registry_of_a_group_holds_the_kinds_the_releases_are_read_from | DbDataGateway.Tests | 0 | 1 | Pull request / gateway-linux | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52576694564) | Assert.Equal() Failure: Collections differ at index 5 ↓ (pos 1) Expected: "entity-model" Actual: "embedding-model" ↑ (pos 1) |
| DbDataKit.Config.Git.Tests.ConfigFileReplaceTests.A_file_held_open_by_a_reader_is_replaced_once_the_reader_lets_go | DbDataKit.Config.Git.Tests | 1 | 0 | Promotion / shared-tests-test-windows-latest-rest | [2026-12-26](https://github.com/DbDataSync/DbDataKit/actions/runs/51999445046) | System.UnauthorizedAccessException : Access to the path is denied. |
| DbDataKit.Host.Tests.HostEndpointsTests.The_host_opens_a_connection_into_the_runner_s_container_to_the_socket_of_its_runs_and_into_no_container_without_an_endpo... | DbDataKit.Host.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52498116853) | System.ArgumentOutOfRangeException : The path 'C:\Users\runneradmin\AppData\Local\Temp\dkt-9132-mn1xenut.42k\dkt-5424-2ao43il0.lsh\he-cjj0bcxk.kf3\c1-runs.sock'... |
| DbDataKit.Host.Tests.HostRunsRuntimeTests.A_platform_that_lists_no_runtimes_is_taken_as_runc | DbDataKit.Host.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52498116853) | System.ArgumentOutOfRangeException : The path 'C:\Users\runneradmin\AppData\Local\Temp\dkt-9132-mn1xenut.42k\dkt-5424-2ao43il0.lsh\dbdatakit-host-runtime-vnfxkd... |
| DbDataKit.Host.Tests.HostRunsRuntimeTests.In_the_keeper_s_vm_the_warning_says_to_give_the_keeper_gvisor_s_archive | DbDataKit.Host.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52498116853) | System.ArgumentOutOfRangeException : The path 'C:\Users\runneradmin\AppData\Local\Temp\dkt-9132-mn1xenut.42k\dkt-5424-2ao43il0.lsh\dbdatakit-host-runtime-d3si1y... |
| DbDataKit.Host.Tests.HostRunsRuntimeTests.Where_the_platform_has_no_runsc_the_runs_use_runc_and_the_host_warns_once_naming_how_to_install_gvisor | DbDataKit.Host.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52498116853) | System.ArgumentOutOfRangeException : The path 'C:\Users\runneradmin\AppData\Local\Temp\dkt-9132-mn1xenut.42k\dkt-5424-2ao43il0.lsh\dbdatakit-host-runtime-tjcwsf... |
| DbDataKit.Host.Tests.HostRunsRuntimeTests.Where_the_platform_has_runsc_the_runs_use_it_and_nothing_is_warned | DbDataKit.Host.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52498116853) | System.ArgumentOutOfRangeException : The path 'C:\Users\runneradmin\AppData\Local\Temp\dkt-9132-mn1xenut.42k\dkt-5424-2ao43il0.lsh\dbdatakit-host-runtime-zpclcl... |
| DbDataKit.Host.Tests.HostSuiteKeysTests.With_master_key_tpm_the_suite_key_is_wrapped_signs_and_renews_and_a_rotation_wraps_it_again | DbDataKit.Host.Tests | 1 | 0 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52486879913) | DbDataKit.Host.HostSettingsException : host.yaml: `master_key` is tpm, and this machine has no TPM 2.0 that systemd-creds can seal to (`systemd-creds has-tpm2`:... |
| DbDataKit.Host.Tests.HostVaultNodeDockerTests.The_first_node_s_host_initialises_the_cluster_keeps_the_recovery_key_turns_on_the_nodes_sign_in_and_revokes_the_ro... | DbDataKit.Host.Tests | 1 | 0 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-25](https://github.com/DbDataSync/DbDataKit/actions/runs/51749837069) | System.ArgumentException : The requested notAfter value (12/26/2026 07:54:45) is later than issuerCertificate.NotAfter (12/26/2026 07:54:44). (Parameter 'notAft... |
| DbDataKit.Join.Tests.HostJoinClientTests.A_service_s_token_is_asked_for_with_the_machine_s_suite_certificate_and_an_answer_with_no_token_is_refused | DbDataKit.Join.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52469883908) | DbDataKit.Trust.PublishedPolicyException : This peer's key list '/tmp/host-trust-dn7S3p/keys.json' does not read (The key list in this file is not a signed key ... |
| DbDataKit.Runner.Connectors.Tests.RunnerOdbcProxyTests.A_proxy_named_by_its_instance_id_is_read_too | DbDataKit.Runner.Connectors.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-state | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52469883908) | DbDataKit.Trust.PublishedPolicyException : This peer's key list '/tmp/dbdatakit-hosted-proxy-lPW1z9/trust/proxy-proxy-1/keys.json' does not read (The key list i... |
| DbDataKit.Runner.Connectors.Tests.RunnerOdbcProxyTests.A_proxy_the_list_does_not_hold_or_holds_twice_or_no_policy_is_refused_naming_it | DbDataKit.Runner.Connectors.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-state | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52469883908) | DbDataKit.Trust.PublishedPolicyException : This peer's key list '/tmp/dbdatakit-hosted-proxy-4eclIN/trust/proxy-proxy-1/keys.json' does not read (The key list i... |
| DbDataKit.Runner.Connectors.Tests.RunnerOdbcProxyTests.A_proxy_whose_certificate_is_not_the_listed_peer_is_not_read(group: "elsewhere", instance: "proxy-1") | DbDataKit.Runner.Connectors.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-state | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52469883908) | DbDataKit.Trust.PublishedPolicyException : This peer's key list '/tmp/dbdatakit-hosted-proxy-pExGaJ/trust/proxy-proxy-1/keys.json' does not read (The key list i... |
| DbDataKit.Runner.Connectors.Tests.RunnerOdbcProxyTests.A_proxy_whose_certificate_is_not_the_listed_peer_is_not_read(group: "windows", instance: "proxy-2") | DbDataKit.Runner.Connectors.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-state | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52469883908) | DbDataKit.Trust.PublishedPolicyException : This peer's key list '/tmp/dbdatakit-hosted-proxy-O6DVGw/trust/proxy-proxy-1/keys.json' does not read (The key list i... |
| DbDataKit.Runner.Connectors.Tests.RunnerOdbcProxyTests.A_runner_of_a_group_the_policy_does_not_list_is_refused_a_proxy_source_naming_the_source_and_its_group | DbDataKit.Runner.Connectors.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-state | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52469883908) | DbDataKit.Trust.PublishedPolicyException : This peer's key list '/tmp/dbdatakit-hosted-proxy-UYJoY8/trust/proxy-proxy-1/keys.json' does not read (The key list i... |
| DbDataKit.Runner.Connectors.Tests.RunnerOdbcProxyTests.A_runner_that_has_not_joined_refuses_a_proxy_connection_naming_the_code | DbDataKit.Runner.Connectors.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-state | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52469883908) | DbDataKit.Trust.PublishedPolicyException : This peer's key list '/tmp/dbdatakit-hosted-proxy-JKcZoB/trust/proxy-proxy-1/keys.json' does not read (The key list i... |
| DbDataKit.Runner.Connectors.Tests.RunnerOdbcProxyTests.A_task_reads_the_rows_of_a_proxy_source_through_the_runner | DbDataKit.Runner.Connectors.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-state | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52469883908) | DbDataKit.Trust.PublishedPolicyException : This peer's key list '/tmp/dbdatakit-hosted-proxy-nanIg4/trust/proxy-proxy-1/keys.json' does not read (The key list i... |
| DbDataKit.Runner.Connectors.Tests.RunnerOdbcProxyTests.A_write_to_a_proxy_source_is_refused_before_the_proxy_is_asked | DbDataKit.Runner.Connectors.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-state | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52469883908) | DbDataKit.Trust.PublishedPolicyException : This peer's key list '/tmp/dbdatakit-hosted-proxy-Cq3nIA/trust/proxy-proxy-1/keys.json' does not read (The key list i... |
| DbDataKit.Runner.Connectors.Tests.RunnerOdbcProxyTests.The_proxy_address_is_checked_against_the_outbound_list_before_anything_connects | DbDataKit.Runner.Connectors.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-state | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52469883908) | DbDataKit.Trust.PublishedPolicyException : This peer's key list '/tmp/dbdatakit-hosted-proxy-KqP7dD/trust/proxy-proxy-1/keys.json' does not read (The key list i... |
| DbDataKit.Runner.Execution.Tests.SandboxedTaskTests.In_the_launchers_container_a_hosted_task_has_no_network_no_login_and_only_its_folders_and_reaches_its_slot_t... | DbDataKit.Runner.Execution.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-state | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52498116853) | Failed: TaskFailure { Kind = Permanent, Message = The task could not be started in the sandbox: The path '/tmp/dkt-12611-H8fLEH/dkt-12647-FmzKCj/dbdatakit-sbx-m... |
| DbDataKit.Runner.Execution.Tests.SandboxedTaskTests.In_the_launchers_container_a_native_finds_the_system_library_it_needs_in_the_package_once_an_archive_brings_... | DbDataKit.Runner.Execution.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-state | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52498116853) | Failed: TaskFailure { Kind = Permanent, Message = The task could not be started in the sandbox: The path '/tmp/dkt-12611-H8fLEH/dkt-12647-FmzKCj/dbdatakit-sbx-9... |
| DbDataKit.Runner.Execution.Tests.SandboxedTaskTests.In_the_launchers_container_an_integration_loads_the_native_library_of_its_package_from_beside_its_assemblies | DbDataKit.Runner.Execution.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-state | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52498116853) | Failed: TaskFailure { Kind = Permanent, Message = The task could not be started in the sandbox: The path '/tmp/dkt-12611-H8fLEH/dkt-12647-FmzKCj/dbdatakit-sbx-0... |
| DbDataKit.Runner.Execution.Tests.SandboxedTaskTests.Through_the_host_service_a_hosted_task_runs_with_no_network_no_login_no_kerberos_and_only_its_files_and_reac... | DbDataKit.Runner.Execution.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-state | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52498116853) | Failed: TaskFailure { Kind = Permanent, Message = The task could not be started in the sandbox: The path '/tmp/dkt-12611-H8fLEH/dkt-12647-FmzKCj/dbdatakit-sbx-c... |
| DbDataKit.Runner.Execution.Tests.SandboxedTaskTests.With_the_launchers_defaults_a_task_of_two_hours_is_refused_and_one_of_45_minutes_runs | DbDataKit.Runner.Execution.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-state | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52498116853) | Failed: TaskFailure { Kind = Permanent, Message = The task could not be started in the sandbox: The path '/tmp/dkt-12611-H8fLEH/dkt-12647-FmzKCj/dbdatakit-sbx-t... |
| DbDataKit.Sandbox.Tests.RelayChannelTests.A_connection_over_the_most_is_closed_as_it_opens_and_never_reaches_the_caller | DbDataKit.Sandbox.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52498116853) | System.ArgumentOutOfRangeException : The path 'C:\Users\runneradmin\AppData\Local\Temp\dkt-4128-s253ljbk.kag\dkt-8492-csbw2san.3y0\relay-345fbqcu.kl4\runner.soc... |
| DbDataKit.Sandbox.Tests.RelayChannelTests.A_connection_the_caller_s_socket_refuses_is_closed_inside_the_container | DbDataKit.Sandbox.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52498116853) | System.TimeoutException : The operation has timed out. |
| DbDataKit.Sandbox.Tests.RelayChannelTests.A_connection_the_launcher_opens_into_a_container_whose_target_refuses_is_closed | DbDataKit.Sandbox.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52498116853) | System.TimeoutException : The operation has timed out. |
| DbDataKit.Sandbox.Tests.RelayChannelTests.After_its_writing_ends_a_channel_writes_nothing_so_its_owner_may_close_the_output_while_a_connection_ends | DbDataKit.Sandbox.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52498116853) | System.ArgumentOutOfRangeException : The path 'C:\Users\runneradmin\AppData\Local\Temp\dkt-4128-s253ljbk.kag\dkt-8492-csbw2san.3y0\relay-b5yl1qnc.soj\pair.sock'... |
| DbDataKit.Sandbox.Tests.RelayChannelTests.An_owner_ends_the_channel_s_writing_before_it_closes_the_streams_so_no_Close_frame_is_written_into_a_closed_pipe | DbDataKit.Sandbox.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52498116853) | System.ArgumentOutOfRangeException : The path 'C:\Users\runneradmin\AppData\Local\Temp\dkt-4128-s253ljbk.kag\dkt-8492-csbw2san.3y0\relay-4vhra2yr.5ar\owned.sock... |
| DbDataKit.Sandbox.Tests.RelayChannelTests.Connections_inside_the_container_reach_the_caller_s_socket_through_the_launcher_and_back | DbDataKit.Sandbox.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52498116853) | System.ArgumentOutOfRangeException : The path 'C:\Users\runneradmin\AppData\Local\Temp\dkt-4128-s253ljbk.kag\dkt-8492-csbw2san.3y0\relay-suym5by1.jrt\runner.soc... |
| DbDataKit.Sandbox.Tests.RelayChannelTests.Connections_opened_from_both_ends_of_one_channel_at_once_pass_data_both_ways | DbDataKit.Sandbox.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52498116853) | System.ArgumentOutOfRangeException : The path 'C:\Users\runneradmin\AppData\Local\Temp\dkt-4128-s253ljbk.kag\dkt-8492-csbw2san.3y0\relay-2hsfifdf.exu\runner.soc... |
| DbDataKit.Sandbox.Tests.RelayChannelTests.Connections_this_end_opens_leave_the_other_end_its_whole_allowance | DbDataKit.Sandbox.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52498116853) | System.ArgumentOutOfRangeException : The path 'C:\Users\runneradmin\AppData\Local\Temp\dkt-4128-s253ljbk.kag\dkt-8492-csbw2san.3y0\relay-vmx5ikwu.wep\runner.soc... |
| DbDataKit.Sandbox.Tests.RelayChannelTests.The_same_connection_opened_twice_ends_the_channel_and_closes_the_first | DbDataKit.Sandbox.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52498116853) | System.ArgumentOutOfRangeException : The path 'C:\Users\runneradmin\AppData\Local\Temp\dkt-4128-s253ljbk.kag\dkt-8492-csbw2san.3y0\relay-xykbn1uv.djb\runner.soc... |
| DbDataKit.Secrets.Store.Tests.HostKeyProtectorTests.A_key_ring_wrapped_with_the_host_key_opens_again_with_the_same_key_and_never_holds_it | DbDataKit.Secrets.Store.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52498116853) | System.ArgumentOutOfRangeException : The path 'C:\Users\runneradmin\AppData\Local\Temp\dkt-6880-id5ehvhm.vaj\dkt-7828-1tem10we.jo1\hk-3urufwzx.mvw\host.sock' is... |
| DbDataKit.Secrets.Store.Tests.HostKeyProtectorTests.A_refusal_from_the_host_is_thrown_at_once_with_its_reason | DbDataKit.Secrets.Store.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52498116853) | System.ArgumentOutOfRangeException : The path 'C:\Users\runneradmin\AppData\Local\Temp\dkt-6880-id5ehvhm.vaj\dkt-7828-1tem10we.jo1\hk-oyyheq4x.sax\host.sock' is... |
| DbDataKit.Secrets.Store.Tests.HostKeyProtectorTests.A_ring_another_protection_wrote_is_refused_naming_both_kinds | DbDataKit.Secrets.Store.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52498116853) | System.ArgumentOutOfRangeException : The path 'C:\Users\runneradmin\AppData\Local\Temp\dkt-6880-id5ehvhm.vaj\dkt-7828-1tem10we.jo1\hk-tijqh3fw.44v\host.sock' is... |
| DbDataKit.Secrets.Store.Tests.HostKeyProtectorTests.An_endpoint_that_is_not_there_yet_is_waited_for_and_one_that_never_comes_fails_naming_it | DbDataKit.Secrets.Store.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52498116853) | System.ArgumentOutOfRangeException : The path 'C:\Users\runneradmin\AppData\Local\Temp\dkt-6880-id5ehvhm.vaj\dkt-7828-1tem10we.jo1\hk-iypz31k2.ltt\late.sock' is... |
| DbDataKit.Secrets.Store.Tests.HostKeyProtectorTests.Another_key_or_another_purpose_cannot_open_the_ring_and_says_where_the_file_comes_from | DbDataKit.Secrets.Store.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52498116853) | System.ArgumentOutOfRangeException : The path 'C:\Users\runneradmin\AppData\Local\Temp\dkt-6880-id5ehvhm.vaj\dkt-7828-1tem10we.jo1\hk-gkbgqcsj.wns\host.sock' is... |
| DbDataKit.Secrets.Store.Tests.HostKeyProtectorTests.During_a_rotation_a_ring_opens_with_either_key_and_a_rewrap_leaves_every_file_under_the_new_one | DbDataKit.Secrets.Store.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52498116853) | System.ArgumentOutOfRangeException : The path 'C:\Users\runneradmin\AppData\Local\Temp\dkt-6880-id5ehvhm.vaj\dkt-7828-1tem10we.jo1\hk-wmokytdw.ldz\old.sock' is ... |
| DbDataKit.Server.Servers.Tests.ConsoleJoinsRunnerGroupTests.The_first_instance_joins_with_the_groups_key_and_a_second_holds_the_same_key(engine: "postgres") | DbDataKit.Server.Servers.Tests | 1 | 0 | Pull request / console-servers | [2026-12-27](https://github.com/DbDataSync/DbDataKit/actions/runs/52041604869) | Assert.Equal() Failure: Strings differ Expected: "bCWZskKDMHwScc7BRMZuj4/fw63uD1Q8oo2KDKtS2L8=" Actual: null |
| DbDataKit.Server.Servers.Tests.EveryFileListedTests.Every_path_the_services_write_while_they_join_copy_publish_and_run_is_in_the_list_with_its_backup_kind | DbDataKit.Server.Servers.Tests | 0 | 1 | Pull request / console-servers | [2026-12-27](https://github.com/DbDataSync/DbDataKit/actions/runs/52033635992) | These paths are in no entry of RecoveryFiles.All, which says how each is backed up; add each to the list: console: links.json |
| DbDataKit.Server.Servers.Tests.SyncOnRunnerLoadsTests.A_bulk_load_of_twenty_segments_whose_drain_process_is_killed_after_the_twelfth_is_finished_by_the_next_dra... | DbDataKit.Server.Servers.Tests | 1 | 0 | Pull request / console-servers | [2026-12-28](https://github.com/DbDataSync/DbDataKit/actions/runs/52250037098) | Waited 120 s for the batch of 20 segments to be completed on the runner. 1.0 s: databases 9.4 s: runtime package installed 9.4 s: connections and replications w... |
| DbDataKit.Server.Servers.Tests.SyncOnRunnerTests.Replications_written_as_files_and_published_are_run_paused_resynced_and_provisioned_on_the_runner_with_no_Sync_... | DbDataKit.Server.Servers.Tests | 0 | 1 | Pull request / console-servers | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52554851414) | run provision: Forbidden { "error": "e12e-set/prod/provision creates, alters or drops tables, so it starts only from the console after a person approves its sta... |
| DbDataKit.Server.Tests.ConsoleWorkspaceTests.The_table_names_each_route_with_its_method_and_role_and_the_project_it_is_in | DbDataKit.Server.Tests | 0 | 1 | Pull request / console-test-ubuntu-latest | [2026-12-27](https://github.com/DbDataSync/DbDataKit/actions/runs/52028813434) | Assert.Equal() Failure: Values differ Expected: 63 Actual: 65 |
| DbDataKit.Server.Tests.ServerStartupTests.A_folder_every_account_can_write_fails_the_folder_step_naming_the_switch_and_starts_with_a_warning_when_it_is_skipped | DbDataKit.Server.Tests | 0 | 1 | Pull request / console-test-ubuntu-latest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52478740237) | Assert.Contains() Failure: Sub-string not found String: "Warning: dbdatakit-console skips the folder permis"··· Not found: "(startup.skip_folder_permissions_che... |
| DbDataKit.Server.Tests.ServerStartupTests.A_port_another_listener_holds_fails_the_ports_step_and_the_failure_file_says_why | DbDataKit.Server.Tests | 0 | 1 | Pull request / console-test-ubuntu-latest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52478740237) | Assert.Contains() Failure: Sub-string not found String: "Warning: Passkeys are misconfigured and will not w"··· Not found: "/tmp/dbdk-start-6XYJ86/logs/dbdataki... |
| gateway-apps-editors-screen.spec.ts:7 › an instance is made and changed from the Apps screen: the form offers the models of the version, sends what was typed, s... | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-27](https://github.com/DbDataSync/DbDataKit/actions/runs/52075582692) | Error: expect(locator).toContainText(expected) failed Locator: getByTestId('instance-editor-why') Expected substring: "A preview runs in a channel other than pr... |
| navigation.spec.ts:33 › an administrator finds every page in its group by its name, each lit when open; the navigation collapses and a viewer sees only theirs | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-27](https://github.com/DbDataSync/DbDataKit/actions/runs/52075582692) | Error: expect(received).toEqual(expected) // deep equality - Expected - 0 + Received + 1 @@ -51,10 +51,11 @@ Array [ "Settings", Array [ "Connections", "Binding... |
| workspace-apply-plan.spec.ts:10 › a plan that drops a column a linked Gateway serves is refused naming the consumer, and runs once the consumer is allowed by na... | DbDataKit.Server.Web.Tests | 0 | 1 | Pull request / console-playwright | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52565881244) | Test timeout of 120000ms exceeded. |
| DbDataKit.Signer.Tests.SuiteSignerTests.A_signer_in_its_own_container_makes_its_own_root_and_answers_the_console_s_calls_over_a_socket | DbDataKit.Signer.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52498116853) | System.ArgumentOutOfRangeException : The path 'C:\Users\runneradmin\AppData\Local\Temp\dkt-1012-rjpu2hu3.enb\dkt-6856-koethbhp.jcg\ddk-signer-d13e3522\signer.so... |
| DbDataKit.Signer.Tests.SuiteSignerTests.Keys_made_before_the_signer_kept_a_key_list_sign_no_policy_until_replace_keys_makes_them_again_with_one | DbDataKit.Signer.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52469883908) | Assert.Equal() Failure: Values differ Expected: 1 Actual: 1797760800 |
| DbDataKit.Signer.Tests.SuiteSignerTests.The_publisher_key_signs_only_a_version_s_message_the_policy_names_it_and_a_new_one_leaves_the_old_named_as_replaced | DbDataKit.Signer.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52469883908) | Assert.Equal() Failure: Values differ Expected: Tuple (1, "513d3f9dbd3b423c") Actual: Tuple (1797760800, "513d3f9dbd3b423c") |
| DbDataKit.Store.Tests.ModelWriterTests.A_reference_to_another_model_is_checked_on_write_through_the_hosts_lookup_and_refused_when_nothing_can_read_that_model(en... | DbDataKit.Store.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest-rest | [2027-01-01](https://github.com/DbDataSync/DbDataKit/actions/runs/53080297027) | System.InvalidOperationException : BeginExecuteReader requires the command to have a transaction when the connection assigned to the command is in a pending loc... |
| DbDataOdbcProxy.Tests.ProxyTests.The_proxy_joins_the_console_with_the_printed_command_and_then_serves_the_callers_the_policy_lets_read | DbDataOdbcProxy.Tests | 0 | 1 | Pull request / odbcproxy-test | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52469883908) | DbDataKit.Trust.PublishedPolicyException : This peer's key list '/tmp/proxy-PLRXH1/peers/runner-1/keys.json' does not read (The key list in this file is not a s... |
| DbDataRunner.Tests.PublishPromotionTests.A_version_moves_to_another_runner_group_sending_only_the_files_it_lacks_and_an_unbound_slot_or_a_key_its_policy_does_no... | DbDataRunner.Tests | 0 | 1 | Pull request / runner-test | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52469883908) | DbDataKit.State.DefinitionPromotionException : production group refused integration 'orders' version 2 for prod (403): The signature is refused: the key 4d53521... |
| DbDataSync.Drivers.MsSql.Tests.StagingValueMatrixTests.EveryValueIntoEveryColumnType_StoresOrRefusesAsTheTableSays | DbDataSync.Drivers.MsSql.Tests | 0 | 1 | Promotion / sync-dotnet-integration-rest | [2027-01-01](https://github.com/DbDataSync/DbDataKit/actions/runs/53083742538) | staging outcomes changed (DBDATAKIT_TEST_MATRIX_UPDATE=1 regenerates the file): expected date string:1.5 STORED DateTime:2026-01-05T00:00:00.0000000 expected da... |
| DbDataSync.TaskRunner.Tests.ReplicationPairsTests.A_runner_owned_replication_keeping_its_state_on_the_target_is_followed_into_the_runners_state_and_a_restored_t... | DbDataSync.TaskRunner.Tests | 1 | 0 | Pull request / sync-dotnet-integration-runner-pairs | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52505510942) | Npgsql.PostgresException : 42P01: relation "dbdatasync.position_log" does not exist POSITION: 22 |
| DbDataWorkspace.Tests.ServerStartupTests.A_port_another_listener_holds_fails_the_ports_step_and_the_failure_file_says_why | DbDataWorkspace.Tests | 0 | 1 | Pull request / workspace-test-ubuntu-latest | [2026-12-29](https://github.com/DbDataSync/DbDataKit/actions/runs/52478740237) | Assert.Contains() Failure: Sub-string not found String: "Error: Hosting failed to start (System.IO.IOExcept"··· Not found: "/tmp/dbdw-start-YviTS8/logs/dbdataki... |
