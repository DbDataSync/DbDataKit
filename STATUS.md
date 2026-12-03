# Status

Written 2026-12-03 18:35 UTC from `next` at [ec9875501c](https://github.com/DbDataSync/DbDataKit/commit/ec9875501c5bd752f7480c496e3f96075d54c9a7) (committed 2026-12-03 17:42 UTC). It counts on `next`, which holds all planning: planning pushed to `main` reaches it by the workflow "Merge main into next", and the task branches merge into it. A task is merged when its row has left its subject and a commit on `next` names it.

Statuses: **merged**; **ready**, its branch `backup/<slug>-<n>` has no wip file left (waiting for the reviewer); **in progress**, its branch has one; **blocked**, a task it depends on is not merged; **not started**; **unknown**, in no subject and named by no commit.

## Totals

263 open tasks in 40 subjects: 3 ready, 2 in progress, 100 blocked, 158 not started. 65 open proposed decisions.

## Plans

| Plan | Tasks | Merged | Ready | In progress | Blocked | Not started | Unknown |
| --- | --- | --- | --- | --- | --- | --- | --- |
| [CIFLOW](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/plans/CIFLOW.md) | 11 | 6 | 0 | 0 | 1 | 4 | 0 |
| [AGENTDEV](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/plans/AGENTDEV.md) | 22 | 17 | 1 | 0 | 2 | 2 | 0 |
| [SEEDSANDSAMPLES](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/plans/SEEDSANDSAMPLES.md) | 14 | 11 | 0 | 1 | 0 | 2 | 0 |
| [SYNCDONE](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/plans/SYNCDONE.md) | 9 | 2 | 0 | 0 | 2 | 5 | 0 |

Each plan's tasks: `python3 -I scripts/plan_status.py <NAME> --base next`, where ready counts as in progress.

## Subjects

In the order of the index. Open tasks are the rows of the subject's task table.

| Subject | Index status | Open tasks | Ready | In progress | Blocked | Not started | Open proposals |
| --- | --- | --- | --- | --- | --- | --- | --- |
| [INSTALLER](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/INSTALLER.md) | active | 10 | 0 | 0 | 3 | 7 | 0 |
| [ENDPOINTS](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/ENDPOINTS.md) | next | 7 | 0 | 0 | 0 | 7 | 0 |
| [TRUSTZONES](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/TRUSTZONES.md) | next | 13 | 0 | 0 | 8 | 5 | 0 |
| [CERTIFICATES](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/CERTIFICATES.md) | queued | 7 | 0 | 0 | 4 | 3 | 0 |
| [ALERTING](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/ALERTING.md) | queued | 6 | 0 | 0 | 4 | 2 | 0 |
| [DATAQUALITY](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/DATAQUALITY.md) | queued | 6 | 0 | 0 | 2 | 4 | 0 |
| [AUTHORING](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/AUTHORING.md) | queued | 13 | 0 | 0 | 2 | 11 | 0 |
| [SYNCAUTHORING](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/SYNCAUTHORING.md) | queued | 1 | 0 | 0 | 0 | 1 | 0 |
| [PAGEFORMAT](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/PAGEFORMAT.md) | queued | 16 | 0 | 0 | 12 | 4 | 0 |
| [PUBLISHING](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/PUBLISHING.md) | queued | 7 | 0 | 0 | 1 | 6 | 0 |
| [SUBSCRIPTIONS](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/SUBSCRIPTIONS.md) | queued | 3 | 0 | 0 | 3 | 0 | 0 |
| [REPORTCATALOGS](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/REPORTCATALOGS.md) | queued | 4 | 0 | 0 | 3 | 1 | 0 |
| [APPHOSTING](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/APPHOSTING.md) | queued | 8 | 0 | 0 | 3 | 5 | 0 |
| [BACKUPRESTORE](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/BACKUPRESTORE.md) | queued | 6 | 0 | 0 | 3 | 3 | 0 |
| [KNOWLEDGE](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/KNOWLEDGE.md) | queued | 11 | 0 | 0 | 10 | 1 | 0 |
| [CHANNELS](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/CHANNELS.md) | queued | 6 | 0 | 0 | 1 | 5 | 0 |
| [SEMANTICS](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/SEMANTICS.md) | queued | 8 | 0 | 0 | 1 | 7 | 0 |
| [MASTERDATA](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/MASTERDATA.md) | queued | 9 | 0 | 0 | 3 | 6 | 0 |
| [RUNNER](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/RUNNER.md) | queued | 6 | 0 | 0 | 1 | 5 | 2 |
| [CODECLEANUP](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/CODECLEANUP.md) | queued | 14 | 0 | 0 | 6 | 8 | 0 |
| [FABRICSERVING](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/FABRICSERVING.md) | open design | 0 | 0 | 0 | 0 | 0 | 0 |
| [AGENTTOOLS](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/AGENTTOOLS.md) | queued | 10 | 1 | 0 | 2 | 7 | 18 |
| [CLOUDDEV](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/CLOUDDEV.md) | queued | 1 | 0 | 0 | 0 | 1 | 2 |
| [SAMPLEDATA](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/SAMPLEDATA.md) | queued | 4 | 0 | 0 | 0 | 4 | 0 |
| [CLI](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/CLI.md) | queued | 12 | 0 | 0 | 4 | 8 | 16 |
| [DOCSREVIEW](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/DOCSREVIEW.md) | queued | 6 | 0 | 0 | 3 | 3 | 0 |
| [WORKSPACEISOLATION](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/WORKSPACEISOLATION.md) | queued | 1 | 0 | 0 | 0 | 1 | 0 |
| [ERRORDETAILS](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/ERRORDETAILS.md) | queued | 8 | 0 | 0 | 5 | 3 | 0 |
| [PLUGINS](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/PLUGINS.md) | open design | 0 | 0 | 0 | 0 | 0 | 0 |
| [SANDBOX](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/SANDBOX.md) | active | 12 | 2 | 0 | 4 | 6 | 27 |
| [CI](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/CI.md) | queued | 16 | 0 | 1 | 1 | 14 | 0 |
| [SYNC](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/SYNC.md) | queued | 5 | 0 | 0 | 2 | 3 | 0 |
| [CONNECTIONS](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/CONNECTIONS.md) | queued | 4 | 0 | 0 | 0 | 4 | 0 |
| [INTEGRATIONS](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/INTEGRATIONS.md) | open design | 0 | 0 | 0 | 0 | 0 | 0 |
| [ACTIONS](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/ACTIONS.md) | queued | 4 | 0 | 0 | 4 | 0 | 0 |
| [AGENTS](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/AGENTS.md) | queued | 5 | 0 | 0 | 2 | 3 | 0 |
| [TESTING](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/TESTING.md) | queued | 6 | 0 | 0 | 1 | 5 | 0 |
| [BUILD](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/BUILD.md) | queued | 1 | 0 | 0 | 1 | 0 | 0 |
| [LINEAGE](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/LINEAGE.md) | queued | 1 | 0 | 0 | 0 | 1 | 0 |
| [SEEDS](https://github.com/DbDataSync/DbDataKit/blob/ec9875501c5bd752f7480c496e3f96075d54c9a7/planning/SEEDS.md) | queued | 6 | 0 | 1 | 1 | 4 | 0 |
| **Total** | | **263** | **3** | **2** | **100** | **158** | **65** |

## Trend

A task is opened on the day its row first appears in a subject and closed on the day it leaves it (merged, moved to another subject under a new id, or dropped). The rows of the first commit of `planning/` are the backlog it started with. Read from the first-parent history of `next`, by the day each commit landed.

From 2026-11-17, the first commit of `planning/`, to 2026-12-03: one point per day (UTC).

```mermaid
xychart-beta
    title "Tasks opened (bars) and closed (line) per day"
    x-axis ["11-17", "11-18", "11-19", "11-20", "11-21", "11-22", "11-23", "11-24", "11-25", "11-26", "11-27", "11-28", "11-29", "11-30", "12-01", "12-02", "12-03"]
    y-axis "Tasks" 0 --> 106
    bar [0, 61, 38, 13, 5, 2, 12, 14, 6, 9, 1, 106, 25, 18, 10, 17, 23]
    line [0, 14, 3, 2, 13, 8, 21, 4, 7, 17, 3, 92, 16, 17, 5, 24, 20]
```

```mermaid
xychart-beta
    title "Open tasks at the end of each day"
    x-axis ["11-17", "11-18", "11-19", "11-20", "11-21", "11-22", "11-23", "11-24", "11-25", "11-26", "11-27", "11-28", "11-29", "11-30", "12-01", "12-02", "12-03"]
    y-axis "Open tasks" 0 --> 267
    line [169, 216, 251, 262, 254, 248, 239, 249, 248, 240, 238, 252, 261, 262, 267, 260, 263]
```

<details><summary>The numbers</summary>

| Day | Opened | Closed | Open at the end of the day |
| --- | --- | --- | --- |
| 2026-12-03 | 23 | 20 | 263 |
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

58 test(s), from 46 retry report(s). Flaky: passed on the retry. Failed: failed twice.

| Test | Suite | Flaky | Failed | Where | Last | First failure |
| --- | --- | --- | --- | --- | --- | --- |
| DbDataKit.Hosting.Tests.OutboundHostTests.The_telemetry_endpoint_is_added_and_the_export_goes_through_the_gate | DbDataKit.Hosting.Tests | 8 | 0 | Promotion / shared-tests-test-windows-latest, Pull request / shared-tests-test-windows-latest, Shared CI / shared-tests-test-windows-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47146969698) | the export reached the listed collector |
| DbDataKit.Serving.Tests.ModuleReferenceRulesTests.A_module_project_reaches_data_only_through_the_serving_core(module: "Authoring.Server") | DbDataKit.Serving.Abstractions.Tests | 0 | 4 | Pull request / shared-tests-test-ubuntu-latest, Pull request / shared-tests-test-windows-latest, Shared CI / shared-tests-test-ubuntu-latest, Shared CI / shared... | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47025044417) | Assert.Empty() Failure: Collection was not empty Collection: [DbDataKit.Authoring.Server: project: references DbDataKit.Connections.DuckDb (DbDataKit.Authoring.... |
| DbDataKit.Serving.Tests.ModuleReferenceRulesTests.A_module_project_reaches_data_only_through_the_serving_core(module: "Views") | DbDataKit.Serving.Abstractions.Tests | 0 | 4 | Pull request / shared-tests-test-ubuntu-latest, Pull request / shared-tests-test-windows-latest, Shared CI / shared-tests-test-ubuntu-latest, Shared CI / shared... | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47025044417) | Assert.Empty() Failure: Collection was not empty Collection: [DbDataKit.Views: project: references DbDataKit.Connections.DuckDb (DbDataKit.Views -> DbDataKit.Se... |
| DbDataKit.Serving.Tests.ModuleReferenceRulesTests.A_module_project_reaches_data_only_through_the_serving_core(module: "Views.Hosting") | DbDataKit.Serving.Abstractions.Tests | 0 | 4 | Pull request / shared-tests-test-ubuntu-latest, Pull request / shared-tests-test-windows-latest, Shared CI / shared-tests-test-ubuntu-latest, Shared CI / shared... | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47025044417) | Assert.Empty() Failure: Collection was not empty Collection: [DbDataKit.Views.Hosting: project: references DbDataKit.Connections.DuckDb (DbDataKit.Views.Hosting... |
| DbDataBuild.Tests.Conformance.FanInFanOutTemplateConformanceTests.Two_shop_systems_land_in_one_table_on_both_engines_and_the_report_built_on_both_agrees_with_th... | DbDataBuild.Tests.Conformance | 0 | 3 | Pull request / build-conformance-templates | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47051750294) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
| runner.spec.ts:38 › the console pairs with a runner, runs, pauses and resumes a task, shows a gone instance, and stages and activates a package version with a l... | DbDataKit.Server.Web.Tests | 0 | 2 | Pull request / kit-playwright | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47002100253) | Error: expect(locator).toContainText(expected) failed Locator: locator('[data-testid="runner-task"][data-task="sample/dev/tally"]').getByTestId('runner-task-las... |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.A_refresh_then_its_checks_a_failing_not_null_is_a_fail_with_sample_keys_and_a_block_and_fixing_the_data_clea... | DbDataBuild.Tests.Conformance | 1 | 0 | Pull request / build-conformance-apply | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47009576186) | refresh with checks failed (1): { "schema": "dbdatabuild.output/1", "command": "connection", "tool_version": "0.4.0", "exit_code": 1, "ok": false, "data": {}, "... |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.Status_and_monitor_warn_when_a_plan_is_overdue_or_slow_and_name_the_slowest_load(name: "sqlserver") | DbDataBuild.Tests.Conformance | 0 | 1 | Promotion / build-conformance-full | [2026-12-02](https://github.com/DbDataSync/DbDataKit/actions/runs/46807325677) | Assert.Contains() Failure: Sub-string not found String: "dbdatabuild connection monitor \| effect"··· Not found: "SLOW: the last run of plan e took" |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.Two_refreshes_at_once_lock_per_load_and_on_busy_decides_what_the_second_does_and_a_deploy_is_kept_out(name: ... | DbDataBuild.Tests.Conformance | 0 | 1 | Promotion / build-conformance-full | [2026-12-02](https://github.com/DbDataSync/DbDataKit/actions/runs/46807325677) | Assert.Equal() Failure: Collections differ ↓ (pos 0) Expected: ["3"] Actual: ["4"] ↑ (pos 0) |
| DbDataBuild.Tests.Conformance.ApplyConformanceTests.Two_refreshes_with_parallel_at_once_lock_per_load_on_their_own_sessions(name: "sqlserver") | DbDataBuild.Tests.Conformance | 0 | 1 | Promotion / build-conformance-full | [2026-12-02](https://github.com/DbDataSync/DbDataKit/actions/runs/46807325677) | Assert.Equal() Failure: Values differ Expected: 3 Actual: 1 |
| DbDataBuild.Tests.Conformance.TemplateConformanceTests.A_template_builds_on_the_engine_and_every_mart_matches_duckdb(name: "sqlserver", template: "chinook") | DbDataBuild.Tests.Conformance | 0 | 1 | Pull request / build-conformance-templates | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47051750294) | Microsoft.Data.SqlClient.SqlException : A connection was successfully established with the server, but then an error occurred during the pre-login handshake. (p... |
| DbDataGateway.Tests.Config.ManagementTests.A_catalog_with_a_cache_section_is_published_in_format_2_and_refused_while_a_live_instance_reads_only_format_1 | DbDataGateway.Tests | 0 | 1 | Pull request / gateway-windows | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47058617630) | DbDataKit.Web.Trust.IncompatibleServerException : 127.0.0.1:62943 did not report a management API version, so it is not a server this console can manage. |
| DbDataGateway.Tests.Config.ViewsModuleTests.A_gateway_with_no_delivery_channels_enqueues_by_the_kind_the_console_stored_and_sends_nothing_itself | DbDataGateway.Tests | 1 | 0 | Pull request / gateway-windows | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47053153883) | Assert.Equal() Failure: Strings differ Expected: "sent" Actual: null |
| DbDataGateway.Tests.Config.ViewsModuleTests.Two_people_of_the_home_open_the_published_dashboard_and_the_one_without_the_data_sources_group_is_refused_in_words | DbDataGateway.Tests | 1 | 0 | DbDataGateway CI / gateway-windows | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47165456213) | Assert.Contains() Failure: Sub-string not found String: "The widget took longer than 30 seconds and was sto"··· Not found: "analysts" |
| DbDataGateway.Tests.Flight.HandshakeRaceTests.Many_handshakes_never_fail_with_cancelled | DbDataGateway.Tests | 0 | 1 | Pull request / gateway-windows | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47050376676) | Grpc.Core.RpcException : Status(StatusCode="Unknown", Detail="Bad gRPC response. HTTP status code: 409") |
| DbDataKit.Agents.Tests.AgentPublishingTests.A_promotion_with_the_model_slot_unbound_is_refused_naming_it_and_a_binding_lets_it_through(engine: "Postgres") | DbDataKit.Agents.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47060680138) | Npgsql.PostgresException : 57P01: terminating connection due to administrator command |
| DbDataKit.Agents.Tests.AgentPublishingTests.A_runner_target_takes_agents_and_skills_and_refuses_the_policy_and_a_newer_format_is_refused(engine: "Postgres") | DbDataKit.Agents.Tests | 0 | 1 | Pull request / shared-tests-test-ubuntu-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47060680138) | Npgsql.NpgsqlException : Failed to connect to 127.0.0.1:15432 ---- System.Net.Sockets.SocketException : Connection refused |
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
| DbDataKit.Secrets.Windows.Tests.DpapiKeyProtectorTests.A_key_protected_for_the_machine_round_trips_through_a_key_ring | DbDataKit.Secrets.Windows.Tests | 1 | 0 | Pull request / shared-tests-test-windows-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47050376676) | DbDataKit.Secrets.Store.KeyPermissionException : The secret key directory 'C:\Users\runneradmin\AppData\Local\Temp\dbdata-secrets-40qrqsg2.vou\keys' has an acce... |
| DbDataKit.Server.Servers.Tests.SyncOnRunnerLoadsTests.A_bulk_load_of_twenty_segments_whose_drain_process_is_killed_after_the_twelfth_is_finished_by_the_next_dra... | DbDataKit.Server.Servers.Tests | 1 | 0 | Pull request / kit-servers | [2026-12-02](https://github.com/DbDataSync/DbDataKit/actions/runs/46961189958) | Waited 120 s for the batch of 20 segments to be completed on the runner. 0.8 s: databases 9.1 s: runtime package installed 9.1 s: connections and replications w... |
| DbDataKit.Server.Tests.AgentAdministersIdentityHomeTests.An_agent_administers_the_identity_home_as_the_person_and_each_change_waits_for_them | DbDataKit.Server.Tests | 0 | 1 | Pull request / kit-test-windows-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47058617630) | System.UnauthorizedAccessException : Access to the path 'b9388252c6effcc40c0469bb2be3de3968ca2a' is denied. |
| DbDataKit.Server.Tests.ConsoleConfigRepositoryTests.Reverting_a_commit_restores_the_file | DbDataKit.Server.Tests | 0 | 1 | Pull request / kit-test-windows-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47058617630) | Assert.Equal() Failure: Strings differ ↓ (pos 13) Expected: "connection: 2\nname: crm\nhost: a\n" Actual: "connection: 2\r\nname: crm\r\nhost: a\r\n" ↑ (pos 13) |
| DbDataKit.Server.Tests.ConsoleDeployTests.A_package_with_no_preflight_is_served_in_prod_as_before_and_the_deploy_says_nothing_was_checked | DbDataKit.Server.Tests | 0 | 1 | Pull request / kit-test-windows-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47159076675) | DbDataKit.Web.Trust.PairingFailedException : 127.0.0.1:57054 could not be reached for pairing (TaskCanceledException). ---- System.Threading.Tasks.TaskCanceledE... |
| DbDataKit.Server.Tests.ConsoleFederationTests.One_person_signs_in_to_two_consoles_and_is_the_same_user_in_both_servers_audit | DbDataKit.Server.Tests | 1 | 0 | Pull request / kit-test-windows-latest | [2026-12-02](https://github.com/DbDataSync/DbDataKit/actions/runs/46947360734) | Assert.NotNull() Failure: Value is null |
| DbDataKit.Server.Tests.ConsoleRunnerTests.A_call_that_is_not_a_row_of_the_table_is_refused_for_an_administrator_as_a_console_is_not_their_client(method: "POST",... | DbDataKit.Server.Tests | 0 | 1 | Pull request / kit-test-windows-latest | [2026-12-02](https://github.com/DbDataSync/DbDataKit/actions/runs/46963996778) | DbDataKit.Web.Trust.IncompatibleServerException : The service is draining for a restart or update, so changes are paused. |
| DbDataKit.Serving.FlightSql.Tests.ServerTests.A_client_may_ask_for_a_compression_and_the_rows_are_the_same(compression: "zstd") | DbDataKit.Serving.FlightSql.Tests | 0 | 1 | Pull request / shared-tests-test-windows-latest | [2026-12-02](https://github.com/DbDataSync/DbDataKit/actions/runs/46965181496) | Grpc.Core.RpcException : Status(StatusCode="Cancelled", Detail="Call canceled by the client.", DebugException="System.OperationCanceledException: The operation ... |
| DbDataKit.Views.Export.Tests.ExporterTests.The_layouts_paper_is_the_pdfs_page_size | DbDataKit.Views.Export.Tests | 0 | 1 | Pull request / shared-views-export-windows-latest | [2026-12-03](https://github.com/DbDataSync/DbDataKit/actions/runs/47060680138) | DbDataKit.Views.Export.ExportException : the export was cancelled. ---- System.OperationCanceledException : The operation was canceled. |
| DbDataKit.Views.Tests.WidgetSchemaTests.Every_bad_widget_map_the_schema_can_express_is_invalid_under_it_and_the_others_are_valid_so_the_cases_say_so_honestly | DbDataKit.Views.Tests | 1 | 0 | Shared CI / shared-tests-test-ubuntu-latest | [2026-12-02](https://github.com/DbDataSync/DbDataKit/actions/runs/46947008412) | widgets/bad/image-by-url.json is valid under the schema; the case says schema: true |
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
