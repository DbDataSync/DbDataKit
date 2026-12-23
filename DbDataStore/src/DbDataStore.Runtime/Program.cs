using DbDataStore.Runtime;

// The program of the Store's runtime package: a runner starts it with no arguments and the task in the environment.
// Design: DbDataRunner/README.md#how-the-engines-run-on-a-runner
return await StoreRuntime.RunAsync(args).ConfigureAwait(false);
