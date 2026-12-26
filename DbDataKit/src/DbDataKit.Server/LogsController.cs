using System.Text.Json.Nodes;
using DbDataKit.Operations;
using DbDataKit.Web;
using DbDataKit.Web.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DbDataKit.Server;

/// <summary>
/// The Logs screen's calls, for the console's own log (<c>console</c>) and the log of each server it manages (by the server's id): <c>POST api/logs/{service}/search</c> runs <c>log search</c>,
/// <c>GET api/logs/{service}/failures/{id}</c> runs <c>failure show</c>, and <c>GET</c>, <c>POST</c> and <c>DELETE api/logs/{service}/levels</c> run <c>log-level show</c>, <c>set</c> and
/// <c>clear</c>. Each runs the service's own operation as the signed-in person: the console's through its pipeline, a server's through the relay with the person's token, so the service decides
/// who may (an administrator of it) and records the call. The body of a search or a level is the operation's input as it is (<c>{"failure": "7f3a..."}</c>, <c>{"level": "debug", "for": "10m"}</c>).
/// Design: docs/error-handling.md#the-logs-screen
/// </summary>
[ApiController]
[Authorize(Policy = Policies.Viewer)]
[Route("api/logs")]
public sealed class LogsController(FailureOperations operations, OperationPipeline pipeline, CurrentUser currentUser, ConsoleInstances instances, ConsoleRelay relay) : ControllerBase
{
    /// <summary>The name the screen gives the console's own log in place of a server's id.</summary>
    public const string Console = "console";

    [HttpPost("{service}/search")]
    public Task<IActionResult> Search(string service, [FromBody] JsonObject? input, CancellationToken ct) => RunAsync(service, operations.LogSearch, input ?? [], ct);

    [HttpGet("{service}/failures/{id}")]
    public Task<IActionResult> Failure(string service, string id, CancellationToken ct) => RunAsync(service, operations.FailureShow, OperationActions.Input(("failure", id)), ct);

    [HttpGet("{service}/levels")]
    public Task<IActionResult> Levels(string service, CancellationToken ct) => RunAsync(service, operations.LogLevelShow, [], ct);

    [HttpPost("{service}/levels")]
    public Task<IActionResult> SetLevel(string service, [FromBody] JsonObject? input, CancellationToken ct) => RunAsync(service, operations.LogLevelSet, input ?? [], ct);

    [HttpDelete("{service}/levels")]
    public Task<IActionResult> ClearLevel(string service, [FromQuery] string? category, CancellationToken ct) =>
        RunAsync(service, operations.LogLevelClear, OperationActions.Input(("category", category)), ct);

    private async Task<IActionResult> RunAsync(string service, Operation operation, JsonObject input, CancellationToken ct)
    {
        if (service == Console)
        {
            var result = await OperationActions.RunAsync(pipeline, operation, currentUser, input, ct);
            return result.Error is { } error ? OperationActions.Refused(error) : Ok(result.Output);
        }
        if (instances.Registry.Find(service) is not { } instance) return NotFound(new { error = $"No server '{service}' is registered." });
        if (currentUser.Id is not { } person) return Unauthorized(new { error = "Sign in first." });
        var (status, body) = await relay.CallOperationAsync(instance, person, currentUser.Name, operation.Noun, operation.Verb, input, ct);
        return StatusCode(status, body);
    }
}
