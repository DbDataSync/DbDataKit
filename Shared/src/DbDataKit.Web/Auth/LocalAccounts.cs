namespace DbDataKit.Web.Auth;

/// <summary>
/// Which roles a host's own accounts may hold. A host whose people sign in through an identity home keeps accounts of its own only for its break-glass administrators, who sign in when the
/// home cannot be reached: an invitation or a change of role to anything else is refused with <see cref="Refusal"/>.
/// </summary>
/// <param name="AdministratorsOnly">True when the host's own accounts are administrators only.</param>
/// <param name="Refusal">What a refused invitation or change of role says: where everyone else is invited instead.</param>
public sealed record LocalAccounts(bool AdministratorsOnly, string Refusal)
{
    /// <summary>Accounts of any role (a host with no identity home).</summary>
    public static LocalAccounts Any { get; } = new(false, "");

    /// <summary>The console's: break-glass administrators only; everyone else is a person of the identity home.</summary>
    public static LocalAccounts BreakGlass { get; } = new(true,
        "The console's own accounts are its break-glass administrators, who sign in when the identity home cannot be reached: their role is admin. Invite everyone else at the identity home, on the Users screen.");
}
