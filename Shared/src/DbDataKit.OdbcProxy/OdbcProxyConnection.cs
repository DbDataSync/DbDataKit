using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using Apache.Arrow;
using Apache.Arrow.Flight;
using Apache.Arrow.Flight.Client;
using Apache.Arrow.Ipc;
using DbDataKit.Connections;
using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Database;
using DbDataKit.Connections.FlightSql;
using DbDataKit.Dialect;
using Grpc.Core;
using Grpc.Net.Client;

namespace DbDataKit.OdbcProxy;

/// <summary>
/// Where a proxy listens, the group it belongs to and, when the caller named a joined proxy, its instance: a caller accepts a proxy whose suite
/// certificate chains to the suite's root and names that group (and that instance).
/// </summary>
public sealed record OdbcProxyEndpoint(Uri Address, string Group, string? Instance = null)
{
    /// <summary>The code of a caller's refusal, before anything connects, of a connection that names a proxy no joined proxy answers to (or two do, or the caller holds no list).</summary>
    public const string UnknownProxy = "odbc-proxy-unknown";

    /// <summary>The name the console lists the proxy under, which a failure's words name the proxy by; null when the endpoint was not taken from the list.</summary>
    public string? Name { get; init; }

    /// <summary>What a caller expects of the proxy's certificate.</summary>
    public DbDataKit.Trust.SuiteExpectation Expect => Instance is { } instance
        ? DbDataKit.Trust.SuiteExpectation.Exactly(DbDataKit.Trust.SuiteName.Of(DbDataKit.Trust.SuiteKinds.Proxy, Group, instance))
        : DbDataKit.Trust.SuiteExpectation.Exactly(DbDataKit.Trust.SuiteKinds.Proxy, Group);

    /// <summary>The joined proxy <paramref name="proxy"/> as the published policy lists it: its Flight listener, and only its own certificate taken.</summary>
    public static OdbcProxyEndpoint Of(DbDataKit.Trust.JoinedProxy proxy)
    {
        ArgumentNullException.ThrowIfNull(proxy);
        return new(proxy.Address, proxy.Group, proxy.Instance) { Name = proxy.Name };
    }
}

/// <summary>
/// One source of a proxy as a database connection (the database connection API): queries and the catalog are read through the proxy, and a write or a
/// statement is refused here with <see cref="ConnectionApiFailureKind.Permission"/>, since the proxy only reads. Every call presents the caller's suite
/// certificate in the TLS handshake and accepts only a proxy of the endpoint's group whose certificate chains to the suite's root; the proxy reads the
/// source when the console's policy lets the caller's group read it. A failure is a
/// <see cref="ConnectionApiException"/>: a source's failure keeps the kind and code the proxy classified it with, and a refusal of the proxy has the
/// rule it named as its code (<see cref="OdbcProxyRules"/>).
/// Design: docs/odbc-proxy.md#the-protocol
/// </summary>
public sealed class OdbcProxyConnection : IDatabaseConnection
{
    private readonly GrpcChannel _channel;
    private readonly FlightClient _client;
    private readonly string _source;
    private readonly string? _compression;
    private readonly string? _onBehalfOf;
    private readonly string _keptBy;

    /// <param name="endpoint">The proxy's address and group.</param>
    /// <param name="source">The source to read.</param>
    /// <param name="handler">The caller's TLS: its suite certificate presented, the proxy's checked (<see cref="OpenAsync"/> makes it).</param>
    /// <param name="compression">The compression to ask for (<see cref="OdbcProxyProtocol.CompressionHeader"/>); null takes the proxy's.</param>
    /// <param name="onBehalfOf">The run or person the caller reads for (<see cref="OdbcProxyProtocol.OnBehalfOfHeader"/>), which the proxy records with each read; null names none.</param>
    public OdbcProxyConnection(OdbcProxyEndpoint endpoint, string source, SocketsHttpHandler handler, string? compression = null, string? onBehalfOf = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentNullException.ThrowIfNull(handler);
        _source = source;
        _compression = compression;
        _onBehalfOf = onBehalfOf;
        _keptBy = KeptBy(endpoint);
        handler.EnableMultipleHttp2Connections = true;
        _channel = GrpcChannel.ForAddress(endpoint.Address, new GrpcChannelOptions { HttpHandler = handler, DisposeHttpClient = true, MaxReceiveMessageSize = OdbcProxyListener.MaxMessageBytes });
        _client = new FlightClient(_channel);
    }

    /// <summary>A connection to <paramref name="source"/> of the proxy at <paramref name="endpoint"/>, made with the caller's <paramref name="client"/>.</summary>
    public static async Task<OdbcProxyConnection> OpenAsync(DbDataKit.Trust.SuiteClient client, OdbcProxyEndpoint endpoint, string source, string? compression = null, string? onBehalfOf = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(endpoint);
        return new OdbcProxyConnection(endpoint, source, await client.HandlerAsync(endpoint.Expect, ct: ct).ConfigureAwait(false), compression, onBehalfOf);
    }

