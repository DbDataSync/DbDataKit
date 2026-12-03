using DbDataKit.State;
using DbDataKit.Web.Auth;

namespace DbDataKit.Server;

/// <summary>
/// An MCP client's token as a bearer token (<c>Authorization: Bearer ddka_...</c>): it signs in as the person who registered the client, while the person's account is enabled, the token is neither revoked nor
/// expired, the client is still registered and the external model connection it was registered through is still one that reads. The principal names the client and its connection, so an operation it calls is
/// an agent's call through that client, matched by the agent data rules through the connection. A token whose connection was removed removes the connection's clients and is refused.
/// </summary>
public sealed class McpClientCredentials(AgentStore store, IUserAccounts users, McpClientConnections external) : IAgentClientCredentials
{
    /// <summary>The path that says who a token signs in as, and through which MCP client.</summary>
    public const string WhoAmIPath = "/api/agents/whoami";

    /// <summary>
    /// True for the paths a request signed in with an agent's token may use: the console's MCP endpoint and the answer to who it is. The rest of the console is the person's own: an agent's calls reach it
    /// through operations on the MCP endpoint, where the agent data rules and the approvals of an agent hold.
    /// </summary>
    public static bool Allows(PathString path) =>
        path.Equals(WhoAmIPath, StringComparison.OrdinalIgnoreCase) || path.Equals(ConsoleMcp.Path, StringComparison.OrdinalIgnoreCase);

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
