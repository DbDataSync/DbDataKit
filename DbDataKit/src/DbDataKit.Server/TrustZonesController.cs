using DbDataKit.Operations;
using DbDataKit.Web.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DbDataKit.Server;

/// <summary>
/// The Zones section of the Trust policy screen: <c>GET api/trust/zones</c> runs <see cref="ZoneOperations.List"/> as the signed-in person, the same
/// operation an agent calls.
/// Design: docs/vaults.md#a-zones-vault
/// </summary>
[ApiController]
[Authorize(Policy = Policies.Viewer)]
[Route("api/trust/zones")]
public sealed class TrustZonesController(ZoneOperations operations, OperationPipeline pipeline, CurrentUser currentUser) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken cancellation)
    {
        var result = await OperationActions.RunAsync(pipeline, operations.List, currentUser, OperationActions.Input(), cancellation);
        return result.Error is { } error ? OperationActions.Refused(error) : Ok(result.Value);
    }
}