    /// <summary>The proxy reads data sources through ODBC drivers.</summary>
    public string Engine => EngineNames.Odbc;

    public async Task<IDatabaseResult> QueryAsync(DatabaseCommand command, int batchRows = 8192, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentOutOfRangeException.ThrowIfLessThan(batchRows, 1);
        var parameters = command.Parameters?.Select(p => OdbcProxyParameter.From(p.Key, p.Value)).ToList();
        var query = new OdbcProxyQuery(_source, command.Text, parameters, Math.Min(batchRows, OdbcProxyProtocol.MaxBatchRows),
            command.Timeout is { } timeout ? (int)Math.Ceiling(timeout.TotalSeconds) : null);
        var call = _client.GetStream(new FlightTicket(OdbcProxyProtocol.Serialize(query)), Headers(), null, cancellationToken);
        try
        {
            FlightIpcDecompression.Enable(call.ResponseStream);
            // the first message carries the schema; reading it also brings a refusal or the source's failure
            var schema = await call.ResponseStream.Schema.ConfigureAwait(false);
            return new Result(call, schema, _keptBy);
        }
        catch (RpcException ex)
        {
            call.Dispose();
            throw Failure(ex, _keptBy);
        }
        catch
        {
            call.Dispose();
            throw;
        }
    }

