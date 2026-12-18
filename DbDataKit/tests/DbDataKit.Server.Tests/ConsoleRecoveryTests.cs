using System.Net;
using System.Text.Json.Nodes;
using DbDataKit.Recovery;
using DbDataKit.Server;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Tests;

/// <summary>
/// The console's restore screens' data, <c>GET /api/recovery</c>: the console's own report and each server's (<c>GET /api/v1/recovery</c>, read through the
/// relay as the signed-in administrator), with the definitions of each kind beside them. A Runner under the host carries the host's report of the
/// machine; a server that stops answering is shown as unreachable with its last report; a server of an older release is said not to report.
/// </summary>
public sealed class ConsoleRecoveryTests : IAsyncLifetime
{
    private const string RunnerId = "runner-rec";
    private const string GatewayId = "gateway-rec";
    private const string OlderId = "older-rec";
    private readonly string directory = Directory.CreateTempSubdirectory("ddk-recovery").FullName;
    private WebApplication console = null!;
    private PairableServer runner = null!;
    private PairableServer gateway = null!;
    private PairableServer older = null!;
    private HttpClient http = null!;
    private string admin = null!;
    private string viewer = null!;

    // the host's answer to the Runner's container: the machine, and the Runner's own folders
    private static JsonObject Host() => new()
    {
        ["machine"] = new JsonObject
        {
            ["name"] = "srv-1", ["settings_file"] = "/etc/dbdatakit/host.yaml", ["platform"] = "docker", ["folders"] = "/etc/dbdatakit",
            ["master_key"] = new JsonObject { ["folder"] = "/etc/dbdatakit/host-keys", ["protection"] = "file", ["rotated"] = null },
            ["network"] = "relay", ["rollback_folder"] = "/etc/dbdatakit/rollback", ["releases"] = "https://example.test", ["trusted_release_commits"] = new JsonArray(),
        },
        ["services"] = new JsonArray(new JsonObject
        {
            ["service"] = "runner", ["image"] = "runner@sha256:1", ["host_folder"] = "/etc/dbdatakit/runner", ["data_mount"] = "/data",
            ["volume"] = "dbdatakit-runner", ["volume_mount"] = "/volume", ["publish"] = new JsonArray(), ["outbound"] = new JsonArray(),
        }),
    };

    private static Action<WebApplication, PairingCodes, PairedClientsFile> Reports(string service, string product, Func<string, JsonObject>? host = null) =>
        (app, _, _) => app.MapRecoveryReport(() => new RecoverySources
        {
            Service = service, Product = product, Version = "9.9.9",
            DataFolder = "/data", Volume = "/volume", SettingsFile = $"/data/{service}.yaml", KeyRing = false,
            Configuration = () => [new RecoveryConfig(RecoveryConfigKinds.ConfigCopy, "its copy of the central configuration", ["/volume/config"])],
            HostEndpoint = host is null ? null : "unix:/run/dbdatakit/host.sock",
            AskHost = host,
        });

