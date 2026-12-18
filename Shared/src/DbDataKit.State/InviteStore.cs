namespace DbDataKit.State;

/// <param name="UserId">Set when this invite adds a credential to somebody who already exists, rather
/// than creating a new user. That is how a Windows-authenticated person enrols a passkey for when they
/// are off the domain — the "one user, both methods" case made concrete.</param>
/// <param name="CreatedByUserId">Null for the bootstrap invite, because nobody made it.</param>
/// <param name="Email">The address the administrator invited the person at (plan 13a U16); it becomes the new account's verified address. Null for an invitation to an existing user, and for the first-run invitation, which nobody made.</param>
public sealed record InviteRecord(
    string Id, string? UserId, string? CreatedByUserId,
    DateTimeOffset CreatedAtUtc, DateTimeOffset ExpiresAtUtc, DateTimeOffset? RedeemedAtUtc, string? Email = null)
{
    /// <summary>What the account an identity home's invitation makes is given when it is redeemed: roles in an app or on a server (<see cref="InviteGrant"/>). Empty for every other invitation.</summary>
    public IReadOnlyList<InviteGrant> Grants { get; init; } = [];
}

/// <summary>Roles an invitation gives the account it makes: in an app (<c>App</c>, such as <c>console</c>) or on a server (<c>Server</c>, its instance id), one of the two.</summary>
public sealed record InviteGrant(string? App, string? Server, IReadOnlyList<string> Roles);

/// <summary>A freshly minted invite. The code is returned **once** and never stored: it is a bearer credential that arrives over chat or email, and a database somebody can
/// read must not be one somebody can sign in from.</summary>
public sealed record MintedInvite(InviteRecord Invite, string Code);
