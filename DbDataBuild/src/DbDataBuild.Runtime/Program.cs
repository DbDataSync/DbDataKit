using DbDataKit.Build.Runner;
using DbDataKit.Runner.EngineHost;

// The program of Build's runtime package: a runner starts it with no arguments and the task in the environment.
// Design: DbDataRunner/README.md#how-the-engines-run-on-a-runner
return await EngineRuntime.RunAsync(args, BuildRuntime.Options).ConfigureAwait(false);
