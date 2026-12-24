using System.Reflection;
using DbDataKit.Jobs;

namespace DbDataKit.Runner.EngineHost;

/// <summary>What the program of a runtime package runs: its job assemblies, the job for task names no class declares, and the options of a run.</summary>
public sealed class EngineRuntimeOptions
{
    /// <summary>The program's name, as the runtime package's manifest starts it; it starts each line the program writes to standard error.</summary>
    public required string Program { get; init; }

    /// <summary>The assemblies whose job classes (<c>[RunnerTask("name")]</c>) the program runs. They are the program's own, loaded in the default load context.</summary>
    public required IReadOnlyList<Assembly> Jobs { get; init; }

    /// <summary>
    /// The job for a task whose name no class declares, or null to refuse such a task. A definition package names some tasks after what they run rather than after a job: Build's one task per refresh plan
    /// (<c>connection-plan</c>) and Sync's one task per replication.
    /// </summary>
    public Type? AnyOtherTask { get; init; }

    /// <summary>The options of every run; <see cref="RemoteRunOptions.AnyTaskName"/> is set for <see cref="AnyOtherTask"/>.</summary>
    public RemoteRunOptions Run { get; init; } = new();

    /// <summary>Called after the end message was sent, with the result.</summary>
    public Action<RunResult>? Ended { get; init; }
}

/// <summary>
/// The program of a runtime package (Build, Sync, the Store): a task host for the engine's own job classes. The runner starts it as it starts its own task host, with the endpoint, the run token and the task in the
/// environment and no argument, and it runs the job class that declares the task. Unlike the Runner's task host it loads no package assembly into a load context of its own: the engine's jobs are loaded with the
/// program, so the database client libraries an engine binds are the ones its jobs use.
/// Design: DbDataRunner/README.md#how-the-engines-run-on-a-runner
/// </summary>
public static class EngineRuntime
{
    /// <summary>Runs one task; the exit code is one of <see cref="TaskHostExitCodes"/>.</summary>
    public static Task<int> RunAsync(string[] args, EngineRuntimeOptions options)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(options);
        if (args.Length > 0)
        {
            Console.Error.WriteLine($"{options.Program}: a runner starts this program with no arguments, and the task's inputs come from its manifest; got '{string.Join(' ', args)}'.");
            return Task.FromResult(TaskHostExitCodes.BadEnvironment);
        }

        var jobs = options.Jobs.SelectMany(TaskJobs.Of).ToList();
        return TaskHostRun.RunAsync(options.Program, task => JobFor(options, jobs, task), options.Ended);
    }

    /// <summary>The job for <paramref name="task"/>: the class that declares it, or <see cref="EngineRuntimeOptions.AnyOtherTask"/>.</summary>
    public static TaskHostJob JobFor(EngineRuntimeOptions options, IReadOnlyList<Type> jobs, string task)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (TaskJobs.Find(jobs, task, options.Program) is { } job) return new TaskHostJob(job, options.Run);
        if (options.AnyOtherTask is { } any) return new TaskHostJob(any, options.Run with { AnyTaskName = true });
        throw new InvalidOperationException($"{options.Program} has no job class with [RunnerTask(\"{task}\")]; its tasks are {string.Join(", ", jobs.Select(JobRunner.TaskNameOf).Order(StringComparer.Ordinal))}.");
    }
}
