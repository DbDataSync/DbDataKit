using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Operations;
using DbDataKit.Serving;
using DbDataKit.Serving.Semantic;
using DbDataKit.State;
using DbDataKit.Views;
using DbDataKit.Web.Trust;
using DbDataGateway.Server.Auth;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Hosting;
using DbDataGateway.Server.Secrets;
using Microsoft.Extensions.Options;

namespace DbDataGateway.Server.Serving;

/// <summary>One call of a tool: who asked, and with what. A tool that runs after approval is called with the requester again, as they are then.</summary>
public sealed record McpCall(StoreCaller Caller, JsonObject Arguments, CancellationToken CancellationToken);

/// <summary>
/// A tool the <c>mcp</c> module offers (plan 20 O12). A tool that only reads runs at once, as the caller. A tool with an <see cref="Effect"/> never runs when an agent calls it: <see cref="Summary"/> says in words what it would do,
/// <see cref="Check"/> refuses a caller who could not do it anyway (so a request that could never run is not put to a person), and <see cref="Run"/> is called only after a person approved the request.
/// </summary>
public sealed record McpTool(string Name, string Description, JsonObject InputSchema, bool Effect, Func<McpCall, Task<JsonNode>> Run, Func<JsonObject, string>? Summary = null, Func<StoreCaller, JsonObject, string?>? Check = null);

/// <summary>What a decision on an approval answers (the route's status and body).</summary>
public sealed record McpDecision(int Status, JsonNode Body)
{
    public static McpDecision Error(int status, string message) => new(status, new JsonObject { ["error"] = message });
}

/// <summary>
/// The approvals of the <c>mcp</c> module, in the group's state (the <c>agents</c> module's <c>approval</c> and <c>audit_event</c> tables, plan 27a AG15: the same store the console's agents use, origin <c>mcp</c>): a step with an effect is written as pending
/// with who asked, the tool, the arguments and a sentence about it; it runs only when a person answers yes, and then exactly once (the first answer stands, <see cref="AgentStore.Answer"/>; a second one, or an answer after the step expired, changes nothing).
/// The person who answers is never the requester and never an agent (a service account); they hold the approver or the admin role on this server. A step nobody answers within <paramref name="window"/> is expired, and an expired or denied step never runs.
/// A step is at-most-once: when the instance stops between the answer and the run, the step is recorded as approved and was not run, and the agent asks again.
/// </summary>
public sealed class McpApprovals(StateDatabase state, Func<StoreCallers> callers, IReadOnlyDictionary<string, McpTool> tools, TimeSpan window)
{
    public const string Origin = "mcp";
    private const string Version = "mcp/1";

    /// <summary>The audit kinds, the ones the agents' audit uses (<c>AgentEventKinds</c>).</summary>
    private static class Kinds
    {
        public const string ToolCalled = "tool-called", ToolRefused = "tool-refused", ToolFailed = "tool-failed", Asked = "approval-asked", Approved = "approval-approved", Denied = "approval-denied";
    }
    private const int DetailLimit = 4000;

    private readonly AgentStore _store = new(state);

    public TimeSpan Window => window;

    /// <summary>Records the step as waiting for a person and returns its id.</summary>
    public Guid Request(StoreCaller caller, McpTool tool, JsonObject arguments)
    {
        ExpireStale();
        var summary = tool.Summary?.Invoke(arguments) ?? $"Run {tool.Name}.";
        var text = arguments.ToJsonString();
        var id = _store.RequestApproval(null, caller.UserId, caller.Name ?? caller.UserId, Version, Origin, tool.Name, summary, text, caller.IsAgent ? "write, agent" : "write");
        _store.RecordAudit(null, null, Kinds.Asked, caller.UserId, caller.Name ?? caller.UserId, Version, Origin, tool.Name, text, summary);
        return id;
    }

    /// <summary>Marks every step that waited longer than the window expired (a person's answer to it then counts for nothing).</summary>
    public int ExpireStale() => _store.ExpireApprovals(window);

