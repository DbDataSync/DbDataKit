using System.Collections.Concurrent;
using System.ComponentModel;
using System.Text.Json.Nodes;
using DbDataKit.Agents;
using DbDataKit.Cli;
using DbDataKit.Operations;
using DbDataKit.State;
using DbDataKit.Web;
using DbDataKit.Web.Auth;
using DbDataKit.Web.Trust;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Server;

/// <summary>The input of <c>approval status</c>.</summary>
public sealed record ApprovalStatusInput([property: Description("The request's id, as the tool that waits for the person gave it.")] string Id);

/// <summary>Where one step that waited for the person stands, and what came of it once it ran.</summary>
/// <param name="Id">The request's id.</param>
/// <param name="Status"><c>pending</c>, <c>approved</c>, <c>denied</c> or <c>expired</c>.</param>
/// <param name="Tool">The tool the agent called.</param>
/// <param name="Preview">The line the person was shown.</param>
/// <param name="Ran">Whether the step ran: null while it waits or after a no.</param>
/// <param name="Output">What the step gave, as JSON text, on the first read within 24 hours of the run (held in memory only, so a restart also loses it); null otherwise.</param>
/// <param name="Error">Why the approved step did not run, or how it failed; null otherwise.</param>
public sealed record ApprovalStatus(string Id, string Status, string Tool, string Preview, bool? Ran, string? Output, string? Error);

/// <summary>
/// The console's MCP endpoint (<c>POST /mcp</c>): the console's operations, and those of the servers it manages (<see cref="ConsoleServerOperations"/>), as MCP tools over streamable HTTP, for an agent
/// that connects through one of the person's MCP clients. A server's operation runs through the same steps here and is then sent to that server as the person, where the server checks their roles. The agent signs in with the
/// client's token as a bearer token and every tool runs as that person, with their role here, through the console's <see cref="OperationPipeline"/>: the agent data rules of the client and of the
/// call's channel hold, and a step whose traits ask for the person's approval does not run at once. It waits in the person's inbox on the Agents page and the agent is told the request's id. When the
/// person approves it there, the console runs the step once, as the person is then; a no, or no answer within a day, means it never runs. <c>approval status</c> tells the agent where its request stands.
/// The transport is the Gateway's (<see cref="McpHttp"/>): one JSON answer per POST, no stream and no session, so a step the policy asks about once per session asks every time here.
/// Design: docs/agent-tools.md#the-consoles-mcp-endpoint
/// </summary>
public sealed class ConsoleMcp(IServiceProvider services, OperationPipeline pipeline, ConsoleAgents agents, IUserAccounts users, ConsoleServerOperations servers, McpClientConnections external, ILogger<ConsoleMcp> logger, TimeProvider? time = null, IHostRoles? roles = null)
{
    /// <summary>Where the endpoint answers.</summary>
    public const string Path = "/mcp";

    /// <summary>The origin of the steps the endpoint puts in the inbox: the one of every outside agent's step, so the inbox shows them as an outside agent's.</summary>
    public const string Origin = "mcp";

    /// <summary>The version the endpoint's steps carry in the inbox; the endpoint answers only the steps that carry it.</summary>
    public const string RequestVersion = "mcp/1";

    /// <summary>How long what an approved step gave is held for the agent when it does not read it.</summary>
    public static readonly TimeSpan OutputKeptFor = TimeSpan.FromHours(24);

    // what an approved step gave, and when it ran, for the agent's approval status: kept in memory only, so an invitation link or a list of people is never written
    // to the agents' record, and only until the agent's first read or for OutputKeptFor, so a link is not held longer than the agent needs it
    private readonly ConcurrentDictionary<Guid, (string Output, DateTimeOffset RanAt)> _outputs = new();
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>The operation that tells an agent where a step it asked for stands.</summary>
    public Operation<ApprovalStatusInput, ApprovalStatus> Status => new("approval", "status", "Says where a step that waits for your approval stands: waiting, approved (and what it gave), denied or expired",
        EffectClass.OfflineOnly, (caller, input, _) => Task.FromResult(StatusOf(caller, input.Id)))
    { Needs = [Need.OnServer(OperationRoles.Viewer)], TargetInput = ["id"] };

    /// <summary>What a call without a token of an MCP client reads.</summary>
    public const string NoClientToken = "A token of one of your MCP clients is needed, as a bearer token (Authorization: Bearer ddk_...). It is a token of the identity home that the console issued for the client (the Agents page, MCP clients); a token made at the home for anything else does not sign in here, and an expired or revoked one does not either.";

    /// <summary>The start of the tokens the console made for MCP clients before the identity home made them.</summary>
    public const string RetiredClientTokenPrefix = "ddka_";

