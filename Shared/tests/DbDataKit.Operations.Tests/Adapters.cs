using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Agents;
using DbDataKit.Cli;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Operations.Tests;

/// <summary>What a call through one adapter gave: the output, or the error sentence; <see cref="Code"/> is the adapter's own signal (exit code, HTTP status, isError).</summary>
public sealed record Answer(string Adapter, JsonObject? Output, string? Error, string Code)
{
    /// <summary>For the web adapter's failure, the whole body it answered (the sentence, and the failure's code and diagnostics when it has them).</summary>
    public JsonObject? Body { get; init; }
}

/// <summary>Calls one operation of a fresh <see cref="Notes"/> through each of the four adapters, as the same caller with the same approver.</summary>
public static class Adapters
{
    public static readonly string[] Names = ["cli", "web", "mcp", "agent"];

    /// <param name="pipeline">The pipeline every adapter is given; null is a plain one.</param>
    public static Task<Answer> CallAsync(string adapter, Notes notes, string operation, JsonObject input, string[] cliArgs, OperationCaller caller, IOperationApprover? approver, OperationPipeline? pipeline = null) => adapter switch
    {
        "cli" => CliAsync(notes, operation, cliArgs, caller, approver, pipeline ?? new OperationPipeline()),
        "web" => WebAsync(notes, operation, input, caller, approver, pipeline ?? new OperationPipeline()),
        "mcp" => McpAsync(notes, operation, input, caller, approver, pipeline ?? new OperationPipeline()),
        "agent" => AgentAsync(notes, operation, input, caller, approver, pipeline ?? new OperationPipeline()),
        _ => throw new ArgumentOutOfRangeException(nameof(adapter)),
    };

    /// <param name="offered">The operations the router offers; null is the notes' own (<see cref="Notes.Operations"/>).</param>
    public static NounRouter Router(Notes notes, OperationCaller caller, IOperationApprover? approver, OperationPipeline? pipeline = null, IReadOnlyList<Operation>? offered = null) =>
        new("notes", [OperationVerbs.Noun("Notes", offered ?? notes.Operations, pipeline ?? new OperationPipeline(), _ => caller, _ => approver)]);

    private static async Task<Answer> CliAsync(Notes notes, string operation, string[] args, OperationCaller caller, IOperationApprover? approver, OperationPipeline pipeline)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await Router(notes, caller, approver, pipeline, notes.Offered).RunAsync([.. operation.Split(' '), .. args, "--format", "json"], new CliContext(output, error, TextReader.Null));
        var document = JsonNode.Parse(output.ToString())!.AsObject();
        return exit == 0
            ? new Answer("cli", document["data"]!.AsObject().DeepClone().AsObject(), null, $"exit {exit}")
            : new Answer("cli", null, string.Join('\n', document["errors"]!.AsArray().Select(e => (string?)e)), $"exit {exit}");
    }

    private static async Task<Answer> WebAsync(Notes notes, string operation, JsonObject input, OperationCaller caller, IOperationApprover? approver, OperationPipeline pipeline)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseTestServer();
        await using var app = builder.Build();
        app.MapOperations("/api/operations", new OperationCatalog(notes.Offered), pipeline, _ => caller, _ => approver);
        await app.StartAsync();
        using var client = app.GetTestClient();
        using var response = await client.PostAsync($"/api/operations/{operation.Replace(' ', '/')}", new StringContent(input.ToJsonString(), Encoding.UTF8, "application/json"));
        var body = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        return response.IsSuccessStatusCode
            ? new Answer("web", body, null, $"{(int)response.StatusCode}")
            : new Answer("web", null, (string?)body["error"], $"{(int)response.StatusCode}") { Body = body };
    }

    private static async Task<Answer> McpAsync(Notes notes, string operation, JsonObject input, OperationCaller caller, IOperationApprover? approver, OperationPipeline pipeline)
    {
        var mcp = new OperationMcp(new OperationCatalog(notes.Offered), pipeline, "notes", "1.0");
        var reply = (await mcp.HandleAsync(new JsonObject
        {
            ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call",
            ["params"] = new JsonObject { ["name"] = operation.Replace(' ', '_'), ["arguments"] = input.DeepClone() },
        }, caller, approver, new OperationSession()))!;
        var result = reply["result"]!;
        return (bool)result["isError"]!
            ? new Answer("mcp", null, (string?)result["content"]![0]!["text"], "isError")
            : new Answer("mcp", result["structuredContent"]!.DeepClone().AsObject(), null, "ok");
    }

    private static async Task<Answer> AgentAsync(Notes notes, string operation, JsonObject input, OperationCaller caller, IOperationApprover? approver, OperationPipeline pipeline)
    {
        var tool = OperationTools.From(notes.Offered, pipeline, caller, approver, new OperationSession()).Single(t => t.Name == operation.Replace(' ', '_'));
        Assert.Empty(tool.Validate(input));
        var outcome = await tool.InvokeAsync((JsonObject)input.DeepClone(), CancellationToken.None);
        return outcome.IsError ? new Answer("agent", null, outcome.Text, "isError") : new Answer("agent", JsonNode.Parse(outcome.Text)!.AsObject(), null, "ok");
    }
}
