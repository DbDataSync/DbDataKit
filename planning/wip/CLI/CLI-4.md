# CLI-4 (work in progress)

Plan:
1. `DbDataKit.Runner.EngineHost`: the task host's run loop, exit codes and job lookup; `dbdatakit-taskhost` uses it. (built)
2. Build: jobs to `Shared/src/DbDataKit.Build.Runner` (moved); they call the command classes directly instead of CliApp's parser; the command classes they need move from `DbDataBuild.Cli` to `DbDataKit.Build.Commands`; program `dbdatabuild-runtime` (`DbDataBuild/src/DbDataBuild.Runtime`).
3. Sync: `DbDataSync.TaskRunner` is the program `dbdatasync-runtime`, no `--runner`.
4. Store: program `dbdatastore-runtime` (`DbDataStore/src/DbDataStore.Runtime`); `dbdatastore --runner` goes.
5. A runtime manifest that starts an old entry (`--runner-task`, `--runner`) is refused naming the new program.
6. Deploy guard: `IGatewayLineage` in `DbDataKit.Lineage`; Build.Commands leaves the `Clients` list. (built)
7. replication-set-tasks.yaml stays (the Workspace does not load Sync's engine); docs say why.
8. Scripts (runtime-manifest.sh, publish-runtime.sh), CI, docs, tests.

Choices: program names `<product>-runtime` match the runtime package names.
