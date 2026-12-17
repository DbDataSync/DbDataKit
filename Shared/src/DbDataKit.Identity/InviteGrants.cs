using DbDataKit.State;
using DbDataKit.Web.Auth;
using DbDataKit.Web.Trust;

namespace DbDataKit.Identity;

/// <summary>
/// Gives the person an invitation made their roles once they redeem it: an assignment in each app and on each server the invitation names (<see cref="InviteRecord.Grants"/>). The console's
/// invitation of a person names the console's app and the server that hosts the home, so the person can sign in to the console and, as an administrator, edit the home's people from it.
/// Design: Shared/src/DbDataKit.Identity/README.md#how-a-console-signs-people-in
/// </summary>
public sealed class InviteGrants(HomeDirectory directory) : IInviteRedemption
{
    public void Redeemed(InviteRecord invite, UserRecord user)
    {
        foreach (var grant in invite.Grants)
        {
            if (!ServerRoles.TryParse(grant.Roles, out var roles)) continue;
            if (grant.App is { Length: > 0 } app) directory.AssignApp(AssignmentSubject.User(user.Id), app, roles);
            else if (grant.Server is { Length: > 0 } server) directory.Assign(AssignmentSubject.User(user.Id), server, roles);
        }
    }
}
