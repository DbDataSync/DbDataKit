using DbDataKit.Config.Git;

namespace DbDataKit.Web.Auth;

/// <summary>
/// Which product's sign-in this is. Everything that has to be told apart between products on the same machine derives from the name, so two products never share a
/// cookie, a configuration section or a claim: <c>DbDataKit</c> reads <c>DbDataKit:Auth</c> and sets the cookie <c>dbdatakit.session</c>.
/// </summary>
/// <param name="Name">The product's name; the cookie, scheme, section and claim derive from it.</param>
/// <param name="InviteCommandText">The command that prints a fresh invitation when it is not <c>&lt;name&gt; invite</c> (the console's is <c>dbdatakit-console user invite</c>).</param>
/// <param name="SetupLinkCommandText">The command that makes a new setup link for a host that has no user yet (the console's is <c>dbdatakit-console setup link</c>); without one it is <see cref="InviteCommand"/>.</param>
public sealed record AuthProduct(string Name, string? InviteCommandText = null, string? SetupLinkCommandText = null)
{
    private string Lower => Name.ToLowerInvariant();

    /// <summary>The configuration section the options are read from.</summary>
    public string Section => $"{Name}:Auth";

    /// <summary>The name of the session cookie.</summary>
    public string SessionCookie => $"{Lower}.session";

    /// <summary>The short-lived cookies that hold a passkey registration's and a passkey sign-in's challenge between the two calls.</summary>
    public string PasskeyRegistrationCookie => $"{Lower}.passkey-registration";

    public string PasskeyAssertionCookie => $"{Lower}.passkey-assertion";

    /// <summary>The authentication scheme the session handler is registered under.</summary>
    public string SchemeName => $"{Name}Session";

    /// <summary>The claim that carries the signed-in user's id.</summary>
    public string UserIdClaim => $"{Lower}:userId";

    /// <summary>The command that prints a fresh first-run invitation.</summary>
    public string InviteCommand => InviteCommandText ?? $"{Lower} invite";

    /// <summary>The command that makes a new setup link while the host has no user (plan 23a FQ19).</summary>
    public string SetupLinkCommand => SetupLinkCommandText ?? InviteCommand;

    /// <summary>What a change is attributed to when nobody is signed in: an unauthenticated deployment, or the server acting on its own.</summary>
    public GitAuthor SystemAuthor { get; } = new(Name, $"{Name.ToLowerInvariant()}@localhost");
}
