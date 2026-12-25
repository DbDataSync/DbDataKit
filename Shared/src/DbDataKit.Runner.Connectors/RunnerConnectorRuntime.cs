using DbDataKit.Connectors.Hosted;
using DbDataKit.Connections;
using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Database;
using DbDataKit.Connections.Api.Files;
using DbDataKit.Connections.Api.Http;
using DbDataKit.Connectors;
using DbDataKit.Dialect;
using DbDataKit.OdbcProxy;
using DbDataKit.Outbound;
using DbDataKit.Runner.Connections;
using DbDataKit.Jobs.Http;
using DbDataKit.Jobs.Testing;
using DbDataKit.Runner.Protocol.Server;
using DbDataKit.Secrets;
using DbDataKit.State;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Runner.Connectors;


/// <summary>What the runner's connector runtime is given besides the connections and secrets: the outbound gate, the audit, the log and the settings.</summary>
public sealed record ConnectorRuntimeOptions
{
    /// <summary>The service's outbound gate: every connection is checked against its list before it is opened, and every HTTP connection at each connect. Null: nothing is checked (a host with no outbound list).</summary>
    public OutboundGate? Outbound { get; init; }

    public IHostedCallAudit? Audit { get; init; }

    public ILogger? Log { get; init; }

    public TimeProvider Time { get; init; } = TimeProvider.System;

    public HostedHandleLimits Limits { get; init; } = new();

    /// <summary>A parser that classifies a statement on a read-only binding besides the lexical check; it can only refuse more. Null: the lexical check alone.</summary>
    public ISqlParser? SqlParser { get; init; }

    /// <summary>The rate limit, retries and dry run of HTTP connections (<see cref="OutsideHttpOptions"/>); null takes the DbDataKit.Jobs library's defaults.</summary>
    public OutsideHttpOptions? Http { get; init; }

    /// <summary>Opens a file store's connection; null: the shipped connector (<see cref="FileConnector.OpenAsync"/>). A test gives a folder's store.</summary>
    public Func<ConnectionDefinition, ISecretResolver, CancellationToken, Task<IFilesConnection>>? OpenFiles { get; init; }

    /// <summary>Whether an open HTTP connection (<c>hosts.extra: ["*"]</c>) may be opened; false: it is refused naming <see cref="AnyHostSetting"/>.</summary>
    public bool AllowAnyHost { get; init; }

    /// <summary>The setting that allows open HTTP connections, as a refusal names it.</summary>
    public string AnyHostSetting { get; init; } = HostedConnectionSettings.AllowAnyHostSetting;

    /// <summary>The HTTP handler under the outbound gate's checks; null: a new one per connection. A test gives its own.</summary>
    public Func<SocketsHttpHandler>? HttpHandler { get; init; }

    /// <summary>Where a recorded run's HTTP exchanges are kept (<see cref="StateHttpRecordings"/>); null: a run is never recorded, whatever it was started with.</summary>
    public IHttpRecordingSink? Recordings { get; init; }

    /// <summary>Replaces each secret the process knows in the text a recording keeps; null: the process's redactor (<see cref="DbDataKit.Secrets.Redactor.Process"/>).</summary>
    public Func<string, string>? Redact { get; init; }

    /// <summary>The most bytes of bodies one slot's recording keeps in a run.</summary>
    public long RecordingMaxBytes { get; init; } = HttpRecorder.DefaultMaxBytes;

    /// <summary>The runner's suite client, which presents its suite certificate to the proxy a connection with an <c>odbc_proxy</c> section names; null: the runner has not joined, and such a connection is refused with the code <see cref="RunnerConnectorRuntime.OdbcProxyNoCertificate"/>.</summary>
    public DbDataKit.Trust.SuiteClient? OdbcProxyClient { get; init; }

    /// <summary>The ODBC proxies joined to the console, from the policy the runner holds (<see cref="DbDataKit.Trust.PublishedPolicy.Proxies"/>); null while it holds none. A connection names its proxy from this list.</summary>
    public Func<IReadOnlyList<DbDataKit.Trust.JoinedProxy>?>? OdbcProxies { get; init; }
}

