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
using DbDataKit.Runner.Protocol.Server;
using DbDataKit.Secrets;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Runner.Connectors;

/// <summary>
/// What the caller of an ODBC proxy presents: its certificate, which the proxy sees in the TLS handshake (the private key stays in this process), and the credential the proxy checks against that certificate. The runtime takes both as they are given and
/// stores neither; where a host gets them from is outside the connector runtime.
/// Design: docs/odbc-proxy.md#reading-through-the-proxy
/// </summary>
public sealed record OdbcProxyCredentials(X509Certificate2 Holder, string Credential);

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

    /// <summary>The certificate and credential this runner presents to the proxy a connection with an <c>odbc_proxy</c> section names; null: the runner holds none, and such a connection is refused with the code <see cref="RunnerConnectorRuntime.OdbcProxyNoCredentials"/>.</summary>
    public Func<ConnectionDefinition, OdbcProxyCredentials?>? OdbcProxyCredentials { get; init; }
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

    /// <summary>The code of the refusal of a connection with an <c>odbc_proxy</c> section when the runner has no certificate and credential for the proxy.</summary>
    public const string OdbcProxyNoCredentials = "odbc-proxy-no-credential";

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
                _ => OpenHttp(definition, calls),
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
        if (definition.OdbcProxy is not null) return OpenOdbcProxy(definition, request, calls);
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
    /// A database connection with an <c>odbc_proxy</c> section, read through <see cref="OdbcProxyConnection"/> and not by an ODBC driver of this machine: the proxy's address is checked against the outbound list before anything connects, the connection accepts the one certificate the definition pins, and
    /// the proxy only reads. The run is named to the proxy (<c>run:&lt;id&gt;</c>) for its audit. The task holds only a handle, as for any database.
    /// Design: docs/odbc-proxy.md#reading-through-the-proxy
    /// </summary>
    private IDatabaseConnection OpenOdbcProxy(ConnectionDefinition definition, HostedOpenRequest request, HostedCalls calls)
    {
        var proxy = definition.OdbcProxy!;
        if (_options.Outbound is { } gate)
        {
            if (HostedDestinations.OdbcProxy(definition) is { } destination) gate.Check(OutboundOperation, destination);
            else if (gate.List.Restricted)
                throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Permission, "outbound-unknown"), $"The connection '{definition.Name}' was not opened: its proxy address cannot be checked against the outbound list.");
        }

        var caller = _options.OdbcProxyCredentials?.Invoke(definition)
            ?? throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Login, OdbcProxyNoCredentials),
                $"The connection '{definition.Name}' reads the source '{proxy.Source}' of an ODBC proxy, and this runner holds no certificate and credential for it.");
        var pin = proxy.Certificate["sha256:".Length..].ToLowerInvariant();
        var connection = new OdbcProxyConnection(new OdbcProxyEndpoint(new Uri(proxy.Address), pin), proxy.Source, caller.Holder, caller.Credential, onBehalfOf: "run:" + request.RunId.ToString("D"));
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

    private IHttpConnection OpenHttp(ConnectionDefinition definition, HostedCalls calls)
    {
        SocketsHttpHandler? handler = _options.HttpHandler?.Invoke();
        if (_options.Outbound is { } gate)
        {
            if (HostedDestinations.Http(definition) is { } destination) gate.Check(OutboundOperation, destination);
            // every connection the client opens goes through the gate: a redirect or a paging link to a host that is not listed is refused before it connects
            handler = gate.CreateHttpHandler(OutboundOperation, handler);
        }

        var connection = HttpConnector.Open(definition, secrets, _options.Http,
            new DbDataKit.Connections.Http.HttpConnectionOptions(InnerHandler: handler) { AllowAnyHost = _options.AllowAnyHost, AnyHostSetting = _options.AnyHostSetting });
        return new HostedHttpConnection(connection, calls);
    }

    public void CloseFailed(Guid runId, string handle, Exception error) =>
        _options.Log?.LogWarning(error, "Run {RunId}: the hosted handle {Handle} did not close cleanly.", runId, handle);
}
