using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;

namespace DbDataKit.Agents;

/// <summary>A tool as a model request offers it: its name, what it does and the JSON schema of its arguments. The model sees only these; the tool runs where the agent runs.</summary>
public sealed record ExchangedTool(string Name, string? Description, JsonElement Schema);

/// <summary>One request to a model held elsewhere: the conversation, the tools offered and the options the agent loop sets.</summary>
public sealed record ExchangedRequest(IList<ChatMessage> Messages, IReadOnlyList<ExchangedTool> Tools, string? ToolMode = null, float? Temperature = null, int? MaxOutputTokens = null);

/// <summary>
/// The JSON of a model request and its answer when the agent runs in one process and its model is held by another: an agent in a Runner task, whose model the Runner opens with the key it holds. The messages and the answer are
/// those of <c>Microsoft.Extensions.AI</c>, written with its own JSON options, so every kind of content (text, tool calls, tool results, usage) crosses whole; a tool crosses as its declaration only.
/// </summary>
public static class ModelExchange
{
    private static JsonSerializerOptions Options => AIJsonUtilities.DefaultOptions;

    /// <summary>The request of one turn: <paramref name="messages"/> and what <paramref name="options"/> offers.</summary>
    public static string Request(IEnumerable<ChatMessage> messages, ChatOptions? options)
    {
        var tools = (options?.Tools ?? []).OfType<AIFunctionDeclaration>().Select(t => new ExchangedTool(t.Name, t.Description, t.JsonSchema)).ToList();
        var mode = options?.ToolMode switch { NoneChatToolMode => "none", RequiredChatToolMode => "required", null => null, _ => "auto" };
        var request = new JsonObject
        {
            ["messages"] = JsonSerializer.SerializeToNode(messages.ToList(), Options),
            ["tools"] = JsonSerializer.SerializeToNode(tools, Options),
        };
        if (mode is not null) request["toolMode"] = mode;
        if (options?.Temperature is { } temperature) request["temperature"] = temperature;
        if (options?.MaxOutputTokens is { } max) request["maxOutputTokens"] = max;
        return request.ToJsonString(Options);
    }

    /// <summary>A request read back; throws <see cref="JsonException"/> naming what is wrong when the text is not one.</summary>
    public static ExchangedRequest ReadRequest(string json)
    {
        var node = JsonNode.Parse(json) as JsonObject ?? throw new JsonException("A model request is a JSON object.");
        var messages = node["messages"]?.Deserialize<List<ChatMessage>>(Options) ?? throw new JsonException("A model request has no messages.");
        var tools = node["tools"]?.Deserialize<List<ExchangedTool>>(Options) ?? [];
        return new ExchangedRequest(messages, tools, (string?)node["toolMode"], (float?)node["temperature"], (int?)node["maxOutputTokens"]);
    }

    /// <summary>The options a read request asks for: its tools as declarations, which a model can call and nobody can run here.</summary>
    public static ChatOptions OptionsOf(ExchangedRequest request) => new()
    {
        Tools = [.. request.Tools.Select(t => (AITool)AIFunctionFactory.CreateDeclaration(t.Name, t.Description, t.Schema))],
        ToolMode = request.ToolMode switch { "none" => ChatToolMode.None, "required" => ChatToolMode.RequireAny, _ => request.Tools.Count > 0 ? ChatToolMode.Auto : null },
        Temperature = request.Temperature,
        MaxOutputTokens = request.MaxOutputTokens,
    };

    /// <summary>The answer of one turn.</summary>
    public static string Response(ChatResponse response) => JsonSerializer.Serialize(response, Options);

    /// <summary>An answer read back; throws <see cref="JsonException"/> when the text is not one.</summary>
    public static ChatResponse ReadResponse(string json) => JsonSerializer.Deserialize<ChatResponse>(json, Options) ?? throw new JsonException("A model answer is a JSON object.");
}
