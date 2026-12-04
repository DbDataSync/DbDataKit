using System.Net;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Hosting;
using DbDataGateway.Tests.Support;
using DbDataKit.Hosting.Startup;

namespace DbDataGateway.Tests.Config;

/// <summary>
/// The PostgreSQL wire listener is reserved: <c>pgwire</c> is a module entry with a listener of its own (<c>pgwire.listen</c>) that takes a free value of the Gateway's block like the others,
/// never a fixed port (5432 included), and a Gateway that lists it refuses to start, naming the setting and that the protocol is not built.
/// </summary>
[Collection(ProcessStateCollection.Name)]
public sealed class PgwireModuleTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("dbgateway-pgwire-").FullName;

    public void Dispose() => TempTree.Delete(_dir);

    [Fact]
    public void A_Gateway_with_pgwire_enabled_refuses_to_start_naming_the_setting_and_that_the_protocol_is_not_built()
    {
        Directory.CreateDirectory(GatewayConfigFile.DirectoryIn(_dir));
        File.WriteAllText(GatewayConfigFile.PathIn(_dir), "modules: [flightsql, pgwire]\n");
        var error = Assert.Throws<GatewayConfigException>(() => GatewayHost.Build([$"--Gateway:DataDirectory={_dir}"]));
        Assert.Contains("`pgwire`", error.Message);
        Assert.Contains("modules", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("not built", error.Message);
        Assert.DoesNotContain("is not a module of this server", error.Message);
        // the message itself names no folder; the location before it is the binder's, the same for every setting
        Assert.Contains(error.Diagnostics, d => d.KeyPath == "Modules" && !d.Message.Contains(_dir, StringComparison.Ordinal) && !(d.Fix ?? "").Contains(_dir, StringComparison.Ordinal));
    }

    [Fact]
    public void The_pgwire_listener_has_no_fixed_port()
    {
        Assert.Empty(new GatewayOptions().Pgwire.Listen);
    }

    [Fact]
    public void Its_listener_takes_a_free_value_of_the_block_like_the_others_and_never_5432()
    {
        var options = new GatewayOptions { Modules = [GatewayModules.FlightSql, GatewayModules.Pgwire] };
        var choice = GatewayListeners.Choose(options, [], (_, _) => true);
        Assert.Null(choice.Failure);
        var pgwire = Assert.Single(choice.Chosen, c => c.FilePath == "pgwire.listen");
        Assert.Equal("Gateway:Pgwire:Listen", pgwire.ConfigKey);
        var block = SuiteServices.Gateway.Ports;
        Assert.InRange(pgwire.Url.Port, block.Start, block.End);
        Assert.NotEqual(5432, pgwire.Url.Port);
        Assert.Equal(choice.Chosen.Count, choice.Chosen.Select(c => c.Url.Port).Distinct().Count());
        Assert.Equal(IPAddress.Any.ToString(), pgwire.Url.Host);
    }
}
