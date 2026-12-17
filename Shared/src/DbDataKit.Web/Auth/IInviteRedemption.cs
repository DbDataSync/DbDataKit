using DbDataKit.State;

namespace DbDataKit.Web.Auth;

/// <summary>What a host does once an invitation is redeemed and its account has a way in: the identity home gives the account the roles the invitation carries (<see cref="InviteRecord.Grants"/>).</summary>
public interface IInviteRedemption
{
    void Redeemed(InviteRecord invite, UserRecord user);
}
