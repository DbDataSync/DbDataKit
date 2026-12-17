using DbDataKit.State;
using DbDataKit.Web.Trust;

namespace DbDataKit.Identity.Tests;

public sealed class InviteGrantsTests : IDisposable
{
    private readonly HomeFixture _home = new();
    public void Dispose() => _home.Dispose();

    [Fact]
    public void A_person_invited_to_the_console_holds_the_console_role_and_the_homes_server_role_once_they_redeem()
    {
        var invites = new IdentityInviteStore(_home.Database);
        var minted = invites.Create(UserRole.Viewer, null, null, null, "ada@example.com",
            [new InviteGrant("console", null, ["viewer"]), new InviteGrant(null, "gateway-1", ["viewer"])]);

        // the grants are kept with the invitation until the account exists
        var found = invites.Find(minted.Code);
        Assert.NotNull(found);
        Assert.Equal(2, found.Grants.Count);

        var ada = _home.Users.CreateUser("Ada", null, UserRole.Viewer);
        new InviteGrants(_home.Directory).Redeemed(found, ada);

        Assert.Equal(ServerRole.Viewer, _home.Directory.RolesIn(ada.Id, "console"));
        Assert.Equal(ServerRole.Viewer, _home.Directory.RolesOn(ada.Id, "gateway-1").Roles);
        Assert.Equal(ServerRole.None, _home.Directory.RolesIn(ada.Id, "notes"));
    }

    [Fact]
    public void An_invitation_without_grants_gives_no_role()
    {
        var invites = new IdentityInviteStore(_home.Database);
        var found = invites.Find(invites.Create(UserRole.Admin, email: "bo@example.com").Code)!;
        var bo = _home.Users.CreateUser("Bo", null, UserRole.Admin);

        new InviteGrants(_home.Directory).Redeemed(found, bo);

        Assert.Empty(found.Grants);
        Assert.Equal(ServerRole.None, _home.Directory.RolesIn(bo.Id, "console"));
    }
}
