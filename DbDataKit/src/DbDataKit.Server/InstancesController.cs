using System.Text.Json.Nodes;
using DbDataKit.Operations;
using DbDataKit.Web.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DbDataKit.Server;

/// <param name="From">The Runner whose group tells the other: its id or name.</param>
/// <param name="To">The Gateway whose group it tells: its id or name.</param>
public sealed record LinkRequest(string From, string To);

/// <param name="Generation">The compatibility generation the server reported, or the one last recorded for it (24a UC05); null when it states none.</param>
/// <param name="OutsideSupport">Set when the server is further from this console than N and N-1: the words that say how far apart they are and which side to upgrade.</param>
/// <param name="Certificate">The server's suite certificates as the console issued them, and a warning when the newest is late for its renewal.</param>
/// <param name="Instances">Each instance of the server's group, by address, the first that joined first: whether it answers, and whether the console calls the group there now.</param>
public sealed record InstanceSummary(string Id, string Name, string Url, string? Product, string? Version, int? ApiVersion, bool Reachable, bool? Ready, string? Problem, DateTimeOffset? JoinedAt, int? Generation = null, string? OutsideSupport = null,
    CertificateSummary? Certificate = null, IReadOnlyList<GroupInstanceStatus>? Instances = null);

/// <summary>One suite certificate the console issued to a server (any instance of its group).</summary>
/// <param name="Peer">The name the certificate carries: <c>spiffe://&lt;trust domain&gt;/&lt;kind&gt;/&lt;group&gt;/&lt;instance&gt;</c> (no group segment for a kind that has none).</param>
public sealed record IssuedCertificateSummary(string Peer, DateTimeOffset Issued, DateTimeOffset NotAfter, bool Revoked);

/// <summary>A server's suite certificates, for the Servers page.</summary>
/// <param name="NotAfter">When the newest certificate ends; null when the console issued none that has not ended.</param>
/// <param name="Renewed">When the newest was issued: at the join or at the server's last renewal.</param>
/// <param name="Issued">The certificates issued to the server that have not ended, newest first.</param>
/// <param name="Warning">Set when the newest is in the last third of its life, which the server should have renewed it before: why that matters.</param>
public sealed record CertificateSummary(DateTimeOffset? NotAfter, DateTimeOffset? Renewed, IReadOnlyList<IssuedCertificateSummary> Issued, string? Warning);

/// <param name="Url">The address of another instance of the group, which must present a suite certificate of the group; empty for the instance at the registered address.</param>
public sealed record JoinRequest(string? Url);

/// <summary>
/// The servers this console manages: list them with how each is, link a Runner group with a Gateway group (and list or remove the links), forget one. Each route runs one of
/// <see cref="ServerAreaOperations"/> as the signed-in person, the same operation an agent calls; its decision point refuses one who is not an
/// administrator.
/// </summary>
[ApiController]
[Authorize(Policy = Policies.Viewer)]
[Route("api/instances")]
public sealed class InstancesController(ServerAreaOperations operations, OperationPipeline pipeline, CurrentUser currentUser) : ControllerBase
{
    private async Task<IActionResult> RunAsync(Operation operation, JsonObject input, Func<object?, IActionResult> answer, CancellationToken cancellation)
    {
        var result = await OperationActions.RunAsync(pipeline, operation, currentUser, input, cancellation);
        return result.Error is { } error ? OperationActions.Refused(error) : answer(result.Value);
    }

    [HttpGet]
    public Task<IActionResult> List(CancellationToken cancellation) =>
        RunAsync(operations.List, OperationActions.Input(), v => Ok(((ServerList)v!).Servers), cancellation);

    /// <summary>
    /// Links a Runner group with a Gateway group this console manages: the Gateway's address goes into the Runner group's <c>gateways</c>, and the trust
    /// policy gets the rule that lets the Runner group tell the Gateway group of changed data and read its lineage.
    /// </summary>
    [HttpPost("link")]
    public Task<IActionResult> Link([FromBody] LinkRequest request, CancellationToken cancellation) =>
        RunAsync(operations.Link, OperationActions.Input(("from", request.From), ("to", request.To)), Ok, cancellation);

    /// <summary>Removes the link of a Runner group with a Gateway group: both groups' settings drop the other's address, and the trust policy's rules for the pair go.</summary>
    [HttpPost("unlink")]
    public Task<IActionResult> Unlink([FromBody] LinkRequest request, CancellationToken cancellation) =>
        RunAsync(operations.Unlink, OperationActions.Input(("from", request.From), ("to", request.To)), Ok, cancellation);

    /// <summary>The links of Runner groups with Gateway groups and what is wrong with each, and the groups with no partner, which Monitoring warns of.</summary>
    [HttpGet("links")]
    public Task<IActionResult> Links(CancellationToken cancellation) =>
        RunAsync(operations.LinkList, OperationActions.Input(), Ok, cancellation);

    [HttpDelete("{id}")]
    public Task<IActionResult> Forget(string id, CancellationToken cancellation) =>
        RunAsync(operations.Forget, OperationActions.Input(("id", id)), _ => NoContent(), cancellation);

    /// <summary>Forgets one instance of a server's group, at its address (<c>?url=https://host:port</c>); the group and its other instances stay.</summary>
    [HttpDelete("{id}/instances")]
    public Task<IActionResult> ForgetInstance(string id, [FromQuery] string url, CancellationToken cancellation) =>
        RunAsync(operations.ForgetInstance, OperationActions.Input(("id", id), ("url", url)), _ => NoContent(), cancellation);

    /// <summary>
    /// Hands an instance of a registered server's group the group's key, which the console keeps: the instance at an address, which must present a suite
    /// certificate of the group, or without one the instance at the registered address again.
    /// </summary>
    [HttpPost("{id}/join")]
    public Task<IActionResult> Join(string id, [FromBody] JoinRequest request, CancellationToken cancellation) =>
        RunAsync(operations.Join, OperationActions.Input(("id", id), ("url", request.Url)), Ok, cancellation);

    /// <summary>
    /// Replaces the console's copy of a registered server's group key with the key an instance of the group holds (it sends only a key that opens the group's state): the instance
    /// at the registered address, or the one at an address, which must present a suite certificate of the group. The repair of a copy that is lost or wrong; a join never replaces it.
    /// </summary>
    [HttpPost("{id}/group-key/take")]
    public Task<IActionResult> TakeGroupKey(string id, [FromBody] JoinRequest request, CancellationToken cancellation) =>
        RunAsync(operations.GroupKeyTake, OperationActions.Input(("id", id), ("url", request.Url)), Ok, cancellation);
}
