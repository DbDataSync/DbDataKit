using System.Text.Json.Nodes;
using DbDataKit.Web.Trust;
using DbDataGateway.Server.Serving;

namespace DbDataGateway.Server.Management;

/// <summary>
/// The approvals of the <c>mcp</c> module on the management API, for the console's Approvals page: <c>GET /api/v1/mcp/approvals[?state=all]</c> and <c>POST /api/v1/mcp/approvals/{id}/approve|deny</c>. The person is the one the console's
/// token names, with the roles the token carries on this server; the rules are <see cref="McpApprovals"/>'s, the same as on the module's own port. An answer counts as a signed-in person's only when the console says the person
/// made the call themselves at its screen (<see cref="ValidatedToken.SignedIn"/>); a call the console makes for an agent working as the person, and the console's own token, never answer.
/// Design: docs/serving-layer.md#the-mcp-module
/// </summary>
public static class GatewayMcpManagement
{
    public const string Prefix = "/api/v1/mcp/approvals";

    /// <summary>
    /// The person a management token names, as the module's rules see them, with the token's roles. They are a signed-in person (<see cref="StoreCaller.Interactive"/>, which an answer to an approval needs) only when a console
    /// signed the token, it names a person and not the console itself, and it says the person made the call at the console's screen (<see cref="ValidatedToken.SignedIn"/>).
    /// </summary>
    public static StoreCaller PersonOf(ValidatedToken token) => new(token.SubjectId, token.SubjectName, IsAgent: false, token.Roles, Interactive: SignedIn(token));

    /// <summary>Whether the token is of a person who made the call themselves, signed in to a console: never an agent's call that the console relays, never the console's own token, never another kind of client's.</summary>
    public static bool SignedIn(ValidatedToken token) => token is { Client.Kind: ClientKind.Console, IsConsole: false, SignedIn: true };

    /// <summary>
    /// The Gateway's operations as the management API runs them for the console (<c>MapServerOperations</c>): the caller is the person the console's token names. The group's store sees them with
    /// the roles the token carries here, as its routes on this API do; the serving services see the identity home's user of that id, with their home groups, or, for a person who is not of the
    /// home, a caller that reaches no data source, as the views' screens do.
    /// </summary>
    public static GatewayOperations Operations(IServiceProvider services, Func<ValidatedToken?> token)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(token);
        T Get<T>() where T : notnull => (T)(services.GetService(typeof(T)) ?? throw new InvalidOperationException($"The Gateway has no {typeof(T).Name}."));
        var options = Get<Microsoft.Extensions.Options.IOptionsMonitor<Configuration.GatewayOptions>>();
        var state = Get<DbDataKit.State.StateDatabase>();
        var store = Hosting.GatewayStoreModule.ApiOf(options, state, Get<Secrets.SecretsRuntime>(), Get<PublishedEntityModels>(), Get<GatewayCache>());
        GatewayCaller? Serving(DbDataKit.Operations.OperationCaller caller)
        {
            var home = Get<HomeCallers>().GetAsync().AsTask().GetAwaiter().GetResult();
            if (home.UserOf(caller.Person) is { } user) return new GatewayCaller(Auth.HomePrincipals.Create(home, user, "console", options.CurrentValue));
            return new GatewayCaller(new Auth.GatewayPrincipal(token()?.SubjectName ?? caller.Person, "console", []));
        }
        return new GatewayOperations(Get<DbDataKit.Serving.IServingServices>(), Get<DbDataKit.Serving.Semantic.SemanticModels>(), store, () => Get<GatewayViewsPublishing>(),
            new DbDataKit.Views.UserViewStore(state), new GatewayOperationCallers(_ => token() is { } named ? PersonOf(named) : null, Serving));
    }

    public static async Task<(int Status, JsonNode Body)> HandleAsync(McpApprovals approvals, ValidatedToken token, string method, string path, string? body, CancellationToken cancellationToken)
    {
        var person = PersonOf(token);
        var rest = path.Length > Prefix.Length ? path[Prefix.Length..] : "";
        var query = rest.IndexOf('?') is var q and >= 0 ? rest[q..] : "";
        if (query.Length > 0) rest = rest[..rest.IndexOf('?')];
        if (rest.Length == 0)
        {
            if (method != "GET") return (405, new JsonObject { ["error"] = "The list is read with GET." });
            if (!McpApprovals.MayAnswer(person)) return (403, new JsonObject { ["error"] = "Listing approval requests needs the approver or admin role on this server." });
            return (200, new JsonObject { ["approvals"] = new JsonArray([.. approvals.List(pendingOnly: !query.Contains("state=all", StringComparison.Ordinal)).Select(a => (JsonNode)McpApprovals.Json(a))]) });
        }
        var parts = rest.Trim('/').Split('/');
        if (parts.Length == 2 && method == "POST" && parts[1] is "approve" or "deny" && Guid.TryParse(parts[0], out var id))
        {
            string? note = null;
            try { note = body is { Length: > 0 } ? JsonNode.Parse(body)?["note"]?.ToString() : null; } catch (System.Text.Json.JsonException) { }
            var decision = await approvals.DecideAsync(person, id, parts[1] == "approve", note, cancellationToken);
            return (decision.Status, decision.Body);
        }
        return (404, new JsonObject { ["error"] = "There is no such approval route." });
    }
}
