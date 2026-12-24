using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Config.Git;
using DbDataKit.Operations;
using DbDataKit.Outbound;
using DbDataKit.Web.Trust;

namespace DbDataGateway.Server.Management;

/// <summary>
/// The Gateway group's outbound list: <c>gateway/outbound.yaml</c> (format <c>gateway-outbound/1</c>) of the Gateway's configuration folder, its local copy of its part of the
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
    public const string FileName = "gateway/outbound.yaml";

    /// <summary>The format the file names.</summary>
    public const string Format = "gateway-outbound/1";

    /// <summary>Where an administrator edits the list, for a refusal of an <c>outbound:</c> line left in <c>server.yaml</c>.</summary>
    public const string WhereEdited = "in gateway/outbound.yaml of the Gateway's configuration (the Outbound list card of the Gateway's Settings page in the console, or the operation `outbound set` on the Gateway)";

    /// <summary>Every setting of the file.</summary>
    public static IReadOnlyDictionary<string, GroupConfigKind> Keys { get; } = new Dictionary<string, GroupConfigKind>(StringComparer.Ordinal)
    {
        [OutboundSettings.Key] = GroupConfigKind.List,
    };

    /// <summary>The file in the Gateway's copy.</summary>
    public static GroupConfigFile Open(LocalConfigCopy copy) => new(copy, FileName, Format, Keys, Check);

    /// <summary>
    /// The gate over the list in <paramref name="copy"/>, read once now, and the refresh that applies a later change of the file (the console's part, an edit on another instance) to it.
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
    /// console to take into its repository. The Gateway has no connections of its own to check yet, so nothing is cut off.
    /// </summary>
    public static OutboundOperations Operations(GatewayOutboundParts parts, Func<ValidatedToken?> token)
    {
        ArgumentNullException.ThrowIfNull(parts);
        return new OutboundOperations(parts.Gate, new OutboundOperationsOptions
        {
            Server = "the Gateway",
            Save = (_, entries) =>
            {
                var author = token() is { } held ? new ManagementCaller(held).Author : throw new OperationFailedException("The call carries no token of this Gateway.");
                var saved = parts.Store.Save(entries, author);
                parts.Refresh.Saw(parts.Store.Text());
                return saved;
            },
        });
    }

    /// <summary>Why <paramref name="text"/> is not a <c>gateway/outbound.yaml</c> the Gateway can run from, naming the file, the line and the entry; null when it is.</summary>
    public static string? Check(string text, string source)
    {
        var (values, problem) = GroupConfigFile.Parse(text, source, Format, Keys);
        if (problem is not null) return problem;
        if (values.GetValueOrDefault(OutboundSettings.Key) is IReadOnlyList<string> entries)
        {
            try { OutboundList.Parse(entries, source); }
            // recovery: the entry that is not valid is the answer, naming the file and the entry
            catch (OutboundSettingsException ex) { return ex.Message; }
        }
        return null;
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
