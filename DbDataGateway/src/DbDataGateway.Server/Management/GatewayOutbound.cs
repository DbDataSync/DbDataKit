using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Config.Git;
using DbDataKit.Connections;
using DbDataKit.Operations;
using DbDataKit.Outbound;
using DbDataKit.Web.Trust;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Data;
using DbDataGateway.Server.Secrets;

namespace DbDataGateway.Server.Management;

/// <summary>
/// The Gateway group's outbound list: <c>gateway/outbound.yaml</c> (format <c>gateway-outbound/1</c>) of the Gateway's configuration folder, its local copy of its configuration folder in the
/// console's configuration, so every instance of the group checks the same list and the console keeps it with the other services' lists. The Gateway registers one
/// <see cref="OutboundGate"/> over it for the code of its own process (the join to a console, the telemetry export); a destination that is not listed is refused before anything
/// connects, and the refusal is written to the management audit (<c>outbound.refused</c>).
/// <code>
/// schema: gateway-outbound/1
/// outbound:
///   - https://login.example.com
///   - tcp://sql01.internal:1433
/// </code>
/// Design: DbDataGateway/README.md#where-the-gateway-connects
/// </summary>
public static class GatewayOutbound
{
    /// <summary>The service a refusal names, and the host's name for the Gateway's container.</summary>
    public const string Service = "gateway";

    /// <summary>The file's path in the configuration folder.</summary>
    public static string FileName => OutboundListFile.Gateway.FileName;

    /// <summary>Where an administrator edits the list, for a refusal of an <c>outbound:</c> line left in <c>server.yaml</c>.</summary>
    public const string WhereEdited = "in gateway/outbound.yaml of the Gateway's configuration (the Outbound list card of the Gateway's Settings page in the console, or the operation `outbound set` on the Gateway)";

    /// <summary>The operation a refusal names when a query opens a data source.</summary>
    public const string ConnectOperation = "data-source.connect";

    /// <summary>The operation a refusal names when a data source is written on an address the list leaves out.</summary>
    public const string WriteOperation = "data-source.write";

    /// <summary>The audit command of a data source the list leaves out, or whose connection string names another address than the one stored, found when the Gateway checks its data sources.</summary>
    public const string ConnectionCheckCommand = "outbound.connection.check";

    /// <summary>The engines whose data sources the Gateway opens; their providers read the host and port of a connection string.</summary>
    public static readonly ProviderRegistry Providers = GatewaySources.Providers();

    /// <summary>A data source as the outbound list sees it: its engine and the address its file stores.</summary>
    public static ConnectionDefinition DefinitionOf(string name, DataSourceOptions source) => new()
    {
        Name = name,
        Engine = source.Provider,
        Address = source.AddressHost is { Length: > 0 } host ? new AddressSpec { Host = host, Port = source.AddressPort } : null,
    };

    /// <summary>
    /// The connection string a data source opens with, its secret references resolved. When a reference does not resolve now (the secrets check at the start names it, and a query on it fails with
    /// that), the string as configured: a password reference in it does not hide the host, and a whole-string reference names none.
    /// </summary>
    public static string ResolvedString(SecretsRuntime? secrets, string name, DataSourceOptions source)
    {
        if (secrets is null) return source.ConnectionString;
        try { return secrets.ResolveConnectionString($"Gateway:DataSources:{name}:ConnectionString", source.ConnectionString, source.Provider); }
        catch (SecretConfigurationException) { return source.ConnectionString; }   // recovery: the secrets check names the reference; the address is read from the string as configured
    }

    /// <summary>
    /// The Gateway's data sources that do not fit <paramref name="list"/> (<see cref="ConnectionDestinations.Problems"/>): an address the list leaves out, and no address while the list limits the
    /// Gateway; with <paramref name="compare"/>, also a connection string that names another address than the one the file stores (what the list would cut off is asked without it, since a
    /// mismatch is there whatever the list). A DuckDB file connects nowhere and is never one.
    /// </summary>
    public static IReadOnlyList<OutboundConnectionProblem> Problems(GatewayOptions options, SecretsRuntime? secrets, OutboundList list, bool compare = true)
    {
        ConnectionDefinition? Find(string name)
        {
            if (!options.DataSources.TryGetValue(name, out var source)) return null;
            var definition = DefinitionOf(name, source);
            if (!compare) definition.ConnectionString = ResolvedString(secrets, name, source);
            return definition;
        }

        return ConnectionDestinations.Problems(Providers, options.DataSources.Keys.Order(StringComparer.Ordinal), Find, list, "the Gateway",
            compare ? definition => ResolvedString(secrets, definition.Name, options.DataSources[definition.Name]) : null);
    }

