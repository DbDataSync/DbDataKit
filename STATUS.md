# Status

Written 2026-12-02 08:29 UTC from `next` at [06be9093e3](https://github.com/DbDataSync/DbDataKit/commit/06be9093e39b0ab0c1fa7ac68a46e46b2b873645) (committed 2026-12-02 07:42 UTC). It counts on `next`, which holds all planning: planning pushed to `main` reaches it by the workflow "Merge main into next", and the task branches merge into it. A task is merged when its row has left its subject and a commit on `next` names it.

Statuses: **merged**; **ready**, its branch `backup/<slug>-<n>` has no wip file left (waiting for the reviewer); **in progress**, its branch has one; **blocked**, a task it depends on is not merged; **not started**; **unknown**, in no subject and named by no commit.

## Totals

270 open tasks in 40 subjects: 6 ready, 3 in progress, 107 blocked, 154 not started. 17 open proposed decisions.

## Plans

| Plan | Tasks | Merged | Ready | In progress | Blocked | Not started | Unknown |
| --- | --- | --- | --- | --- | --- | --- | --- |
| [CIFLOW](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/plans/CIFLOW.md) | 11 | 5 | 0 | 0 | 1 | 5 | 0 |
| [AGENTDEV](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/plans/AGENTDEV.md) | 22 | 11 | 0 | 1 | 3 | 7 | 0 |
| [SEEDSANDSAMPLES](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/plans/SEEDSANDSAMPLES.md) | 14 | 4 | 0 | 0 | 3 | 7 | 0 |
| [SYNCDONE](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/plans/SYNCDONE.md) | 9 | 2 | 0 | 0 | 2 | 5 | 0 |

Each plan's tasks: `python3 -I scripts/plan_status.py <NAME> --base next`, where ready counts as in progress.

## Subjects

In the order of the index. Open tasks are the rows of the subject's task table.

| Subject | Index status | Open tasks | Ready | In progress | Blocked | Not started | Open proposals |
| --- | --- | --- | --- | --- | --- | --- | --- |
| [INSTALLER](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/INSTALLER.md) | active | 10 | 0 | 0 | 3 | 7 | 0 |
| [ENDPOINTS](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/ENDPOINTS.md) | next | 7 | 0 | 0 | 0 | 7 | 0 |
| [TRUSTZONES](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/TRUSTZONES.md) | next | 13 | 0 | 0 | 8 | 5 | 0 |
| [CERTIFICATES](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/CERTIFICATES.md) | queued | 7 | 0 | 0 | 4 | 3 | 0 |
| [ALERTING](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/ALERTING.md) | queued | 6 | 0 | 0 | 4 | 2 | 0 |
| [DATAQUALITY](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/DATAQUALITY.md) | queued | 6 | 0 | 0 | 2 | 4 | 0 |
| [AUTHORING](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/AUTHORING.md) | queued | 8 | 0 | 0 | 0 | 8 | 0 |
| [SYNCAUTHORING](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/SYNCAUTHORING.md) | queued | 1 | 0 | 0 | 0 | 1 | 0 |
| [PAGEFORMAT](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/PAGEFORMAT.md) | queued | 16 | 0 | 0 | 12 | 4 | 0 |
| [PUBLISHING](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/PUBLISHING.md) | queued | 7 | 0 | 0 | 1 | 6 | 0 |
| [SUBSCRIPTIONS](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/SUBSCRIPTIONS.md) | queued | 3 | 0 | 0 | 3 | 0 | 0 |
| [REPORTCATALOGS](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/REPORTCATALOGS.md) | queued | 4 | 0 | 0 | 3 | 1 | 0 |
| [APPHOSTING](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/APPHOSTING.md) | queued | 8 | 0 | 0 | 3 | 5 | 0 |
| [BACKUPRESTORE](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/BACKUPRESTORE.md) | queued | 6 | 0 | 0 | 3 | 3 | 0 |
| [KNOWLEDGE](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/KNOWLEDGE.md) | queued | 11 | 0 | 0 | 10 | 1 | 0 |
| [CHANNELS](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/CHANNELS.md) | queued | 6 | 0 | 0 | 1 | 5 | 0 |
| [SEMANTICS](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/SEMANTICS.md) | queued | 9 | 0 | 0 | 1 | 8 | 0 |
| [MASTERDATA](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/MASTERDATA.md) | queued | 9 | 0 | 0 | 3 | 6 | 0 |
| [RUNNER](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/RUNNER.md) | queued | 6 | 0 | 0 | 1 | 5 | 0 |
| [CODECLEANUP](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/CODECLEANUP.md) | queued | 14 | 0 | 0 | 6 | 8 | 0 |
| [FABRICSERVING](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/FABRICSERVING.md) | open design | 0 | 0 | 0 | 0 | 0 | 0 |
| [AGENTTOOLS](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/AGENTTOOLS.md) | queued | 12 | 2 | 1 | 2 | 7 | 5 |
| [CLOUDDEV](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/CLOUDDEV.md) | queued | 4 | 0 | 0 | 1 | 3 | 0 |
| [SAMPLEDATA](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/SAMPLEDATA.md) | queued | 5 | 0 | 0 | 2 | 3 | 0 |
| [CLI](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/CLI.md) | queued | 13 | 0 | 0 | 7 | 6 | 0 |
| [DOCSREVIEW](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/DOCSREVIEW.md) | queued | 6 | 0 | 0 | 3 | 3 | 0 |
| [WORKSPACEISOLATION](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/WORKSPACEISOLATION.md) | queued | 1 | 0 | 0 | 0 | 1 | 0 |
| [ERRORDETAILS](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/ERRORDETAILS.md) | queued | 8 | 0 | 0 | 5 | 3 | 0 |
| [PLUGINS](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/PLUGINS.md) | open design | 0 | 0 | 0 | 0 | 0 | 0 |
| [SANDBOX](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/SANDBOX.md) | active | 16 | 1 | 2 | 6 | 7 | 4 |
| [CI](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/CI.md) | queued | 16 | 3 | 0 | 1 | 12 | 8 |
| [SYNC](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/SYNC.md) | queued | 5 | 0 | 0 | 2 | 3 | 0 |
| [CONNECTIONS](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/CONNECTIONS.md) | queued | 4 | 0 | 0 | 0 | 4 | 0 |
| [INTEGRATIONS](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/INTEGRATIONS.md) | open design | 0 | 0 | 0 | 0 | 0 | 0 |
| [ACTIONS](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/ACTIONS.md) | queued | 4 | 0 | 0 | 4 | 0 | 0 |
| [AGENTS](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/AGENTS.md) | queued | 5 | 0 | 0 | 2 | 3 | 0 |
| [TESTING](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/TESTING.md) | queued | 6 | 0 | 0 | 1 | 5 | 0 |
| [BUILD](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/BUILD.md) | queued | 2 | 0 | 0 | 1 | 1 | 0 |
| [LINEAGE](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/LINEAGE.md) | queued | 1 | 0 | 0 | 0 | 1 | 0 |
| [SEEDS](https://github.com/DbDataSync/DbDataKit/blob/06be9093e39b0ab0c1fa7ac68a46e46b2b873645/planning/SEEDS.md) | queued | 5 | 0 | 0 | 2 | 3 | 0 |
| **Total** | | **270** | **6** | **3** | **107** | **154** | **17** |

## Trend

A task is opened on the day its row first appears in a subject and closed on the day it leaves it (merged, moved to another subject under a new id, or dropped). The rows of the first commit of `planning/` are the backlog it started with. Read from the first-parent history of `next`, by the day each commit landed.

From 2026-11-17, the first commit of `planning/`, to 2026-12-02: one point per day (UTC).

```mermaid
xychart-beta
    title "Tasks opened (bars) and closed (line) per day"
    x-axis ["11-17", "11-18", "11-19", "11-20", "11-21", "11-22", "11-23", "11-24", "11-25", "11-26", "11-27", "11-28", "11-29", "11-30", "12-01", "12-02"]
    y-axis "Tasks" 0 --> 106
    bar [0, 61, 38, 13, 5, 2, 12, 14, 6, 9, 1, 106, 25, 18, 10, 12]
    line [0, 14, 3, 2, 13, 8, 21, 4, 7, 17, 3, 92, 16, 17, 5, 9]
```

```mermaid
xychart-beta
    title "Open tasks at the end of each day"
    x-axis ["11-17", "11-18", "11-19", "11-20", "11-21", "11-22", "11-23", "11-24", "11-25", "11-26", "11-27", "11-28", "11-29", "11-30", "12-01", "12-02"]
    y-axis "Open tasks" 0 --> 270
    line [169, 216, 251, 262, 254, 248, 239, 249, 248, 240, 238, 252, 261, 262, 267, 270]
```

<details><summary>The numbers</summary>

| Day | Opened | Closed | Open at the end of the day |
| --- | --- | --- | --- |
| 2026-12-02 | 12 | 9 | 270 |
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

## Tests retried in the last 7 days

3 test(s), from 1 retry report(s). Flaky: passed on the retry. Failed: failed twice.

| Test | Suite | Flaky | Failed | Where | Last | First failure |
| --- | --- | --- | --- | --- | --- | --- |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.Status_and_monitor_warn_when_a_plan_is_overdue_or_slow_and_name_the_slowest_load(name: "sqlserver") | DbDataBuild.Tests.Conformance | 0 | 1 | Promotion / build-conformance-full | [2026-12-02](https://github.com/DbDataSync/DbDataKit/actions/runs/46807325677) | Assert.Contains() Failure: Sub-string not found String: "dbdatabuild connection monitor \| effect"··· Not found: "SLOW: the last run of plan e took" |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.Two_refreshes_at_once_lock_per_load_and_on_busy_decides_what_the_second_does_and_a_deploy_is_kept_out(name: ... | DbDataBuild.Tests.Conformance | 0 | 1 | Promotion / build-conformance-full | [2026-12-02](https://github.com/DbDataSync/DbDataKit/actions/runs/46807325677) | Assert.Equal() Failure: Collections differ ↓ (pos 0) Expected: ["3"] Actual: ["4"] ↑ (pos 0) |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.Two_refreshes_with_parallel_at_once_lock_per_load_on_their_own_sessions(name: "sqlserver") | DbDataBuild.Tests.Conformance | 0 | 1 | Promotion / build-conformance-full | [2026-12-02](https://github.com/DbDataSync/DbDataKit/actions/runs/46807325677) | Assert.Equal() Failure: Values differ Expected: 3 Actual: 1 |