    /// <summary>What a call with one of those tokens reads.</summary>
    public const string RetiredClientToken = "Tokens that start with 'ddka_' are no longer accepted: the tokens of MCP clients are now tokens of the identity home, starting with 'ddk_'. Issue the client a new token on the Agents page (MCP clients) and use it in place of the old one.";

    /// <summary>Answers one POST to the endpoint.</summary>
    public async Task<IResult> PostAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (AgentClientClaims.ClientOf(context.User) is not { } client)
        {
            if (context.User.Identity?.IsAuthenticated == true)
                return Results.Json(new { error = "The console's MCP endpoint is for an MCP client: sign in with a token of one of your MCP clients, as a bearer token." }, statusCode: StatusCodes.Status403Forbidden);
            context.Response.Headers.WWWAuthenticate = "Bearer realm=\"dbdatakit-mcp\"";
            var sent = context.Request.Headers.Authorization.ToString();
            if (sent.StartsWith("Bearer " + RetiredClientTokenPrefix, StringComparison.Ordinal))
                return Results.Json(new { error = RetiredClientToken }, statusCode: StatusCodes.Status401Unauthorized);
            return Results.Json(new { error = NoClientToken }, statusCode: StatusCodes.Status401Unauthorized);
        }
        if (OperationActions.CallerOf(context.RequestServices.GetRequiredService<CurrentUser>()) is not { } person)
            return Results.Json(new { error = "The token signs in as nobody." }, statusCode: StatusCodes.Status401Unauthorized);
        var caller = AgentClientClaims.Caller(context.User, person);
        var inbox = new Inbox(agents.Store, caller.Person, client);
        return await McpHttp.AnswerAsync(context, async (message, cancellation) =>
        {
            try
            {
                var mcp = new OperationMcp(new OperationCatalog(await OfferedAsync(cancellation)), pipeline, ConsoleSettings.Product, ConsoleHost.Version)
                {
                    CallerFor = servers.CallerOn,
                    Instructions = "Each tool is one operation of the dbdatakit console, or of a server it manages (the tool's name ends with 'on' and the server), run as the person who connected you, "
                        + "with their role there. A tool that changes something does not run at once: it waits for that person's approval on the console's Agents page, and you are given the request's id. "
                        + "Ask approval_status with that id to see whether it ran and what it gave.",
                };
                return await mcp.HandleAsync(message, caller, inbox, session: null, cancellation);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "The console's MCP endpoint failed to answer a message for {Person} through {Client}", caller.Person, client);
                return new JsonObject
                {
                    ["jsonrpc"] = "2.0", ["id"] = (message as JsonObject)?["id"]?.DeepClone(),
                    ["error"] = new JsonObject { ["code"] = -32603, ["message"] = "The console failed to answer this call. Its log has the details." },
                };
            }
        });
    }

    /// <summary>True for a step the endpoint put in the inbox: the console runs it when the person approves it.</summary>
    public static bool Owns(ApprovalRow row) => row is { Origin: Origin, AgentVersion: RequestVersion, ConversationId: null };

    /// <summary>
    /// Runs a step the person just approved, once: the caller is the person as they are now (their role, their account enabled), through the client that asked, so the role, the agent data rules and the
    /// input are checked again. What came of it is recorded with the agents' record (the outcome, never the output) and is what <c>approval status</c> answers.
    /// </summary>
    public async Task<(bool Ran, string? Error)> RunApprovedAsync(ApprovalRow row, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(row);
        (bool, string?) Outcome(string kind, bool ran, string? error)
        {
            agents.Store.RecordAudit(null, null, kind, row.Person, row.Agent, row.AgentVersion, Origin, row.Tool, row.Arguments, $"{row.Id:D}: {error ?? "ran"}");
            return (ran, error);
        }
        if ((await OfferedAsync(cancellation)).FirstOrDefault(o => o.ToolName == row.Tool) is not { } operation)
            return Outcome(AgentEventKinds.ToolFailed, false, $"The console no longer offers '{row.Tool}'. Nothing ran.");
        if (users.Get(row.Person) is not { Enabled: true } user)
            return Outcome(AgentEventKinds.ToolRefused, false, "The person who approved it cannot sign in any more. Nothing ran.");
        // the client that asked, and the external model connection it is registered through, as they are now: a client removed since (or its connection) runs nothing
        if (agents.Store.ClientNamed(row.Person, row.Agent) is not { } client)
            return Outcome(AgentEventKinds.ToolRefused, false, $"The MCP client '{row.Agent}' that asked for it was removed. Nothing ran.");
        if (external.StateOf(client.Connection) != ExternalConnectionState.Usable)
            return Outcome(AgentEventKinds.ToolRefused, false, $"The external model connection '{client.Connection}' of the MCP client '{row.Agent}' is gone or does not read. Nothing ran.");
        var caller = servers.CallerOn(operation, OperationActions.CallerOf(user.Id, roles?.RolesOf(user.Id) ?? ServerRole.None, OperationConnection.McpClient) with { Via = row.Agent, ModelConnection = client.Connection });
        JsonNode? input;
        try { input = JsonNode.Parse(row.Arguments ?? "{}"); }
        catch (System.Text.Json.JsonException ex)
        {
            logger.LogWarning(ex, "The input kept with the approved step {Request} does not read", row.Id);
            return Outcome(AgentEventKinds.ToolFailed, false, "The input kept with the step does not read. Nothing ran.");
        }
        OperationResult result;
        try { result = await pipeline.InvokeAsync(operation, caller, input, new Answered(row.Note), session: null, cancellation); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The approved step {Request} ({Tool}) failed", row.Id, row.Tool);
            return Outcome(AgentEventKinds.ToolFailed, false, $"'{operation.Name}' failed. The console's log has the details.");
        }
        if (result.Error is { } error)
            return Outcome(error.Kind == OperationErrorKinds.Failed ? AgentEventKinds.ToolFailed : AgentEventKinds.ToolRefused, false, error.Text);
        DropStaleOutputs();
        _outputs[row.Id] = (result.Output!.ToJsonString(), _time.GetUtcNow());
        return Outcome(AgentEventKinds.ToolCalled, true, null);
    }

    /// <summary>What the endpoint offers: the console's own operations, then those of the servers it manages (<see cref="ConsoleServerOperations"/>).</summary>
    public async Task<IReadOnlyList<Operation>> OfferedAsync(CancellationToken cancellation) => [.. ConsoleOperations.All(services), .. await servers.AllAsync(cancellation)];

    private ApprovalStatus StatusOf(OperationCaller caller, string id)
    {
        agents.ExpireOld();
        if (!Guid.TryParse(id, out var guid) || agents.Store.Approval(guid) is not { } row || !Owns(row) || !string.Equals(row.Person, caller.Person, StringComparison.Ordinal))
            throw new OperationFailedException($"There is no request '{id}' of yours.") { Reason = OperationFailures.NotFound };
        if (row.Status != "approved") return new ApprovalStatus(id, row.Status, row.Tool, row.Preview, null, null, null);
        var prefix = row.Id.ToString("D") + ": ";
        var outcome = agents.Store.Audit(person: row.Person, origin: Origin, limit: 500)
            .Where(a => a.Detail is { } d && d.StartsWith(prefix, StringComparison.Ordinal) && a.Kind is AgentEventKinds.ToolCalled or AgentEventKinds.ToolFailed or AgentEventKinds.ToolRefused)
            .OrderByDescending(a => a.OccurredAt).FirstOrDefault();
        if (outcome is null) return new ApprovalStatus(id, row.Status, row.Tool, row.Preview, false, null, "It was approved and did not run: ask for it again.");
        return outcome.Kind == AgentEventKinds.ToolCalled
            ? new ApprovalStatus(id, row.Status, row.Tool, row.Preview, true, TakeOutput(row.Id), null)
            : new ApprovalStatus(id, row.Status, row.Tool, row.Preview, false, null, outcome.Detail![prefix.Length..]);
    }

    // the output of a step that ran, removed as it is read so a second read has none; one held past OutputKeptFor is dropped instead
    private string? TakeOutput(Guid request)
    {
        DropStaleOutputs();
        return _outputs.TryRemove(request, out var held) && _time.GetUtcNow() - held.RanAt < OutputKeptFor ? held.Output : null;
    }

    private void DropStaleOutputs()
    {
        var now = _time.GetUtcNow();
        foreach (var (request, held) in _outputs)
            if (now - held.RanAt >= OutputKeptFor) _outputs.TryRemove(request, out _);
    }

    /// <summary>Puts an agent's step in the person's inbox, as an outside agent's step through the client.</summary>
    private sealed class Inbox(AgentStore store, string person, string client) : IOperationApprovalQueue
    {
        public Task<string> QueueAsync(OperationApprovalPrompt prompt, CancellationToken cancellation)
        {
            var tool = prompt.Operation.Replace(' ', '_').Replace('-', '_');
            var preview = prompt.Rule is null ? prompt.Preview : $"{prompt.Preview} (asked by {prompt.Rule})";
            var arguments = prompt.Input.ToJsonString();
            var id = store.RequestApproval(null, person, client, RequestVersion, Origin, tool, preview, arguments, string.Join(", ", prompt.Traits.Names()));
            store.RecordAudit(null, null, AgentEventKinds.Asked, person, client, RequestVersion, Origin, tool, arguments, preview);
            return Task.FromResult(id.ToString("D"));
        }
    }

    /// <summary>The person's yes, given in the inbox before the step runs.</summary>
    private sealed class Answered(string? note) : IOperationApprover
    {
        public Task<ApprovalDecision> AskAsync(OperationApprovalPrompt prompt, CancellationToken cancellation) => Task.FromResult(new ApprovalDecision(true, note));
    }
}