    /// <summary>
    /// The check the Gateway makes of its data sources against its list: at the start, after its configuration is read again and after the list changes. A data source newly found is written to
    /// the management audit (<see cref="ConnectionCheckCommand"/>), with what is wrong.
    /// </summary>
    public static OutboundConnectionChecks Checks(GatewayOutboundParts parts, Func<GatewayOptions> options, SecretsRuntime? secrets, Func<IAuditLog?> audit, Microsoft.Extensions.Logging.ILogger? log = null) =>
        new(() => Problems(options(), secrets, parts.Gate.List),
            problem => audit()?.Append(new AuditEntry(DateTimeOffset.UtcNow, DbDataKit.State.Api.StateAuditLog.ServerItself, "the Gateway", DbDataKit.Hosting.Startup.SuiteServices.Gateway.Program, null, false,
                ConnectionCheckCommand, "data-source " + problem.Connection, "refused", "", problem.Problem)),
            "The Gateway's data sources", log);

    /// <summary>
    /// Refuses a query's data source before it connects when the list does not allow where it goes: a connection string that names another host or port than the file stores is refused naming
    /// both, and an address off the list naming it; while the list limits the Gateway, a string whose address cannot be read is refused too. Each refusal of an address is audited by the gate with
    /// <see cref="ConnectOperation"/>. A DuckDB file connects nowhere and is never refused.
    /// </summary>
    /// <exception cref="Grpc.Core.RpcException">PermissionDenied, with what was refused: the data source may not be opened.</exception>
    public static void CheckConnect(OutboundGate gate, string name, DataSourceOptions source, string connectionString)
    {
        if (!Providers.TryGet(source.Provider, out var provider) || provider.Composer.OpensLocalFile) return;
        var stored = ConnectionDestinations.Stored(DefinitionOf(name, source));
        var inString = ConnectionDestinations.InString(Providers, source.Provider, connectionString);
        try
        {
            if (stored is { } s && inString is { } a && s != a) gate.RefuseMismatch(ConnectOperation, name, s, a);
            if ((inString ?? stored) is { } destination) gate.Check(ConnectOperation, destination);
        }
        catch (OutboundRefusedException refused) { throw new Grpc.Core.RpcException(new Grpc.Core.Status(Grpc.Core.StatusCode.PermissionDenied, refused.Message, refused)); }
        if (inString is null && stored is null && gate.List.Restricted)
            throw new Grpc.Core.RpcException(new Grpc.Core.Status(Grpc.Core.StatusCode.PermissionDenied,
                $"The data source '{name}' was not opened: its connection string names no host and port the Gateway can read, so it cannot be checked against the outbound list. Give the data source an address."));
    }

    /// <summary>The file in the Gateway's copy.</summary>
    public static GroupConfigFile Open(LocalConfigCopy copy) => new(copy, FileName, OutboundListFile.Gateway.Format, OutboundListFile.Keys, OutboundListFile.Gateway.Check);

    /// <summary>Why <paramref name="text"/> is not a <c>gateway/outbound.yaml</c> the Gateway can run from, naming the file, the line and the entry; null when it is.</summary>
    public static string? Check(string text, string source) => OutboundListFile.Gateway.Check(text, source);

    /// <summary>
    /// The gate over the list in <paramref name="copy"/>, read once now, and the refresh that applies a later change of the file (the console's configuration folder, an edit on another instance) to it.
    /// Refusals go to <see cref="GatewayOutboundParts.Audit"/>'s target, which the Gateway sets once its audit exists. A file that does not read fails with
    /// <see cref="GroupConfigException"/> or <see cref="OutboundSettingsException"/>, naming the file, the line and the entry.
    /// </summary>
    public static GatewayOutboundParts Create(LocalConfigCopy copy)
    {
        var store = new GroupOutboundList(Open(copy));
        var text = store.Text();
        var audit = new OutboundAuditLater();
        var gate = new OutboundGate(GroupOutboundList.Read(text), Service, audit);
        var refresh = new GroupOutboundRefresh(store, gate, OutboundSettings.DefaultRefresh);
        refresh.Saw(text);
        return new GatewayOutboundParts(gate, store, refresh, audit);
    }

