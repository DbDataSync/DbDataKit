using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Operations;
using DbDataKit.Web.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DbDataKit.Server;

/// <summary>One item of a new release: a package on a runner (or a definition on a Gateway, <paramref name="Product"/> <c>gateway</c> with its <paramref name="Kind"/>) moved from one channel to the next; <paramref name="Source"/> is the server the version is read from (absent: the target itself).</summary>
public sealed record ReleaseItemBody(string Target, string Name, int Version, string FromChannel, string ToChannel, string? Source = null, string? Product = null, string? Kind = null);

public sealed record ReleaseBody(string Name, List<ReleaseItemBody>? Items);

/// <summary>
/// The Releases screen's calls: <c>GET api/releases[/{id}]</c>, <c>GET api/releases/kinds</c>, <c>POST api/releases</c> (a draft), <c>{id}/approve</c>, <c>{id}/start</c>, <c>{id}/resume</c> and <c>{id}/abandon</c>. Each runs one of
/// <see cref="ReleaseOperations"/> as the signed-in person, which decides who may and records the call; start and resume answer when the release has succeeded or stopped.
/// </summary>
[ApiController]
[Authorize(Policy = Policies.Viewer)]
[Route("api/releases")]
public sealed class ReleasesController(ReleaseOperations operations, OperationPipeline pipeline, CurrentUser currentUser) : ControllerBase
{
    private async Task<IActionResult> RunAsync(Operation operation, JsonObject input, Func<object?, IActionResult> answer, CancellationToken cancellation)
    {
        try
        {
            var result = await OperationActions.RunAsync(pipeline, operation, currentUser, input, cancellation);
            return result.Error is { } error ? OperationActions.Refused(error) : answer(result.Value);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return StatusCode(499, new { error = "The request was cancelled; the release is stopped at its item and can be resumed." });
        }
    }

    private static JsonObject Id(string id) => OperationActions.Input(("id", id));

    [HttpGet]
    public Task<IActionResult> List(CancellationToken ct) => RunAsync(operations.List, OperationActions.Input(), v => Ok(((ReleaseList)v!).Releases), ct);

    /// <summary>The kinds of a Gateway's definitions a release promotes, for the screen's kind picker.</summary>
    [HttpGet("kinds")]
    public IActionResult Kinds() => Ok(ConsoleReleases.GatewayKinds);

    [HttpGet("{id}")]
    public Task<IActionResult> Get(string id, CancellationToken ct) => RunAsync(operations.Show, Id(id), Ok, ct);

    [HttpPost]
    public Task<IActionResult> Create([FromBody] ReleaseBody body, CancellationToken ct)
    {
        var items = JsonSerializer.SerializeToNode((body.Items ?? []).Select(i => new ReleaseItemInput(i.Target, i.Name, i.Version, i.FromChannel, i.ToChannel, i.Source, i.Product, i.Kind)).ToList(), OperationJson.Options);
        return RunAsync(operations.Create, OperationActions.Input(("name", body.Name), ("items", items)), v => Created("/api/releases/", v), ct);
    }

    [HttpPost("{id}/approve")]
    public Task<IActionResult> Approve(string id, CancellationToken ct) => RunAsync(operations.Approve, Id(id), Ok, ct);

    [HttpPost("{id}/abandon")]
    public Task<IActionResult> Abandon(string id, CancellationToken ct) => RunAsync(operations.Abandon, Id(id), Ok, ct);

    [HttpPost("{id}/start")]
    public Task<IActionResult> Start(string id, CancellationToken ct) => RunAsync(operations.Start, Id(id), Ok, ct);

    [HttpPost("{id}/resume")]
    public Task<IActionResult> Resume(string id, CancellationToken ct) => RunAsync(operations.Resume, Id(id), Ok, ct);
}
