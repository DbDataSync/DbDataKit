using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DbDataKit.Connections;
using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Database;
using DbDataKit.Jobs;
using DbDataKit.OdbcProxy;
using DbDataKit.Outbound;
using DbDataKit.Runner.Connections;
using DbDataKit.Runner.Protocol.Server;
using DbDataKit.Secrets;
using DbDataKit.Web;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Runner.Connectors.Tests;

/// <summary>
/// A task's database connection with an <c>odbc_proxy</c> section through the connector runtime, against a proxy on a loopback port that serves a DuckDB file in place of an ODBC data source: the rows arrive as a database connection's, the proxy's address is checked against the
/// outbound list first, the one certificate the definition pins is accepted, a write is refused, and a runner with no certificate and credential refuses the connection naming the code. The credential is made with the library's issuer, as the proxy's own tests make it.
/// </summary>
public sealed class RunnerOdbcProxyTests : IAsyncLifetime
{
    private const string Group = "runner-group-1";
    private static readonly TaskRef Task1 = new("orders", "prod", "pull");
    private readonly string _root = Directory.CreateTempSubdirectory("dbdatakit-hosted-proxy-").FullName;
    private readonly ConcurrentQueue<HostedCall> _calls = new();
    private WebApplication _proxy = null!;
    private X509Certificate2 _proxyCertificate = null!;
    private X509Certificate2 _holder = null!;
    private ConsoleSigningKey _key = null!;
    private Uri _address = null!;

    private sealed class Audit(ConcurrentQueue<HostedCall> calls) : IHostedCallAudit
    {
        public void Record(HostedCall call) => calls.Enqueue(call);
    }

    private sealed class Consoles(params PairedClient[] list) : IPairedClients
    {
        public PairedClient? Find(string clientId) => list.FirstOrDefault(c => c.Id == clientId);
    }

    private sealed class NoLogins : ISlotResolver
    {
        public IReadOnlyDictionary<string, string> Handles(TaskRef task, IReadOnlyList<ConnectionSlot> slots) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<string, string>> EnvironmentAsync(IReadOnlyDictionary<string, string> handles, IReadOnlyList<ConnectionSlot> slots, CancellationToken ct) => throw new NotSupportedException();

        public Task<ConnectionGrant> ResolveAsync(string slot, string connection, string role, CancellationToken ct) => throw new NotSupportedException("a proxy source has no login of its own here");
    }

