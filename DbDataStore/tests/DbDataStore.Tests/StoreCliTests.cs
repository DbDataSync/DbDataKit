using DbDataKit.Cli;
using DbDataKit.DataModel.Runner;
using DbDataKit.Runner.EngineHost;
using DbDataStore.Runtime;
using DbDataStore.Server;

namespace DbDataStore.Tests;

/// <summary><c>dbdatastore</c>: what it says it is, and a noun it does not have answered as any unknown command; and the runtime program, which takes no arguments.</summary>
public sealed class StoreCliTests
{
    private static async Task<(int Exit, string Output, string Error)> Run(params string[] args)
    {
        var (output, error) = (new StringWriter(), new StringWriter());
        var exit = await StoreCli.RunAsync(args, output, error);
        return (exit, output.ToString(), error.ToString());
    }

    [Theory]
    [InlineData("server", "run")]
    [InlineData("service", "install")]
    [InlineData("state", "show")]
    public async Task A_noun_the_program_does_not_have_is_not_a_command(string noun, string verb)
    {
        var (exit, _, error) = await Run(noun, verb, "--repo", "x");

        Assert.Equal(CliExit.Usage, exit);
        Assert.Contains("not a command", error);
        Assert.DoesNotContain("deleted", error);
    }

    [Fact]
    public async Task Without_arguments_it_says_it_is_a_command_line_on_a_folder_and_names_the_runtime_program()
    {
        var (exit, text, _) = await Run();
        Assert.Equal(CliExit.Usage, exit);
        Assert.Contains(StoreRuntime.Program, text);
        Assert.Contains("Workspace", text);
        Assert.Contains("model", text);
        Assert.DoesNotContain("deleted", text);

        var (help, output, _) = await Run("--help");
        Assert.Equal(CliExit.Ok, help);
        Assert.Contains("runtime", output);
    }

    [Theory]
    [InlineData(ModelDeployPackage.DeployTask, typeof(ModelDeployJob))]
    [InlineData(ModelDeployPackage.ContractTask, typeof(ModelContractJob))]
    [InlineData(DbDataKit.Runner.Preflight.TaskName, typeof(ModelPreflightJob))]
    public void The_runtime_program_runs_the_job_of_each_task_of_a_models_package(string task, Type job)
    {
        Assert.Equal(job, EngineRuntime.JobFor(StoreRuntime.Options, TaskJobs.Of(typeof(ModelDeployJob).Assembly), task).Job);
    }

    [Fact]
    public void The_runtime_program_refuses_a_task_a_models_package_does_not_have()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => EngineRuntime.JobFor(StoreRuntime.Options, TaskJobs.Of(typeof(ModelDeployJob).Assembly), "drain"));
        Assert.Contains("dbdatastore-runtime has no job class", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_runtime_program_refuses_arguments()
    {
        Assert.Equal(TaskHostExitCodes.BadEnvironment, await StoreRuntime.RunAsync(["deploy"]));
    }
}