/// <summary>
/// The connector runtime of the Runner: it opens the connection a slot of a run is bound to, with the login the runner holds, and hands the protocol host a connection whose every call is checked, traced and audited. The task's
/// process gets a handle and never the login.
/// <list type="bullet">
/// <item>The binding: the slot's connection must be of a kind that serves the connection API asked for; a <c>write</c> login on a read-only connection is refused, and a read-only binding (the connection's <c>access: readonly</c> or a
/// <c>read</c> login) refuses writes on every call (<see cref="HostedDatabaseConnection"/>, <see cref="HostedFilesConnection"/>, <see cref="HostedHttpConnection"/>).</item>
/// <item>The outbound list: a database's stored address is compared with the host and port in its secret connection string (<see cref="IConnectionStringComposer.ReadEndpoint"/>), a mismatch is refused naming both, and the address is
/// checked against the list; a file store's server likewise; an HTTP connection's address when it opens, and every connection its client opens (redirects and paging links included) through the gate's handler.</item>
/// <item>Each call and each refusal is a span, a log line and an audit record (<see cref="HostedCall"/>).</item>
/// </list>
/// </summary>
public sealed class RunnerConnectorRuntime(IConnectionCatalog catalog, ISecretResolver secrets, ISlotResolver slots, ConnectorRuntimeOptions? options = null) : IConnectorRuntime
{
    /// <summary>The operation the outbound gate names when it refuses a hosted connection.</summary>
    public const string OutboundOperation = "connection.hosted";

    /// <summary>The code of the refusal of a connection with an <c>odbc_proxy</c> section when the runner holds no suite certificate.</summary>
    public const string OdbcProxyNoCertificate = "odbc-proxy-no-certificate";

    /// <summary>The code of the refusal of a connection with an <c>odbc_proxy</c> section whose proxy is not one joined proxy of the console's list the runner holds.</summary>
    public const string OdbcProxyUnknown = OdbcProxyEndpoint.UnknownProxy;

    private readonly ConnectorRuntimeOptions _options = options ?? new ConnectorRuntimeOptions();

    public HostedHandleLimits Limits => _options.Limits;

