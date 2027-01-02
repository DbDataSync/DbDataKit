# RELEASES-24 (work in progress)

Built: `MappingCopyConformanceTests` (the four copy cases on replication mappings and the refresh case), with the harness `SyncReplication`, which runs a mapping in process with Sync's `RunExecutor` through `MappingRuns.Use`, as a Runner's refresh does.

Left: the template half, split off by the session; it waits on the owner's decision about where a whole-workspace template lives. The row is rewritten to say so.

Choice: the tests run Sync's engine in process, not on a Runner (the Runner path is RELEASES-23's test). Example: a refresh of `hourly` on `sqlserver` calls the mapping step, which queues a pass of `events` and waits for it, then loads `dst.summary`.
