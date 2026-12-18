using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.State;
using DbDataKit.Web.Trust;

namespace DbDataKit.Identity;

/// <summary>An access token the home vouched for: the person it signs in as, as the home describes them now, and the token's id, name and end.</summary>
public sealed record VerifiedAccessToken(HomeIdentity Identity, string TokenId, string TokenName, DateTimeOffset? ExpiresAtUtc);

/// <summary>
/// The home's answer about an access token (<c>ddk_...</c>), for a paired console that was handed one: whether it signs anyone in, and if it does, who, with the same claims an id token carries
/// (<c>sub</c>, <c>name</c>, <c>email</c>, <c>email_verified</c>, <c>groups</c>, <c>dbdata_roles</c>, <c>attrs</c>) and the token's <c>token_id</c>, <c>token_name</c> and <c>expires</c>. A token that is
/// unknown, wrong, revoked or expired, or whose person is disabled, answers <c>{"active": false}</c> and nothing else. The home records when the token was last used, as at any other use.
/// Design: docs/agent-tools.md#mcp-clients
/// </summary>
public static class AccessTokenVerification
{
    /// <summary>The call under the home's admin API (<see cref="IdentityAdminApi.Prefix"/>): <c>POST tokens/verify</c> with <c>{"token"}</c>.</summary>
    public const string Path = "tokens/verify";

    /// <summary>The home's answer about <paramref name="token"/>.</summary>
    public static JsonObject Answer(StateDatabase state, string? token, AccessTokenPolicy? policy = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        var users = new IdentityUserStore(state);
        if (string.IsNullOrWhiteSpace(token) || new AccessTokens(state, users, policy).VerifyBearerToken(token.Trim()) is not var (user, record)) return new JsonObject { ["active"] = false };
        var directory = new HomeDirectory(state);
        var answer = new JsonObject
        {
            ["active"] = true,
            ["token_id"] = record.Id,
            ["token_name"] = record.Name,
            ["expires"] = record.ExpiresAtUtc?.UtcDateTime.ToString("O"),
            ["sub"] = user.Id,
            ["name"] = user.DisplayName,
            ["email"] = user.Email,
            ["email_verified"] = user.EmailVerified,
            ["groups"] = new JsonArray([.. directory.GroupsOf(user.Id).Select(g => (JsonNode)JsonValue.Create(g.Name))]),
            ["dbdata_roles"] = JsonSerializer.SerializeToNode(directory.AllRoles(user.Id)),
        };
        if (DirectoryAttributes.ToClaim(directory.AttributesOf(user.Id)) is { } attributes) answer[DirectoryAttributes.Claim] = JsonSerializer.SerializeToNode(attributes);
        return answer;
    }

    /// <summary>What a console reads from the home's answer: the token and its person, or null for a token the home does not vouch for. An answer that is not the home's throws <see cref="FormatException"/>.</summary>
    public static VerifiedAccessToken? Read(JsonNode? answer)
    {
        if (answer is not JsonObject fields || fields["active"] is not JsonValue active || !active.TryGetValue<bool>(out var yes) || !yes) return null;
        // an answer that says active but does not describe the token and its person is not the home's: it is refused loudly, never read as nobody
        const string Unreadable = "The identity home's answer about the token could not be read.";
        try
        {
            var claims = JsonSerializer.Deserialize<JsonElement>(fields.ToJsonString());
            var identity = HomeIdentity.FromClaims(claims) ?? throw new FormatException(Unreadable + " Its attrs are not what the home sends.");
            if ((string?)fields["token_id"] is not { Length: > 0 } id) throw new FormatException(Unreadable + " It names no token_id.");
            var expires = (string?)fields["expires"] is { } at ? DateTimeOffset.Parse(at, System.Globalization.CultureInfo.InvariantCulture) : (DateTimeOffset?)null;
            return new VerifiedAccessToken(identity, id, (string?)fields["token_name"] ?? "", expires);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new FormatException(Unreadable, ex);
        }
    }
}