    public async ValueTask InitializeAsync()
    {
        runner = await PairableServer.StartAsync(product: ServerProducts.Runner, instanceId: RunnerId, map: Reports("runner", ServerProducts.Runner, _ => Host()));
        gateway = await PairableServer.StartAsync(product: ServerProducts.Gateway, instanceId: GatewayId, map: Reports("gateway", ServerProducts.Gateway));
        older = await PairableServer.StartAsync(product: ServerProducts.Workspace, instanceId: OlderId);

        console = TestConsole.Build(new ConsoleSettings(directory, new Uri("https://localhost:0")), ConsoleHost.Certificate(directory), _ => { }, webRoot: Path.Combine(directory, "none"));
        await console.StartAsync();
        http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(console.Urls.First()) };
        var users = console.Services.GetRequiredService<IUserAccounts>();
        var sessions = console.Services.GetRequiredService<ISessionStore>();
        admin = sessions.Create(users.CreateUser("Ada Admin", null, UserRole.Admin).Id).Id;
        viewer = sessions.Create(users.CreateUser("Vic Viewer", null, UserRole.Viewer).Id).Id;
        var instances = console.Services.GetRequiredService<ConsoleInstances>();
        await instances.PairAsync(runner.Url, runner.NewCodeWith(ServerRole.Admin), "runner-a", default);
        await instances.PairAsync(gateway.Url, gateway.NewCodeWith(ServerRole.Admin), "gateway-a", default);
        await instances.PairAsync(older.Url, older.NewCodeWith(ServerRole.Admin), "workspace-old", default);
    }

    public async ValueTask DisposeAsync()
    {
        http.Dispose();
        await console.StopAsync();
        await console.DisposeAsync();
        await runner.DisposeAsync();
        await gateway.DisposeAsync();
        await older.DisposeAsync();
        TestFolders.Delete(directory);
    }

    private async Task<(HttpStatusCode Status, JsonObject Body)> Get(string session)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/recovery");
        request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={session}");
        using var response = await http.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response.StatusCode, text.Length > 0 && JsonNode.Parse(text) is JsonObject o ? o : []);
    }

    private static JsonObject Server(JsonObject answer, string id) => (JsonObject)answer["servers"]!.AsArray().Single(s => s!["id"]!.GetValue<string>() == id)!;

    [Fact]
    public async Task An_administrator_reads_every_server_s_report_with_the_host_s_and_the_definitions()
    {
        var (status, answer) = await Get(admin);
        Assert.Equal(HttpStatusCode.OK, status);

        // the console first, then each server
        var ids = answer["servers"]!.AsArray().Select(s => s!["id"]!.GetValue<string>()).ToList();
        Assert.Equal("", ids[0]);
        Assert.Equal([GatewayId, OlderId, RunnerId], ids.Skip(1).Order(StringComparer.Ordinal));
        Assert.Equal("console", Server(answer, "")["report"]!["service"]!.GetValue<string>());

        var runnerReport = Server(answer, RunnerId)["report"]!;
        Assert.Equal("/data/runner.yaml", runnerReport["bootstrap"]!.AsArray().Single(i => i!["name"]!.GetValue<string>() == "settings file")!["value"]!.GetValue<string>());
        Assert.Equal("srv-1", runnerReport["host"]!["machine"]!["name"]!.GetValue<string>());
        var copy = runnerReport["configuration"]!.AsArray().Single(c => c!["kind"]!.GetValue<string>() == RecoveryConfigKinds.ConfigCopy)!;
        Assert.Equal("volume dbdatakit-runner: config", copy["paths"]![0]!["machine_path"]!.GetValue<string>());

        var gatewayReport = Server(answer, GatewayId)["report"]!;
        Assert.Equal(ServerProducts.Gateway, gatewayReport["product"]!.GetValue<string>());
        Assert.Null(gatewayReport["host"]);
        Assert.Null(gatewayReport["configuration"]!.AsArray().Single(c => c!["kind"]!.GetValue<string>() == RecoveryConfigKinds.ConfigCopy)!["paths"]![0]!["machine_path"]);

        // a server of a release before the report is named, not left blank
        var old = Server(answer, OlderId);
        Assert.Null(old["report"]);
        Assert.Contains("does not report what restoring it depends on", old["problem"]!.GetValue<string>(), StringComparison.Ordinal);

        // the loss text of each kind is the shared definition's
        var ring = answer["catalog"]!["keys"]!.AsArray().Single(k => k!["id"]!.GetValue<string>() == RecoveryKeys.ServiceKeyRing)!;
        Assert.Equal(RecoveryKeys.Find(RecoveryKeys.ServiceKeyRing)!.Lost, ring["lost"]!.GetValue<string>());
        Assert.True(answer["catalog"]!["configuration"]!.AsArray().Single(c => c!["id"]!.GetValue<string>() == RecoveryConfigKinds.ConfigCopy)!["central"]!.GetValue<bool>());
    }

    [Fact]
    public async Task A_server_that_stops_answering_is_shown_unreachable_with_its_last_report()
    {
        Assert.Equal(HttpStatusCode.OK, (await Get(admin)).Status);
        await gateway.StopAsync();

        var (_, answer) = await Get(admin);

        var stale = Server(answer, GatewayId);
        Assert.False(stale["reachable"]!.GetValue<bool>());
        Assert.True(stale["stale"]!.GetValue<bool>());
        Assert.StartsWith("It does not answer", stale["problem"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(ServerProducts.Gateway, stale["report"]!["product"]!.GetValue<string>());
        // kept in the volume, so a console that restarts still shows it
        Assert.True(File.Exists(Path.Combine(console.Services.GetRequiredService<ConsoleRecovery>().Folder, GatewayId + ".json")));
        Assert.True(Server(answer, RunnerId)["reachable"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Each_server_is_shown_with_the_newest_commit_of_its_part_and_the_console_with_its_repository_s_newest_commit()
    {
        var config = console.Services.GetRequiredService<ConsoleConfigRepository>();
        var volume = console.Services.GetRequiredService<ConsoleSettings>().Volume;
        var file = Path.Combine(volume, ConsoleConfigDistribution.FolderOf(RunnerId), "connections", "crm.yaml");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllTextAsync(file, "kind: postgres\n", TestContext.Current.CancellationToken);
        var sha = config.Commit([file], "Add crm to runner-a", new ConfigActor("ada", "Ada Admin"));
        Assert.NotNull(sha);

        var (_, answer) = await Get(admin);

        var copy = Server(answer, RunnerId)["config_copy"]!;
        Assert.Equal(sha, copy["expected"]!.GetValue<string>());
        Assert.NotNull(copy["keeps_copy"]);
        // a server whose part was never committed is shown with no newest commit, not left out
        Assert.Null(Server(answer, GatewayId)["config_copy"]!["expected"]);
        var repository = Server(answer, "")["report"]!["configuration"]!.AsArray().Single(c => c!["kind"]!.GetValue<string>() == RecoveryConfigKinds.ConfigRepository)!;
        Assert.Equal(sha, repository["commit"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_viewer_is_refused()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await Get(viewer)).Status);
    }
}
