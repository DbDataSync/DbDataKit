namespace DbDataKit.State;

/// <summary>
/// One account per person across the ways of signing in to a host's own accounts. A local user (a passkey) and a Windows account are matched on the address (<see cref="AccountKey"/>): the
/// first sign-in by a method that no account has seen finds the account that holds the person's address and gets a credential on it, so the person has the same roles and the same user id (the audit's) whichever way they come in.
/// <para>
/// **What is trusted to say whose an address is.** (1) A local user's address is the one an administrator entered when making the invitation (or set afterwards); what the person types when redeeming is never used. (2) A Windows
/// account's is its user principal name as the domain issued it (the Kerberos ticket's claim), never the SAM name. Anything else (an address nobody checked, an account made before addresses were keyed) is stored for display and **never links**: it neither finds an account nor
/// is found by one. An address is held by one account; a sign-in that would take one another account holds is refused with a message, not merged and not renamed.
/// </para>
/// </summary>
public sealed class AccountLinker(IUserAccounts users)
{
    /// <summary>
    /// The user for a Windows sign-in. A SID already known is that user (its UPN, when the domain gives one, becomes the account's address, or is refused if another account holds it). A new SID needs the UPN: it joins the account that
    /// holds that address (an invited local user), or makes a new one. A new SID with no UPN, only a SAM name (<c>DOMAIN\user</c>), is refused: a SAM name is not an address, and guessing one would
    /// make the same person two accounts, or two people one.
    /// </summary>
    public UserRecord SignInWindows(string sid, string name, string? upn, UserRole role)
    {
        // a claim that is not an address (a SAM name where a UPN should be) is no key; the SID alone identifies the account
        var key = AccountKey.Normalize(upn);
        var user = users.FindByCredential(CredentialMethods.Windows, sid);
        if (user is null)
        {
            if (key is null)
                throw new AccountConflictException(
                    $"'{name}' is a Windows account the domain gave no user principal name (user@domain), so it cannot be matched to a person's account here. " +
                    "Give the account a UPN in the directory, or sign in another way.");
            user = users.FindByEmail(key);
            if (user is null)
            {
                user = users.CreateUser(name, upn!.Trim(), role, emailVerified: true);
                users.AddCredential(user.Id, CredentialMethods.Windows, sid, label: name);
                return user;
            }
            users.AddCredential(user.Id, CredentialMethods.Windows, sid, label: name);
        }
        else if (key is not null && user.EmailKey != key)
            user = users.SetVerifiedEmail(user.Id, upn!);

        // the group is the authority for what a Windows sign-in is allowed, as it always was
        if (user.Role != role)
        {
            users.SetRole(user.Id, role);
            user = user with { Role = role };
        }
        return user;
    }
}
