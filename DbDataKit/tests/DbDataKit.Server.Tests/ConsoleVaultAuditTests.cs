using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Operations;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Tests;

/// <summary>
/// The Vault audit log screen's calls (<c>api/vault-audit</c>): the settings saved in <c>vault-audit.yaml</c> of the console's configuration
/// repository, who may change and search, and the search the console asks its machine's host for, which names the nodes it did not search.
/// </summary>
public sealed class ConsoleVaultAuditTests : IAsyncLifetime
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ddk-vault-audit-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<JsonObject> asked = [];
    private JsonObject hostAnswer = new() { ["unavailable"] = "The host of this machine runs no vault node, so it keeps no audit log." };
    private WebApplication app = null!;
    private HttpClient http = null!;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        app = TestConsole.Build(new ConsoleSettings(directory, new Uri("https://localhost:0"), PublicUrl: new Uri("https://console.example.com:7800")),
            ConsoleHost.Certificate(directory), _ => { }, webRoot: Path.Combine(directory, "none"), configure: services => services.AddSingleton(sp =>
                new ConsoleVaultAuditOperations(sp.GetRequiredService<ConsoleVaultAudit>(), (search, _) =>
                {
                    asked.Add(search);
                    return Task.FromResult((JsonObject)hostAnswer.DeepClone());
                }, () => ["console.example.com", "vault-2.example.com"])));
        await app.StartAsync();
        http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(app.Urls.First()) };
    }

    public async ValueTask DisposeAsync()
    {
        http.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
        TestFolders.Delete(directory);
    }

    private async Task<(HttpStatusCode Status, JsonNode? Body)> SendAsync(HttpMethod method, string path, ConsoleRole role, object? body = null)
    {
        var user = TestPeople.Create(app.Services, role + " person " + Guid.NewGuid().ToString("N")[..6], role);
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={TestPeople.Session(app.Services, user)}");
        request.Headers.Add("Origin", app.Urls.First());
        if (body is not null) request.Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request, Cancel);
        var text = await response.Content.ReadAsStringAsync(Cancel);
        return (response.StatusCode, text.Length == 0 ? null : JsonNode.Parse(text));
    }

    [Fact]
    public async Task An_administrator_saves_the_settings_into_the_repository_and_a_viewer_reads_and_changes_nothing()
    {
        var (status, held) = await SendAsync(HttpMethod.Get, "/api/vault-audit", ConsoleRole.Viewer);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(30, (int)held!["days"]!);
        Assert.Null((string?)held["syslog"]);

        var refused = await SendAsync(HttpMethod.Put, "/api/vault-audit", ConsoleRole.Viewer, new { days = 90 });
        Assert.Equal(HttpStatusCode.Forbidden, refused.Status);

        var saved = await SendAsync(HttpMethod.Put, "/api/vault-audit", ConsoleRole.Admin, new { days = 90, syslog = "tls://logs.example.com:6514", syslogCa = (string?)null });
        Assert.True(saved.Status == HttpStatusCode.OK, $"{saved.Status}: {saved.Body?.ToJsonString()}");
        Assert.Equal(90, (int)saved.Body!["days"]!);
        var file = await File.ReadAllTextAsync(Path.Combine(directory, ConsoleVaultAudit.FileName), Cancel);
        Assert.StartsWith("schema: vault-audit/1", file);
        Assert.Equal(new VaultAuditSettings(90, "tls://logs.example.com:6514"), app.Services.GetRequiredService<ConsoleVaultAudit>().Read());

        var wrong = await SendAsync(HttpMethod.Put, "/api/vault-audit", ConsoleRole.Admin, new { days = 3 });
        Assert.NotEqual(HttpStatusCode.OK, wrong.Status);
        Assert.Contains("'days' is from 7 to 3650", wrong.Body!.ToJsonString().Replace("\\u0027", "'"));
    }

    [Fact]
    public async Task A_certificate_given_for_the_syslog_server_is_kept_as_written_and_an_empty_one_removes_it()
    {
        using var key = SuiteCredential.NewKey();
        var request = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=logs", key, System.Security.Cryptography.HashAlgorithmName.SHA256);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var pem = certificate.ExportCertificatePem();
        var audit = app.Services.GetRequiredService<ConsoleVaultAudit>();
        var saved = await SendAsync(HttpMethod.Put, "/api/vault-audit", ConsoleRole.Admin, new { days = 30, syslog = "tls://logs.example.com:6514", syslogCa = pem });
        Assert.True(saved.Status == HttpStatusCode.OK, $"{saved.Status}: {saved.Body?.ToJsonString()}");
        Assert.Equal(pem.Trim(), audit.Read().SyslogCa);
        var removed = await SendAsync(HttpMethod.Put, "/api/vault-audit", ConsoleRole.Admin, new { days = 30, syslog = "", syslogCa = "" });
        Assert.True(removed.Status == HttpStatusCode.OK, $"{removed.Status}: {removed.Body?.ToJsonString()}");
        Assert.Equal(VaultAuditSettings.Default, audit.Read());
    }

    [Fact]
    public async Task A_search_is_an_administrator_s_and_names_the_nodes_it_did_not_search()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Post, "/api/vault-audit/search", ConsoleRole.Viewer, new { })).Status);

        var none = await SendAsync(HttpMethod.Post, "/api/vault-audit/search", ConsoleRole.Admin, new { });
        Assert.Equal(HttpStatusCode.OK, none.Status);
        Assert.Contains("keeps no audit log", (string)none.Body!["problem"]!);

        hostAnswer = new JsonObject
        {
            ["audit"] = System.Text.Json.JsonSerializer.SerializeToNode(new VaultAuditFound("main", "console.example.com",
                [new VaultAuditEntry("2026-12-29T05:00:00Z", "spiffe://suite.test/runner/eu/rn1", "runner rn1", "dbdatakit-read-runner-eu", "7", "read", "secret/data/connections/erp/login", true, null, "10.0.0.2")], false),
                System.Text.Json.JsonSerializerOptions.Web),
        };
        var found = await SendAsync(HttpMethod.Post, "/api/vault-audit/search", ConsoleRole.Admin, new { certificate = "rn1", from = "2026-12-29T00:00:00Z" });
        Assert.True(found.Status == HttpStatusCode.OK, $"{found.Status}: {found.Body?.ToJsonString()}");
        Assert.Equal("spiffe://suite.test/runner/eu/rn1", (string?)found.Body!["entries"]![0]!["name"]);
        Assert.Equal(["vault-2.example.com"], found.Body["notSearched"]!.AsArray().Select(n => (string)n!));
        Assert.Equal("rn1", (string?)asked[^1]["certificate"]);
        Assert.StartsWith("2026-12-29T00:00:00", (string)asked[^1]["from"]!);

        var wrong = await SendAsync(HttpMethod.Post, "/api/vault-audit/search", ConsoleRole.Admin, new { from = "yesterday" });
        Assert.NotEqual(HttpStatusCode.OK, wrong.Status);
        Assert.Contains("is not a time", wrong.Body!.ToJsonString());
    }
}
