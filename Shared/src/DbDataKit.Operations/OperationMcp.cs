using System.Text.Json.Nodes;
using DbDataKit.Cli;

namespace DbDataKit.Operations;

/// <summary>
/// Operations as MCP tools: the JSON-RPC messages of the Model Context Protocol (<c>initialize</c>, <c>ping</c>, <c>tools/list</c>, <c>tools/call</c>) answered for one caller, whatever carries them
/// (streamable HTTP, standard input and output). Each operation is a tool named <see cref="Operation.ToolName"/> whose input schema is the operation's and whose output schema is the operation's closed one;
/// a call goes through <see cref="OperationPipeline"/>, and its result carries the output as <c>structuredContent</c> and as text.
/// </summary>
public sealed class OperationMcp(OperationCatalog catalog, OperationPipeline pipeline, string serverName, string version)
{
    public static readonly string[] ProtocolVersions = ["2025-06-18", "2025-03-26", "2024-11-05"];

    /// <summary>What <c>initialize</c> tells the agent about the server; null says each tool is an operation run as the person, and that a change waits for their approval.</summary>
    public string? Instructions { get; init; }

    /// <summary>
    /// The caller of one operation, made from the client's caller; null calls every operation as that caller. A host that offers another server's operations (<see cref="RelayedOperation"/>) gives
    /// the person's roles on that server here, so the role check is made against what they hold where the operation runs.
    /// </summary>
    public Func<Operation, OperationCaller, OperationCaller>? CallerFor { get; init; }

    /// <summary>One tool as <c>tools/list</c> gives it.</summary>
    public static JsonObject Describe(Operation operation) => new()
    {
        ["name"] = operation.ToolName,
        ["description"] = $"{operation.Summary}{(operation.Server is { } server ? $", on the server {server}" : "")} [{operation.Effect.Describe()}]",
        ["inputSchema"] = operation.InputSchema,
        ["outputSchema"] = operation.OutputSchema,
        ["annotations"] = new JsonObject
        {
            ["readOnlyHint"] = !operation.Traits.Changes(),
            ["traits"] = new JsonArray([.. operation.Traits.Names().Select(n => (JsonNode)JsonValue.Create(n)!)]),
        },
    };

    /// <summary>The answer to one message, or null for a notification.</summary>
    /// <param name="message">The JSON-RPC message.</param>
    /// <param name="caller">Who the client acts for (an MCP client connects as a person: <see cref="OperationConnection.McpClient"/>).</param>
    /// <param name="approver">Asks the person when a step needs it; null: such a step is refused.</param>
    /// <param name="session">The client's session, for steps approved once.</param>
    /// <param name="cancellation">Stops a running call.</param>
    public async Task<JsonObject?> HandleAsync(JsonNode message, OperationCaller caller, IOperationApprover? approver, OperationSession? session, CancellationToken cancellation = default)
    {
        if (message is not JsonObject request || request["method"] is not JsonValue methodValue || !methodValue.TryGetValue<string>(out var method))
            return Error((message as JsonObject)?["id"]?.DeepClone(), -32600, "Not a JSON-RPC request.");
        var id = request["id"]?.DeepClone();
        if (id is null) return null;
        switch (method)
        {
            case "initialize":
                var asked = request["params"]?["protocolVersion"] is JsonValue v && v.TryGetValue<string>(out var protocol) ? protocol : null;
                return Result(id, new JsonObject
                {
                    ["protocolVersion"] = asked is not null && ProtocolVersions.Contains(asked) ? asked : ProtocolVersions[0],
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject { ["listChanged"] = false } },
                    ["serverInfo"] = new JsonObject { ["name"] = serverName, ["version"] = version },
                    ["instructions"] = Instructions ?? $"Each tool is one {serverName} operation, run as the person who connected you. A step that changes something waits for that person's approval.",
                });
            case "ping":
                return Result(id, new JsonObject());
            case "tools/list":
                return Result(id, new JsonObject { ["tools"] = new JsonArray([.. catalog.Operations.Select(o => (JsonNode)Describe(o))]) });
            case "tools/call":
                var name = request["params"]?["name"] is JsonValue n && n.TryGetValue<string>(out var text) ? text : null;
                if (name is null || catalog.Operations.FirstOrDefault(o => o.ToolName == name) is not { } operation)
                    return Error(id, -32602, name is null ? "A tool name is needed." : $"There is no tool '{name}'.");
                var result = await pipeline.InvokeAsync(operation, CallerFor?.Invoke(operation, caller) ?? caller, request["params"]?["arguments"], approver, session, cancellation).ConfigureAwait(false);
                return Result(id, result.Error is { } error
                    ? new JsonObject { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = error.Message }), ["isError"] = true }
                    : new JsonObject
                    {
                        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = result.Output!.ToJsonString() }),
                        ["structuredContent"] = result.Output!.DeepClone(),
                        ["isError"] = false,
                    });
            default:
                return Error(id, -32601, $"The method '{method}' is not offered.");
        }
    }

    private static JsonObject Result(JsonNode id, JsonNode result) => new() { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result };

    private static JsonObject Error(JsonNode? id, int code, string message) => new() { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new JsonObject { ["code"] = code, ["message"] = message } };
}
