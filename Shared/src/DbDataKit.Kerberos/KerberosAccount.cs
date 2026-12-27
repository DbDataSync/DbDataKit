using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DbDataKit.Secrets;

namespace DbDataKit.Kerberos;

/// <summary>
/// A Kerberos account a service holds: what the account is and what its keytab holds, never a key. It is kept beside the keytab as the secret
/// <c>dbdatakit:&lt;service&gt;:kerberos:&lt;name&gt;:account</c> in the format <c>kerberos-account/1</c> (<see cref="ToJson"/>), and it is what the
/// screens show.
/// </summary>
/// <param name="Name">The name the suite knows the account by (letters, digits, '.', '_' and '-', in lower case); a connection names it.</param>
/// <param name="Account">The account's sAMAccountName, without the domain.</param>
/// <param name="Realm">The Kerberos realm: the domain's name in capitals.</param>
/// <param name="Domain">The domain's DNS name, in lower case.</param>
/// <param name="Kdcs">The KDCs an administrator named; empty when they are found by DNS each time.</param>
/// <param name="KeyVersion">The version of the account's key, which every entry of the keytab carries.</param>
/// <param name="EncryptionTypes">The types of the keys in the keytab (AES only).</param>
/// <param name="Spns">The service principal names the keytab also holds keys for (<c>HTTP/app.example.com</c>), registered on the account by a domain administrator.</param>
/// <param name="Created">When the keytab was made.</param>
/// <param name="CreatedBy">Who made it.</param>
/// <param name="PasswordExpires">When the domain says the account's password expires; null when it does not expire or the domain did not say.</param>
public sealed record KerberosAccount(
    string Name, string Account, string Realm, string Domain, IReadOnlyList<string> Kdcs, uint KeyVersion, IReadOnlyList<int> EncryptionTypes,
    IReadOnlyList<string> Spns, DateTimeOffset Created, string CreatedBy, DateTimeOffset? PasswordExpires)
{
    /// <summary>The format's name and version, written in every description.</summary>
    public const string Format = "kerberos-account";

    public const int FormatVersion = 1;

    /// <summary>The account's own principal: <c>account@REALM</c>.</summary>
    public string Principal => $"{Account}@{Realm}";

    public JsonObject ToJson() => new()
    {
        ["format"] = $"{Format}/{FormatVersion}",
        ["name"] = Name,
        ["account"] = Account,
        ["principal"] = Principal,
        ["realm"] = Realm,
        ["domain"] = Domain,
        ["kdcs"] = new JsonArray([.. Kdcs.Select(k => (JsonNode)JsonValue.Create(k)!)]),
        ["key_version"] = KeyVersion,
        ["encryption_types"] = new JsonArray([.. EncryptionTypes.Select(t => (JsonNode)JsonValue.Create(Kerberos.EncryptionTypes.Name(t))!)]),
        ["spns"] = new JsonArray([.. Spns.Select(s => (JsonNode)JsonValue.Create(s)!)]),
        ["created"] = Created.ToString("O"),
        ["created_by"] = CreatedBy,
        ["password_expires"] = PasswordExpires?.ToString("O"),
    };

    /// <summary>Reads a description; one of another format or version fails naming the secret it came from and the version this code reads.</summary>
    public static KerberosAccount FromJson(string text, string source)
    {
        JsonObject o;
        try { o = JsonNode.Parse(text) as JsonObject ?? throw new FormatException("not a JSON object"); }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or FormatException)
        {
            throw new FormatException($"{source} is not a Kerberos account's description: {ex.Message}", ex);
        }
        var format = (string?)o["format"];
        if (format != $"{Format}/{FormatVersion}")
            throw new FormatException($"{source} is in the format '{format ?? "(none)"}'; this version reads {Format}/{FormatVersion}. Enter the account's password again to make it anew.");
        try
        {
            return new KerberosAccount(
                (string)o["name"]!, (string)o["account"]!, (string)o["realm"]!, (string)o["domain"]!,
                [.. ((JsonArray?)o["kdcs"] ?? []).Select(k => (string)k!)],
                (uint)o["key_version"]!,
                [.. ((JsonArray?)o["encryption_types"] ?? []).Select(t => Kerberos.EncryptionTypes.Parse((string)t!) ?? throw new FormatException($"'{t}' is not an encryption type the suite keeps"))],
                [.. ((JsonArray?)o["spns"] ?? []).Select(s => (string)s!)],
                DateTimeOffset.Parse((string)o["created"]!, System.Globalization.CultureInfo.InvariantCulture),
                (string?)o["created_by"] ?? "",
                o["password_expires"] is JsonValue e ? DateTimeOffset.Parse((string)e!, System.Globalization.CultureInfo.InvariantCulture) : null);
        }
        catch (Exception ex) when (ex is InvalidOperationException or NullReferenceException or FormatException or InvalidCastException)
        {
            throw new FormatException($"{source} is a {Format}/{FormatVersion} description with a field missing or of the wrong type: {ex.Message}", ex);
        }
    }
}

