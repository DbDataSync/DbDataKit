using System.Security.Claims;
using DbDataKit.Operations;
using DbDataKit.State;

namespace DbDataKit.Web.Auth;

/// <summary>Who an MCP client's token signs in as: the person, the client's id and name, and the external model connection the client was registered through.</summary>
public sealed record AgentClientSignIn(UserRecord User, string ClientId, string ClientName, string? Connection = null);

/// <summary>
/// The tokens of the MCP clients a host accepts (<c>Authorization: Bearer &lt;token&gt;</c>): an outside agent that connects through a registered client signs in as the person who owns it. A host that
/// registers one has <see cref="SessionAuthenticationHandler"/> try it for a bearer token that starts with <see cref="Prefix"/>; the person is the same user, with the same id and roles, as by any other way in,
/// and the principal carries the client (<see cref="AgentClientClaims"/>). Verifying may ask another server (the console asks the identity home), so it is asynchronous.
/// </summary>
public interface IAgentClientCredentials
{
    /// <summary>The start of the tokens these credentials verify; a bearer token that starts otherwise is left to the host's other ways in.</summary>
    string Prefix { get; }

    /// <summary>The person and the client a token signs in as, or null when it does not (unknown, revoked, expired, its client removed, its person disabled).</summary>
    Task<AgentClientSignIn?> VerifyAsync(string token, CancellationToken cancellation);
}

/// <summary>The claims of a principal signed in with an MCP client's token, and the caller of an operation such a principal makes.</summary>
public static class AgentClientClaims
{
    /// <summary>The value of <see cref="PasswordCredentials.MethodClaim"/> on a principal signed in with an MCP client's token.</summary>
    public const string Method = "mcp-client";

    /// <summary>The name of the MCP client the principal signed in through.</summary>
    public const string Client = "dbdata_mcp_client";

    /// <summary>The id of that MCP client.</summary>
    public const string ClientId = "dbdata_mcp_client_id";

    /// <summary>The external model connection that MCP client was registered through.</summary>
    public const string Connection = "dbdata_mcp_client_connection";

    /// <summary>The MCP client's name when the principal signed in with a client's token; null for a person's own sign-in.</summary>
    public static string? ClientOf(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.HasClaim(PasswordCredentials.MethodClaim, Method) ? user.FindFirst(Client)?.Value : null;
    }

    /// <summary>The external model connection of the MCP client the principal signed in through; null for a person's own sign-in.</summary>
    public static string? ConnectionOf(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.HasClaim(PasswordCredentials.MethodClaim, Method) ? user.FindFirst(Connection)?.Value : null;
    }

    /// <summary>
    /// The caller of an operation a principal makes, from the person's own caller (<paramref name="person"/>, which the host made from the roles): the same person through the MCP client and its external
    /// model connection, so the agent data rules of that connection and the approvals of an agent hold, when the principal signed in with a client's token; <paramref name="person"/> unchanged otherwise.
    /// </summary>
    public static OperationCaller Caller(ClaimsPrincipal user, OperationCaller person)
    {
        ArgumentNullException.ThrowIfNull(person);
        return ClientOf(user) is { } client ? person with { Connection = OperationConnection.McpClient, Via = client, ModelConnection = ConnectionOf(user) } : person;
    }
}
