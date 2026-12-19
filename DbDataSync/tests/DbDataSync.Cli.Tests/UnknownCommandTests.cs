using System.Diagnostics;

namespace DbDataSync.Cli.Tests;

/// <summary><c>dbdatasync</c> answers a noun it does not have, <c>server</c> among them, as any unknown command, and refuses the removed <c>ui mcp</c> with what to do instead.</summary>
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
    public void Ui_mcp_is_refused_with_the_way_to_connect_an_agent_to_the_gateways_mcp_endpoint()
    {
        var removed = Run("ui", "mcp");

        Assert.Equal(2, removed.Exit);
        Assert.Contains("'ui mcp' was removed", removed.Error);
        Assert.Contains("https://<gateway>/mcp", removed.Error);
        Assert.Contains("registered MCP client", removed.Error);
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