    /// <summary>
    /// <c>outbound show|check|set</c> over the Gateway's list: a change is stored in <c>gateway/outbound.yaml</c> in the name of the person the management token of the call names, for the
    /// console to take into its repository. A list that cuts off a data source is refused until it is confirmed, and the data sources are checked again after a change.
    /// </summary>
    /// <param name="parts">The Gateway's gate and list; null only to describe the operations with no Gateway running.</param>
    /// <param name="token">The management token of the call being run.</param>
    /// <param name="connections">The data sources a list would leave out; null when there is nothing to check.</param>
    /// <param name="checks">The check of the data sources, run again after a change and shown on the card.</param>
    public static OutboundOperations Operations(GatewayOutboundParts? parts, Func<ValidatedToken?> token, Func<OutboundList, IReadOnlyList<OutboundConnectionProblem>>? connections = null,
        OutboundConnectionChecks? checks = null)
    {
        return new OutboundOperations(parts?.Gate!, new OutboundOperationsOptions
        {
            Server = "the Gateway",
            Connections = connections,
            Flagged = checks is null ? null : () => checks.Current,
            Changed = checks is null ? null : checks.Run,
            Save = (_, entries) =>
            {
                var author = token() is { } held ? new ManagementCaller(held).Author : throw new OperationFailedException("The call carries no token of this Gateway.");
                var saved = parts!.Store.Save(entries, author);
                parts.Refresh.Saw(parts.Store.Text());
                return saved;
            },
        });
    }
}

/// <summary>The Gateway's gate, the stored list it reads, the refresh that applies a change, and where its refusals are audited.</summary>
public sealed record GatewayOutboundParts(OutboundGate Gate, GroupOutboundList Store, GroupOutboundRefresh Refresh, OutboundAuditLater Audit);

/// <summary>Logs each refusal as a warning, then hands it to the management audit.</summary>
public sealed class LoggedOutboundAudit(IOutboundAudit inner, Microsoft.Extensions.Logging.ILogger log) : IOutboundAudit
{
    public void Refused(OutboundRefusal refusal)
    {
        Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(log, "Outbound refused: the {Service} service may not connect to {Destination} for {Operation}.", refusal.Service,
            new OutboundDestination(refusal.Host, refusal.Port).ToString(), refusal.Operation);
        inner.Refused(refusal);
    }
}

/// <summary>
/// The Gateway's outbound list on its management API, for the Outbound list card of its Settings page: <c>GET /api/v1/outbound</c> (viewer), <c>POST /api/v1/outbound/check</c> and
/// <c>PUT /api/v1/outbound</c> (administrator), each running one of the operations <c>outbound show|check|set</c> as the caller, so the screen, the console's agents and the
/// pipeline's audit see one thing. The body of <c>PUT</c> is <c>{"entries": [...] | null, "confirm": true}</c>.
/// </summary>
public sealed class GatewayOutboundManagement(OutboundOperations operations, IAuditLog? audit)
{
    public const string Route = GatewayManagement.Prefix + "/outbound";

    public static bool Handles(string route) => route is Route or Route + "/check";

    public async Task<ManagementResult> HandleAsync(string method, string route, string? body, ManagementCaller caller, CancellationToken cancellation)
    {
        Operation? operation = (method, route) switch
        {
            ("GET", Route) => operations.Show,
            ("POST", Route + "/check") => operations.Check,
            ("PUT", Route) => operations.Set,
            _ => null,
        };
        if (operation is null) return ManagementResult.Problem(405, "The outbound list is read with GET, checked with POST .../check and replaced with PUT.");
        if (caller.OperationCaller() is not { } person) return ManagementResult.Problem(401, "Sign in first.");
        JsonNode? input;
        try { input = method == "GET" ? new JsonObject() : string.IsNullOrWhiteSpace(body) ? null : JsonNode.Parse(body); }
        // recovery: a body that is not JSON is the caller's mistake, answered with what the body is
        catch (JsonException) { return ManagementResult.Problem(400, "The body is {\"entries\": [\"https://api.example.com\", ...]}, or {\"entries\": null} to allow every destination."); }
        var pipeline = new OperationPipeline(new OperationPipelineOptions { Audit = audit is null ? null : new GatewayOperationAudit(audit, caller) });
        var result = await pipeline.InvokeAsync(operation, person, input, cancellation: cancellation);
        if (result.Error is not { } error) return ManagementResult.Ok(result.Output!);
        var answer = error.Answer();
        answer["kind"] = error.Kind;
        return new ManagementResult(error.Kind switch
        {
            OperationErrorKinds.Input => 400,
            OperationErrorKinds.Failed => error.Reason is null ? 400 : OperationEndpoints.StatusOf(error),
            OperationErrorKinds.Caller => 401,
            _ => 403,
        }, answer);
    }
}
