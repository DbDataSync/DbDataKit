using System.Text.Json.Nodes;
using DbDataKit.Operations;
using DbDataKit.Web.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DbDataKit.Server;

public sealed record PairRequest(string Url, string Code, string? Name);

/// <param name="From">The server that will publish (a Build server): its id or name.</param>
/// <param name="To">The server it publishes to (a Gateway): its id or name.</param>
/// <param name="Name">What the publisher calls the other server; the other server's name, made into an id, when empty.</param>
public sealed record LinkRequest(string From, string To, string? Name);

public sealed record PendingSummary(string Id, string Name, string Product, string Url, DateTimeOffset LastSeen);

/// <param name="Generation">The compatibility generation the server reported, or the one last recorded for it (24a UC05); null when it states none.</param>
/// <param name="OutsideSupport">Set when the server is further from this console than N and N-1: the words that say how far apart they are and which side to upgrade.</param>
/// <param name="GroupJoin">On a pairing of a server whose group takes its key from the console (a runner, plan 28c E20d): null when the instance was given the group's key, else why not (the pairing stands; join it again from the server's page).</param>
/// <param name="Certificate">The server's management certificate as the console knows it: its end, its last renewal, the certificates the console trusts from it and a warning when a renewal is due and has not happened.</param>
public sealed record InstanceSummary(string Id, string Name, string Url, string? Product, string? Version, int? ApiVersion, bool Reachable, bool? Ready, string? Problem, DateTimeOffset? PairedAt, int? Generation = null, string? OutsideSupport = null, string? GroupJoin = null,
    CertificateSummary? Certificate = null);

/// <summary>One certificate on a server's trust list in the console.</summary>
/// <param name="Current">Whether it is the one the server presents now, as far as the console knows.</param>
public sealed record TrustedCertificateSummary(string Fingerprint, DateTimeOffset Added, DateTimeOffset? Expires, DateTimeOffset? Seen, bool Current);

/// <summary>A management certificate and its renewal, for the Servers page.</summary>
/// <param name="NotAfter">When the certificate presented now ends; null when the console has not learned it yet.</param>
/// <param name="Renewed">When the console last renewed it; null when it never has.</param>
/// <param name="Checked">When the console last asked about it.</param>
/// <param name="Trusted">The certificates the console accepts from the server.</param>
/// <param name="Warning">Set when the certificate is inside its renewal window (or no longer covers the server's names) and the renewal has not happened: why not.</param>
/// <param name="Problem">What went wrong at the last check, even outside the window.</param>
public sealed record CertificateSummary(DateTimeOffset? NotAfter, DateTimeOffset? Renewed, DateTimeOffset? Checked, IReadOnlyList<TrustedCertificateSummary> Trusted, string? Warning, string? Problem);

/// <param name="Url">The address of another instance of the group; empty to hand the key to the instance at the registered address again.</param>
/// <param name="Code">A pairing code made on that instance (or any of the group): it proves the instance serves the group before the key is sent.</param>
public sealed record JoinRequest(string? Url, string? Code);

/// <summary>
/// The servers this console manages: list them with how each is, pair another, forget one. Each route runs one of <see cref="ServerAreaOperations"/> as the
/// signed-in person, the same operation an agent calls; its decision point refuses one who is not an administrator, since pairing gives this console's signing
/// key to another machine.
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

    /// <summary>The servers that announced themselves and wait to be confirmed (never their codes).</summary>
    [HttpGet("pending")]
    public Task<IActionResult> Pending(CancellationToken cancellation) =>
        RunAsync(operations.PendingList, OperationActions.Input(), v => Ok(((PendingServerList)v!).Servers), cancellation);

    /// <summary>Pairs with a waiting server, as an administrator's confirmation.</summary>
    [HttpPost("pending/{id}/confirm")]
    public Task<IActionResult> Confirm(string id, CancellationToken cancellation) =>
        RunAsync(operations.Confirm, OperationActions.Input(("id", id)), Ok, cancellation);

    /// <summary>Forgets a waiting server without pairing; it will be listed again while it keeps announcing.</summary>
    [HttpDelete("pending/{id}")]
    public Task<IActionResult> Reject(string id, CancellationToken cancellation) =>
        RunAsync(operations.Reject, OperationActions.Input(("id", id)), _ => NoContent(), cancellation);

    [HttpGet]
    public Task<IActionResult> List(CancellationToken cancellation) =>
        RunAsync(operations.List, OperationActions.Input(), v => Ok(((ServerList)v!).Servers), cancellation);

    [HttpPost]
    public Task<IActionResult> Pair([FromBody] PairRequest request, CancellationToken cancellation) =>
        RunAsync(operations.Pair, OperationActions.Input(("url", request.Url), ("code", request.Code), ("name", request.Name)), Ok, cancellation);

    /// <summary>
    /// Pairs two servers this console manages: the Gateway makes a single-use code, and the runner pairs with it, both as the signed-in person, so no code is
    /// typed; the runner then tells the Gateway's cache when it wrote data.
    /// </summary>
    [HttpPost("link")]
    public Task<IActionResult> Link([FromBody] LinkRequest request, CancellationToken cancellation) =>
        RunAsync(operations.Link, OperationActions.Input(("from", request.From), ("to", request.To), ("name", request.Name)), Ok, cancellation);

    [HttpDelete("{id}")]
    public Task<IActionResult> Forget(string id, CancellationToken cancellation) =>
        RunAsync(operations.Forget, OperationActions.Input(("id", id)), _ => NoContent(), cancellation);

    /// <summary>
    /// Joins an instance to the group of a registered server: hands it the group's key, which the console keeps. With an address and a code, the instance at
    /// that address is paired first, which proves it serves the group; without, the instance at the registered address is given the key again.
    /// </summary>
    [HttpPost("{id}/join")]
    public Task<IActionResult> Join(string id, [FromBody] JoinRequest request, CancellationToken cancellation) =>
        RunAsync(operations.Join, OperationActions.Input(("id", id), ("url", request.Url), ("code", request.Code)), Ok, cancellation);

    /// <summary>
    /// Replaces the console's copy of a registered server's group key with the key an instance of the group holds (it sends only a key that opens the group's state): the instance
    /// at the registered address, or the one at an address paired first with a code made there. The repair of a copy that is lost or wrong; a join never replaces it.
    /// </summary>
    [HttpPost("{id}/group-key/take")]
    public Task<IActionResult> TakeGroupKey(string id, [FromBody] JoinRequest request, CancellationToken cancellation) =>
        RunAsync(operations.GroupKeyTake, OperationActions.Input(("id", id), ("url", request.Url), ("code", request.Code)), Ok, cancellation);
}
