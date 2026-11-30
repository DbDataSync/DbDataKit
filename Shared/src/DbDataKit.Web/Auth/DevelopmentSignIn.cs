namespace DbDataKit.Web.Auth;

/// <summary>
/// Registered by a host that signs people in when it runs with the development flag (<c>server run --development</c>): a request that brings no session,
/// or one that no longer resolves, is the development administrator (<see cref="Trust.DevelopmentAdministrator"/>), whom the host made at its start. A
/// console token or a user name with a token is still checked as usual. <c>/api/auth/status</c> says so, and the web app shows a banner on every page.
/// </summary>
public sealed class DevelopmentSignIn;
