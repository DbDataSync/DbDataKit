using DbDataKit.Cli;
using DbDataStore.Server;

namespace DbDataStore.Tests;

/// <summary><c>dbdatastore</c> without <c>--runner</c>: what it says it is, and a noun it does not have answered as any unknown command.</summary>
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
    public async Task Without_arguments_it_says_it_is_a_runner_runtime_and_a_command_line_on_a_folder()
    {
        var (exit, text, _) = await Run();
        Assert.Equal(CliExit.Usage, exit);
        Assert.Contains("dbdatastore --runner", text);
        Assert.Contains("Workspace", text);
        Assert.Contains("model", text);
        Assert.DoesNotContain("deleted", text);

        var (help, output, _) = await Run("--help");
        Assert.Equal(CliExit.Ok, help);
        Assert.Contains("runtime", output);
    }

    [Fact]
    public async Task The_runtime_refuses_arguments_beyond_its_flag()
    {
        Assert.Equal(2, await StoreRunnerEntry.RunAsync(["deploy"]));
    }
}
