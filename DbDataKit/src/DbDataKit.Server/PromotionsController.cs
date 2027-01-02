using DbDataKit.State;
using DbDataKit.Web.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DbDataKit.Server;

/// <summary>What a person asks the console to promote (plan 30 PB06): a package of a runner group (the embedded runner is <c>console-runner</c>) to another group, in the channel asked there.</summary>
/// <param name="From">The server the version is read from (its id or name).</param>
/// <param name="To">The server it is published to.</param>
/// <param name="Version">The version to send; absent is the one <paramref name="FromChannel"/> serves in the source group.</param>
/// <param name="Bindings">The target channel's own bindings (slot to the name of what it is bound to there, never a value), written before the version is published.</param>
/// <param name="ConfirmEvaluation">For an agent: promote it although its evaluation is below the target channel's minimum or it was never evaluated, after the person read the warning.</param>
/// <param name="ConfirmPreflight">For a package served in a production channel: activate it although its preflight found errors, after the person read them.</param>
/// <param name="ConfirmCompatibility">Go ahead although the version removes or retypes a column another definition reads, after the person read the warning (409, code <c>compatibility</c>).</param>
public sealed record PromotionBody(string From, string To, string Name, string FromChannel, string ToChannel, int? Version = null, string? Mode = null, Dictionary<string, string>? Bindings = null, int? ExpectedVersion = null, string? Note = null, string? Kind = null,
    bool ConfirmEvaluation = false, bool ConfirmPreflight = false, bool ConfirmCompatibility = false);

/// <summary>
/// The Promote action of the runner's Packages screen (plan 30 PB06): <c>POST api/promotions</c> sends a version of a package from one group to another as the signed-in person (<see cref="ConsolePromotions"/>): the files the target holds are not sent again,
/// the signature travels and the target verifies it, a slot the channel does not bind and a dependency that is not active there refuse the move naming it. An agent below its evaluation minimum is held with a warning (409, code <c>evaluation</c>) until the body says <c>confirmEvaluation</c>.
/// A package served in a production channel goes through the checks of a deploy (<see cref="ConsoleServedPromotions"/>): its preflight (409, code <c>preflight</c>, until the body says <c>confirmPreflight</c>) and the Runner's checks of an
/// activation (a required trial run); the answer is 202 while the preflight or the runs in flight have not ended. Administrators only (the target is written as an administrator); each group records the person.
/// </summary>
[ApiController]
[Route("api/promotions")]
public sealed class PromotionsController(ConsoleServedPromotions promotions) : ControllerBase
{
    /// <summary>The kind a promotion moves when the body names none: the runner's packages.</summary>
    public const string Kind = DbDataKit.Runner.PackageManifest.DefinitionKind;

    /// <summary>The kinds a console promotes between runner groups (the rows of <see cref="ServerProducts.RunnerRoutes"/> name them): packages, and the agents and skills a package depends on.</summary>
    public static readonly IReadOnlyList<string> Kinds = [Kind, DbDataKit.Agents.AgentDefinitions.Agent, DbDataKit.Agents.AgentDefinitions.Skill];

    private RelayPerson Person => new(User.FindFirst(ConsoleHost.Auth.UserIdClaim)?.Value ?? User.Identity?.Name ?? "unknown", User.Identity?.Name);

    [HttpPost]
    [Authorize(Policies.Admin)]
    public async Task<IActionResult> Promote([FromBody] PromotionBody body, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(body.From) || string.IsNullOrWhiteSpace(body.To) || string.IsNullOrWhiteSpace(body.Name) || string.IsNullOrWhiteSpace(body.FromChannel) || string.IsNullOrWhiteSpace(body.ToChannel))
            return BadRequest(new { error = "Name the package, the server and channel it is read from and the server and channel it goes to." });
        var kind = body.Kind ?? Kind;
        if (!Kinds.Contains(kind)) return BadRequest(new { error = $"The console promotes {string.Join(", ", Kinds)} between runners; '{body.Kind}' is not one." });
        if (body.Mode is not (null or "serve" or "stage")) return BadRequest(new { error = "The mode is 'serve' or 'stage'." });
        try
        {
            using var confirming = ConsoleCompatibility.Confirming(body.ConfirmCompatibility);
            var served = await promotions.PromoteAsync(body.From, body.To, new PromoteRequest(kind, body.Name, body.FromChannel, body.ToChannel, body.Version, body.Mode, body.Bindings, body.ExpectedVersion, body.Note), Person, ct,
                body.ConfirmEvaluation, body.ConfirmPreflight);
            var (done, warning) = served.Promotion;
            var mode = served.Activation is "activated" or "already-served" ? "serve" : done.Mode;
            var answer = new
            {
                kind = done.Kind, name = done.Name, fromChannel = done.FromChannel, toChannel = done.ToChannel, sourceVersion = done.SourceVersion, targetVersion = done.TargetVersion, changed = done.Changed,
                mode, signature = done.Signature, sent = done.Sent, skipped = done.Skipped, bound = done.Bound, evaluationWarning = warning,
                activation = served.Activation, message = served.Message, preflight = served.Preflight,
            };
            return served.Activation == "waiting" ? StatusCode(202, answer) : Ok(answer);
        }
        catch (DefinitionPromotionException ex)
        {
            return StatusCode(ex.Status is >= 400 and < 600 ? ex.Status : 502, new { error = ex.Message, code = ex.Code });
        }
    }
}
