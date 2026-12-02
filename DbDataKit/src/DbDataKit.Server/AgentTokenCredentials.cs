using DbDataKit.State;
using DbDataKit.Web.Auth;

namespace DbDataKit.Server;

/// <summary>
/// An outside agent's way into the console as <c>ui mcp --report-to</c> sends it: the person's id as the user name and a token made on the Agents page as the password (HTTP Basic). The token is a token of one of
/// the person's MCP clients and signs in as the same user, with the same id and role, so the inbox shows the step to that person and only that person can answer it. What such a request may reach is limited to
/// the outside endpoints (<see cref="Allows"/>). It goes away with <c>ui mcp</c>; an MCP client's own way in is its token as a bearer token (<see cref="McpClientCredentials"/>).
/// </summary>
public sealed class AgentTokenCredentials(AgentStore store, IUserAccounts users, McpClientConnections external) : IPasswordCredentials
{
    /// <summary>The paths a request signed in with a token may use: the outside agent's ask, its answer and the record it posts. Everything else of the console is for a person signed in.</summary>
    public const string AllowedPrefix = "/api/agents/outside/";

    /// <summary>The path that says who a token signs in as, and through which MCP client.</summary>
    public const string WhoAmIPath = "/api/agents/whoami";

    /// <summary>
    /// True for the paths a request signed in with an agent's token may use: the console's MCP endpoint, the outside endpoints and the answer to who it is. The rest of the console is the person's own: an
    /// agent's calls reach it through operations on the MCP endpoint, where the agent data rules and the approvals of an agent hold.
    /// </summary>
    public static bool Allows(PathString path) =>
        path.StartsWithSegments(AllowedPrefix.TrimEnd('/'), StringComparison.OrdinalIgnoreCase) || path.Equals(WhoAmIPath, StringComparison.OrdinalIgnoreCase)
        || path.Equals(ConsoleMcp.Path, StringComparison.OrdinalIgnoreCase);

    public UserRecord? Verify(string userName, string password)
    {
        if (store.VerifyToken(password) is not { } person || !string.Equals(person, userName.Trim(), StringComparison.Ordinal)) return null;
        // a token of a client whose external model connection is gone or does not read is refused here too
        if (store.VerifyClientToken(password) is { } client && external.StateOf(client.Connection) != ExternalConnectionState.Usable) return null;
        var user = users.Get(person);
        return user is { Enabled: true } ? user : null;
    }
}

/// <summary>
/// An MCP client's token as a bearer token (<c>Authorization: Bearer ddka_...</c>): it signs in as the person who registered the client, while the person's account is enabled, the token is neither revoked nor
/// expired, the client is still registered and the external model connection it was registered through is still one that reads. The principal names the client and its connection, so an operation it calls is
/// an agent's call through that client, matched by the agent data rules through the connection. A token whose connection was removed removes the connection's clients and is refused.
/// </summary>
public sealed class McpClientCredentials(AgentStore store, IUserAccounts users, McpClientConnections external) : IAgentClientCredentials
{
    public string Prefix => AgentStore.TokenPrefix;

    public AgentClientSignIn? Verify(string token)
    {
        if (store.VerifyClientToken(token) is not { } signIn) return null;
        switch (external.StateOf(signIn.Connection))
        {
            case ExternalConnectionState.Removed:
                external.RemoveClientsOf(signIn.Connection, "its file was gone at the next call");
                return null;
            case ExternalConnectionState.NotUsable:
                return null;
        }
        return users.Get(signIn.Person) is { Enabled: true } user ? new AgentClientSignIn(user, signIn.ClientId, signIn.ClientName, signIn.Connection) : null;
    }
}
