using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Identity;
using DbDataKit.State;
using DbDataKit.Web;
using DbDataKit.Web.Trust;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Server;

/// <summary>A token the identity home made for an MCP client: its id there, its secret (shown once) and when it ends.</summary>
public sealed record MadeAccessToken(string Id, string Secret, DateTimeOffset? ExpiresAtUtc);

/// <summary>Why the identity home did not make, revoke or answer about a token, in words a person can act on.</summary>
public sealed class HomeTokenException(string message, Exception? inner = null, int? status = null) : Exception(message, inner)
{
    /// <summary>What the home answered, when it answered.</summary>
    public int? Status { get; } = status;
}

/// <summary>How the console calls the identity home's admin API as itself (<see cref="IdentityAdminApi"/>): through the relay to the Gateway that holds the home.</summary>
public interface IIdentityHomeCalls
{
    /// <summary>The name of the server that holds the home, for the log; null while the console has no home or does not know that server.</summary>
    string? Home { get; }

    /// <summary>Calls <paramref name="path"/> (below <see cref="IdentityAdminApi.Prefix"/>) as the console, claiming <paramref name="roles"/>; the status and the JSON body.</summary>
    /// <exception cref="InvalidOperationException">The console has no home.</exception>
    /// <exception cref="HttpRequestException">The home did not answer.</exception>
    Task<(int Status, JsonNode? Body)> CallAsync(ServerRole roles, HttpMethod method, string path, object? body, CancellationToken ct);
}

/// <summary>The home's admin API through the relay, at the Gateway the console's home record names.</summary>
public sealed class RelayedIdentityHome(ConsoleHome home, ConsoleInstances instances, ConsoleRelay relay) : IIdentityHomeCalls
{
    public string? Home => Server()?.Name;

    public Task<(int Status, JsonNode? Body)> CallAsync(ServerRole roles, HttpMethod method, string path, object? body, CancellationToken ct) =>
        relay.CallAsConsoleAsync(Server() ?? throw new InvalidOperationException("The console has no identity home."), roles, method, IdentityAdminApi.Prefix + "/" + path, body, ct);

    private RegisteredInstance? Server() => home.Record is { } record ? instances.Registry.Find(record.Server) : null;
}

/// <summary>
/// The identity home's access tokens (<c>ddk_...</c>) as the console uses them for MCP clients. The console asks the home, through the Gateway that holds it and as itself, to make a token for the person who
/// owns a client, to revoke one, and who a token handed to the console's MCP endpoint signs in as. An answer about a token is kept for <see cref="AnswerKeptFor"/>, so a token revoked at the home stops
/// working here within that time; nothing about a token is written to the console's state but its id. The person a token signs in as is recorded as a person of the home, with the roles the home gives
/// them now (<see cref="FederatedUsers.SignIn"/>), so the console and the servers it relays to read the home's word at most <see cref="AnswerKeptFor"/> old.
/// Design: docs/agent-tools.md#mcp-clients
/// </summary>
public sealed class HomeAccessTokens(IIdentityHomeCalls calls, ConsoleHome home, FederatedUsers federated, ILogger<HomeAccessTokens> log, TimeProvider? clock = null)
{
    /// <summary>How long the console keeps the home's answer about a token before it asks again.</summary>
    public static readonly TimeSpan AnswerKeptFor = TimeSpan.FromSeconds(60);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, (VerifiedAccessToken? Answer, UserRecord? Person, string? Home, DateTimeOffset Until)> _answers = new(StringComparer.Ordinal);

