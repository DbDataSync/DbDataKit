using DbDataKit.Runner.EngineHost;
using DbDataSync.TaskRunner.Runner;

// The program of Sync's runtime package: a runner starts it with no arguments and the task in the environment; the Runner is Sync's only scheduler.
// Design: DbDataRunner/README.md#how-the-engines-run-on-a-runner
return await EngineRuntime.RunAsync(args, SyncRuntime.Options).ConfigureAwait(false);
