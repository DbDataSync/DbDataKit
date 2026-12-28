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
/// The driver's own error text never reaches a client: the client is told the failure's kind, code and id. The Gateway's log holds the whole
/// failure like every service's: one entry with the id, the kind and the code, and the exception with the driver's text. The detail an administrator
/// reads by the id holds the driver's text too. And the Gateway writes the same entry as every other service for the same failure.
/// </summary>
public class DriverTextLoggingTests
{
    private static async Task<(string ClientDetail, IReadOnlyList<CapturedLine> Log, DbDataKit.Failures.FailureDetail? Detail)> RunAsync()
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
            // the capture has a rule of its own: the service's levels decide only for the providers that have none
            b.Logging.AddFilter<CaptureLoggerProvider>(null, LogLevel.Trace);
            b.Logging.AddProvider(logs);
        });
        await app.StartAsync();
        var aliceToken = HomeSeed.ServiceAccount(app.Services.GetRequiredService<DbDataKit.State.StateDatabase>(), "alice");
        string address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().Replace("0.0.0.0", "127.0.0.1");

        using var client = new GatewayFlightClient(address);
        await client.AuthenticateAsync("alice", aliceToken);
        var ex = await Rpc.ExpectAsync(async () => await client.QueryAsync("SELECT * FROM salaries_of_the_board", new QueryOptions { DataSource = "duck" }));
        // the detail is read from the Gateway's log while it runs: the log closes with the Gateway
        var id = System.Text.RegularExpressions.Regex.Match(ex.Status.Detail, @"\(failure ([0-9a-f]{32})\)").Groups[1].Value;
        var detail = app.Services.GetRequiredService<DbDataKit.Failures.IFailureDetails>().Find(id);
        await app.StopAsync();
        await app.DisposeAsync();
        try { Directory.Delete(dir, true); } catch (IOException) { }
        return (ex.Status.Detail, logs.Lines, detail);
    }

    [Fact]
    public async Task Driver_text_goes_to_the_log_and_the_failure_detail_and_never_to_the_client()
    {
        var (told, log, detail) = await RunAsync();

        Assert.DoesNotContain("salaries_of_the_board", told);
        var id = System.Text.RegularExpressions.Regex.Match(told, @"\(failure ([0-9a-f]{32})\)").Groups[1].Value;
        Assert.NotEmpty(id);
        var entry = Assert.Single(log, l => l.Text.StartsWith($"the data source 'duck' failed (failure {id})", StringComparison.Ordinal));
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Contains("salaries_of_the_board", entry.Text);
        Assert.NotNull(detail);
        Assert.Equal(id, detail.Id);
        Assert.Contains("salaries_of_the_board", detail.EngineMessage ?? string.Join("\n", detail.Exceptions.Select(e => e.Message)));
    }

    [Fact]
    public async Task The_gateway_writes_the_same_failure_entry_as_every_service()
    {
        string dir = Path.Combine(Path.GetTempPath(), "dbgateway-logs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var settings = new Dictionary<string, string?>
        {
            ["Gateway:FlightSql:Listen"] = "http://127.0.0.1:0",
            ["Gateway:Tls:Mode"] = "None",
            ["Gateway:Management:Enabled"] = "false",
            ["Gateway:DataDirectory"] = dir,
        };
        await using var app = TestGateway.Build([], b => b.Configuration.AddInMemoryCollection(settings));

        var (detail, entry) = DbDataKit.Testing.Suite.SameFailure.Write(app.Services);

        Assert.Equal(DbDataKit.Testing.Suite.SameFailure.Expected, entry);
        Assert.Equal(detail.Id, app.Services.GetRequiredService<DbDataKit.Failures.IFailureDetails>().Find(detail.Id)?.Id);
        try { Directory.Delete(dir, true); } catch (IOException) { }
    }
}
