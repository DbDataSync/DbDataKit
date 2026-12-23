using DbDataKit.DataModel.Runner;
using DbDataKit.Jobs;
using DbDataKit.Runner.EngineHost;

namespace DbDataStore.Runtime;

/// <summary>
/// What the program of the Store's runtime package (<c>dbdatastore-runtime</c>) runs when a runner starts it: the tasks of a model's definition package, <c>deploy</c> (<see cref="ModelDeployJob"/>), <c>contract</c>
/// (<see cref="ModelContractJob"/>) and <c>preflight</c> (<see cref="ModelPreflightJob"/>), each the job class that declares it. The storage slot is opened with this program's drivers (<see cref="StoreGrantConnections"/>), and a
/// deploy loads the model's seeds with this program's loader (<see cref="StoreSeeds"/>), which runs them in DuckDB.
/// Design: DbDataRunner/README.md#how-the-engines-run-on-a-runner
/// </summary>
public static class StoreRuntime
{
    /// <summary>The program's name, the same as the runtime package's.</summary>
    public const string Program = ModelDeployPackage.RuntimeName;

    public static EngineRuntimeOptions Options { get; } = new()
    {
        Program = Program,
        Jobs = [typeof(ModelDeployJob).Assembly],
        Run = new RemoteRunOptions { Client = "DbDataStore", SlotFactory = StoreGrantConnections.SlotFactory },
    };

    /// <summary>Runs the task the runner names, with the seed loader of this program in place.</summary>
    public static Task<int> RunAsync(string[] args)
    {
        ModelSeeds.Loader = new StoreSeeds();
        return EngineRuntime.RunAsync(args, Options);
    }
}
