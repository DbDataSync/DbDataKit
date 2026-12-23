using DbDataBuild.Cli;
using DbDataKit.Build.Commands;

namespace DbDataBuild.Tests.Unit;

/// <summary><c>dbdatabuild</c> is a command line on a project folder and the runtime a Runner starts: a noun it does not have is answered as any unknown command.</summary>
public sealed class UnknownCommandTests
{
    [Theory]
    [InlineData("server", "run")]
    [InlineData("service", "install")]
    [InlineData("semantic", "publish")]
    public void A_noun_or_verb_the_program_does_not_have_is_an_unknown_command(string noun, string verb)
    {
        var (output, error) = (new StringWriter(), new StringWriter());
        var exit = CliApp.Run([noun, verb], output, error, environment: _ => null);

        Assert.NotEqual(CliApp.ExitOk, exit);
        Assert.DoesNotContain("deleted", error.ToString() + output.ToString());
    }
}