    /// <summary>The steps waiting for a person, or every step, newest first; for an approver.</summary>
    public IReadOnlyList<ApprovalRow> List(bool pendingOnly)
    {
        ExpireStale();
        return [.. _store.Approvals(pendingOnly, null, 200).Where(a => a.Origin == Origin)];
    }

    /// <summary>One step of the module, or null.</summary>
    public ApprovalRow? Get(Guid id)
    {
        ExpireStale();
        return _store.Approval(id) is { Origin: Origin } row ? row : null;
    }

    public static bool MayAnswer(StoreCaller person) => !person.IsAgent && (person.Holds(ServerRole.Approver) || person.Holds(ServerRole.Admin));

    /// <summary>
    /// A person's answer. Refused (403) for an agent, for the requester and for a person without the approver or admin role; 404 for a step this module does not know; 409 when the step is not waiting any more (answered or expired).
    /// An approval runs the tool as the requester (their roles as they are now), once, and answers with what it gave.
    /// </summary>
    public async Task<McpDecision> DecideAsync(StoreCaller by, Guid id, bool approve, string? note, CancellationToken cancellationToken)
    {
        ExpireStale();
        if (_store.Approval(id) is not { Origin: Origin } row) return McpDecision.Error(404, "There is no such approval request.");
        if (by.IsAgent) return McpDecision.Error(403, "An agent cannot answer an approval request: a person does.");
        if (string.Equals(by.UserId, row.Person, StringComparison.Ordinal)) return McpDecision.Error(403, "The one who asked cannot answer their own request: another person does.");
        if (!by.Interactive) return McpDecision.Error(403, "An approval is given by a person who signed in (at the console's Approvals page, or with an access token the identity home issued), not with a personal access token, a service account's token or an agent's call through the console: a token can be handed to an agent.");
        if (!MayAnswer(by)) return McpDecision.Error(403, "Answering an approval request needs the approver or admin role on this server.");
        if (row.Status != "pending") return McpDecision.Error(409, $"The request is {row.Status}; it cannot be answered any more.");
        if (!_store.Answer(id, approve, by.UserId, note, anyPerson: true)) return McpDecision.Error(409, "The request was answered or expired just now; it cannot be answered any more.");
        var who = by.Name ?? by.UserId;
        _store.RecordAudit(null, null, approve ? Kinds.Approved : Kinds.Denied, row.Person, row.Agent, row.AgentVersion, Origin, row.Tool, row.Arguments, $"{id:D}: {who} ({by.UserId}){(string.IsNullOrWhiteSpace(note) ? "" : ": " + note)}");
        if (!approve) return new McpDecision(200, new JsonObject { ["id"] = id.ToString("D"), ["status"] = "denied" });
        return new McpDecision(200, await RunAsync(row, cancellationToken));
    }

    private async Task<JsonNode> RunAsync(ApprovalRow row, CancellationToken cancellationToken)
    {
        var node = new JsonObject { ["id"] = row.Id.ToString("D"), ["status"] = "approved" };
        string Record(string kind, string detail)
        {
            _store.RecordAudit(null, null, kind, row.Person, row.Agent, row.AgentVersion, Origin, row.Tool, row.Arguments, $"{row.Id:D}: {Limit(detail)}");
            return detail;
        }
        try
        {
            if (!tools.TryGetValue(row.Tool, out var tool)) { node["ran"] = false; node["error"] = Record(Kinds.ToolFailed, $"The tool '{row.Tool}' is not offered any more."); return node; }
            if (callers().CallerFor(row.Person) is not { } requester) { node["ran"] = false; node["error"] = Record(Kinds.ToolFailed, "The one who asked is not an enabled user of the identity home any more."); return node; }
            if (tool.Check?.Invoke(requester, JsonNode.Parse(row.Arguments ?? "{}") as JsonObject ?? []) is { } refusal) { node["ran"] = false; node["error"] = Record(Kinds.ToolRefused, refusal); return node; }
            var result = await tool.Run(new McpCall(requester, JsonNode.Parse(row.Arguments ?? "{}") as JsonObject ?? [], cancellationToken));
            Record(Kinds.ToolCalled, result.ToJsonString());
            node["ran"] = true;
            node["result"] = result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            node["ran"] = false;
            node["error"] = Record(Kinds.ToolFailed, ex.Message);
        }
        return node;
    }

