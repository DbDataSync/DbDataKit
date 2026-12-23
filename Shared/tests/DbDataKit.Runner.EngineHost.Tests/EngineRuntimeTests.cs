using DbDataKit.Jobs;
using DbDataKit.Runner.Protocol;

namespace DbDataKit.Runner.EngineHost.Tests;

/// <summary>
/// The program of a runtime package: it runs the job class that declares the task the runner names, a task no class declares runs the engine's job for any other task (or is refused when the engine has none), and a
/// program started with arguments or without a runner refuses to run with the exit code that says so.
/// </summary>
public sealed class EngineRuntimeTests
{
    private static EngineRuntimeOptions Options(Type? anyOther = null) => new()
    {
        Program = "test-runtime",
        Jobs = [typeof(EngineRuntimeTests).Assembly],
        AnyOtherTask = anyOther,
        Run = new RemoteRunOptions { Client = "Test" },
    };

    /// <summary>The job classes of this assembly but the one that declares a task twice.</summary>
    private static IReadOnlyList<Type> Jobs => [.. TaskJobs.Of(typeof(EngineRuntimeTests).Assembly).Where(t => t != typeof(SecondDeployJob))];

    [Fact]
    public void The_job_classes_of_an_assembly_are_the_concrete_ones_that_declare_a_task()
    {
        var all = TaskJobs.Of(typeof(EngineRuntimeTests).Assembly);

        Assert.Contains(typeof(DeployJob), all);
        Assert.Contains(typeof(DrainJob), all);
        Assert.DoesNotContain(typeof(UndeclaredJob), all);
        Assert.DoesNotContain(typeof(AbstractJob), all);
    }

    [Fact]
    public void A_task_runs_the_class_that_declares_it_with_the_runs_options()
    {
        var job = EngineRuntime.JobFor(Options(typeof(DrainJob)), Jobs, "deploy");

        Assert.Equal(typeof(DeployJob), job.Job);
        Assert.False(job.Options.AnyTaskName);
        Assert.Equal("Test", job.Options.Client);
    }

    [Fact]
    public void A_task_no_class_declares_runs_the_engines_job_for_any_other_task()
    {
        var job = EngineRuntime.JobFor(Options(typeof(DrainJob)), Jobs, "orders-to-warehouse");

        Assert.Equal(typeof(DrainJob), job.Job);
        Assert.True(job.Options.AnyTaskName);
    }

    [Fact]
    public void A_task_no_class_declares_is_refused_naming_the_tasks_when_the_engine_has_no_job_for_any_other()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => EngineRuntime.JobFor(Options(), Jobs, "orders-to-warehouse"));

        Assert.Contains("test-runtime has no job class with [RunnerTask(\"orders-to-warehouse\")]", ex.Message, StringComparison.Ordinal);
        Assert.Contains("deploy", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_classes_that_declare_one_task_are_refused_naming_both()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => TaskJobs.Find([typeof(DeployJob), typeof(SecondDeployJob)], "deploy", "test-runtime"));

        Assert.Contains(nameof(DeployJob), ex.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(SecondDeployJob), ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_program_started_with_arguments_refuses_to_run()
    {
        Assert.Equal(TaskHostExitCodes.BadEnvironment, await EngineRuntime.RunAsync(["--runner-task"], Options(typeof(DrainJob))));
    }

    [Fact]
    public async Task A_program_started_without_a_runner_in_its_environment_refuses_to_run()
    {
        Assert.SkipWhen(Environment.GetEnvironmentVariable(RunnerProtocolNames.EndpointVariable) is not null, "this process was started by a runner");

        Assert.Equal(TaskHostExitCodes.BadEnvironment, await EngineRuntime.RunAsync([], Options(typeof(DrainJob))));
    }
}

[RunnerTask("deploy")]
public sealed class DeployJob : RunnerJob<NoInput, NoProgress, NoSlots>
{
    protected override Task RunAsync(CancellationToken ct) => Task.CompletedTask;
}

[RunnerTask("deploy")]
public sealed class SecondDeployJob : RunnerJob<NoInput, NoProgress, NoSlots>
{
    protected override Task RunAsync(CancellationToken ct) => Task.CompletedTask;
}

[RunnerTask("drain")]
public sealed class DrainJob : RunnerJob<NoInput, NoProgress, NoSlots>
{
    protected override Task RunAsync(CancellationToken ct) => Task.CompletedTask;
}

public sealed class UndeclaredJob : RunnerJob<NoInput, NoProgress, NoSlots>
{
    protected override Task RunAsync(CancellationToken ct) => Task.CompletedTask;
}

[RunnerTask("abstract")]
public abstract class AbstractJob : RunnerJob<NoInput, NoProgress, NoSlots>;
