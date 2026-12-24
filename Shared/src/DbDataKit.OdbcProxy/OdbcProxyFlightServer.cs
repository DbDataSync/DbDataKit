using Apache.Arrow;
using Apache.Arrow.Flight;
using Apache.Arrow.Flight.Server;
using Apache.Arrow.Ipc;
using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Database;
using DbDataKit.Connections.FlightSql;
using DbDataKit.Connectors;
using DbDataKit.Dialect;
using DbDataKit.Semantic.Ssas;
using DbDataKit.Serving.FlightSql;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace DbDataKit.OdbcProxy;

/// <summary>What a proxy's calls are checked and answered with.</summary>
public sealed record OdbcProxyServerOptions
{
    /// <summary>The compression of result streams. The default is Arrow data compression with zstd; a caller may ask for another with <see cref="OdbcProxyProtocol.CompressionHeader"/>.</summary>
    public CompressionOptions Compression { get; init; } = new();

    /// <summary>A parser that classifies a statement as a second opinion to the lexical check; it can only refuse more. Null: the lexical check alone.</summary>
    public ISqlParser? Parser { get; init; }

    /// <summary>Where each call that reaches a source is recorded, with its caller and outcome; null records nothing beyond the log.</summary>
    public IOdbcProxyAudit? Audit { get; init; }

    /// <summary>Runs queries on the Analysis Services sources of the proxy (a source whose engine is <see cref="SsasSource.Engine"/>); null: the proxy serves none, and a read of one is refused.</summary>
    public ISsasQueryRunner? Ssas { get; init; }