    private static string Limit(string text) => text.Length <= DetailLimit ? text : text[..DetailLimit] + "...";

    /// <summary>What an agent sees of its own request: the status, and once it was approved what the run gave (from the audit).</summary>
    public JsonObject StatusFor(StoreCaller asker, Guid id)
    {
        if (Get(id) is not { } row || !string.Equals(row.Person, asker.UserId, StringComparison.Ordinal)) return new JsonObject { ["error"] = "There is no such approval request of yours." };
        var node = new JsonObject { ["id"] = id.ToString("D"), ["status"] = row.Status, ["tool"] = row.Tool, ["summary"] = row.Preview };
        if (row.Status == "approved")
        {
            var prefix = id.ToString("D") + ": ";
            var outcome = _store.Audit(person: row.Person, kind: null, origin: Origin, limit: 500).Where(a => a.Detail is { } d && d.StartsWith(prefix, StringComparison.Ordinal) && a.Kind is Kinds.ToolCalled or Kinds.ToolFailed or Kinds.ToolRefused)
                .OrderByDescending(a => a.OccurredAt).FirstOrDefault();
            if (outcome is null) node["ran"] = false;
            else
            {
                node["ran"] = outcome.Kind == Kinds.ToolCalled;
                var text = outcome.Detail![prefix.Length..];
                if (outcome.Kind == Kinds.ToolCalled) node["result"] = TryParse(text); else node["error"] = text;
            }
        }
        return node;
    }

    private static JsonNode? TryParse(string text)
    {
        try { return JsonNode.Parse(text); } catch (JsonException) { return JsonValue.Create(text); }
    }

    public static JsonObject Json(ApprovalRow row) => new()
    {
        ["id"] = row.Id.ToString("D"), ["status"] = row.Status, ["tool"] = row.Tool, ["summary"] = row.Preview, ["asked_by"] = row.Person, ["agent"] = row.Agent,
        ["arguments"] = row.Arguments is null ? null : TryParse(row.Arguments), ["asked_at"] = row.RequestedAt.ToString("O"), ["answered_at"] = row.AnsweredAt?.ToString("O"), ["answered_by"] = row.AnsweredBy, ["note"] = row.Note,
    };
}

/// <summary>
/// The tools of the <c>mcp</c> module: the Gateway's operations (<see cref="GatewayOperations"/>) under their own tool names, each run through the Gateway's <see cref="OperationPipeline"/> as the
/// agent's call for the person the token names. A tool whose operation changes something waits in the module's own inbox (<see cref="McpApprovals"/>): before it is put to a person the pipeline checks the
/// role and the input, and a draft is checked as it would be saved, so a request that could never run is refused at once; once a person approves it, the operation runs through the pipeline again.
/// Design: docs/serving-layer.md#the-mcp-module
/// </summary>
public static class McpTools
{
    /// <summary>What the module's agents are told they run through, as the pipeline's caller names it: the module itself, since its tokens name no MCP client.</summary>
    public const string Via = "mcp";

