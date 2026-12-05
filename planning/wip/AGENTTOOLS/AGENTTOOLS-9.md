# AGENTTOOLS-9: the rest of the Runner's and the Gateway's operations (drafting worker's handover)

Branch `backup/draft-agenttools-2`. Finished on this branch, with tests, goldens, docs and the subject's "What exists today": the Runner's slot
bindings (`binding set|remove`), publishing settings (`setting show|set`) and posture choices (`posture list|choose|revoke`), and the Gateway's
`data-source test`. The row says what is left.

## Left, by part

- **Tests the row asks for**: `binding set` has no test of its own yet (a package with a slot; `RunnerOperationsTests`), and the row's MCP test
  (through the console's `/mcp`: publish an app and a semantic model to a Gateway, bind a package's slot on a Runner, each waiting in the inbox),
  which needs the Gateway's app and semantic-model operations first.
- **The Runner**: labels (`RunnerGroupApi.MapLabels`, `GET|PUT instances/{id}/labels`: the PUT's validation moves into a method the route and a
  `label set` operation share, as `ChoosePosture` does) and lineage (`RunnerLineageApi`).
- **The Gateway**: apps, views, semantic models, access (`access explain`, the mask key), lineage, a data source's schema and adopt.
- **Then**: the screens and command lines on the operations, the role checks inside `RunnerPublishApi`'s shared caller and `GatewayDataSources`
  removed, and `RunnerOperationCallers` / `GatewayDataSourceCall` replaced by direct calls.

## Note for the finisher

The Gateway's `ManagementTests` start many hosts that each watch the configuration folder; on a machine shared with other builds they fail at
`GatewayConfigDirectoryProvider.Watch()` when the user's inotify instances (128) run out. Run one test alone, or with
`DOTNET_USE_POLLING_FILE_WATCHER=1`.
