using DbDataKit.Connectors.Hosted;
using System.Collections.Concurrent;
using System.Net;
using DbDataKit.Connections;
using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Database;
using DbDataKit.Jobs;
using DbDataKit.OdbcProxy;
using DbDataKit.Outbound;
using DbDataKit.Runner.Connections;
using DbDataKit.Runner.Protocol.Server;
using DbDataKit.Secrets;
using DbDataKit.Trust;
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
/// A task's database connection with an <c>odbc_proxy</c> section through the connector runtime, against a proxy on a loopback port that serves a DuckDB file in place of an ODBC data source: the connection names the proxy by the
/// name the console's list of joined proxies gives it, and the runner takes the address and the peer from that list. The rows arrive as a database connection's, the proxy's address is checked against the outbound list first, only
/// the listed proxy's certificate is taken, a write is refused, a name the list does not hold (or holds twice) is refused naming it, a runner that has not joined refuses the connection naming the code, and a Runner of a group the
/// policy does not list for the source is refused, naming the source and its group.
/// The proxy and the Runners hold suite certificates of a test issuer, which also signs the policy.
/// </summary>
public sealed class RunnerOdbcProxyTests : IAsyncLifetime
{
    private const string Group = "runner-group-1";
    private const string OtherGroup = "runner-group-2";
    private const string ProxyGroup = "windows";
    private static readonly TaskRef Task1 = new("orders", "prod", "pull");
    private readonly string _root = Directory.CreateTempSubdirectory("dbdatakit-hosted-proxy-").FullName;
    private readonly ConcurrentQueue<HostedCall> _calls = new();
    private WebApplication _proxy = null!;
    private readonly LocalSuiteIssuer _suite = new();
    private SuiteClient _runner = null!;
    private SuiteClient _stranger = null!;
    private Uri _address = null!;

    private sealed class Audit(ConcurrentQueue<HostedCall> calls) : IHostedCallAudit
    {
        public void Record(HostedCall call) => calls.Enqueue(call);
    }

    private sealed class NoLogins : ISlotResolver
    {
        public IReadOnlyDictionary<string, string> Handles(TaskRef task, IReadOnlyList<ConnectionSlot> slots) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<string, string>> EnvironmentAsync(IReadOnlyDictionary<string, string> handles, IReadOnlyList<ConnectionSlot> slots, CancellationToken ct) => throw new NotSupportedException();

        public Task<ConnectionGrant> ResolveAsync(string slot, string connection, string role, CancellationToken ct) => throw new NotSupportedException("a proxy source has no login of its own here");
    }

