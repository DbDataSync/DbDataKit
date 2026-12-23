using DbDataKit.Build.Commands.Runner;
using DbDataKit.Jobs;
using DbDataKit.Runner.EngineHost;

namespace DbDataKit.Build.Runner;

/// <summary>
/// What the program of Build's runtime package runs. A published Build project has one task per refresh plan, named <c>connection-plan</c> after what it runs, and every one of them runs <see cref="RefreshJob"/>; the other
/// tasks (the operations, the views, the preflight, the quality check, the catch-up) are named by their job classes and have no hyphen, so no plan is taken for one.
/// Design: DbDataRunner/README.md#how-the-engines-run-on-a-runner
/// </summary>
public static class BuildRuntime
{
    /// <summary>The program's name, the same as the runtime package's.</summary>
    public const string Program = RunnerProject.RuntimeName;

    public static EngineRuntimeOptions Options { get; } = new()
    {
        Program = Program,
        Jobs = [typeof(RefreshJob).Assembly],
        AnyOtherTask = typeof(RefreshJob),
        Run = new RemoteRunOptions { Client = "DbDataBuild" },
    };
}