    /// <summary>
    /// Who <paramref name="token"/> signs in as at the console: the token as the home describes it and the person, recorded as a person of the home. Null when the home does not vouch for it (unknown,
    /// revoked, expired, its person disabled) or gives the person no role on the console, or when the console has no home or cannot reach it (logged).
    /// </summary>
    public async Task<(VerifiedAccessToken Token, UserRecord Person)?> VerifyAsync(string token, CancellationToken ct = default)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
        var now = _clock.GetUtcNow();
        // an answer of the home before is no answer of this one
        var from = home.Record?.Server;
        if (_answers.TryGetValue(key, out var kept) && kept.Until > now && kept.Home == from) return kept is { Answer: { } a, Person: { } p } ? (a, p) : null;
        if (calls.Home is not { } server) return null;
        (int Status, JsonNode? Body) answer;
        try { answer = await calls.CallAsync(ServerRole.Viewer, HttpMethod.Post, AccessTokenVerification.Path, new { token }, ct); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidOperationException)
        {
            // recovery: the token is refused until the home answers
            log.LogWarning(ex, "The identity home at {Server} did not answer about an access token; the token is refused until it does", server);
            return null;
        }
        if (answer.Status != 200)
        {
            log.LogWarning("The identity home at {Server} answered {Status} about an access token: {Body}; the token is refused", server, answer.Status, answer.Body?.ToJsonString());
            return null;
        }
        VerifiedAccessToken? verified;
        try { verified = AccessTokenVerification.Read(answer.Body); }
        catch (FormatException ex)
        {
            // recovery: the token is refused
            log.LogError(ex, "The identity home at {Server} gave an answer about an access token the console cannot read; the token is refused", server);
            return null;
        }
        var person = verified is null ? null : federated.SignIn(verified.Identity, home.Record?.AppId ?? HomeRecord.DefaultApp);
        _answers[key] = (verified, person, from, now + AnswerKeptFor);
        return verified is not null && person is not null ? (verified, person) : null;
    }

    /// <summary>Makes a token at the home for <paramref name="userId"/>, named <paramref name="name"/>, lasting <paramref name="days"/> (the home's default when null).</summary>
    /// <exception cref="HomeTokenException">The console has no home, the home cannot be reached, or it refused (its reason is in the message).</exception>
    public async Task<MadeAccessToken> CreateAsync(string userId, string name, int? days, CancellationToken ct = default)
    {
        var body = new JsonObject { ["user"] = userId, ["name"] = name };
        if (days is { } d) body["days"] = d;
        var (status, answer) = await Call(HttpMethod.Post, "tokens", body, ct);
        if (status != 200) throw new HomeTokenException($"The identity home did not make the token: {Reason(status, answer)}", null, status);
        var expires = (string?)answer?["expires"] is { } at ? DateTimeOffset.Parse(at, System.Globalization.CultureInfo.InvariantCulture) : (DateTimeOffset?)null;
        return new MadeAccessToken((string?)answer?["id"] ?? throw new HomeTokenException("The identity home's answer names no token id."),
            (string?)answer?["token"] ?? throw new HomeTokenException("The identity home's answer holds no token."), expires);
    }

    /// <summary>Revokes a token at the home. A token the home no longer has, or has revoked already, counts as revoked.</summary>
    /// <exception cref="HomeTokenException">The console has no home, the home cannot be reached, or it refused.</exception>
    public async Task RevokeAsync(string tokenId, CancellationToken ct = default)
    {
        var (status, answer) = await Call(HttpMethod.Delete, "tokens/" + Uri.EscapeDataString(tokenId), null, ct);
        if (status is not (204 or 200 or 404)) throw new HomeTokenException($"The identity home did not revoke the token {tokenId}: {Reason(status, answer)}");
        // the next use of the token asks the home again
        _answers.Clear();
    }

    /// <summary>Revokes each token at the home, logging the ones that could not be; for a client that goes, whose tokens the console refuses from then on in any case.</summary>
    public async Task RevokeAllAsync(IEnumerable<string> tokenIds, CancellationToken ct = default)
    {
        foreach (var id in tokenIds)
        {
            try { await RevokeAsync(id, ct); }
            // recovery: the console refuses the token, and an administrator can revoke it at the home
            catch (HomeTokenException ex) { log.LogWarning(ex, "The token {Token} of a removed MCP client could not be revoked at the identity home; the console refuses it, and an administrator can revoke it at the home", id); }
        }
    }

    /// <summary>The home's service accounts, by their user id and name.</summary>
    /// <exception cref="HomeTokenException">The console has no home, the home cannot be reached, or it refused.</exception>
    public async Task<IReadOnlyList<(string Id, string Name)>> ServiceAccountsAsync(CancellationToken ct = default)
    {
        var (status, answer) = await Call(HttpMethod.Get, "service-accounts", null, ct);
        if (status != 200) throw new HomeTokenException($"The identity home did not list its service accounts: {Reason(status, answer)}");
        var list = answer?["service_accounts"] as JsonArray ?? throw new HomeTokenException("The identity home's list of service accounts cannot be read.");
        return [.. list.Select(a => ((string?)a?["id"] ?? "", (string?)a?["name"] ?? "")).Where(a => a.Item1.Length > 0)];
    }

    private async Task<(int Status, JsonNode? Body)> Call(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        if (calls.Home is not { } server) throw new HomeTokenException("The console has no identity home: join a Gateway to the console first.");
        try { return await calls.CallAsync(ServerRole.Admin, method, path, body, ct); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or InvalidOperationException)
        {
            throw new HomeTokenException($"The identity home at {server} did not answer.", ex);
        }
    }

    private static string Reason(int status, JsonNode? answer) => (string?)answer?["error"] ?? $"it answered {status}";
}
