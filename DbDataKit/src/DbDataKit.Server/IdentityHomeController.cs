using System.Text.Json.Nodes;
using DbDataKit.Operations;
using DbDataKit.Web.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DbDataKit.Server;

/// <summary>
/// The choice of identity home, for the Users screen: the setting with the Gateways to choose from (<c>GET</c>) and another choice (<c>PUT</c>). Each route runs one of
/// <see cref="ConsoleIdentityHomeOperations"/> as the signed-in person, which decides who may and records the call. <c>GET /api/identity/home</c> says which home people sign in through.
/// Design: Shared/src/DbDataKit.Identity/README.md#how-a-console-signs-people-in
/// </summary>
[ApiController]
[Route("api/identity/home/choice")]
[Authorize(Policies.Viewer)]
public sealed class IdentityHomeController(ConsoleIdentityHomeOperations operations, OperationPipeline pipeline, CurrentUser currentUser) : ControllerBase
{
    private async Task<IActionResult> RunAsync(Operation operation, JsonObject input, CancellationToken cancellation)
    {
        var result = await OperationActions.RunAsync(pipeline, operation, currentUser, input, cancellation);
        return result.Error is { } error ? OperationActions.Refused(error) : Ok(result.Value);
    }

    [HttpGet]
    public Task<IActionResult> Show(CancellationToken ct) => RunAsync(operations.Show, OperationActions.Input(), ct);

    [HttpPut]
    [Authorize(Policies.Admin)]
    public Task<IActionResult> Set([FromBody] IdentityHomeSetInput body, CancellationToken ct) => RunAsync(operations.Set, OperationActions.Input(("gateway", body.Gateway)), ct);
}
