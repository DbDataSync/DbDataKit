# Status

Written 2026-12-03 06:50 UTC from `next` at [95a10dabc4](https://github.com/DbDataSync/DbDataKit/commit/95a10dabc4122a1d2d7687d93cc026e3545004ef) (committed 2026-12-03 06:49 UTC). It counts on `next`, which holds all planning: planning pushed to `main` reaches it by the workflow "Merge main into next", and the task branches merge into it. A task is merged when its row has left its subject and a commit on `next` names it.

Statuses: **merged**; **ready**, its branch `backup/<slug>-<n>` has no wip file left (waiting for the reviewer); **in progress**, its branch has one; **blocked**, a task it depends on is not merged; **not started**; **unknown**, in no subject and named by no commit.

## Totals

255 open tasks in 40 subjects: 0 ready, 0 in progress, 103 blocked, 152 not started. 67 open proposed decisions.

## Plans

| Plan | Tasks | Merged | Ready | In progress | Blocked | Not started | Unknown |
| --- | --- | --- | --- | --- | --- | --- | --- |
| [CIFLOW](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/plans/CIFLOW.md) | 11 | 6 | 0 | 0 | 1 | 4 | 0 |
| [AGENTDEV](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/plans/AGENTDEV.md) | 22 | 13 | 0 | 0 | 2 | 7 | 0 |
| [SEEDSANDSAMPLES](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/plans/SEEDSANDSAMPLES.md) | 14 | 8 | 0 | 0 | 2 | 4 | 0 |
| [SYNCDONE](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/plans/SYNCDONE.md) | 9 | 2 | 0 | 0 | 2 | 5 | 0 |

Each plan's tasks: `python3 -I scripts/plan_status.py <NAME> --base next`, where ready counts as in progress.

## Subjects

In the order of the index. Open tasks are the rows of the subject's task table.

| Subject | Index status | Open tasks | Ready | In progress | Blocked | Not started | Open proposals |
| --- | --- | --- | --- | --- | --- | --- | --- |
| [INSTALLER](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/INSTALLER.md) | active | 10 | 0 | 0 | 3 | 7 | 0 |
| [ENDPOINTS](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/ENDPOINTS.md) | next | 7 | 0 | 0 | 0 | 7 | 0 |
| [TRUSTZONES](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/TRUSTZONES.md) | next | 13 | 0 | 0 | 8 | 5 | 0 |
| [CERTIFICATES](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/CERTIFICATES.md) | queued | 7 | 0 | 0 | 4 | 3 | 0 |
| [ALERTING](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/ALERTING.md) | queued | 6 | 0 | 0 | 4 | 2 | 0 |
| [DATAQUALITY](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/DATAQUALITY.md) | queued | 6 | 0 | 0 | 2 | 4 | 0 |
| [AUTHORING](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/AUTHORING.md) | queued | 8 | 0 | 0 | 0 | 8 | 0 |
| [SYNCAUTHORING](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/SYNCAUTHORING.md) | queued | 1 | 0 | 0 | 0 | 1 | 0 |
| [PAGEFORMAT](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/PAGEFORMAT.md) | queued | 16 | 0 | 0 | 12 | 4 | 0 |
| [PUBLISHING](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/PUBLISHING.md) | queued | 7 | 0 | 0 | 1 | 6 | 0 |
| [SUBSCRIPTIONS](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/SUBSCRIPTIONS.md) | queued | 3 | 0 | 0 | 3 | 0 | 0 |
| [REPORTCATALOGS](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/REPORTCATALOGS.md) | queued | 4 | 0 | 0 | 3 | 1 | 0 |
| [APPHOSTING](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/APPHOSTING.md) | queued | 8 | 0 | 0 | 3 | 5 | 0 |
| [BACKUPRESTORE](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/BACKUPRESTORE.md) | queued | 6 | 0 | 0 | 3 | 3 | 0 |
| [KNOWLEDGE](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/KNOWLEDGE.md) | queued | 11 | 0 | 0 | 10 | 1 | 0 |
| [CHANNELS](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/CHANNELS.md) | queued | 6 | 0 | 0 | 1 | 5 | 0 |
| [SEMANTICS](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/SEMANTICS.md) | queued | 8 | 0 | 0 | 1 | 7 | 4 |
| [MASTERDATA](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/MASTERDATA.md) | queued | 9 | 0 | 0 | 3 | 6 | 0 |
| [RUNNER](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/RUNNER.md) | queued | 6 | 0 | 0 | 1 | 5 | 2 |
| [CODECLEANUP](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/CODECLEANUP.md) | queued | 14 | 0 | 0 | 6 | 8 | 0 |
| [FABRICSERVING](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/FABRICSERVING.md) | open design | 0 | 0 | 0 | 0 | 0 | 0 |
| [AGENTTOOLS](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/AGENTTOOLS.md) | queued | 9 | 0 | 0 | 2 | 7 | 10 |
| [CLOUDDEV](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/CLOUDDEV.md) | queued | 1 | 0 | 0 | 0 | 1 | 6 |
| [SAMPLEDATA](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/SAMPLEDATA.md) | queued | 4 | 0 | 0 | 1 | 3 | 0 |
| [CLI](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/CLI.md) | queued | 13 | 0 | 0 | 7 | 6 | 0 |
| [DOCSREVIEW](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/DOCSREVIEW.md) | queued | 6 | 0 | 0 | 3 | 3 | 0 |
| [WORKSPACEISOLATION](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/WORKSPACEISOLATION.md) | queued | 1 | 0 | 0 | 0 | 1 | 0 |
| [ERRORDETAILS](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/ERRORDETAILS.md) | queued | 8 | 0 | 0 | 5 | 3 | 0 |
| [PLUGINS](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/PLUGINS.md) | open design | 0 | 0 | 0 | 0 | 0 | 0 |
| [SANDBOX](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/SANDBOX.md) | active | 12 | 0 | 0 | 4 | 8 | 27 |
| [CI](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/CI.md) | queued | 15 | 0 | 0 | 1 | 14 | 15 |
| [SYNC](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/SYNC.md) | queued | 5 | 0 | 0 | 2 | 3 | 0 |
| [CONNECTIONS](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/CONNECTIONS.md) | queued | 4 | 0 | 0 | 0 | 4 | 0 |
| [INTEGRATIONS](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/INTEGRATIONS.md) | open design | 0 | 0 | 0 | 0 | 0 | 0 |
| [ACTIONS](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/ACTIONS.md) | queued | 4 | 0 | 0 | 4 | 0 | 0 |
| [AGENTS](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/AGENTS.md) | queued | 5 | 0 | 0 | 2 | 3 | 0 |
| [TESTING](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/TESTING.md) | queued | 6 | 0 | 0 | 1 | 5 | 0 |
| [BUILD](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/BUILD.md) | queued | 1 | 0 | 0 | 1 | 0 | 3 |
| [LINEAGE](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/LINEAGE.md) | queued | 1 | 0 | 0 | 0 | 1 | 0 |
| [SEEDS](https://github.com/DbDataSync/DbDataKit/blob/95a10dabc4122a1d2d7687d93cc026e3545004ef/planning/SEEDS.md) | queued | 4 | 0 | 0 | 2 | 2 | 0 |
| **Total** | | **255** | **0** | **0** | **103** | **152** | **67** |

## Trend

A task is opened on the day its row first appears in a subject and closed on the day it leaves it (merged, moved to another subject under a new id, or dropped). The rows of the first commit of `planning/` are the backlog it started with. Read from the first-parent history of `next`, by the day each commit landed.

From 2026-11-17, the first commit of `planning/`, to 2026-12-03: one point per day (UTC).

```mermaid
xychart-beta
    title "Tasks opened (bars) and closed (line) per day"
    x-axis ["11-17", "11-18", "11-19", "11-20", "11-21", "11-22", "11-23", "11-24", "11-25", "11-26", "11-27", "11-28", "11-29", "11-30", "12-01", "12-02", "12-03"]
    y-axis "Tasks" 0 --> 106
    bar [0, 61, 38, 13, 5, 2, 12, 14, 6, 9, 1, 106, 25, 18, 10, 17, 6]
    line [0, 14, 3, 2, 13, 8, 21, 4, 7, 17, 3, 92, 16, 17, 5, 24, 11]
```

```mermaid
xychart-beta
    title "Open tasks at the end of each day"
    x-axis ["11-17", "11-18", "11-19", "11-20", "11-21", "11-22", "11-23", "11-24", "11-25", "11-26", "11-27", "11-28", "11-29", "11-30", "12-01", "12-02", "12-03"]
    y-axis "Open tasks" 0 --> 267
    line [169, 216, 251, 262, 254, 248, 239, 249, 248, 240, 238, 252, 261, 262, 267, 260, 255]
```

<details><summary>The numbers</summary>

| Day | Opened | Closed | Open at the end of the day |
| --- | --- | --- | --- |
| 2026-12-03 | 6 | 11 | 255 |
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

## Tests retried in the last 7 days

25 test(s), from 29 retry report(s). Flaky: passed on the retry. Failed: failed twice.

| Test | Suite | Flaky | Failed | Where | Last | First failure |
| --- | --- | --- | --- | --- | --- | --- |
| DbDataKit.Hosting.Tests.OutboundHostTests.The_telemetry_endpoint_is_added_and_the_export_goes_through_the_gate | DbDataKit.Hosting.Tests | 4 | 0 | Pull request / shared-tests-test-windows-latest, Shared CI / shared-tests-test-windows-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47050376676) | the export reached the listed collector |
| DbDataKit.Serving.Tests.ModuleReferenceRulesTests.A_module_project_reaches_data_only_through_the_serving_core(module: "Authoring.Server") | DbDataKit.Serving.Abstractions.Tests | 0 | 4 | Pull request / shared-tests-test-ubuntu-latest, Pull request / shared-tests-test-windows-latest, Shared CI / shared-tests-test-ubuntu-latest, Shared CI / shared... | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47025044417) | Assert.Empty() Failure: Collection was not empty Collection: [DbDataKit.Authoring.Server: project: references DbDataKit.Connections.DuckDb (DbDataKit.Authoring.... |
| DbDataKit.Serving.Tests.ModuleReferenceRulesTests.A_module_project_reaches_data_only_through_the_serving_core(module: "Views") | DbDataKit.Serving.Abstractions.Tests | 0 | 4 | Pull request / shared-tests-test-ubuntu-latest, Pull request / shared-tests-test-windows-latest, Shared CI / shared-tests-test-ubuntu-latest, Shared CI / shared... | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47025044417) | Assert.Empty() Failure: Collection was not empty Collection: [DbDataKit.Views: project: references DbDataKit.Connections.DuckDb (DbDataKit.Views -> DbDataKit.Se... |
| DbDataKit.Serving.Tests.ModuleReferenceRulesTests.A_module_project_reaches_data_only_through_the_serving_core(module: "Views.Hosting") | DbDataKit.Serving.Abstractions.Tests | 0 | 4 | Pull request / shared-tests-test-ubuntu-latest, Pull request / shared-tests-test-windows-latest, Shared CI / shared-tests-test-ubuntu-latest, Shared CI / shared... | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47025044417) | Assert.Empty() Failure: Collection was not empty Collection: [DbDataKit.Views.Hosting: project: references DbDataKit.Connections.DuckDb (DbDataKit.Views.Hosting... |
| DbDataBuild.Tests.Conformance.FanInFanOutTemplateConformanceTests.Two_shop_systems_land_in_one_table_on_both_engines_and_the_report_built_on_both_agrees_with_th... | DbDataBuild.Tests.Conformance | 0 | 2 | Pull request / build-conformance-templates | [2026-12-02](https://github.com/DbDataSync/DbDataKit/actions/runs/46965181496) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| runner.spec.ts:38 › the console pairs with a runner, runs, pauses and resumes a task, shows a gone instance, and stages and activates a package version with a l... | DbDataKit.Server.Web.Tests | 0 | 2 | Pull request / kit-playwright | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47002100253) | Error: expect(locator).toContainText(expected) failed Locator: locator('[data-testid="runner-task"][data-task="sample/dev/tally"]').getByTestId('runner-task-las... |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.A_refresh_then_its_checks_a_failing_not_null_is_a_fail_with_sample_keys_and_a_block_and_fixing_the_data_clea... | DbDataBuild.Tests.Conformance | 1 | 0 | Pull request / build-conformance-apply | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47009576186) | refresh with checks failed (1): { "schema": "dbdatabuild.output/1", "command": "connection", "tool_version": "0.4.0", "exit_code": 1, "ok": false, "data": {}, "... |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.Status_and_monitor_warn_when_a_plan_is_overdue_or_slow_and_name_the_slowest_load(name: "sqlserver") | DbDataBuild.Tests.Conformance | 0 | 1 | Promotion / build-conformance-full | [2026-12-02](https://github.com/DbDataSync/DbDataKit/actions/runs/46807325677) | Assert.Contains() Failure: Sub-string not found String: "dbdatabuild connection monitor \| effect"··· Not found: "SLOW: the last run of plan e took" |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.Two_refreshes_at_once_lock_per_load_and_on_busy_decides_what_the_second_does_and_a_deploy_is_kept_out(name: ... | DbDataBuild.Tests.Conformance | 0 | 1 | Promotion / build-conformance-full | [2026-12-02](https://github.com/DbDataSync/DbDataKit/actions/runs/46807325677) | Assert.Equal() Failure: Collections differ ↓ (pos 0) Expected: ["3"] Actual: ["4"] ↑ (pos 0) |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.Two_refreshes_with_parallel_at_once_lock_per_load_on_their_own_sessions(name: "sqlserver") | DbDataBuild.Tests.Conformance | 0 | 1 | Promotion / build-conformance-full | [2026-12-02](https://github.com/DbDataSync/DbDataKit/actions/runs/46807325677) | Assert.Equal() Failure: Values differ Expected: 3 Actual: 1 |
| DbDataGateway.Tests.Flight.HandshakeRaceTests.Many_handshakes_never_fail_with_cancelled | DbDataGateway.Tests | 0 | 1 | Pull request / gateway-windows | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47050376676) | Grpc.Core.RpcException : Status(StatusCode="Unknown", Detail="Bad gRPC response. HTTP status code: 409") |
| DbDataKit.Authoring.Tests.WorkspaceApiTests.A_file_too_big_or_not_text_is_refused_and_a_file_that_is_a_folder_is_named | DbDataKit.Authoring.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47048969314) | System.Threading.Tasks.TaskCanceledException : The operation was canceled. ---- System.Threading.Tasks.TaskCanceledException : The operation was canceled. -----... |
| DbDataKit.Config.Git.Tests.GitRemotePusherTests.With_the_remote_down_the_commit_succeeds_the_status_shows_the_failure_and_the_push_catches_up_when_it_returns | DbDataKit.Config.Git.Tests | 1 | 0 | Shared CI / shared-tests-test-windows-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47036869618) | Assert.True() Failure Expected: True Actual: False |
| DbDataKit.Runner.Execution.Tests.TaskExecutorTests.A_process_that_crashes_after_its_end_message_keeps_the_outcome_it_reported(engine: "Postgres") | DbDataKit.Runner.Execution.Tests | 1 | 0 | Pull request / shared-tests-test-ubuntu-latest | [2026-12-02](https://github.com/DbDataSync/DbDataKit/actions/runs/46881591630) | Failed: ProcessExited The process exited with code 137 without sending the end message. (exit 137) [Information] Started sample/prod/crashes-after-end version 1... |
| DbDataKit.Secrets.Windows.Tests.DpapiKeyProtectorTests.A_key_protected_for_the_machine_round_trips_through_a_key_ring | DbDataKit.Secrets.Windows.Tests | 1 | 0 | Pull request / shared-tests-test-windows-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47050376676) | DbDataKit.Secrets.Store.KeyPermissionException : The secret key directory 'C:\Users\runneradmin\AppData\Local\Temp\dbdata-secrets-40qrqsg2.vou\keys' has an acce... |
| DbDataKit.Server.Servers.Tests.SyncOnRunnerLoadsTests.A_bulk_load_of_twenty_segments_whose_drain_process_is_killed_after_the_twelfth_is_finished_by_the_next_dra... | DbDataKit.Server.Servers.Tests | 1 | 0 | Pull request / kit-servers | [2026-12-02](https://github.com/DbDataSync/DbDataKit/actions/runs/46961189958) | Waited 120 s for the batch of 20 segments to be completed on the runner. 0.8 s: databases 9.1 s: runtime package installed 9.1 s: connections and replications w... |
| DbDataKit.Server.Tests.ConsoleFederationTests.One_person_signs_in_to_two_consoles_and_is_the_same_user_in_both_servers_audit | DbDataKit.Server.Tests | 1 | 0 | Pull request / kit-test-windows-latest | [2026-12-02](https://github.com/DbDataSync/DbDataKit/actions/runs/46947360734) | Assert.NotNull() Failure: Value is null |
| DbDataKit.Server.Tests.ConsoleRunnerTests.A_call_that_is_not_a_row_of_the_table_is_refused_for_an_administrator_as_a_console_is_not_their_client(method: "POST",... | DbDataKit.Server.Tests | 0 | 1 | Pull request / kit-test-windows-latest | [2026-12-02](https://github.com/DbDataSync/DbDataKit/actions/runs/46963996778) | DbDataKit.Web.Trust.IncompatibleServerException : The service is draining for a restart or update, so changes are paused. |
| DbDataKit.Serving.FlightSql.Tests.ServerTests.A_client_may_ask_for_a_compression_and_the_rows_are_the_same(compression: "zstd") | DbDataKit.Serving.FlightSql.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest | [2026-12-02](https://github.com/DbDataSync/DbDataKit/actions/runs/46965181496) | Grpc.Core.RpcException : Status(StatusCode="Cancelled", Detail="Call canceled by the client.", DebugException="System.OperationCanceledException: The operation ... |
| DbDataKit.Views.Tests.WidgetSchemaTests.Every_bad_widget_map_the_schema_can_express_is_invalid_under_it_and_the_others_are_valid_so_the_cases_say_so_honestly | DbDataKit.Views.Tests | 1 | 0 | Shared CI / shared-tests-test-ubuntu-latest | [2026-12-02](https://github.com/DbDataSync/DbDataKit/actions/runs/46947008412) | widgets/bad/image-by-url.json is valid under the schema; the case says schema: true |
| DbDataRunner.Tests.PublishApiTests.A_publisher_uploads_only_a_changed_file_stages_and_the_staged_version_runs_only_after_activation(engine: "Sqlite") | DbDataRunner.Tests | 0 | 1 | Pull request / runner-windows | [2026-12-02](https://github.com/DbDataSync/DbDataKit/actions/runs/46965181496) | DbDataKit.Runner.Client.RunnerClientException : The runner refused the file Cronos.dll (409): The service is draining for a restart or update, so changes are pa... |
| DbDataRunner.Tests.PublishApiTests.A_read_slot_a_channel_leaves_unbound_reads_prods_binding_and_a_write_slot_is_refused_naming_slot_and_channel | DbDataRunner.Tests | 0 | 1 | Pull request / runner-windows | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47029486757) | {"error":"The service is draining for a restart or update, so changes are paused."} |
| DbDataRunner.Tests.RunnerMetadataTests.A_channel_with_no_version_reads_any_slot_it_binds_while_another_channel_holds_a_version | DbDataRunner.Tests | 0 | 1 | Pull request / runner-windows | [2026-12-02](https://github.com/DbDataSync/DbDataKit/actions/runs/46963996778) | Assert.Equal() Failure: Values differ Expected: NotFound Actual: Conflict |
| DbDataRunner.Tests.RunnerMetadataTests.A_read_is_refused_for_a_slot_the_package_does_not_declare_a_call_that_names_no_person_and_the_generic_run_route | DbDataRunner.Tests | 1 | 0 | Pull request / runner-windows | [2026-12-02](https://github.com/DbDataSync/DbDataKit/actions/runs/46970859985) | DbDataKit.Web.Trust.PairingFailedException : 127.0.0.1:64544 could not be reached for pairing (TaskCanceledException). ---- System.Threading.Tasks.TaskCanceledE... |
| DbDataRunner.Tests.StagingServerTests.A_staged_publish_alone_is_not_scheduled_and_the_default_mode_of_an_integration_is_stage | DbDataRunner.Tests | 0 | 1 | Pull request / runner-windows | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47050376676) | DbDataKit.Web.Trust.IncompatibleServerException : The service is draining for a restart or update, so changes are paused. |
