using System.Diagnostics;

namespace DbDataSync.Cli.Tests;

/// <summary><c>dbdatasync</c> answers a noun it does not have, <c>server</c> among them, as any unknown command.</summary>
public sealed class UnknownCommandTests
{
    [Fact]
    public void Server_run_is_an_unknown_command()
    {
        var program = Path.Combine(AppContext.BaseDirectory, "DbDataSync.Cli.dll");
        using var process = Process.Start(new ProcessStartInfo("dotnet", [program, "server", "run"]) { RedirectStandardError = true, RedirectStandardOutput = true })!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();

        Assert.NotEqual(0, process.ExitCode);
        Assert.Contains("server", error + output.Result);
        Assert.DoesNotContain("deleted", error + output.Result);
    }
}
