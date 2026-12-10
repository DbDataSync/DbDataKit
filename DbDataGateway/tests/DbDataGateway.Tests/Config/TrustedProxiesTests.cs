using System.Text.Json.Nodes;
using DbDataKit.Config.Yaml;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Hosting;
using DbDataGateway.Server.Tls;
using DbDataGateway.Tests.Support;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DbDataGateway.Tests.Config;

/// <summary>
/// The public listener's trusted proxies (<c>public.trustedProxies</c>): a request from a listed proxy is routed by the host name it forwards, and every module behind the
/// listener sees the client's address and scheme the proxy forwarded; the same headers from any other address are removed before routing. A module here is a small web
/// application mounted on the listener that answers with what it saw, claiming the requests for one host name as the apps module claims a bound name.
/// </summary>
public sealed class TrustedProxiesTests : IAsyncDisposable
{
    private const string Bound = "bound.example.test";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dbgateway-proxies-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<IAsyncDisposable> _running = [];

    public TrustedProxiesTests() => Directory.CreateDirectory(_dir);

    public async ValueTask DisposeAsync()
    {
        foreach (var running in _running) await running.DisposeAsync();
        TempTree.Delete(_dir);
    }

    [Fact]
    public async Task A_request_through_a_listed_proxy_is_routed_by_its_forwarded_host_and_keeps_the_client_address_and_scheme()
    {
        using var client = Trusting(await StartAsync(["127.0.0.1"]));
        var seen = await Seen(client, "/", ("X-Forwarded-Host", Bound), ("X-Forwarded-Proto", "http"), ("X-Forwarded-For", "203.0.113.9"));
        Assert.Equal(Bound, (string?)seen["host"]);
        Assert.Equal("http", (string?)seen["scheme"]);
        Assert.Equal("203.0.113.9", (string?)seen["client"]);

        // the prefix a listed proxy forwards is left for the apps module, which reads it
        Assert.Equal("/planning", (string?)(await Seen(client, "/", ("X-Forwarded-Host", Bound), ("X-Forwarded-Prefix", "/planning")))["prefix"]);
    }

