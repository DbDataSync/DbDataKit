# ERRORDETAILS-8 and ERRORDETAILS-9 (one branch)

Built: every catch the check listed passes the caught exception, except those in files a named task deletes (left in the baseline):
WorkerProcessHost.cs (CI-45), LineageCommand.cs (the Gateway's `lineage` verbs, CLI-5), StoreConnections.cs (DbDataStore.Server, CLI-6),
Sync TaskRunner's MappingPreview/SetCatalogJobs/StrategyTrial (CLI-4).

Choices: exception types got an optional `Exception? inner = null` last parameter; gRPC statuses carry the original as the debug exception
(never sent to the client). Doc: docs/error-handling.md.

Left: build and tests.