    private async Task<SuiteTrustFolder> AdmitAsync(SuiteName name)
    {
        var directory = Directory.CreateDirectory(Path.Combine(_root, "trust", name.Kind + "-" + name.Instance)).FullName;
        var folder = new SuiteTrustFolder(directory, new FileSuiteKeys(Path.Combine(directory, "keys.json")));
        await _suite.AdmitAsync(folder, name, ["127.0.0.1", "localhost"], []);
        return folder;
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

        _suite.Rules = TrustPolicy.Read($"schema: trust-policy/1\nrules:\n  - caller: runner/{Group}\n    read_source: sales\n    proxy: proxy/{ProxyGroup}\n", "trust-policy.yaml");
        var proxy = await AdmitAsync(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Proxy, ProxyGroup, "proxy-1"));
        var runner = await AdmitAsync(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Runner, Group, "runner-1"));
        var stranger = await AdmitAsync(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Runner, OtherGroup, "runner-2"));
        _suite.Publish(proxy, runner, stranger);
        _runner = new SuiteClient(runner);
        _stranger = new SuiteClient(stranger);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => OdbcProxyListener.Listen(k, 0, new SuiteListener(proxy, () => null), IPAddress.Loopback));
        builder.Services.AddOdbcProxy(new OdbcProxyAccess(proxy), new OdbcProxySourceList([new OdbcProxySource("sales", context)]));
        _proxy = builder.Build();
        _proxy.MapOdbcProxy();
        await _proxy.StartAsync();
        _address = new Uri(_proxy.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single().Replace("[::]", "127.0.0.1", StringComparison.Ordinal));
    }

    public async ValueTask DisposeAsync()
    {
        await _proxy.StopAsync();
        await _proxy.DisposeAsync();
        _suite.Dispose();
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a DuckDB handle still pooled; the temp folder is the system's */ }
    }

    private static ConnectionDefinition Definition(string proxy = "winsrv01", string source = "sales") => new()
    {
        Name = "sales-access", Engine = EngineNames.Odbc, Access = AccessMode.Readonly,
        OdbcProxy = new OdbcProxySpec { Proxy = proxy, Source = source },
    };

    /// <summary>The console's list of joined proxies as the runner's policy carries it: the proxy on the loopback port, named winsrv01.</summary>
    private IReadOnlyList<JoinedProxy> Joined(string group = ProxyGroup, string instance = "proxy-1") => [new JoinedProxy("winsrv01", instance, group, _address)];

    private RunnerConnectorRuntime Runtime(ConnectionDefinition definition, OutboundGate? gate = null, bool joined = true, SuiteClient? caller = null, IReadOnlyList<JoinedProxy>? proxies = null, bool policy = true) =>
        new(new InMemoryConnectionCatalog([definition]), new SecretResolverChain([new EnvSecretProvider(_ => null)]), new NoLogins(), new ConnectorRuntimeOptions
        {
            Outbound = gate,
            Audit = new Audit(_calls),
            OdbcProxyClient = joined ? caller ?? _runner : null,
            OdbcProxies = () => policy ? proxies ?? Joined() : null,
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

    [Theory]
    [InlineData("elsewhere", "proxy-1")]
    [InlineData(ProxyGroup, "proxy-2")]
    public async Task A_proxy_whose_certificate_is_not_the_listed_peer_is_not_read(string group, string instance)
    {
        // the list says the proxy at the address is another group's, or another instance: the certificate the address presents is not taken
        var runtime = Runtime(Definition(), proxies: Joined(group, instance));
        var hosted = await runtime.OpenAsync(Open("sales-access"), CancellationToken.None);
        await using var db = (IDatabaseConnection)hosted.Connection;
        var failure = await Refused(async () =>
        {
            await using var result = await db.QueryAsync(new DatabaseCommand("select id from orders"));
            await foreach (var _ in result.ReadBatchesAsync()) { }
        });
        Assert.Equal(new ConnectionApiFailure(ConnectionApiFailureKind.Tls, "odbc-proxy-certificate"), failure.Failure);
    }

    [Fact]
    public async Task A_proxy_named_by_its_instance_id_is_read_too()
    {
        var hosted = await Runtime(Definition(proxy: "proxy-1")).OpenAsync(Open("sales-access"), CancellationToken.None);
        await using var db = (IDatabaseConnection)hosted.Connection;
        await using var result = await db.QueryAsync(new DatabaseCommand("select id from orders"));
        await foreach (var _ in result.ReadBatchesAsync()) { }
    }

    [Fact]
    public async Task A_proxy_the_list_does_not_hold_or_holds_twice_or_no_policy_is_refused_naming_it()
    {
        var unknown = await Refused(() => Runtime(Definition(proxy: "winsrv02")).OpenAsync(Open("sales-access"), CancellationToken.None));
        Assert.Equal(new ConnectionApiFailure(ConnectionApiFailureKind.Permission, RunnerConnectorRuntime.OdbcProxyUnknown), unknown.Failure);
        Assert.Contains("'winsrv02'", unknown.Message, StringComparison.Ordinal);
        Assert.Contains("winsrv01", unknown.Message, StringComparison.Ordinal);

        var twice = await Refused(() => Runtime(Definition(), proxies: [.. Joined(), new JoinedProxy("WINSRV01", "proxy-9", ProxyGroup, _address)]).OpenAsync(Open("sales-access"), CancellationToken.None));
        Assert.Equal(RunnerConnectorRuntime.OdbcProxyUnknown, twice.Failure.Code);
        Assert.Contains("proxy-9", twice.Message, StringComparison.Ordinal);

        var none = await Refused(() => Runtime(Definition(), policy: false).OpenAsync(Open("sales-access"), CancellationToken.None));
        Assert.Equal(RunnerConnectorRuntime.OdbcProxyUnknown, none.Failure.Code);
        Assert.Contains("no policy", none.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_runner_that_has_not_joined_refuses_a_proxy_connection_naming_the_code()
    {
        var failure = await Refused(() => Runtime(Definition(), joined: false).OpenAsync(Open("sales-access"), CancellationToken.None));
        Assert.Equal(RunnerConnectorRuntime.OdbcProxyNoCertificate, failure.Failure.Code);
        Assert.Contains("sales", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_runner_of_a_group_the_policy_does_not_list_is_refused_a_proxy_source_naming_the_source_and_its_group()
    {
        // the policy lets runner group 1 read sales and nothing else: group 2 is refused sales, and group 1 is refused hr
        foreach (var (caller, source, group) in new[] { (_stranger, "sales", OtherGroup), (_runner, "hr", Group) })
        {
            var hosted = await Runtime(Definition(source: source), caller: caller).OpenAsync(Open("sales-access"), CancellationToken.None);
            await using var db = (IDatabaseConnection)hosted.Connection;
            var failure = await Refused(async () =>
            {
                await using var result = await db.QueryAsync(new DatabaseCommand("select id from orders"));
                await foreach (var _ in result.ReadBatchesAsync()) { }
            });
            Assert.Equal(OdbcProxyRules.NotAllowed, failure.Failure.Code);
            Assert.Contains($"'{source}'", failure.Message, StringComparison.Ordinal);
            Assert.Contains($"runner group {group}", failure.Message, StringComparison.Ordinal);
        }
    }
}
