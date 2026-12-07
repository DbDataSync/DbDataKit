using System.Net;
using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Web.Trust;
using DbDataGateway.Server.Hosting;

namespace DbDataGateway.Tests.Config;

public sealed partial class ManagementTests
{
    private string ConnectionPath(string name) => Path.Combine(ConfigDirectory, "connections", name + ".yaml");

    [Fact]
    public async Task The_clients_call_lists_the_server_clients_by_id_and_name_for_an_administrator_only()
    {
        await StartAsync();
        var admin = await PairAsync();   // a console: not offered as a taker
        await PairPublisherAsync(build1);

        var listed = await CallAsync(admin, HttpMethod.Get, "/api/v1/clients", ServerRole.Admin);
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        var text = await listed.Content.ReadAsStringAsync();
        var clients = JsonNode.Parse(text)!["clients"]!.AsArray();
        Assert.Equal("build-1", (string)clients.Single()!["id"]!);
        Assert.Equal("build-1", (string)clients.Single()!["name"]!);
        Assert.DoesNotContain("key", text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(HttpStatusCode.Forbidden, (await CallAsync(admin, HttpMethod.Get, "/api/v1/clients", ServerRole.Viewer)).StatusCode);
    }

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