    // what an account may do on a source, asked once a minute: a probe is a round trip to the server
    internal System.Collections.Concurrent.ConcurrentDictionary<string, (DateTimeOffset At, string? Writes)> WritePermissions { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Where the detail of each failure of a source is kept by its id, for the operation <c>failure show</c> of the proxy's management API: the proxy's host gives the store of its process,
    /// and a proxy with none keeps them in a store of its own.
    /// </summary>
    public DbDataKit.Failures.IFailureDetails Failures { get; init; } = new DbDataKit.Failures.FailureDetailStore();

    /// <summary>The clock of the record's times.</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;
}

/// <summary>
/// The ODBC proxy's Flight server. Each call is checked in this order: the protocol version, the caller's suite certificate and the policy's rule for
/// the source it reads (<see cref="OdbcProxyAccess"/>), the source, and for a query the statement, which must be one <c>SELECT</c> (<see cref="ReadOnlyPolicy"/> with the source's
/// dialect). The source is then opened read-only, which for ODBC sets the driver's read-only access mode; the source's login is what really limits the
/// read. A query's rows stream back as compressed Arrow batches. A failure of the source reaches the caller as its classified kind and code and the id of
/// its detail in the trailers (<see cref="FailureTrailers"/>); the detail is kept by that id and the whole exception goes to the proxy's log. Every call that
/// would change data or send data is refused.
/// Design: docs/odbc-proxy.md#the-protocol
/// </summary>
public sealed class OdbcProxyFlightServer(
    OdbcProxyAccess access, IOdbcProxySources sources, OdbcProxyServerOptions options, ILogger<OdbcProxyFlightServer> log) : FlightServer
{
    public override async Task DoGet(FlightTicket ticket, FlightServerRecordBatchStreamWriter responseStream, ServerCallContext context)
    {
        CheckVersion(context);
        var query = Read<OdbcProxyQuery>(ticket.Ticket.Span);
        var (caller, source) = Authorize(context, query.Source, OdbcProxyCalls.Query);
        if (IsSsas(source))
        {
            await ServeSsasAsync(query, caller, source, responseStream, context).ConfigureAwait(false);
            return;
        }
        var provider = ProviderOf(source);
        var decision = ReadOnlyPolicy.Check(query.Sql, provider.Dialect(source.Context.Definition), options.Parser);
        if (!decision.Allowed)
        {
            log.LogWarning("ODBC proxy refused a statement of {Peer} on {Source}: {Reason}", caller.Peer, source.Name, decision.Reason);
            Record(context, caller, OdbcProxyCalls.Query, "refused: " + OdbcProxyRules.NotASelect);
            throw Refuse(StatusCode.PermissionDenied, OdbcProxyRules.NotASelect, $"The ODBC proxy runs one SELECT only, and this statement is not one: {decision.Reason}.");
        }
        if (query.BatchRows < 1)
        {
            Record(context, caller, OdbcProxyCalls.Query, "refused: " + OdbcProxyRules.BadRequest);
            throw Refuse(StatusCode.InvalidArgument, OdbcProxyRules.BadRequest, "A query's batches hold at least one row.");
        }
        var plan = CompressionPlan.Resolve(options.Compression, null, context.RequestHeaders.GetValue(OdbcProxyProtocol.CompressionHeader));
        var command = new DatabaseCommand(query.Sql, Parameters(query.Parameters), query.TimeoutSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null);

        log.LogInformation("ODBC proxy read of {Source} for {Peer}", source.Name, caller.Peer);
        try
        {
            await using var connection = await DatabaseConnector.OpenAsync(source.Context, provider, cancellationToken: context.CancellationToken).ConfigureAwait(false);
            await using var result = await connection.QueryAsync(command, Math.Min(query.BatchRows, OdbcProxyProtocol.MaxBatchRows), context.CancellationToken).ConfigureAwait(false);
            await plan.StartStreamAsync(responseStream, result.Schema, context).ConfigureAwait(false);
            await foreach (var batch in result.ReadBatchesAsync(context.CancellationToken).ConfigureAwait(false))
                await responseStream.WriteAsync(batch).ConfigureAwait(false);
            Record(context, caller, OdbcProxyCalls.Query, Ok);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not RpcException)
        {
            throw Fail(ex, source.Name, caller, context, OdbcProxyCalls.Query);
        }
    }

    public override async Task DoAction(FlightAction request, IAsyncStreamWriter<FlightResult> responseStream, ServerCallContext context)
    {
        CheckVersion(context);
        if (request.Type == OdbcProxyProtocol.ServerFactsAction)
        {
            await ServerFactsAsync(request, responseStream, context).ConfigureAwait(false);
            return;
        }
        if (request.Type != OdbcProxyProtocol.CatalogAction)
            throw Refuse(StatusCode.PermissionDenied, OdbcProxyRules.ReadOnly,
                $"The ODBC proxy has no action '{request.Type}'; it only reads, with a query or the actions '{OdbcProxyProtocol.CatalogAction}' and '{OdbcProxyProtocol.ServerFactsAction}'.");

        var catalog = Read<OdbcProxyCatalogRequest>(request.Body.Span);
        var (caller, source) = Authorize(context, catalog.Source, OdbcProxyCalls.Catalog);
        RefuseSsas(source, caller, context, OdbcProxyCalls.Catalog);
        log.LogInformation("ODBC proxy catalog read of {Source} for {Peer}", source.Name, caller.Peer);
        try
        {
            await using var connection = await DatabaseConnector.OpenAsync(source.Context, ProviderOf(source), cancellationToken: context.CancellationToken).ConfigureAwait(false);
            await foreach (var entry in connection.ReadCatalogAsync(new DatabaseCatalogRequest(catalog.Schema, catalog.Table), context.CancellationToken).ConfigureAwait(false))
            {
                var wire = new OdbcProxyCatalogEntry(entry.Catalog, entry.Schema, entry.Name, entry.Kind.ToString().ToLowerInvariant(),
                    Convert.ToBase64String(await SchemaBytesAsync(entry.Columns, context.CancellationToken).ConfigureAwait(false)), entry.PrimaryKey);
                await responseStream.WriteAsync(new FlightResult(ByteString.CopyFrom(OdbcProxyProtocol.Serialize(wire)))).ConfigureAwait(false);
            }
            Record(context, caller, OdbcProxyCalls.Catalog, Ok);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not RpcException)
        {
            throw Fail(ex, source.Name, caller, context, OdbcProxyCalls.Catalog);
        }
    }

    private async Task ServerFactsAsync(FlightAction request, IAsyncStreamWriter<FlightResult> responseStream, ServerCallContext context)
    {
        var asked = Read<OdbcProxyFactsRequest>(request.Body.Span);
        var (caller, source) = Authorize(context, asked.Source, OdbcProxyCalls.ServerFacts);
        RefuseSsas(source, caller, context, OdbcProxyCalls.ServerFacts);
        try
        {
            await using var connection = await DatabaseConnector.OpenAsync(source.Context, ProviderOf(source), cancellationToken: context.CancellationToken).ConfigureAwait(false);
            var facts = await DatabaseConnector.ReadServerFactsAsync(connection, context.CancellationToken).ConfigureAwait(false);
            await responseStream.WriteAsync(new FlightResult(ByteString.CopyFrom(OdbcProxyProtocol.Serialize(facts)))).ConfigureAwait(false);
            Record(context, caller, OdbcProxyCalls.ServerFacts, Ok);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not RpcException)
        {
            throw Fail(ex, source.Name, caller, context, OdbcProxyCalls.ServerFacts);
        }
    }

    public override async Task ListActions(IAsyncStreamWriter<FlightActionType> responseStream, ServerCallContext context)
    {
        await responseStream.WriteAsync(new FlightActionType(OdbcProxyProtocol.CatalogAction, "The tables and views of a source, each with its columns and primary key.")).ConfigureAwait(false);
        await responseStream.WriteAsync(new FlightActionType(OdbcProxyProtocol.ServerFactsAction, "What a source's database says about itself: product, version, identifier quoting and case.")).ConfigureAwait(false);
    }

    public override Task DoPut(FlightServerRecordBatchStreamReader requestStream, IAsyncStreamWriter<FlightPutResult> responseStream, ServerCallContext context) =>
        throw Refuse(StatusCode.PermissionDenied, OdbcProxyRules.ReadOnly, "The ODBC proxy only reads: it takes no data.");

    public override Task DoExchange(FlightServerRecordBatchStreamReader requestStream, FlightServerRecordBatchStreamWriter responseStream, ServerCallContext context) =>
        throw Refuse(StatusCode.PermissionDenied, OdbcProxyRules.ReadOnly, "The ODBC proxy only reads: it takes no data.");

    public override Task<FlightInfo> GetFlightInfo(FlightDescriptor request, ServerCallContext context) =>
        throw Refuse(StatusCode.Unimplemented, OdbcProxyRules.BadRequest, "The ODBC proxy answers a query's ticket with DoGet; it plans no flights.");

    public override Task<Schema> GetSchema(FlightDescriptor request, ServerCallContext context) =>
        throw Refuse(StatusCode.Unimplemented, OdbcProxyRules.BadRequest, "The ODBC proxy answers a query's ticket with DoGet; it plans no flights.");

    public override Task ListFlights(FlightCriteria request, IAsyncStreamWriter<FlightInfo> responseStream, ServerCallContext context) =>
        throw Refuse(StatusCode.Unimplemented, OdbcProxyRules.BadRequest, "The ODBC proxy lists no flights.");

    public override Task Handshake(IAsyncStreamReader<FlightHandshakeRequest> requestStream, IAsyncStreamWriter<FlightHandshakeResponse> responseStream, ServerCallContext context) =>
        throw Refuse(StatusCode.Unimplemented, OdbcProxyRules.BadRequest, "The ODBC proxy has no handshake: every call presents the caller's suite certificate in its TLS handshake.");

    private static void CheckVersion(ServerCallContext context)
    {
        var asked = context.RequestHeaders.GetValue(OdbcProxyProtocol.VersionHeader);
        if (asked != OdbcProxyProtocol.Version.ToString(System.Globalization.CultureInfo.InvariantCulture))
            throw Refuse(StatusCode.FailedPrecondition, OdbcProxyRules.Version,
                $"This ODBC proxy speaks version {OdbcProxyProtocol.Version} of its protocol; the call {(asked is null ? "named no version" : $"is of version {asked}")}.");
    }

    private (OdbcProxyCaller Caller, OdbcProxySource Source) Authorize(ServerCallContext context, string sourceName, string call)
    {
        var result = access.Decide(context.GetHttpContext().Connection.ClientCertificate, sourceName);
        if (!result.Ok)
        {
            log.LogWarning("ODBC proxy refused a call for {Source} by {Peer}: {Rule} ({Problem})", sourceName, result.Caller?.Peer ?? "an unknown caller", result.Rule, result.Problem);
            if (result.Caller is { } refused) Record(context, refused, call, "refused: " + result.Rule);
            throw result.Rule == OdbcProxyRules.NoCertificate
                ? Refuse(StatusCode.Unauthenticated, result.Rule, $"A call to the ODBC proxy presents the caller's suite certificate: {result.Problem}.")
                : Refuse(StatusCode.PermissionDenied, result.Rule!, $"The ODBC proxy refused the source '{sourceName}': {result.Problem}.");
        }

        OdbcProxySource? source;
        try
        {
            source = sources.Find(sourceName);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not RpcException)
        {
            // a source whose login the proxy cannot read, or whose file no longer loads: the caller gets the classified kind, the log the rest
            throw Fail(ex, sourceName, result.Caller!, context, call);
        }
        if (source is null)
        {
            Record(context, result.Caller!, call, "refused: " + OdbcProxyRules.UnknownSource);
            throw Refuse(StatusCode.NotFound, OdbcProxyRules.UnknownSource, $"The ODBC proxy serves no source '{sourceName}'.");
        }
        if (!source.Context.ReadOnly)
        {
            log.LogError("ODBC proxy source {Source} is not read-only; it is not served", source.Name);
            Record(context, result.Caller!, call, "refused: " + OdbcProxyRules.ReadOnly);
            throw Refuse(StatusCode.FailedPrecondition, OdbcProxyRules.ReadOnly, $"The source '{sourceName}' is not configured read-only, and the ODBC proxy serves read-only sources only.");
        }
        return (result.Caller!, source);
    }

    private static bool IsSsas(OdbcProxySource source) => string.Equals(source.Context.Definition.Engine, SsasSource.Engine, StringComparison.OrdinalIgnoreCase);

    private void RefuseSsas(OdbcProxySource source, OdbcProxyCaller caller, ServerCallContext context, string call)
    {
        if (!IsSsas(source)) return;
        Record(context, caller, call, "refused: " + OdbcProxyRules.BadRequest);
        throw Refuse(StatusCode.InvalidArgument, OdbcProxyRules.BadRequest, $"The source '{source.Name}' is an Analysis Services database, which is read with queries only: it has no catalog or server facts to ask for.");
    }

    /// <summary>
    /// A query on an Analysis Services source: the text must be a DAX, MDX or DMV query (an XMLA or TMSL command that processes or changes a model is refused), and the account the source signs in
    /// with must be one that only reads (a role that can process or change the database is refused naming what it can do). The rows stream back as Arrow batches.
    /// Design: docs/odbc-proxy.md#analysis-services-through-the-proxy
    /// </summary>
    private async Task ServeSsasAsync(OdbcProxyQuery query, OdbcProxyCaller caller, OdbcProxySource source, FlightServerRecordBatchStreamWriter responseStream, ServerCallContext context)
    {
        var runner = options.Ssas;
        if (runner is null)
        {
            Record(context, caller, OdbcProxyCalls.Query, "refused: " + OdbcProxyRules.BadRequest);
            throw Refuse(StatusCode.FailedPrecondition, OdbcProxyRules.BadRequest, $"The source '{source.Name}' is an Analysis Services database, and this proxy runs none: it has no Analysis Services client.");
        }
        if (SsasQueryGuard.Refusal(query.Sql) is { } why)
        {
            log.LogWarning("ODBC proxy refused a statement of {Peer} on {Source}: {Reason}", caller.Peer, source.Name, why);
            Record(context, caller, OdbcProxyCalls.Query, "refused: " + OdbcProxyRules.NotAQuery);
            throw Refuse(StatusCode.PermissionDenied, OdbcProxyRules.NotAQuery, $"The ODBC proxy runs a DAX, MDX or DMV query on an Analysis Services source, and this statement is not one: {why}.");
        }
        if (query.BatchRows < 1)
        {
            Record(context, caller, OdbcProxyCalls.Query, "refused: " + OdbcProxyRules.BadRequest);
            throw Refuse(StatusCode.InvalidArgument, OdbcProxyRules.BadRequest, "A query's batches hold at least one row.");
        }
        var connectionString = source.Context.Login?.ConnectionString is { IsEmpty: false } login ? login.RevealString() : source.Context.Definition.ConnectionString ?? "";
        try
        {
            var now = options.Clock.GetUtcNow();
            if (!options.WritePermissions.TryGetValue(connectionString, out var known) || now - known.At > TimeSpan.FromMinutes(1))
                options.WritePermissions[connectionString] = known = (now, await runner.WritePermissionAsync(connectionString, context.CancellationToken).ConfigureAwait(false));
            if (known.Writes is { } writes)
            {
                log.LogWarning("ODBC proxy refused the source {Source}: its account may {Writes}", source.Name, writes);
                Record(context, caller, OdbcProxyCalls.Query, "refused: " + OdbcProxyRules.ReadOnly);
                throw Refuse(StatusCode.PermissionDenied, OdbcProxyRules.ReadOnly,
                    $"The source '{source.Name}' signs in to Analysis Services with an account that may {writes}, and the ODBC proxy serves only an account that can read: give the source a role that reads.");
            }
            log.LogInformation("ODBC proxy read of {Source} for {Peer}", source.Name, caller.Peer);
            var timeout = query.TimeoutSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : (TimeSpan?)null;
            var result = await runner.RunAsync(connectionString, query.Sql, timeout, OdbcProxyProtocol.MaxSsasRows, context.CancellationToken).ConfigureAwait(false);
            var plan = CompressionPlan.Resolve(options.Compression, null, context.RequestHeaders.GetValue(OdbcProxyProtocol.CompressionHeader));
            var batches = SsasArrow.ToBatches(result, Math.Min(query.BatchRows, OdbcProxyProtocol.MaxBatchRows));
            await plan.StartStreamAsync(responseStream, batches.Schema, context).ConfigureAwait(false);
            foreach (var batch in batches.Batches) await responseStream.WriteAsync(batch).ConfigureAwait(false);
            Record(context, caller, OdbcProxyCalls.Query, Ok);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not RpcException)
        {
            throw Fail(ex, source.Name, caller, context, OdbcProxyCalls.Query);
        }
    }

    private static IDbProvider ProviderOf(OdbcProxySource source)
    {
        if (source.Provider is { } provider) return provider;
        if (ShippedConnectors.Databases.TryGet(source.Context.Definition.Engine, out var shipped)) return shipped;
        throw new InvalidOperationException($"The source '{source.Name}' is a '{source.Context.Definition.Engine}' connection, which no shipped provider opens.");
    }

    private static T Read<T>(ReadOnlySpan<byte> bytes) where T : class
    {
        try
        {
            return OdbcProxyProtocol.Deserialize<T>(bytes);
        }
        catch (InvalidDataException ex)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, ex.Message, ex), Rule(OdbcProxyRules.BadRequest));
        }
    }

    private static Dictionary<string, object?>? Parameters(IReadOnlyList<OdbcProxyParameter>? parameters)
    {
        if (parameters is null) return null;
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var parameter in parameters)
        {
            try
            {
                values[parameter.Name] = parameter.ToValue();
            }
            catch (InvalidDataException ex)
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, ex.Message, ex), Rule(OdbcProxyRules.BadRequest));
            }
        }
        return values;
    }

    private static async Task<byte[]> SchemaBytesAsync(Schema schema, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        using (var writer = new ArrowStreamWriter(buffer, schema, leaveOpen: true))
        {
            await writer.WriteStartAsync(cancellationToken).ConfigureAwait(false);
            await writer.WriteEndAsync(cancellationToken).ConfigureAwait(false);
        }
        return buffer.ToArray();
    }

    /// <summary>
    /// A source's failure as the caller gets it, at the edge of the proxy's Flight calls: through <see cref="DbDataKit.Failures.FailureLog.Fail"/>, its detail is kept by an id
    /// (<see cref="OdbcProxyServerOptions.Failures"/>), which an administrator of the proxy reads with the operation <c>failure show</c>, and the whole exception goes to the proxy's log with the id. The caller gets the classified kind and code and the id in the trailers, and words that never hold the
    /// driver's text: a classified failure's own words, or that the proxy failed.
    /// Design: docs/odbc-proxy.md#when-a-source-fails
    /// </summary>
    [DbDataKit.Failures.FailureEdge("a Flight call of the proxy")]
    private RpcException Fail(Exception ex, string source, OdbcProxyCaller caller, ServerCallContext context, string call)
    {
        var detail = DbDataKit.Failures.FailureLog.Fail(log, ex, $"{call} of the source '{source}' for {caller.Peer}", options.Failures, time: options.Clock);
        Record(context, caller, call, ex is ConnectionApiException failed ? $"failed: {failed.Failure.Kind.ToString().ToLowerInvariant()}" : "failed");
        if (ex is ConnectionApiException api && Enum.TryParse<ConnectionFailureKind>(api.Failure.Kind.ToString(), out var kind))
            return new RpcException(new Status(StatusCode.Unknown, $"{api.Message} (failure {detail.Id})", ex),
                FailureTrailers.ToTrailers(new ConnectionFailure(kind, api.Failure.Code, null).WithFailureId(detail.Id)));
        return new RpcException(new Status(StatusCode.Internal, $"The ODBC proxy failed reading the source (failure {detail.Id}).", ex),
            FailureTrailers.ToTrailers(new ConnectionFailure(ConnectionFailureKind.Other, OdbcProxyRules.Failed, null).WithFailureId(detail.Id)));
    }

    private const string Ok = "ok";

    /// <summary>Records one call of a caller with a good credential (<see cref="OdbcProxyServerOptions.Audit"/>); the run or person is the caller's word, cut to its limit and to printable characters.</summary>
    private void Record(ServerCallContext context, OdbcProxyCaller caller, string call, string outcome)
    {
        if (options.Audit is not { } audit) return;
        var stated = context.RequestHeaders.GetValue(OdbcProxyProtocol.OnBehalfOfHeader);
        var onBehalfOf = stated is null ? null : new string([.. stated.Where(c => !char.IsControl(c)).Take(OdbcProxyProtocol.MaxOnBehalfOfLength)]);
        audit.Record(new OdbcProxyRead(options.Clock.GetUtcNow(), caller, call, string.IsNullOrWhiteSpace(onBehalfOf) ? null : onBehalfOf, outcome));
    }

    private static RpcException Refuse(StatusCode code, string rule, string message) => new(new Status(code, message), Rule(rule));

    private static Grpc.Core.Metadata Rule(string rule) => new() { { OdbcProxyProtocol.RuleHeader, rule } };
}