    [Fact]
    public async Task A_range_lists_every_proxy_in_it()
    {
        using var client = Trusting(await StartAsync(["127.0.0.0/8"]));
        Assert.Equal("203.0.113.9", (string?)(await Seen(client, "/", ("X-Forwarded-Host", Bound), ("X-Forwarded-For", "203.0.113.9")))["client"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("10.0.0.0/8")]
    public async Task The_same_headers_from_an_address_that_is_not_listed_are_ignored(string proxies)
    {
        using var client = Trusting(await StartAsync(proxies.Split(',', StringSplitOptions.RemoveEmptyEntries)));
        var headers = new[] { ("X-Forwarded-Host", Bound), ("X-Forwarded-Proto", "http"), ("X-Forwarded-For", "203.0.113.9"), ("X-Forwarded-Prefix", "/planning") };

        // not routed by the forwarded name: the module that claims that name does not get the request
        using (var request = Request("/", headers))
        using (var response = await client.SendAsync(request, TestContext.Current.CancellationToken))
            Assert.Equal(System.Net.HttpStatusCode.NotFound, response.StatusCode);

        // and a module that gets the request by its path sees the connection as it is, with no forwarded header left to read
        var seen = await Seen(client, "/echo/x", headers);
        Assert.Equal("127.0.0.1", (string?)seen["client"]);
        Assert.Equal("https", (string?)seen["scheme"]);
        Assert.NotEqual(Bound, (string?)seen["host"]);
        Assert.Null((string?)seen["prefix"]);
        Assert.Equal(0, (int?)seen["forwarded"]);
    }

    [Fact]
    public void An_entry_that_is_not_an_address_or_a_range_is_an_error_on_that_entry()
    {
        Assert.DoesNotContain(Load("public: { trustedProxies: [10.0.0.5, 10.0.0.0/8, '::1'] }\n"), d => d.Severity == ConfigSeverity.Error);
        Assert.Contains(Load("public: { trustedProxies: [10.0.0.5, proxy.example.com] }\n"), d => d.KeyPath == "Public.TrustedProxies[1]" && d.Message.Contains("proxy.example.com"));
        Assert.Contains(Load("public: { trustedProxies: [0.0.0.0/0] }\n"), d => d.KeyPath == "Public.TrustedProxies[0]");
        Assert.Contains(Load("public: { trustedProxies: [10.0.0.0/40] }\n"), d => d.KeyPath == "Public.TrustedProxies[0]");
    }

    [Fact]
    public void Apps_trusted_proxies_stops_the_start_naming_the_file_and_the_setting_that_replaces_it()
    {
        var file = GatewayConfigFile.PathIn(_dir);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "schemaVersion: 2\napps: { trustedProxies: [10.0.0.0/8] }\n");
        var load = ConfigTestSupport.LoadDirectory(GatewayConfigFile.DirectoryIn(_dir));
        Assert.Null(load.Value);
        var refusal = Assert.Single(load.Diagnostics, d => d.Severity == ConfigSeverity.Error);
        Assert.Equal("Apps.TrustedProxies", refusal.KeyPath);
        Assert.EndsWith("server.yaml", refusal.Path, StringComparison.Ordinal);
        Assert.Contains("`apps.trustedProxies` is gone", refusal.Message, StringComparison.Ordinal);
        Assert.Contains("public.trustedProxies", refusal.Message, StringComparison.Ordinal);
    }

    private static IReadOnlyList<ConfigDiagnostic> Load(string yaml)
    {
        using var file = TempConfig.Create(("server.yaml", yaml));
        return ConfigTestSupport.LoadDirectory(file.Directory).Diagnostics;
    }

    /// <summary>Starts a public listener on loopback with <paramref name="proxies"/>, and one module on it that claims the requests for <see cref="Bound"/> and the paths under <c>/echo</c>.</summary>
    private async Task<int> StartAsync(string[] proxies)
    {
        var server = new InProcessServer();
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<IServer>(server);
        var module = builder.Build();
        module.Run(context => context.Response.WriteAsync(new JsonObject
        {
            ["host"] = context.Request.Host.Host,
            ["scheme"] = context.Request.Scheme,
            ["client"] = context.Connection.RemoteIpAddress?.ToString(),
            ["prefix"] = context.Request.Headers["X-Forwarded-Prefix"].FirstOrDefault(),
            ["forwarded"] = context.Request.Headers.Keys.Count(k => k.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase)),
        }.ToJsonString()));
        await module.StartAsync(TestContext.Current.CancellationToken);
        _running.Add(module);
        var mounts = new PublicMounts();
        mounts.Add(new PublicMount { Name = "echo", Server = server, Prefix = "/echo", Claims = context => context.Request.Host.Host == Bound });

        var holder = new TlsCertificateHolder();
        var port = 0;
        var listener = await TestPorts.StartAsync(
            () =>
            {
                port = TestPorts.Free();
                var options = new GatewayOptions { DataDirectory = _dir, Tls = { Mode = TlsMode.SelfSigned } };
                options.Public.Listen.Add($"https://127.0.0.1:{port}");
                options.Public.TrustedProxies.AddRange(proxies);
                holder.Set(CertificateProvider.Load(options, _dir, NullLogger.Instance));
                return new PublicListener(new StaticMonitor(options), mounts, holder, null!, NullLoggerFactory.Instance);
            },
            listener => listener.StartAsync(TestContext.Current.CancellationToken),
            listener => listener.DisposeAsync());
        _running.Add(listener);
        return port;
    }

    private static HttpClient Trusting(int port) =>
        new(new HttpClientHandler { UseProxy = false, ServerCertificateCustomValidationCallback = (_, _, _, _) => true }) { BaseAddress = new Uri($"https://127.0.0.1:{port}") };

    private static HttpRequestMessage Request(string path, (string Name, string Value)[] headers)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        foreach (var (name, value) in headers) request.Headers.TryAddWithoutValidation(name, value);
        return request;
    }

    private static async Task<JsonNode> Seen(HttpClient client, string path, params (string Name, string Value)[] headers)
    {
        using var request = Request(path, headers);
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {body}");
        return JsonNode.Parse(body)!;
    }

    private sealed class StaticMonitor(GatewayOptions value) : IOptionsMonitor<GatewayOptions>
    {
        public GatewayOptions CurrentValue => value;
        public GatewayOptions Get(string? name) => value;
        public IDisposable? OnChange(Action<GatewayOptions, string?> listener) => null;
    }
}
