using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Operations;
using DbDataKit.Runner;
using DbDataKit.Web.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DbDataKit.Server;

/// <summary>What a person approved before a DDL task runs: the exact text of the statements they were shown, that they approve it, and the run's inputs and version.</summary>
/// <param name="Statements">The exact statements the person was shown; the Runner records their digest with the run.</param>
/// <param name="Approved">True when the person approved the statements; anything else is refused.</param>
/// <param name="Inputs">The inputs of the run, all of them (a plan that travels as an input is what was approved).</param>
/// <param name="Version">The version of the package to run, or null for the served one.</param>
public sealed record ApprovedRunBody(string? Statements, bool Approved, Dictionary<string, string>? Inputs = null, string? Version = null);

/// <summary>
/// The console's screen's way to start a DDL task (a task that creates, alters or drops tables): <c>POST api/runner-runs/{server}/{package}/{channel}/{task}</c> after the person approved the exact statements. It runs the
/// Runner's operation <c>task run</c> (<c>task run on runner-1</c>) as the signed-in person with the statements, through the console's pipeline, which checks that the person holds the operator role on the Runner and records
/// the call; the console signs the statements with the run (<see cref="DdlApproval"/>), and the Runner refuses a DDL run without that signature, so the Runner's own screens, its command line and another server cannot
/// start one. An agent starts the same run with the same operation through the console's MCP endpoint, approved in the person's inbox.
/// </summary>
[ApiController]
[Route("api/runner-runs")]
public sealed class ApprovedRunsController(ConsoleInstances instances, ConsoleRelay relay, ConsoleServerOperations operations, OperationPipeline pipeline, CurrentUser currentUser) : ControllerBase
{
    [HttpPost("{server}/{package}/{channel}/{task}")]
    [Authorize(Policies.Viewer)]
    public async Task<IActionResult> Run(string server, string package, string channel, string task, [FromBody] ApprovedRunBody body, CancellationToken ct)
    {
        if (!body.Approved || string.IsNullOrWhiteSpace(body.Statements))
            return BadRequest(new { error = "A person approves the exact statements first: send them as \"statements\" with \"approved\": true." });
        if (TaskRef.Problem(package, channel, task) is { } problem) return BadRequest(new { error = problem });
        if (instances.Registry.Find(server) is not { } instance) return NotFound(new { error = $"No server '{server}' is registered." });
        // the product the server said last, so a Runner that is stopped is told apart from a server of another kind
        if (await relay.ProductOfAsync(instance, ct) is { } product && product != ServerProducts.Runner) return Conflict(new { error = $"'{instance.Name}' is not a runner." });
        if (OperationActions.CallerOf(currentUser) is not { } caller) return Unauthorized(new { error = "Sign in first." });
        if (await operations.OfAsync(instance, DdlApproval.Noun, DdlApproval.Verb, ct) is not { } run)
            return StatusCode(502, new { error = $"{instance.Name} did not list its operation task run." });

        var input = OperationActions.Input(("package", package), ("channel", channel), ("task", task), ("inputs", JsonSerializer.SerializeToNode(body.Inputs ?? [])),
            ("version", string.IsNullOrWhiteSpace(body.Version) ? null : (JsonNode)body.Version.Trim()), (DdlApproval.StatementsInput, body.Statements));
        var result = await pipeline.InvokeAsync(run, operations.CallerOn(run, caller), input, cancellation: ct);
        // the run is queued on the Runner, as its own run route answers
        return result.Error is { } error ? OperationActions.Refused(error) : StatusCode(202, result.Output);
    }
}
