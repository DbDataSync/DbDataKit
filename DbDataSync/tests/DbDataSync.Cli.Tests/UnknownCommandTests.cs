using System.Diagnostics;

namespace DbDataSync.Cli.Tests;

/// <summary><c>dbdatasync</c> answers a noun it does not have, <c>server</c> among them, as any unknown command.</summary>
public sealed class UnknownCommandTests
{
    [Fact]
    public async Task Server_run_is_an_unknown_command()
    {
        var program = Path.Combine(AppContext.BaseDirectory, "DbDataSync.Cli.dll");
        using var process = Process.Start(new ProcessStartInfo("dotnet", [program, "server", "run"]) { RedirectStandardError = true, RedirectStandardOutput = true })!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var said = error + await output;

        Assert.NotEqual(0, process.ExitCode);
        Assert.Contains("server", said);
        Assert.DoesNotContain("deleted", said);
    }

    [Fact]
    public void Ui_is_an_unknown_command()
    {
        var unknown = Run("ui", "mcp");

        Assert.Equal(2, unknown.Exit);
        Assert.Contains("'ui' is not a command", unknown.Error);
    }

    private static (int Exit, string Error) Run(params string[] args)
    {
        var program = Path.Combine(AppContext.BaseDirectory, "DbDataSync.Cli.dll");
        using var process = Process.Start(new ProcessStartInfo("dotnet", [program, .. args]) { RedirectStandardError = true, RedirectStandardOutput = true })!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, error + output.Result);
    }
}
