using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Operations;
using DbDataKit.Web.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DbDataKit.Server;

/// <summary>
/// The install's channels list for the screens: <c>GET /api/channels</c> answers every screen that treats production differently (the console's, and the
/// Workspace's, Runner's and Gateway's screens it hosts), and <c>PUT /api/channels</c> is the Channels card of the console's settings. Each route runs one of
/// <see cref="ConsoleChannelOperations"/> as the signed-in person, which decides who may and records the call.
/// <code>
/// GET /api/channels
/// {"channels": [{"name": "live-eu", "production": true, "reads_from": null}, {"name": "test-eu", "production": false, "reads_from": "live-eu"}],
///  "channel_when_none_named": null, "is_default": false, "problem": null}
/// </code>
/// Design: docs/publishing.md#the-channels-list
/// </summary>
[ApiController]
[Route("api/channels")]
[Authorize(Policies.Viewer)]
public sealed class ChannelsController(ConsoleChannelOperations operations, OperationPipeline pipeline, CurrentUser currentUser) : ControllerBase
{
    private async Task<IActionResult> RunAsync(Operation operation, JsonObject input, CancellationToken cancellation)
    {
        var result = await OperationActions.RunAsync(pipeline, operation, currentUser, input, cancellation);
        return result.Error is { } error ? OperationActions.Refused(error) : new ContentResult { Content = JsonSerializer.Serialize(result.Value, OperationJson.Options), ContentType = "application/json", StatusCode = 200 };
    }

    /// <summary>The list, the channel a call that names none goes to, and whether the file reads.</summary>
    [HttpGet]
    public Task<IActionResult> Show(CancellationToken ct) => RunAsync(operations.Show, OperationActions.Input(), ct);

    /// <summary>What is left under a channel the list does not hold, on every Gateway and Runner and in the console's bindings.yml.</summary>
    [HttpGet("orphans")]
    [Authorize(Policies.Admin)]
    public Task<IActionResult> Orphans(CancellationToken ct) => RunAsync(operations.OrphanList, OperationActions.Input(), ct);

    /// <summary>Moves one item of the list to a channel of the list.</summary>
    [HttpPost("orphans/move")]
    [Authorize(Policies.Admin)]
    public Task<IActionResult> Move([FromBody] JsonObject body, CancellationToken ct) => RunAsync(operations.OrphanMove, body, ct);

    /// <summary>Removes one item of the list.</summary>
    [HttpPost("orphans/remove")]
    [Authorize(Policies.Admin)]
    public Task<IActionResult> Remove([FromBody] JsonObject body, CancellationToken ct) => RunAsync(operations.OrphanRemove, body, ct);

    /// <summary>Saves the list and commits <c>channels.yaml</c> and its copies in the signed-in person's name.</summary>
    [HttpPut]
    [Authorize(Policies.Admin)]
    public Task<IActionResult> Set([FromBody] JsonObject body, CancellationToken ct) =>
        RunAsync(operations.Set, new JsonObject { ["channels"] = body["channels"]?.DeepClone(), ["confirm_leaving"] = body["confirm_leaving"]?.DeepClone() ?? false }, ct);
}
