using DbDataKit.Cli;
using DbDataGateway.Server.Hosting;

namespace DbDataGateway.Tests.Config;

public sealed partial class ManagementTests
{
    private string ConnectionPath(string name) => Path.Combine(ConfigDirectory, "connections", name + ".yaml");

    /// <summary>A data source is adopted through the management API (the console); the command line has no verb for it, nor for pairing the apps host with a Store.</summary>
    [Theory]
    [InlineData("datasource", "adopt", "erp", "build-1")]
    [InlineData("apps", "store-pair")]
    [InlineData("apps", "store-list")]
    [InlineData("apps", "store-remove")]
    public async Task Adopting_from_the_command_line_and_pairing_the_apps_host_with_a_store_are_unknown_commands(params string[] args)
    {
        var error = new StringWriter();
        TestGateway.WriteState(dataDirectory);   // the command reads the state the server uses
        var exit = await Cli.RunAsync([.. args, "--repo", dataDirectory], new CliContext(TextWriter.Null, error, TextReader.Null));

        Assert.Equal(CliExit.Usage, exit);
        Assert.Equal(args[0] == "apps"
            ? $"dbdatakit-gateway apps: '{args[1]}' is not a verb. Run 'dbdatakit-gateway apps help' for the list."
            : $"dbdatakit-gateway: '{args[0]}' is not a command. Run 'dbdatakit-gateway help' for the list.", error.ToString().Trim());
    }
}
