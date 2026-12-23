using DbDataKit.Jobs;
using DbDataKit.Runner.Protocol;
using DbDataKit.Runner.EngineHost;
using DbDataKit.Sync.Packaging;

namespace DbDataSync.TaskRunner.Runner;

/// <summary>
/// What the program of Sync's runtime package (<c>dbdatasync-runtime</c>) runs when a runner starts it: the job class that declares the task the runner names. A published replication set has one task per replication,
/// each named for its replication (<see cref="ReplicationSetPackage"/>), and every one runs <see cref="DrainJob"/>; the set's manual tasks (<c>provision</c>, <c>preflight</c>, <c>preview</c>, <c>try-strategy</c>,
/// <c>script-test</c>, <c>library-validate</c>, <c>discover</c>, <c>describe</c>) are named by their job classes.
/// Design: DbDataRunner/README.md#how-the-engines-run-on-a-runner
/// </summary>
public static class SyncRuntime
{
    /// <summary>The program's name, the same as the runtime package's.</summary>
    public const string Program = ReplicationSetPackage.RuntimeName;

    /// <summary>The line written after the run, so the runner's log says what crossed the socket.</summary>
    public const string TrafficPrefix = "runner socket traffic: ";

    public static EngineRuntimeOptions Options { get; } = new()
    {
        Program = Program,
        Jobs = [typeof(DrainJob).Assembly],
        AnyOtherTask = typeof(DrainJob),
        Run = new RemoteRunOptions { Client = "DbDataSync" },
        Ended = _ => Console.Out.WriteLine($"{TrafficPrefix}sent {RunnerSocketTraffic.BytesSent} bytes, received {RunnerSocketTraffic.BytesReceived} bytes."),
    };
}