    /// <summary>
    /// The operations the module offers, in the order of its tool list, each under the operation's own tool name (<see cref="Operation.ToolName"/>, <c>semantic_model_query</c>), the name the console
    /// offers it under with <c>_on_&lt;server&gt;</c> after it; for a change, the sentence a person reads in the inbox.
    /// </summary>
    private static readonly (string Operation, Func<JsonObject, string>? Summary)[] Offered =
    [
        ("semantic-model list", null),
        ("semantic-model describe", null),
        ("semantic-model query", null),
        ("semantic-model explain", null),
        ("semantic-model members", null),
        ("view list", null),
        ("entity-model list", null),
        ("entity-model describe", null),
        ("entity-row list", null),
        ("entity-row show", null),
        ("entity-row history", null),
        ("entity-row write",
            arguments => $"Write {(arguments["changes"] as JsonArray)?.Count ?? 0} change(s) to the master data model '{arguments["model"]}'{(arguments["description"] is { } why ? ": " + why : "")}."),
        ("entity-draft list", null),
        ("entity-draft show", null),
        ("entity-draft discard", arguments => $"Remove the draft '{arguments["draft"]}' of the master data model '{arguments["model"]}', with every write it holds."),
        ("entity-draft submit", arguments => $"Submit the draft '{arguments["draft"]}' of the master data model '{arguments["model"]}' as a change request{(arguments["description"] is { } why ? ": " + why : "")}."),
        ("change-request list", null),
        ("change-request show", null),
        ("view validate", null),
        ("dashboard draft", arguments => $"Save a dashboard '{arguments["name"]}' ('{arguments["document"]?["title"]}') as a draft of the one who asked."),
        ("report draft", arguments => $"Save a report '{arguments["name"]}' ('{arguments["document"]?["title"]}') as a draft of the one who asked."),
        ("layout add", arguments => $"Add the layout '{arguments["layout"]?["name"]}' to the {arguments["kind"]} '{arguments["name"]}'."),
        ("view pin", arguments => $"Pin the widget '{arguments["widget_id"]}' to the dashboard '{arguments["dashboard"]}'."),
    ];

    /// <summary>
    /// The module's pipeline: no agent data rules yet, every operation that changes something asks, so it waits in the module's inbox, and a list of change requests says whether the person may decide
    /// them (<see cref="ChangeRequestDecisionStage"/>).
    /// </summary>
    public static OperationPipeline Pipeline() => new(new OperationPipelineOptions
    {
        Prompting = (operation, _) => operation.Traits.Changes() ? Prompting.Ask : Prompting.DoNotAsk,
        Results = [ChangeRequestDecisionStage.Instance],
    });

    /// <summary>The module's caller of an operation: the person or service account the token signed in, with the roles the home gives them here, as an agent's call through the module.</summary>
    public static OperationCaller CallerOf(StoreCaller caller)
    {
        ArgumentNullException.ThrowIfNull(caller);
        return new OperationCaller(caller.UserId, OperationEndpoints.RoleNames(caller.Roles), OperationConnection.McpClient, Via)
        {
            Groups = new HashSet<string>(caller.Groups ?? [], StringComparer.OrdinalIgnoreCase),
        };
    }

    /// <summary>The module's tools over the Gateway's operations.</summary>
    public static IReadOnlyList<McpTool> Create(GatewayOperations operations, OperationPipeline pipeline)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(pipeline);
        var byName = operations.All.ToDictionary(o => o.Name, StringComparer.Ordinal);
        return [.. Offered.Select(o => Tool(byName[o.Operation], o.Summary, operations, pipeline))];
    }

    private static McpTool Tool(Operation operation, Func<JsonObject, string>? summary, GatewayOperations operations, OperationPipeline pipeline)
    {
        var effect = operation.Traits.Changes();
        var description = effect
            ? $"{operation.Summary}. It does NOT run now: it asks a person, who sees it and answers; use approval_status with the id you get."
            : $"{operation.Summary}.";
        return new McpTool(operation.ToolName, description, operation.InputSchema, effect,
            async call =>
            {
                var result = await pipeline.InvokeAsync(operation, CallerOf(call.Caller), call.Arguments, Approved.Instance, null, call.CancellationToken).ConfigureAwait(false);
                return result.Error is { } error ? throw new McpArgumentException(error.Text) : result.Output!;
            },
            Summary: summary,
            Check: effect ? (caller, arguments) => Refusal(operation, operations, pipeline, caller, arguments) : null);
    }

    /// <summary>
    /// Why a change could not run for this caller, or null: the pipeline checks the role and the input and stops where the person would be asked, and a draft is checked as it would be saved. The
    /// pipeline is called without waiting: with no rule stage and no handler reached, every step it takes completes at once.
    /// </summary>
    private static string? Refusal(Operation operation, GatewayOperations operations, OperationPipeline pipeline, StoreCaller caller, JsonObject arguments)
    {
        var who = CallerOf(caller);
        try
        {
            var result = pipeline.InvokeAsync(operation, who, arguments, new Probe(operation, operations, who)).GetAwaiter().GetResult();
            return result.Error is { Kind: OperationErrorKinds.Pending } ? null
                : result.Error?.Text ?? throw new InvalidOperationException($"'{operation.Name}' ran when it was only checked; an operation that changes something asks on the mcp module.");
        }
        catch (ProbeRefusal refusal) { return refusal.Message; }
    }

    /// <summary>Stands where the person would be asked, when the module checks a change before it puts it to a person: it asks nobody and stops the call there.</summary>
    private sealed class Probe(Operation operation, GatewayOperations operations, OperationCaller caller) : IOperationApprovalQueue
    {
        public Task<string> QueueAsync(OperationApprovalPrompt prompt, CancellationToken cancellation) =>
            operations.Precheck(operation, caller, prompt.Input) is { } refusal ? throw new ProbeRefusal(refusal) : Task.FromResult("checked");
    }

    /// <summary>A draft that would be refused when it is saved.</summary>
    private sealed class ProbeRefusal(string message) : Exception(message);

    /// <summary>A person's yes, given on the module's inbox before the step runs.</summary>
    private sealed class Approved : IOperationApprover
    {
        public static readonly Approved Instance = new();

        public Task<ApprovalDecision> AskAsync(OperationApprovalPrompt prompt, CancellationToken cancellation) => Task.FromResult(new ApprovalDecision(true));
    }
}

