namespace DbDataKit.Web.Auth;

/// <summary>
/// A way to sign in that a host adds beside Windows and passkeys, registered as a singleton and listed in <c>/api/auth/status</c>'s <c>methods</c> while it is offered, so the sign-in screen
/// offers it. A console registers <see cref="IdentityHome"/>, offered once a Gateway's identity home is set up for it.
/// </summary>
public sealed record SignInMethod(string Name)
{
    /// <summary>The identity home: the screen sends the person to <c>/api/identity/sign-in</c>.</summary>
    public static readonly SignInMethod IdentityHome = new("identity-home");

    /// <summary>Whether the method is offered now; null: always.</summary>
    public Func<bool>? Offered { get; init; }
}
