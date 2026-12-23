using DbDataKit.State;

namespace DbDataKit.Web.Trust;

/// <summary>
/// The person a server started with the development flag (<c>server run --development</c>) takes every request without credentials to be. Every server
/// names them the same way, with the same user id, so the audit of a development instance agrees from the console to the Gateway. A server that keeps
/// people (the console, the Gateway's identity home) makes them at its start with every role it has; the Workspace and the Runner keep nobody and take
/// a request without a token as theirs, with every server role.
/// </summary>
public static class DevelopmentAdministrator
{
    /// <summary>The user id, the same in every server (an id of the form the state's users have, 32 hexadecimal digits).</summary>
    public const string Id = "00000000000000000000000000000d0a";

    /// <summary>The name screens and the audit show.</summary>
    public const string Name = "Development administrator";

    /// <summary>Every server role: viewer, operator, author, approver and admin.</summary>
    public const ServerRole Roles = ServerRole.Viewer | ServerRole.Operator | ServerRole.Author | ServerRole.Approver | ServerRole.Admin;

    /// <summary>The paired client a request without a token comes from on a server in development mode: no console signed it, so it is named for the mode.</summary>
    public static TrustedTokenIssuer Client { get; } = new("development", "development mode", [], Roles, ClientKind.Console);

    /// <summary>How long the token <see cref="Token"/> makes is good for: one request.</summary>
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Makes the person in <paramref name="users"/> when they are not there, and gives them back the name and the access they had when they
    /// are, so a development instance always has its administrator (what they may do is the host's: the console's own accounts are administrators,
    /// and a Gateway assigns them every role on itself). Returns the person as stored.
    /// </summary>
    public static UserRecord Ensure(IUserAccounts users)
    {
        ArgumentNullException.ThrowIfNull(users);
        var user = users.UpsertFederated(Id, Name, null);
        if (!user.Enabled) users.SetEnabled(Id, true);
        return users.Get(Id) ?? user;
    }

    /// <summary>The token a request without one stands for on a server in development mode: the person, with every role, from <see cref="Client"/>.</summary>
    public static ValidatedToken Token(DateTimeOffset now) =>
        new(Client, Id, Name, IsConsole: false, Roles, new Dictionary<string, ServerRole>(), "development-" + Guid.NewGuid().ToString("N"), now, now + Lifetime);
}
