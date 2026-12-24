using System.Text.Json.Nodes;
using DbDataKit.Operations;
using DbDataKit.Web.Trust;
using DbDataKit.Web.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DbDataKit.Server;

/// <summary>
/// The console's own outbound list, for the Outbound list card of the Trust policy page: the list with what the console adds itself (<c>GET</c>), a candidate list's check
/// (<c>POST check</c>) and a save (<c>PUT</c>). Each route runs one of <see cref="ConsoleOutboundOperations"/> as the signed-in person, which decides who may and records the call;
/// the answers have the shape of a server's <c>/api/v1/outbound</c>, so the shell's card reads both.
/// Design: DbDataKit/README.md#where-the-console-connects
/// </summary>
[ApiController]
[Route("api/outbound")]
[Authorize(Policies.Viewer)]
public sealed class OutboundController(ConsoleOutboundOperations operations, OperationPipeline pipeline, CurrentUser currentUser) : ControllerBase
{
    private async Task<IActionResult> RunAsync(Operation operation, JsonObject input, Func<object?, JsonNode> answer, CancellationToken cancellation)
    {
        var result = await OperationActions.RunAsync(pipeline, operation, currentUser, input, cancellation);
        return result.Error is { } error ? OperationActions.Refused(error) : new ContentResult { Content = answer(result.Value).ToJsonString(), ContentType = "application/json", StatusCode = 200 };
    }

    private static JsonArray? Entries(IReadOnlyList<string>? entries) => entries is null ? null : new JsonArray([.. entries.Select(e => (JsonNode?)JsonValue.Create(e))]);

    /// <summary>The list, whether it restricts, and the destinations the console adds itself.</summary>
    [HttpGet]
    public Task<IActionResult> Show(CancellationToken ct) => RunAsync(operations.Show, OperationActions.Input(), v => OutboundListEdit.Json((OutboundShown)v!), ct);

    /// <summary>What a candidate list would cut off; the console has no connections of its own on the list, so the answer is empty.</summary>
    [HttpPost("check")]
    [Authorize(Policies.Admin)]
    public Task<IActionResult> Check([FromBody] OutboundCheckInput body, CancellationToken ct) =>
        RunAsync(operations.Check, new JsonObject { ["entries"] = Entries(body.Entries) }, v => new JsonObject { ["cut_off"] = OutboundListEdit.Json(((OutboundCutOff)v!).CutOff) }, ct);

    /// <summary>Saves the list (null entries: every destination) and commits <c>outbound.yml</c> in the signed-in person's name.</summary>
    [HttpPut]
    [Authorize(Policies.Admin)]
    public Task<IActionResult> Set([FromBody] OutboundSetInput body, CancellationToken ct) =>
        RunAsync(operations.Set, new JsonObject { ["entries"] = Entries(body.Entries), ["confirm"] = body.Confirm }, v => OutboundListEdit.Json((OutboundShown)v!), ct);
}
