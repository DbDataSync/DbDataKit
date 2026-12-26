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
/// <c>GET</c> and <c>PUT api/logs/{service}/settings</c> read and set the lasting level and days of the service's log (<see cref="ConsoleLogs"/>): the <c>logs:</c> section in the
/// console's configuration repository, which an administrator of the console changes and the console commits in that person's name (<c>{"level": "warning", "keep_days": 30}</c>).
/// Design: docs/error-handling.md#the-logs-screen
/// </summary>
[ApiController]
[Authorize(Policy = Policies.Viewer)]
[Route("api/logs")]
public sealed class LogsController(FailureOperations operations, OperationPipeline pipeline, CurrentUser currentUser, ConsoleInstances instances, ConsoleRelay relay, ConsoleLogs lasting) : ControllerBase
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

    [HttpGet("{service}/settings")]
    public IActionResult Settings(string service) => Lasting(() => lasting.Read(service));

    /// <summary>Sets the lasting level and days of the service's log; a value left out keeps what the repository holds.</summary>
    [HttpPut("{service}/settings")]
    [Authorize(Policy = Policies.Admin)]
    public IActionResult SetSettings(string service, [FromBody] LogSettingsBody body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var actor = ConsoleConfigRepository.Current ?? new ConfigActor(currentUser.Id ?? "unknown", currentUser.Name ?? "unknown");
        return Lasting(() => lasting.Set(service, body.Level, body.KeepDays, actor));
    }

    private IActionResult Lasting(Func<LastingLogSettings> act)
    {
        try { return Ok(act()); }
        // recovery: the page shows why, in words (no such server, a value the section does not take, a file that does not read)
        catch (OperationFailedException ex) { return BadRequest(new { error = ex.Message }); }
    }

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

/// <summary>The body of a lasting level: <c>{"level": "warning", "keep_days": 30}</c>.</summary>
public sealed record LogSettingsBody(
    [property: System.Text.Json.Serialization.JsonPropertyName("level")] string? Level,
    [property: System.Text.Json.Serialization.JsonPropertyName("keep_days")] int? KeepDays);