    private static X509Certificate2 Make(string name)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);
    }

    public async ValueTask InitializeAsync()
    {
        var file = Path.Combine(_root, "sales.duckdb");
        var context = new ConnectionContext { Definition = new ConnectionDefinition { Name = "sales", Engine = EngineNames.DuckDb, Access = AccessMode.Readonly, Address = new AddressSpec { Database = file } } };
        var seed = new ConnectionContext { Definition = new ConnectionDefinition { Name = "sales", Engine = EngineNames.DuckDb, Access = AccessMode.Readwrite, Address = new AddressSpec { Database = file } } };
        await using (var db = await DbDataKit.Connectors.DatabaseConnector.OpenAsync(seed))
        {
            await db.ExecuteAsync(new DatabaseCommand("CREATE TABLE orders (id INTEGER, region VARCHAR)"));
            await db.ExecuteAsync(new DatabaseCommand("INSERT INTO orders VALUES (1, 'east'), (2, 'west'), (3, 'east')"));
        }

        _key = ConsoleSigningKey.Generate();
        _proxyCertificate = Make("proxy");
        _holder = Make("runner-group");
        var consoles = new Consoles(new PairedClient("console-1", "the console", _key.PublicKey, ServerRole.Admin));
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => OdbcProxyListener.Listen(k, 0, _proxyCertificate, IPAddress.Loopback));
        builder.Services.AddOdbcProxy(new OdbcProxyGrantValidator("proxy-1", consoles), new OdbcProxySourceList([new OdbcProxySource("sales", context)]));
        _proxy = builder.Build();
        _proxy.MapOdbcProxy();
        await _proxy.StartAsync();
        _address = new Uri(_proxy.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single().Replace("[::]", "127.0.0.1", StringComparison.Ordinal));
    }

    public async ValueTask DisposeAsync()
    {
        await _proxy.StopAsync();
        await _proxy.DisposeAsync();
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a DuckDB handle still pooled; the temp folder is the system's */ }
    }

    private string Credential(string source = "sales") =>
        new OdbcProxyGrantIssuer("console-1", _key).Issue(new OdbcProxyGrantRequest("proxy-1", Group, source, OdbcProxyGrant.Fingerprint(_holder)), TimeSpan.FromDays(1));

    private ConnectionDefinition Definition(string? pin = null, string source = "sales", Uri? address = null) => new()
    {
        Name = "sales-access", Engine = EngineNames.Odbc, Access = AccessMode.Readonly,
        OdbcProxy = new OdbcProxySpec { Address = (address ?? _address).GetLeftPart(UriPartial.Authority), Certificate = "sha256:" + (pin ?? OdbcProxyGrant.Fingerprint(_proxyCertificate)), Source = source },
    };

    private RunnerConnectorRuntime Runtime(ConnectionDefinition definition, OutboundGate? gate = null, bool withCaller = true) =>
        new(new InMemoryConnectionCatalog([definition]), new SecretResolverChain([new EnvSecretProvider(_ => null)]), new NoLogins(), new ConnectorRuntimeOptions
        {
            Outbound = gate,
            Audit = new Audit(_calls),
            OdbcProxyCredentials = withCaller ? _ => new OdbcProxyCredentials(_holder, Credential(definition.OdbcProxy?.Source ?? "sales")) : null,
        });

    private static HostedOpenRequest Open(string connection) => new(Guid.NewGuid(), Task1, "sales", connection, DatabaseApi.Id, "default", false);

    private static async Task<ConnectionApiException> Refused(Func<Task> call) => await Assert.ThrowsAsync<ConnectionApiException>(call);

    [Fact]
    public async Task A_task_reads_the_rows_of_a_proxy_source_through_the_runner()
    {
        var runtime = Runtime(Definition());
        var hosted = await runtime.OpenAsync(Open("sales-access"), CancellationToken.None);
        Assert.True(hosted.ReadOnly);
        Assert.Equal(EngineNames.Odbc, hosted.Engine);
        await using var db = (IDatabaseConnection)hosted.Connection;
        var ids = new List<int>();
        await using (var result = await db.QueryAsync(new DatabaseCommand("select id from orders where region = 'east' order by id")))
            await foreach (var batch in result.ReadBatchesAsync())
                ids.AddRange(((Apache.Arrow.Int32Array)batch.Column(0)).Values.ToArray());
        Assert.Equal([1, 3], ids);
        Assert.Contains(_calls, c => c is { Operation: "open", Outcome: HostedCallOutcome.Succeeded });
    }

    [Fact]
    public async Task A_write_to_a_proxy_source_is_refused_before_the_proxy_is_asked()
    {
        var hosted = await Runtime(Definition()).OpenAsync(Open("sales-access"), CancellationToken.None);
        await using var db = (IDatabaseConnection)hosted.Connection;
        Assert.Equal("binding-read-only", (await Refused(() => db.ExecuteAsync(new DatabaseCommand("delete from orders")))).Failure.Code);
    }

    [Fact]
    public async Task The_proxy_address_is_checked_against_the_outbound_list_before_anything_connects()
    {
        var audit = new OutboundAudit();
        var refused = new OutboundGate(OutboundList.Parse(["tcp://db.example:5432"], "test"), "runner", audit);
        var failure = await Refused(() => Runtime(Definition(), refused).OpenAsync(Open("sales-access"), CancellationToken.None));
        Assert.Equal("outbound-refused", failure.Failure.Code);
        Assert.Contains(audit.Refusals, r => r.Host == "127.0.0.1" && r.Port == _address.Port);

        var listed = new OutboundGate(OutboundList.Parse([$"tcp://127.0.0.1:{_address.Port}"], "test"), "runner", audit);
        var hosted = await Runtime(Definition(), listed).OpenAsync(Open("sales-access"), CancellationToken.None);
        await ((IAsyncDisposable)hosted.Connection).DisposeAsync();
    }

    private sealed class OutboundAudit : IOutboundAudit
    {
        public List<OutboundRefusal> Refusals { get; } = [];

        public void Refused(OutboundRefusal refusal) => Refusals.Add(refusal);
    }

    [Fact]
    public async Task A_proxy_whose_certificate_is_not_the_pinned_one_is_not_read()
    {
        var wrong = new string('0', 64);
        var runtime = Runtime(Definition(pin: wrong));
        var hosted = await runtime.OpenAsync(Open("sales-access"), CancellationToken.None);
        await using var db = (IDatabaseConnection)hosted.Connection;
        await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            await using var result = await db.QueryAsync(new DatabaseCommand("select id from orders"));
            await foreach (var _ in result.ReadBatchesAsync()) { }
        });
    }

    [Fact]
    public async Task A_runner_with_no_certificate_and_credential_for_the_proxy_refuses_the_connection_naming_the_code()
    {
        var failure = await Refused(() => Runtime(Definition(), withCaller: false).OpenAsync(Open("sales-access"), CancellationToken.None));
        Assert.Equal(RunnerConnectorRuntime.OdbcProxyNoCredentials, failure.Failure.Code);
        Assert.Contains("sales", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_proxy_refuses_a_source_the_credential_is_not_for()
    {
        var other = Definition(source: "hr");
        var runtime = new RunnerConnectorRuntime(new InMemoryConnectionCatalog([other]), new SecretResolverChain([new EnvSecretProvider(_ => null)]), new NoLogins(),
            new ConnectorRuntimeOptions { Audit = new Audit(_calls), OdbcProxyCredentials = _ => new OdbcProxyCredentials(_holder, Credential("sales")) });
        var hosted = await runtime.OpenAsync(Open("sales-access"), CancellationToken.None);
        await using var db = (IDatabaseConnection)hosted.Connection;
        var failure = await Refused(async () =>
        {
            await using var result = await db.QueryAsync(new DatabaseCommand("select id from orders"));
            await foreach (var _ in result.ReadBatchesAsync()) { }
        });
        Assert.Equal("credential-refused", failure.Failure.Code);
    }
}
