using DbDataKit.Operations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DbDataKit.Web.Auth.Controllers;

public sealed record UserCredentialSummary(
    string Id, string Method, string? Label, DateTimeOffset CreatedAtUtc, DateTimeOffset? LastUsedAtUtc);

/// <param name="Id">The account's id.</param>
/// <param name="DisplayName">The person's name.</param>
/// <param name="Email">The account's address, if any.</param>
/// <param name="Role">Admin or Viewer.</param>
/// <param name="Enabled">Whether the person may sign in.</param>
/// <param name="Credentials">The ways the person signs in.</param>
/// <param name="EmailVerified">Whether the address is one this installation matches other ways of signing in on. False with an address: it was typed by the person and nobody checked it; an administrator can set it.</param>
public sealed record UserSummary(
    string Id, string DisplayName, string? Email, string Role, bool Enabled,
    IReadOnlyList<UserCredentialSummary> Credentials, bool EmailVerified = false);

/// <param name="Role">Admin or Viewer.</param>
/// <param name="Enabled">Whether the person may sign in.</param>
/// <param name="Email">Sets the account's address: an administrator vouches for it, so it is the key the person's other ways of signing in are matched on (plan 13a U16). Refused when another account holds it.</param>
public sealed record UpdateUserRequest(string? Role, bool? Enabled, string? Email = null);

/// <summary>
/// Who exists, what they may do, and how they get in. Each route runs one of <see cref="UserOperations"/> as the signed-in person, the same operation an agent calls. Any signed-in person reaches the
/// route and the operation's decision point refuses one who is not an administrator, so a refused call is recorded by the operation like any other.
/// </summary>
[ApiController]
[Authorize(Policy = Policies.Viewer)]
[Route("api/users")]
public sealed class UsersController(UserOperations operations, OperationPipeline pipeline, CurrentUser currentUser)
    : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> List(CancellationToken cancellation)
    {
        var result = await OperationActions.RunAsync(pipeline, operations.List, currentUser, OperationActions.Input(), cancellation);
        return result.Error is { } error ? OperationActions.Refused(error) : Ok(((UserList)result.Value!).Users);
    }

    [HttpPut("{id}")]
    public async Task<IActionResult> Update(string id, [FromBody] UpdateUserRequest request, CancellationToken cancellation)
    {
        var input = OperationActions.Input(("id", id), ("role", request.Role), ("enabled", request.Enabled), ("email", request.Email));
        var result = await OperationActions.RunAsync(pipeline, operations.Update, currentUser, input, cancellation);
        return result.Error is { } error ? OperationActions.Refused(error) : Ok(result.Value);
    }

    /// <summary>Removes one way in; refused when it is the person's last (<see cref="UserOperations.RemoveCredential"/>).</summary>
    [HttpDelete("{id}/credentials/{credentialId}")]
    public async Task<IActionResult> RemoveCredential(string id, string credentialId, CancellationToken cancellation)
    {
        var result = await OperationActions.RunAsync(pipeline, operations.RemoveCredential, currentUser, OperationActions.Input(("id", id), ("credential_id", credentialId)), cancellation);
        return result.Error is { } error ? OperationActions.Refused(error) : NoContent();
    }
}
