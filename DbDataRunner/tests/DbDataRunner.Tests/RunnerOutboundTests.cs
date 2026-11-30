using System.Net;
using System.Text.Json.Nodes;
using DbDataKit.Hosting.Certificates;
using DbDataKit.Outbound;
using DbDataKit.Serving.Notify;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using DbDataRunner.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DbDataRunner.Tests;

/// <summary>
/// The Runner server's outbound list (the <c>outbound:</c> setting of <c>server.yaml</c>) on a real server: a run's data change reaches a Gateway whose address is listed, and the same Gateway at an address
/// that is not listed is refused before anything connects and written to the runner's audit with the destination and the operation. The list is read and changed on the management API.
/// </summary>
public sealed class RunnerOutboundTests : IAsyncDisposable
{
    private readonly string gatewayDirectory = Directory.CreateTempSubdirectory("dbdr-ob-gw-").FullName;
    private readonly List<string> received = [];
    private WebApplication? gateway;

    public async ValueTask DisposeAsync()
    {
        if (gateway is not null) await gateway.DisposeAsync();
        try { Directory.Delete(gatewayDirectory, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* temp */ }
    }

    /// <summary>A Gateway's cache route over HTTPS on this machine: it takes a data change and says it served it.</summary>
    private async Task<(int Port, string Fingerprint)> StartGatewayAsync()
    {
        var certificate = DirectoryCertificate.Load(gatewayDirectory);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0, l => l.UseHttps(certificate)));
        gateway = builder.Build();
        gateway.UseManagementApiVersion();
        gateway.MapPost("/api/v1/cache/changed", async (HttpContext context) =>
        {
            using var reader = new StreamReader(context.Request.Body);
            var body = await reader.ReadToEndAsync();
            lock (received) received.Add(body);
            return Results.Json(new { served = true });
        });
        await gateway.StartAsync();
        return (new Uri(gateway.Urls.First()).Port, PairingProof.CertificateFingerprint(certificate));
    }

    [Fact]
    public async Task A_listed_Gateway_is_told_and_the_same_Gateway_at_an_unlisted_address_is_refused_and_audited()
    {
        var (port, fingerprint) = await StartGatewayAsync();
        await using var h = new RunnerHarness(StateEngineIds.Sqlite);
        h.Settings = h.Settings with { Outbound = OutboundList.Parse([$"https://127.0.0.1:{port}"], "server.yaml") };
        var pairings = RunnerDataChanges.PairingsIn(h.Directory);
        pairings.Add(new GatewayPairing("listed", $"https://127.0.0.1:{port}", "gw", fingerprint, DateTimeOffset.UnixEpoch));
        pairings.Add(new GatewayPairing("unlisted", $"https://localhost:{port}", "gw", fingerprint, DateTimeOffset.UnixEpoch));
        h.Install(SamplePackage.Task("reports"));
        await h.StartAsync();

        var (queued, _) = await h.PostAsync("/api/v1/tasks/sample/dev/reports/run");
        Assert.Equal(HttpStatusCode.Accepted, queued);

        await h.WaitAsync(() => Task.FromResult(Snapshot().Count > 0 ? Snapshot() : null), "the listed Gateway to be told");
        var refused = await h.WaitAsync(() => Task.FromResult(h.Audit.Read(new AuditQuery(Verb: StateOutboundAudit.Verb, Limit: 20)).FirstOrDefault()), "the refusal to be audited");
        Assert.Equal(($"localhost:{port}", AuditEvent.Refused, "system", "dbdatarunner"), (refused.Entry.TargetId, refused.Entry.Outcome, refused.Entry.ActorKind, refused.Entry.ActorId));
        Assert.Equal(RunnerOutbound.GatewayNotifyOperation, (string)JsonNode.Parse(refused.Entry.Detail!)!["operation"]!);
        Assert.Single(Snapshot());   // only the listed address was reached
        Assert.Contains(h.Log, l => l.Contains($"may not connect to localhost:{port}", StringComparison.Ordinal));
    }

    private List<string> Snapshot() { lock (received) return [.. received]; }

    [Fact]
    public async Task The_list_is_read_by_a_viewer_and_changed_by_an_administrator_without_a_restart()
    {
        await using var h = new RunnerHarness(StateEngineIds.Sqlite);
        File.WriteAllText(h.Settings.ServerYaml, "# the runner\noutbound:\n  - https://api.nuget.org\n");
        await h.StartAsync();
        var gate = h.Services.GetRequiredService<OutboundGate>();

        var (status, body) = await h.GetAsync("/api/v1/outbound", ServerRole.Viewer);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(("server.yaml", true), ((string)body!["file"]!, (bool)body["restricted"]!));
        Assert.Equal(["https://api.nuget.org"], body["entries"]!.AsArray().Select(e => (string)e!));
        Assert.Empty(body["additions"]!.AsArray());

        Assert.Equal(HttpStatusCode.Forbidden, (await h.CallAsync(HttpMethod.Put, "/api/v1/outbound", ServerRole.Operator, new { entries = new[] { "ssh://github.com" } })).Status);

        var (wrong, why) = await h.CallAsync(HttpMethod.Put, "/api/v1/outbound", ServerRole.Admin, new { entries = new[] { "https://api.nuget.org/v3/index.json" } });
        Assert.Equal(HttpStatusCode.BadRequest, wrong);
        Assert.Contains("https://api.nuget.org/v3/index.json", (string)why!["error"]!);
        Assert.Contains("https://api.nuget.org", File.ReadAllText(h.Settings.ServerYaml));

        Assert.Throws<OutboundRefusedException>(() => gate.Check("git.fetch", "github.com", 22));
        var (changed, after) = await h.CallAsync(HttpMethod.Put, "/api/v1/outbound", ServerRole.Admin, new { entries = new[] { "ssh://github.com", "tcp://db.internal:5432" } });
        Assert.Equal(HttpStatusCode.OK, changed);
        Assert.Equal(["ssh://github.com", "tcp://db.internal:5432"], after!["entries"]!.AsArray().Select(e => (string)e!));
        gate.Check("git.fetch", "github.com", 22);
        Assert.Throws<OutboundRefusedException>(() => gate.Check("package.fetch", "api.nuget.org", 443));
        Assert.Equal(["ssh://github.com", "tcp://db.internal:5432"], OutboundSettings.Load(h.Settings.ServerYaml).Entries);
        Assert.Contains("# the runner", File.ReadAllText(h.Settings.ServerYaml));

        var (open, opened) = await h.CallAsync(HttpMethod.Put, "/api/v1/outbound", ServerRole.Admin, new { entries = (string[]?)null });
        Assert.Equal(HttpStatusCode.OK, open);
        Assert.False((bool)opened!["restricted"]!);
        Assert.Null(opened["entries"]);
        gate.Check("package.fetch", "api.nuget.org", 443);

        var audited = h.Audit.Read(new AuditQuery(Verb: OutboundApi.SetVerb, Limit: 20));
        Assert.Equal(2, audited.Count(r => r.Entry.Outcome == AuditEvent.Ok));
        Assert.Equal(2, audited.Count(r => r.Entry.Outcome == AuditEvent.Refused));
    }

    [Fact]
    public void An_entry_that_is_not_valid_fails_the_build_naming_the_file()
    {
        var directory = Directory.CreateTempSubdirectory("dbdr-ob-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(directory, "server.yaml"), "outbound:\n  - https://api.nuget.org/v3/index.json\n");
            var failure = Assert.Throws<OutboundSettingsException>(() => RunnerServer.Build(new RunnerSettings(directory, new Uri("https://127.0.0.1:0")), RunnerServer.Certificate(directory), _ => { }));
            Assert.Contains("server.yaml", failure.Message);
            Assert.Contains("https://api.nuget.org/v3/index.json", failure.Message);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(directory, true); } catch (IOException) { }
        }
    }

    [Theory]
    [InlineData("sqlserver", "sql01.internal", null, "sql01.internal", 1433)]
    [InlineData("sqlserver", @"SQL01\Night", null, "sql01", 1433)]
    [InlineData("postgres", "pg01", 5433, "pg01", 5433)]
    [InlineData("mariadb", "db", null, "db", 3306)]
    [InlineData("oracle", "ora", null, "ora", 1521)]
    public void A_connection_names_its_destination(string engine, string host, int? port, string expectedHost, int expectedPort) =>
        Assert.Equal(new OutboundDestination(expectedHost, expectedPort),
            RunnerOutbound.DestinationOf(new DbDataKit.Connections.ConnectionDefinition { Engine = engine, Address = new DbDataKit.Connections.AddressSpec { Host = host, Port = port } }));
}
