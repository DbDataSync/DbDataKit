using DbDataKit.Operations;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DbDataKit.Web.Trust;

/// <summary>
/// A server's operations offered to the console that manages it, under the management API: <c>GET /api/v1/operations</c> lists them (<see cref="OperationDescriptions.Listing"/>), and
/// <c>POST /api/v1/operations/{noun}/{verb}</c> runs one as the person the console's token names, with the roles the token gives them here, through the server's own
/// <see cref="OperationPipeline"/>. The console offers the listed operations to agents on its MCP endpoint: it applies the agent data rules, the person's approval and its audit first, and sends a call
/// here only when it may run, so the call arrives as the person's own (<see cref="OperationConnection.Web"/>) and the server's pipeline checks the operation's needs again, with the same code. A token of the console itself
/// (no person behind it) may list the operations and cannot run one.
/// Design: docs/agent-tools.md#the-consoles-mcp-endpoint
/// </summary>
public static class ServerOperations
{
    /// <summary>Where the operations are listed, under the management API prefix.</summary>
    public const string Route = "/api/v1/operations";

    /// <summary>Where one operation is run: <c>/api/v1/operations/package/publish</c>.</summary>
    public static string RouteOf(string noun, string verb) => $"{Route}/{Uri.EscapeDataString(noun)}/{Uri.EscapeDataString(verb)}";

    /// <summary>Maps the listing and one route per operation. The routes are under <see cref="ManagementAuthentication.ApiPrefix"/>, so the token check of the management API has run before them.</summary>
    /// <param name="endpoints">The server's routes.</param>
    /// <param name="catalog">The server's operations: the same ones its screens and command line call.</param>
    /// <param name="pipeline">The server's pipeline.</param>
    public static IEndpointConventionBuilder MapServerOperations(this IEndpointRouteBuilder endpoints, OperationCatalog catalog, OperationPipeline pipeline)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var group = endpoints.MapGroup(Route);
        group.MapGet("", (HttpContext context) =>
            context.ManagementTokenOrNull() is not { } token
                ? Results.Json(new { error = "Sign in first." }, statusCode: StatusCodes.Status401Unauthorized)
                : ManagementAuthorization.Authorize(token, ServerRole.Viewer).Allowed
                    ? Results.Json(OperationDescriptions.Listing(catalog.Operations))
                    : Results.Json(new { error = "Listing the operations needs the viewer role." }, statusCode: StatusCodes.Status403Forbidden));
        foreach (var operation in catalog.Operations)
            group.MapOperation($"/{operation.Noun}/{operation.Verb}", operation, pipeline, CallerOf);
        return group;
    }

    /// <summary>
    /// The person a management token names, as an operation's caller here: their id, the role names of what they hold on this server and in each project the token names (each limited by what the
    /// server lets that console grant), as their own call. Null for a request with no token, or with the console's own token, which names no person.
    /// </summary>
    public static OperationCaller? CallerOf(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.ManagementTokenOrNull() is not { IsConsole: false } token) return null;
        return new OperationCaller(token.SubjectId, OperationEndpoints.RoleNames(ManagementAuthorization.Effective(token)), OperationConnection.Web)
        {
            Grants = OperationEndpoints.ProjectGrants(token.Projects, token.Client.Ceiling),
        };
    }
}

/// <summary>
/// A server's record of its operations' calls, in its management audit (<see cref="IAuditLog"/>), in the shape of the management API's other entries: the person and the console the token names, the
/// operation as <c>project.create</c>, its target (the first object its needs name) and the rest of what it acted on, and how it ended (<c>ok</c>, or the kind of refusal and its sentence). A call the console relays for an agent arrives as the person's own, so it is
/// recorded as theirs; the console's audit names the agent and its client.
/// Design: docs/agent-tools.md#the-consoles-mcp-endpoint
/// </summary>
public sealed class ServerOperationAudit(IAuditLog audit, IHttpContextAccessor http) : IOperationAudit
{
    public void Record(OperationAuditEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var token = http.HttpContext?.ManagementTokenOrNull();
        var outcome = entry.Outcome == OperationAuditOutcomes.Ran ? "ok" : entry.Message is { } message ? $"{entry.Outcome}: {message}" : entry.Outcome;
        audit.Append(new AuditEntry(entry.At, token?.Client.Id ?? "", token?.Client.Name ?? "", entry.Caller.Person, token?.SubjectName, token?.IsConsole ?? false,
            entry.Operation.Replace(' ', '.'), entry.Target, outcome, token?.TokenId ?? "", entry.Details.Count == 0 ? null : string.Join("; ", entry.Details)));
    }
}
