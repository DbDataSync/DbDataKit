using DbDataKit.Trust;
using DbDataKit.Web.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DbDataKit.Server;

/// <summary>The policy text a person saves on the Trust policy screen.</summary>
public sealed record TrustPolicyBody(string Yaml);

/// <summary>
/// The Trust policy screen's calls: <c>GET api/trust/policy</c> gives the text of <c>trust-policy.yaml</c>, why it does not read when it does not, and the
/// number of the policy the console last published; <c>PUT api/trust/policy</c> (an administrator's act) replaces it when it reads as a policy, commits it
/// to the configuration repository in the person's name, and publishes it to every trusted suite peer at once. A text that does not read is refused
/// with the line that is wrong, and nothing is written.
/// Design: docs/suite-trust.md#the-policy
/// </summary>
[ApiController]
[Route("api/trust/policy")]
public sealed class TrustPolicyController(ConsoleSuiteTrust trust, ConsoleConfigRepository? config = null) : ControllerBase
{
    [HttpGet]
    [Authorize(Policies.Viewer)]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var (text, problem) = trust.PolicyText();
        long? sequence = null;
        try { sequence = (await trust.StatusAsync(ct)).Sequence; }
        catch (InvalidOperationException) { /* the authority is not open yet: the screen shows the text without a number */ }
        return Ok(new { yaml = text, problem, sequence, file = TrustPolicy.FileName });
    }

    [HttpPut]
    [Authorize(Policies.Admin)]
    public IActionResult Save([FromBody] TrustPolicyBody body)
    {
        if (trust.SavePolicy(body.Yaml ?? "") is { } problem) return BadRequest(new { saved = false, error = problem });
        config?.Commit([TrustPolicy.FileName], "Change the trust policy");
        return Ok(new { saved = true });
    }
}