/// <summary>
/// What an administrator enters to make a Kerberos account, the password apart: the suite's name for it, the sAMAccountName, the domain, the KDCs
/// to use (<c>host</c> or <c>host:port</c>; empty to find them by DNS) and the SPNs the keytab also holds keys for. <see cref="Check"/> says what is
/// wrong with it.
/// </summary>
public sealed partial record KerberosAccountRequest(string Name, string Account, string Domain, IReadOnlyList<string> Kdcs, IReadOnlyList<string> Spns)
{
    /// <summary>What a name is: 1 to 64 letters, digits, '.', '_' or '-', starting with a letter or a digit (a connection's <c>kerberos_account</c> is checked against it too).</summary>
    public const string NamePatternText = "[A-Za-z0-9][A-Za-z0-9._-]{0,63}";

    /// <summary>Problems with the request, each in words; empty when it can be made.</summary>
    public IReadOnlyList<string> Check()
    {
        var problems = new List<string>();
        if (!NamePattern().IsMatch(Name)) problems.Add($"The name '{Name}' is 1 to 64 letters, digits, '.', '_' or '-', starting with a letter or a digit.");
        if (!AccountPattern().IsMatch(Account)) problems.Add($"The account '{Account}' is its sAMAccountName without the domain (svc-dbdatakit, not DOMAIN\\svc-dbdatakit or svc-dbdatakit@domain), up to 64 characters.");
        if (Domain.Length > DnsName.MaxLength || !DomainPattern().IsMatch(Domain)) problems.Add($"The domain '{Domain}' is a DNS name such as corp.example.com.");
        foreach (var kdc in Kdcs)
            if (!KdcPattern().IsMatch(kdc)) problems.Add($"The KDC '{kdc}' is a host name or address, with ':port' when it is not 88.");
        foreach (var spn in Spns)
            if (SpnPattern().Match(spn) is not { Success: true } match || match.Groups["host"].Length > DnsName.MaxLength) problems.Add($"The SPN '{spn}' is a service and a host, such as HTTP/app.example.com.");
        return problems;
    }

    [GeneratedRegex("^" + NamePatternText + "$")]
    private static partial Regex NamePattern();

    // sAMAccountName may not hold " / \ [ ] : ; | = , + * ? < > @ or a control character
    [GeneratedRegex("""^[^"/\\\[\]:;|=,+*?<>@\s\p{C}][^"/\\\[\]:;|=,+*?<>@\p{C}]{0,63}$""")]
    private static partial Regex AccountPattern();

    [GeneratedRegex("^[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?(\\.[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?)+$")]
    private static partial Regex DomainPattern();

    [GeneratedRegex("^([A-Za-z0-9.-]+|\\[[0-9A-Fa-f:.]+\\])(:[0-9]{1,5})?$")]
    private static partial Regex KdcPattern();

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_-]{0,63}/(?<host>[A-Za-z0-9.-]+)(:[0-9]{1,5})?$")]
    private static partial Regex SpnPattern();
}
