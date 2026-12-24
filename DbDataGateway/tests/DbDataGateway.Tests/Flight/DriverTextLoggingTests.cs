using DbDataGateway.Client;
using DbDataGateway.Server.Auth;
using DbDataGateway.Server.Hosting;
using DbDataGateway.Tests.Support;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Logging;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataGateway.Tests.Flight;

/// <summary>
/// The driver's own error text never reaches a client or the log: the client is told the failure's kind, code and id, the log line names the same,
/// and the driver's text is in the failure's detail, which an administrator reads by the id.
/// </summary>
public class DriverTextLoggingTests
{
    private static async Task<(string ClientDetail, IReadOnlyList<CapturedLine> Log, DbDataKit.Failures.IFailureDetails Details)> RunAsync()
    {
        string dir = Path.Combine(Path.GetTempPath(), "dbgateway-logs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var logs = new CaptureLoggerProvider();
        var settings = new Dictionary<string, string?>
        {
            ["Gateway:FlightSql:Listen"] = "http://127.0.0.1:0",
            ["Gateway:Tls:Mode"] = "None",
            ["Gateway:Management:Enabled"] = "false",   // the management API is https only and on by default (plan 33 D15); not the subject here
            ["Gateway:DataDirectory"] = dir,
            ["Gateway:Compression:Mode"] = "None",
            ["Gateway:DataSources:duck:Provider"] = EngineNames.DuckDb,
            ["Gateway:DataSources:duck:ConnectionString"] = "Data Source=:memory:",
            ["Gateway:DataSources:duck:Classifier"] = "off",
        };
        HomeSeed.Open(settings, ["duck"]);
        await using var app = TestGateway.Build([], b =>
        {
            b.Configuration.AddInMemoryCollection(settings);
            b.Logging.SetMinimumLevel(LogLevel.Trace);
            b.Logging.AddProvider(logs);
        });
        await app.StartAsync();
        var aliceToken = HomeSeed.ServiceAccount(app.Services.GetRequiredService<DbDataKit.State.StateDatabase>(), "alice");
        string address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().Replace("0.0.0.0", "127.0.0.1");

        using var client = new GatewayFlightClient(address);
        await client.AuthenticateAsync("alice", aliceToken);
        var ex = await Rpc.ExpectAsync(async () => await client.QueryAsync("SELECT * FROM salaries_of_the_board", new QueryOptions { DataSource = "duck" }));
        try { Directory.Delete(dir, true); } catch (IOException) { }
        return (ex.Status.Detail, logs.Lines, app.Services.GetRequiredService<DbDataKit.Failures.IFailureDetails>());
    }

    [Fact]
    public async Task Driver_text_goes_to_the_failure_detail_not_to_the_client_or_the_log()
    {
        var (told, log, details) = await RunAsync();

        Assert.DoesNotContain("salaries_of_the_board", told);
        var id = System.Text.RegularExpressions.Regex.Match(told, @"\(failure ([0-9a-f]{32})\)").Groups[1].Value;
        Assert.NotEmpty(id);
        var line = Assert.Single(log, l => l.Text.Contains("Data source duck failed"));
        Assert.Contains("Syntax Catalog-Error", line.Text);
        Assert.Contains(id, line.Text);
        Assert.DoesNotContain("salaries_of_the_board", line.Text);
        Assert.Contains("salaries_of_the_board", details.Find(id)!.EngineMessage ?? string.Join("\n", details.Find(id)!.Exceptions.Select(e => e.Message)));
    }
}
