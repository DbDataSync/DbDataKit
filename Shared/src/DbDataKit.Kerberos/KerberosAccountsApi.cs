using System.Text.Json;
using System.Text.Json.Nodes;

namespace DbDataKit.Kerberos;

/// <summary>An answer of <see cref="KerberosAccountsApi"/>: the HTTP status and the JSON body a service sends as it is.</summary>
public sealed record KerberosApiResult(int Status, JsonNode Body);

/// <summary>
/// The calls a service with Kerberos accounts answers on its management API, under <c>/api/v1/kerberos/accounts</c>; the service checks the
/// administrator role before it passes a call here and gives the audit sink that records under the caller:
/// <list type="bullet">
/// <item><c>GET</c>: <c>{"accounts": [account]}</c>, each as <see cref="KerberosAccount.ToJson"/>: names, principals, key versions, never a key.</item>
/// <item><c>GET {name}</c>: one account, or 404.</item>
/// <item><c>PUT {name}</c>, body <c>{"account", "domain", "password", "kdcs": [], "spns": []}</c>: makes the account's keytab from the password,
/// which the service uses for that and does not keep; answers the account. A KDC's refusal is 422 in its words, no KDC answering is 502.</item>
/// <item><c>POST {name}/check</c>: signs in with the stored key (<see cref="KerberosAccounts.CheckAsync"/>): <c>{"ok", "message", "key_version", "domain_key_version", "password_expires", "kdc"}</c>.</item>
/// <item><c>DELETE {name}</c>: removes it.</item>
/// </list>
/// </summary>
public sealed class KerberosAccountsApi(KerberosAccounts accounts)
{
    /// <summary>The path under a service's <c>/api/v1</c>.</summary>
    public const string Path = "kerberos/accounts";

    /// <summary>The longest body of a call: a description and a password, not a file.</summary>
    public const int MaxBodyChars = 16 * 1024;

    /// <summary>Answers one call; <paramref name="rest"/> is the path's segments after <see cref="Path"/>, already unescaped, and <paramref name="audit"/> records under <paramref name="actor"/>.</summary>
    public async Task<KerberosApiResult> HandleAsync(string method, IReadOnlyList<string> rest, string? body, KerberosActor actor, Action<KerberosAuditEntry> audit, CancellationToken ct)
    {
        try
        {
            switch (method, rest.Count)
            {
                case ("GET", 0):
                    var list = await accounts.ListAsync(ct);
                    return Ok(new JsonObject { ["accounts"] = new JsonArray([.. list.Select(a => (JsonNode)a.ToJson())]) });
                case ("GET", 1):
                    return await accounts.GetAsync(rest[0], ct) is { } one ? Ok(one.ToJson()) : Problem(404, $"This service holds no Kerberos account '{rest[0]}'.");
                case ("PUT", 1):
                    return await SetAsync(rest[0], body, actor, audit, ct);
                case ("DELETE", 1):
                    return await accounts.DeleteAsync(rest[0], actor, audit, ct)
                        ? Ok(new JsonObject { ["name"] = rest[0].ToLowerInvariant(), ["removed"] = true })
                        : Problem(404, $"This service holds no Kerberos account '{rest[0]}'.");
                case ("POST", 2) when rest[1] == "check":
                    var check = await accounts.CheckAsync(rest[0], actor, audit, ct);
                    return Ok(new JsonObject
                    {
                        ["ok"] = check.Ok, ["message"] = check.Message, ["key_version"] = check.KeytabKeyVersion, ["domain_key_version"] = check.DomainKeyVersion,
                        ["password_expires"] = check.PasswordExpires?.ToString("O"), ["kdc"] = check.Kdc,
                    });
                default:
                    return Problem(404, "There is no such call: the Kerberos accounts are GET, GET/PUT/DELETE {name} and POST {name}/check.");
            }
        }
        catch (KeyNotFoundException ex)
        {
            return Problem(404, ex.Message);
        }
        catch (FormatException ex)
        {
            return Problem(409, ex.Message);
        }
        catch (ArgumentException ex)
        {
            return Problem(400, ex.Message);
        }
        catch (KerberosException ex)
        {
            return Problem(ex.Code is null ? 502 : 422, ex.Message);
        }
    }

    private async Task<KerberosApiResult> SetAsync(string name, string? body, KerberosActor actor, Action<KerberosAuditEntry> audit, CancellationToken ct)
    {
        const string shape = "The body is {\"account\": \"svc-name\", \"domain\": \"corp.example.com\", \"password\": \"...\", \"kdcs\": [], \"spns\": []}.";
        if (body is null || body.Length > MaxBodyChars) return Problem(400, shape);
        JsonObject? o;
        try { o = JsonNode.Parse(body) as JsonObject; }
        catch (JsonException) { o = null; }
        if (o is null || o["account"] is not JsonValue || o["domain"] is not JsonValue || o["password"] is not JsonValue) return Problem(400, shape);
        static List<string>? Strings(JsonNode? node) => node switch
        {
            null => [],
            JsonArray a when a.All(x => x is JsonValue v && v.TryGetValue<string>(out _)) => [.. a.Select(x => ((string)x!).Trim()).Where(x => x.Length > 0)],
            _ => null,
        };
        var kdcs = Strings(o["kdcs"]);
        var spns = Strings(o["spns"]);
        if (kdcs is null || spns is null || !((JsonValue)o["password"]!).TryGetValue<string>(out var password)) return Problem(400, shape);
        var request = new KerberosAccountRequest(name, ((string?)o["account"] ?? "").Trim(), ((string?)o["domain"] ?? "").Trim(), kdcs, spns);
        var account = await accounts.SetAsync(request, password, actor, audit, ct);
        return Ok(account.ToJson());
    }

    private static KerberosApiResult Ok(JsonNode body) => new(200, body);

    private static KerberosApiResult Problem(int status, string message) => new(status, new JsonObject { ["error"] = message });
}