/// <summary>A call whose arguments or whose rights do not allow it: the tool answers with the message and nothing ran.</summary>
public sealed class McpArgumentException(string message) : Exception(message);

/// <summary>
/// The MCP protocol of the module (plan 20 O12), over streamable HTTP in its plain form: each JSON-RPC message is a POST, each answer one JSON document (no stream is opened, no session is kept, so any instance of a group answers any call).
/// <c>initialize</c>, <c>ping</c>, <c>tools/list</c> and <c>tools/call</c> are answered; a notification is accepted and answers nothing.
/// </summary>
public sealed class McpServer(IReadOnlyList<McpTool> tools, McpApprovals approvals, string version)
{
    public static readonly string[] ProtocolVersions = ["2025-06-18", "2025-03-26", "2024-11-05"];

    private readonly IReadOnlyDictionary<string, McpTool> _tools = tools.ToDictionary(t => t.Name, StringComparer.Ordinal);
    private readonly McpTool _status = Status(approvals);

    private static McpTool Status(McpApprovals approvals) => new("approval_status", "Where a request for a person's approval stands: waiting, approved (with what the run gave), denied or expired. Ask with the id you were given.",
        new JsonObject { ["type"] = "object", ["properties"] = new JsonObject { ["id"] = new JsonObject { ["type"] = "string" } }, ["required"] = new JsonArray("id") }, false,
        call => Task.FromResult<JsonNode>(Guid.TryParse(call.Arguments["id"]?.ToString(), out var id) ? approvals.StatusFor(call.Caller, id) : throw new McpArgumentException("The argument 'id' is the id of a request.")));

