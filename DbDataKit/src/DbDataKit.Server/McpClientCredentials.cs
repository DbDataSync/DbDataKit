using DbDataKit.Identity;
using DbDataKit.Web.Auth;

namespace DbDataKit.Server;

/// <summary>
/// An MCP client's token as a bearer token (<c>Authorization: Bearer ddk_...</c>): an access token of the identity home that the console asked the home to make for the client's owner. It signs in as that
/// person while the home vouches for the token (not revoked or expired, the person enabled and given a role on the console), the console has not revoked it, the client is still registered and the external
/// model connection it was registered through still reads. The principal names the client and its connection, so an operation it calls is an agent's call through that client, matched by the agent data
/// rules through the connection. A token of the home made for anything else (a person's own, a service account's made at the home) is no client's, and is refused here. A token whose connection was
/// removed removes the connection's clients and is refused.
/// </summary>
public sealed class McpClientCredentials(ConsoleAgents agents, HomeAccessTokens home, McpClientConnections external) : IAgentClientCredentials
{
    /// <summary>The path that says who a token signs in as, and through which MCP client.</summary>
    public const string WhoAmIPath = "/api/agents/whoami";

    /// <summary>
    /// True for the paths a request signed in with an agent's token may use: the console's MCP endpoint and the answer to who it is. The rest of the console is the person's own: an agent's calls reach it
    /// through operations on the MCP endpoint, where the agent data rules and the approvals of an agent hold.
    /// </summary>
    public static bool Allows(PathString path) =>
        path.Equals(WhoAmIPath, StringComparison.OrdinalIgnoreCase) || path.Equals(ConsoleMcp.Path, StringComparison.OrdinalIgnoreCase);

    public string Prefix => AccessTokens.TokenPrefix;

    public async Task<AgentClientSignIn?> VerifyAsync(string token, CancellationToken cancellation)
    {
        if (await home.VerifyAsync(token, cancellation) is not var (verified, person)) return null;
        if (agents.Store.ClientOfToken(verified.TokenId) is not { } client || client.Owner != person.Id) return null;
        switch (external.StateOf(client.Connection))
        {
            case ExternalConnectionState.Removed:
                await external.RemoveDeletedByHand(client.Connection, cancellation);
                return null;
            case ExternalConnectionState.NotUsable:
                return null;
        }
        agents.Store.MarkClientTokenUsed(verified.TokenId);
        return new AgentClientSignIn(person, client.Id, client.Name, client.Connection);
    }
}