    public async Task<HostedConnection> OpenAsync(HostedOpenRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ConnectionDefinition? definition;
        try { definition = catalog.Find(request.Connection); }
        catch (InvalidDataException e) { throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Other, "connection-unreadable"), $"The connection '{request.Connection}' bound to the slot '{request.Slot}' cannot be read: {e.Message}", e); }

        var kind = definition?.KindName;
        var engine = kind == ConnectionKinds.Database ? definition!.Engine : kind ?? "";
        var readOnly = definition?.Access == AccessMode.Readonly || request.Role == "read";
        var binding = new HostedBinding(request.RunId, request.Task, request.Slot, request.Connection, request.Api, engine, readOnly, request.DryRun);
        var calls = new HostedCalls(binding, _options.Audit, _options.Log, _options.Time);
        var started = _options.Time.GetTimestamp();
        try
        {
            if (definition is null)
                throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.NotFound, "connection-unknown"), $"The slot '{request.Slot}' is bound to the connection '{request.Connection}', which this runner does not know.");
            var serves = kind == ConnectionKinds.Database ? DatabaseApi.Id : kind == ConnectionKinds.Http ? HttpApi.Id : ConnectionKinds.IsFileStore(kind) ? FilesApi.Id : null;
            if (serves != request.Api)
                throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Unsupported, "api-mismatch"),
                    $"The slot '{request.Slot}' is bound to the connection '{request.Connection}', a {kind} connection, which {(serves is null ? "no connection API serves" : $"serves {serves}")}; the task asked for {request.Api}.");
            if (request.Role == "write" && definition.Access == AccessMode.Readonly)
                throw Refusals.ReadOnly(binding, "a write login");

            IAsyncDisposable connection = request.Api.Name switch
            {
                "database" => await OpenDatabaseAsync(definition, request, calls, ct).ConfigureAwait(false),
                "files" => await OpenFilesAsync(definition, calls, ct).ConfigureAwait(false),
                _ => OpenHttp(definition, request, calls),
            };
            calls.Record("open", null, HostedCallOutcome.Succeeded, null, default, _options.Time.GetElapsedTime(started), null);
            return new HostedConnection(connection, request.Api, request.Connection, engine, readOnly);
        }
        catch (Exception e) when (Opened(e) is { } failure)
        {
            var outcome = failure.Failure.Kind == ConnectionApiFailureKind.Permission ? HostedCallOutcome.Refused : HostedCallOutcome.Failed;
            calls.Record("open", null, outcome, failure.Failure.Code, default, _options.Time.GetElapsedTime(started), outcome == HostedCallOutcome.Refused ? failure.Message : null);
            if (ReferenceEquals(failure, e)) throw;
            throw failure;
        }
    }

    /// <summary>What an open that did not succeed is, as the task sees it: a refusal of the outbound list, a login the runner could not resolve, or the connector's classified failure.</summary>
    private static ConnectionApiException? Opened(Exception e) => e switch
    {
        SlotResolutionException resolution => new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Login, "login-unresolved"), resolution.Message, resolution),
        _ => HostedCalls.Classify(e),
    };

    private async Task<IDatabaseConnection> OpenDatabaseAsync(ConnectionDefinition definition, HostedOpenRequest request, HostedCalls calls, CancellationToken ct)
    {
        if (definition.OdbcProxy is not null) return await OpenOdbcProxyAsync(definition, request, calls, ct).ConfigureAwait(false);
        if (!ShippedConnectors.Databases.TryGet(definition.Engine, out var provider))
            throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Unsupported, "engine-not-shipped"),
                $"The connection '{definition.Name}' is a `{definition.Engine}` connection, which no shipped connector opens (they open {string.Join(", ", ShippedConnectors.Databases.Engines)}).");
        // the login, resolved in the runner's own process by the same rules as ResolveConnection: a read request never gets the write login
        var grant = await slots.ResolveAsync(request.Slot, request.Connection, request.Role, ct).ConfigureAwait(false);
        CheckDatabase(definition, grant.ConnectionStringSecret ?? definition.ConnectionString, provider);
        var role = request.Role switch { "read" => LoginRole.Read, "write" => LoginRole.Write, _ => LoginRole.Default };
        var mode = Enum.TryParse<AuthMode>(grant.AuthMode, true, out var parsed) ? parsed : AuthMode.None;
        using var login = new ResolvedLogin(role, mode, "runner:" + grant.Connection)
        {
            UserName = grant.User,
            KerberosAccount = grant.KerberosAccount,
            Password = grant.Password is null ? null : SecretValue.From(grant.Password),
            ConnectionString = grant.ConnectionStringSecret is null ? null : SecretValue.From(grant.ConnectionStringSecret),
            Token = grant.Token is null ? null : SecretValue.From(grant.Token),
        };
        var connection = await DatabaseConnector.OpenAsync(new ConnectionContext { Definition = definition, Login = login, Role = role }, provider, new DatabaseConnectorOptions { Command = "hosted:" + request.Slot }, ct).ConfigureAwait(false);
        return new HostedDatabaseConnection(connection, calls, provider.Dialect(definition), _options.SqlParser);
    }

    /// <summary>
    /// A database connection with an <c>odbc_proxy</c> section, read through <see cref="OdbcProxyConnection"/> and not by an ODBC driver of this machine. The proxy the section names is found in the console's list of joined proxies
    /// that the runner's policy carries, which gives its address and the peer its certificate names; its address is checked against the outbound list before anything connects, the runner presents its suite certificate and accepts
    /// only that proxy's, and the proxy only reads. The run is named to the proxy (<c>run:&lt;id&gt;</c>) for its audit. The task holds only a handle, as for any database.
    /// Design: docs/odbc-proxy.md#reading-through-the-proxy
    /// </summary>
    private async Task<IDatabaseConnection> OpenOdbcProxyAsync(ConnectionDefinition definition, HostedOpenRequest request, HostedCalls calls, CancellationToken ct)
    {
        var section = definition.OdbcProxy!;
        var caller = _options.OdbcProxyClient
            ?? throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Login, OdbcProxyNoCertificate),
                $"The connection '{definition.Name}' reads the source '{section.Source}' of the ODBC proxy '{section.Proxy}', and this runner holds no suite certificate to present to it: it has not joined a console.");
        var (proxy, problem) = DbDataKit.Trust.JoinedProxy.Find(_options.OdbcProxies?.Invoke(), section.Proxy);
        if (proxy is null)
            throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Permission, OdbcProxyUnknown),
                $"The connection '{definition.Name}' reads the source '{section.Source}' through the ODBC proxy '{section.Proxy}', and {problem}.");
        if (_options.Outbound is { } gate && OutboundDestination.FromUri(proxy.Address) is { } destination) gate.Check(OutboundOperation, destination);

        OdbcProxyConnection connection;
        try { connection = await OdbcProxyConnection.OpenAsync(caller, OdbcProxyEndpoint.Of(proxy), section.Source, onBehalfOf: "run:" + request.RunId.ToString("D"), ct: ct).ConfigureAwait(false); }
        catch (InvalidOperationException ex)
        {
            throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Login, OdbcProxyNoCertificate),
                $"The connection '{definition.Name}' reads the source '{section.Source}' of the ODBC proxy '{section.Proxy}', and this runner cannot present its suite certificate: {ex.Message}", ex);
        }
        return new HostedDatabaseConnection(connection, calls, ShippedConnectors.Databases.TryGet(definition.Engine, out var odbc) ? odbc.Dialect(definition) : DialectCatalog.Builtin.Get(EngineId.Ansi), _options.SqlParser);
    }

    /// <summary>
    /// The address a database connection goes to, checked before it is opened: the host and port in its secret connection string must be the ones stored with it (a mismatch is refused naming both), and the address must be on the
    /// outbound list. A connection string the engine cannot read an address from is refused while the list limits the runner.
    /// </summary>
    private void CheckDatabase(ConnectionDefinition definition, string? connectionString, IDbProvider provider)
    {
        if (_options.Outbound is not { } gate) return;
        var stored = HostedDestinations.Database(definition);
        var inString = connectionString is null ? null : provider.Composer.ReadEndpoint(connectionString) is { } e ? new OutboundDestination(e.Host, e.Port) : (OutboundDestination?)null;
        if (stored is { } s && inString is { } a && s != a)
        {
            try { gate.RefuseMismatch(OutboundOperation, definition.Name, s, a); }
            catch (OutboundRefusedException refused) { throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Permission, "outbound-mismatch"), refused.Message, refused); }
        }

        if ((inString ?? stored) is { } destination) gate.Check(OutboundOperation, destination);
        else if (connectionString is not null && gate.List.Restricted)
            throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Permission, "outbound-unknown"),
                $"The connection '{definition.Name}' was not opened: its connection string names no host and port the runner can read, so it cannot be checked against the outbound list. Give the connection an address.");
    }

    private async Task<IFilesConnection> OpenFilesAsync(ConnectionDefinition definition, HostedCalls calls, CancellationToken ct)
    {
        if (_options.Outbound is { } gate)
        {
            if (HostedDestinations.FileStore(definition) is { } destination) gate.Check(OutboundOperation, destination);
            else if (gate.List.Restricted)
                throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Permission, "outbound-unknown"),
                    $"The connection '{definition.Name}' was not opened: it names no server the runner can check against the outbound list.");
        }

        var open = _options.OpenFiles ?? ((d, s, token) => FileConnector.OpenAsync(d, s, new FileConnectorOptions { Log = _options.Log }, token));
        return new HostedFilesConnection(await open(definition, secrets, ct).ConfigureAwait(false), calls);
    }

    private IHttpConnection OpenHttp(ConnectionDefinition definition, HostedOpenRequest request, HostedCalls calls)
    {
        SocketsHttpHandler? handler = _options.HttpHandler?.Invoke();
        if (_options.Outbound is { } gate)
        {
            if (HostedDestinations.Http(definition) is { } destination) gate.Check(OutboundOperation, destination);
            // every connection the client opens goes through the gate: a redirect or a paging link to a host that is not listed is refused before it connects
            handler = gate.CreateHttpHandler(OutboundOperation, handler);
        }

        var recorder = Recorder(request);
        var connection = HttpConnector.Open(definition, secrets, _options.Http,
            new DbDataKit.Connections.Http.HttpConnectionOptions(InnerHandler: handler) { AllowAnyHost = _options.AllowAnyHost, AnyHostSetting = _options.AnyHostSetting, Observer = recorder });
        if (recorder is not null) connection = new RecordedHttpConnection(connection, recorder, r => SaveAsync(request, definition, r));
        return new HostedHttpConnection(connection, calls);
    }

    /// <summary>
    /// The recorder of a run started with recording on, or null. A run in the production channel is never recorded, however it was started: what it sends and gets is production's data, and a recording is
    /// meant to become a file of a project.
    /// Design: docs/integrations.md#recordings-from-a-trial-run
    /// </summary>
    private HttpRecorder? Recorder(HostedOpenRequest request)
    {
        if (!request.RecordHttp || _options.Recordings is null) return null;
        if (DbDataKit.Connections.Bindings.BindingSet.IsProduction(request.Task.Channel))
        {
            _options.Log?.LogWarning("Run {RunId}: the slot {Slot} is not recorded, because the run is in the production channel '{Channel}'.", request.RunId, request.Slot, request.Task.Channel);
            return null;
        }

        return new HttpRecorder(_options.Redact ?? DbDataKit.Secrets.Redactor.Process.Redact, _options.RecordingMaxBytes);
    }

    /// <summary>Hands a closed connection's recording to the sink. A failure to keep it is logged and never fails the run, nor replaces an error of the connection's own close.</summary>
    private async Task SaveAsync(HostedOpenRequest request, ConnectionDefinition definition, HttpRecorder recorder)
    {
        try
        {
            var endpoint = definition.Endpoint is { } e && !EndpointTemplate.IsHidden(e) && !EndpointTemplate.Names(e).Any() ? e : null;
            await _options.Recordings!.SaveAsync(request.RunId, request.Slot, request.Connection, recorder.Recording(endpoint), recorder.Truncated, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            // recovery: a recording is for the run's page only; the run goes on without it, and the log says why
            _options.Log?.LogWarning(e, "Run {RunId}: the recording of the slot {Slot} could not be kept.", request.RunId, request.Slot);
        }
    }

    public void CloseFailed(Guid runId, string handle, Exception error) =>
        _options.Log?.LogWarning(error, "Run {RunId}: the hosted handle {Handle} did not close cleanly.", runId, handle);
}