    public async IAsyncEnumerable<DatabaseCatalogEntry> ReadCatalogAsync(DatabaseCatalogRequest? request = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var body = OdbcProxyProtocol.Serialize(new OdbcProxyCatalogRequest(_source, request?.Schema, request?.Table));
        using var call = _client.DoAction(new FlightAction(OdbcProxyProtocol.CatalogAction, body), Headers(), null, cancellationToken);
        var results = call.ResponseStream.ReadAllAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);
        await using (results.ConfigureAwait(false))
        {
            while (true)
            {
                try
                {
                    if (!await results.MoveNextAsync().ConfigureAwait(false)) yield break;
                }
                catch (RpcException ex)
                {
                    throw Failure(ex, _keptBy);
                }
                yield return Entry(OdbcProxyProtocol.Deserialize<OdbcProxyCatalogEntry>(results.Current.Body.Span));
            }
        }
    }

    /// <summary>What the source's database says about itself: product, version, and how its driver quotes identifiers and cases names.</summary>
    public async Task<DbDataKit.Metadata.ServerFacts> ReadServerFactsAsync(CancellationToken cancellationToken = default)
    {
        var body = OdbcProxyProtocol.Serialize(new OdbcProxyFactsRequest(_source));
        using var call = _client.DoAction(new FlightAction(OdbcProxyProtocol.ServerFactsAction, body), Headers(), null, cancellationToken);
        try
        {
            await foreach (var result in call.ResponseStream.ReadAllAsync(cancellationToken).ConfigureAwait(false))
                return OdbcProxyProtocol.Deserialize<DbDataKit.Metadata.ServerFacts>(result.Body.Span);
        }
        catch (RpcException ex)
        {
            throw Failure(ex, _keptBy);
        }
        throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Other, "odbc-proxy-no-facts"), "The ODBC proxy answered no facts for the source.");
    }

    public Task<long> WriteAsync(DatabaseTable table, IAsyncEnumerable<RecordBatch> batches, CancellationToken cancellationToken = default) =>
        throw ReadOnly($"writing to {table}");

    public Task<long> ExecuteAsync(DatabaseCommand command, CancellationToken cancellationToken = default) =>
        throw ReadOnly("a statement");

    public ValueTask DisposeAsync()
    {
        _channel.Dispose();
        return ValueTask.CompletedTask;
    }

    private static ConnectionApiException ReadOnly(string what) =>
        new(new ConnectionApiFailure(ConnectionApiFailureKind.Permission, OdbcProxyRules.ReadOnly), $"The ODBC proxy only reads: {what} is not sent to it.");

    private Grpc.Core.Metadata Headers()
    {
        var headers = new Grpc.Core.Metadata
        {
            { OdbcProxyProtocol.VersionHeader, OdbcProxyProtocol.Version.ToString(CultureInfo.InvariantCulture) },
        };
        if (_compression is { Length: > 0 }) headers.Add(OdbcProxyProtocol.CompressionHeader, _compression);
        if (_onBehalfOf is { Length: > 0 }) headers.Add(OdbcProxyProtocol.OnBehalfOfHeader, _onBehalfOf);
        return headers;
    }

    private static DatabaseCatalogEntry Entry(OdbcProxyCatalogEntry entry)
    {
        using var reader = new ArrowStreamReader(new MemoryStream(Convert.FromBase64String(entry.Columns)));
        var kind = Enum.TryParse<DatabaseObjectKind>(entry.Kind, ignoreCase: true, out var parsed) ? parsed : DatabaseObjectKind.Table;
        return new DatabaseCatalogEntry(entry.Catalog, entry.Schema, entry.Name, kind, reader.Schema, entry.PrimaryKey);
    }

    /// <summary>How a failure's words name the proxy that keeps its detail: by the name the console lists it under, else by its address.</summary>
    private static string KeptBy(OdbcProxyEndpoint endpoint) => $"the ODBC proxy '{endpoint.Name ?? endpoint.Address.Authority}'";

    /// <summary>
    /// A failed call as the connection API reports it: a refusal of the proxy with its rule as the code, a source's failure with the kind and code the
    /// proxy classified it with, the proxy out of reach or its certificate not one of the suite. A source's failure names the id of the detail the proxy
    /// kept, and the proxy (<paramref name="keptBy"/>), whose administrator reads it with <c>failure show</c>: its inner exception is a
    /// <see cref="ConnectionFailureException"/> with that id, so the detail the caller's own service keeps of the failure, and the words it answers with,
    /// name it too. The call's exception is the innermost one.
    /// Design: docs/odbc-proxy.md#when-a-source-fails
    /// </summary>
    internal static ConnectionApiException Failure(RpcException ex, string keptBy)
    {
        if (ex.Trailers.GetValue(OdbcProxyProtocol.RuleHeader) is { } rule)
            return new ConnectionApiException(new ConnectionApiFailure(KindOfRule(rule), rule), ex.Status.Detail, ex);
        if (FailureTrailers.FromTrailers(ex.Trailers, new EngineId(EngineNames.Odbc), keptBy) is { } failure)
        {
            var kind = Enum.TryParse<ConnectionApiFailureKind>(failure.Kind.ToString(), out var parsed) ? parsed : ConnectionApiFailureKind.Other;
            var api = new ConnectionApiFailure(kind, failure.Code ?? failure.Kind.ToString().ToLowerInvariant());
            return failure.FailureId is null
                ? new ConnectionApiException(api, ex)
                : new ConnectionApiException(api, $"{api} (failure {failure.FailureId} of {keptBy})", new ConnectionFailureException(failure, ex));
        }
        if (Causes(ex).Any(e => e is AuthenticationException))
            return new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Tls, "odbc-proxy-certificate"), "The ODBC proxy did not present a suite certificate of the group the connection names, or refused the caller's: " + string.Join(" ", Causes(ex).OfType<AuthenticationException>().Select(e => e.Message)), ex);
        return ex.StatusCode switch
        {
            StatusCode.Unavailable => new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Network, "odbc-proxy-unreachable"), ex),
            StatusCode.DeadlineExceeded => new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Timeout, "odbc-proxy-deadline"), ex),
            StatusCode.Cancelled => new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Other, "odbc-proxy-cancelled"), ex),
            _ => new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Other, "odbc-proxy-" + ex.StatusCode.ToString().ToLowerInvariant()), ex),
        };
    }

    private static ConnectionApiFailureKind KindOfRule(string rule) => rule switch
    {
        OdbcProxyRules.NoCertificate => ConnectionApiFailureKind.Login,
        OdbcProxyRules.NotAllowed or OdbcProxyRules.NotASelect or OdbcProxyRules.ReadOnly => ConnectionApiFailureKind.Permission,
        OdbcProxyRules.UnknownSource => ConnectionApiFailureKind.NotFound,
        OdbcProxyRules.Version => ConnectionApiFailureKind.Unsupported,
        _ => ConnectionApiFailureKind.Syntax,
    };

    private static IEnumerable<Exception> Causes(RpcException ex)
    {
        for (Exception? e = ex.Status.DebugException; e is not null; e = e.InnerException) yield return e;
    }

    /// <summary>A query's rows while they stream from the proxy; disposing it ends the call.</summary>
    private sealed class Result(FlightRecordBatchStreamingCall call, Schema schema, string keptBy) : IDatabaseResult
    {
        public Schema Schema { get; } = schema;

        public async IAsyncEnumerable<RecordBatch> ReadBatchesAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            while (true)
            {
                bool more;
                try
                {
                    more = await call.ResponseStream.MoveNext(cancellationToken).ConfigureAwait(false);
                }
                catch (RpcException ex)
                {
                    throw Failure(ex, keptBy);
                }
                if (!more) yield break;
                yield return call.ResponseStream.Current;
            }
        }

        public ValueTask DisposeAsync()
        {
            call.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