    /// <summary>The answer to one message, or null for a notification.</summary>
    public async Task<JsonNode?> HandleAsync(StoreCaller caller, JsonNode message, CancellationToken cancellationToken)
    {
        if (message is not JsonObject request || request["method"]?.GetValue<string>() is not { } method) return Error(null, -32600, "Not a JSON-RPC request.");
        var id = request["id"]?.DeepClone();
        if (id is null) return null;
        try
        {
            switch (method)
            {
                case "initialize":
                    var asked = (request["params"] as JsonObject)?["protocolVersion"]?.ToString();
                    return Result(id, new JsonObject
                    {
                        ["protocolVersion"] = ProtocolVersions.Contains(asked) ? asked : ProtocolVersions[0],
                        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
                        ["serverInfo"] = new JsonObject { ["name"] = "dbdatakit-gateway", ["version"] = version },
                        ["instructions"] = "Reads run at once as you. A tool that changes something does not run: it asks a person and answers 'pending approval <id>'; ask approval_status with that id later.",
                    });
                case "ping": return Result(id, new JsonObject());
                case "tools/list":
                    return Result(id, new JsonObject { ["tools"] = new JsonArray([.. _tools.Values.Append(_status).Select(Describe)]) });
                case "tools/call":
                    return Result(id, await CallAsync(caller, request["params"] as JsonObject, cancellationToken));
                default: return Error(id, -32601, $"The method '{method}' is not offered.");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Error(id, -32603, ex.Message);
        }
    }

    private static JsonNode Describe(McpTool tool) => new JsonObject
    {
        ["name"] = tool.Name, ["description"] = tool.Description, ["inputSchema"] = tool.InputSchema.DeepClone(),
        ["annotations"] = new JsonObject { ["readOnlyHint"] = !tool.Effect, ["destructiveHint"] = tool.Effect, ["idempotentHint"] = false },
    };

    private async Task<JsonObject> CallAsync(StoreCaller caller, JsonObject? parameters, CancellationToken cancellationToken)
    {
        var name = parameters?["name"]?.ToString() ?? "";
        var tool = name == _status.Name ? _status : _tools.GetValueOrDefault(name);
        if (tool is null) return Reply($"There is no tool '{name}'.", isError: true);
        var arguments = parameters?["arguments"] as JsonObject ?? [];
        try
        {
            if (tool.Effect)
            {
                if (tool.Check?.Invoke(caller, arguments) is { } refusal) return Reply(refusal, isError: true);
                var id = approvals.Request(caller, tool, arguments);
                return Reply($"pending approval {id:D}", isError: false, new JsonObject { ["status"] = "pending", ["approval"] = id.ToString("D"), ["expires_in_minutes"] = (int)approvals.Window.TotalMinutes });
            }
            if (tool.Check?.Invoke(caller, arguments) is { } denied) return Reply(denied, isError: true);
            var result = await tool.Run(new McpCall(caller, arguments, cancellationToken));
            return Reply(result.ToJsonString(), isError: false, result as JsonObject);
        }
        catch (Exception ex) when (ex is McpArgumentException or ServingException)
        {
            return Reply(ex.Message, isError: true);
        }
    }

    private static JsonObject Reply(string text, bool isError, JsonObject? structured = null)
    {
        var node = new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }), ["isError"] = isError };
        if (structured is not null) node["structuredContent"] = structured.DeepClone();
        return node;
    }

    private static JsonObject Result(JsonNode id, JsonNode result) => new() { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };

    private static JsonObject Error(JsonNode? id, int code, string message) => new() { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };
}

/// <summary>The tools, the approvals and the protocol of the <c>mcp</c> module, made once per process: the module's listener and the management API's approval routes (the console's inbox, plan 27a AG33) answer from the same ones.</summary>
public sealed class McpServices
{
    public McpServices(IOptionsMonitor<GatewayOptions> options, StateDatabase state, SecretsRuntime secrets, IServingServices serving, SemanticModels semantic, PublishedEntityModels models, GatewayViewsPublishing views, HomeCallers homeCallers, GatewayCache? servingCache = null)
    {
        StoreCallers Callers() => homeCallers.GetAsync().AsTask().GetAwaiter().GetResult();
        // the module's agents are the identity home's people and service accounts, as their tokens signed them in
        Operations = new GatewayOperations(serving, semantic, GatewayStoreModule.ApiOf(options, state, secrets, models, servingCache), () => views, new UserViewStore(state), new GatewayOperationCallers(
            caller => Callers().CallerFor(caller.Person),
            caller => Callers().UserOf(caller.Person) is { } user ? new GatewayCaller(HomePrincipals.Create(Callers(), user, "mcp", options.CurrentValue)) : null));
        var tools = McpTools.Create(Operations, McpTools.Pipeline());
        Approvals = new McpApprovals(state, Callers, tools.ToDictionary(t => t.Name, StringComparer.Ordinal), TimeSpan.FromMinutes(options.CurrentValue.Mcp.ApprovalMinutes));
        Server = new McpServer(tools, Approvals, typeof(McpServices).Assembly.GetName().Version?.ToString() ?? "0");
    }

    public McpApprovals Approvals { get; }

    /// <summary>The Gateway's operations as the module's tools run them.</summary>
    public GatewayOperations Operations { get; }

    public McpServer Server { get; }
}
