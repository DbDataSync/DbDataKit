using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Testing.Vault;

/// <summary>
/// A fake vault in process: the calls of OpenBao's API (and HashiCorp Vault's, the same) and of Azure Key Vault's the suite makes, with what a test puts in it.
/// It binds port 0 on the loopback address itself and keeps the listener for as long as it runs.
/// </summary>
public sealed class FakeVault : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly ConcurrentDictionary<string, List<Dictionary<string, string>>> _kv = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, List<string>> _azure = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string?> _tokens = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, (string Role, string? Mount)> _certificates = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (string Issuer, string Subject, string Jwks)> _federated = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _azureTokens = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<string> _requests = new();
    private readonly X509Certificate2? _certificate;
    private bool _disposed;

    private FakeVault(WebApplication app, X509Certificate2? certificate)
    {
        _app = app;
        _certificate = certificate;
    }

    /// <summary>The fake's address, <c>http://127.0.0.1:&lt;port&gt;</c> (or https).</summary>
    public string Address { get; private set; } = "";

    /// <summary>The PEM file of the fake's own certificate (https only), for a connection's <c>tls.ca_file</c>.</summary>
    public string? CaFile { get; private set; }

    /// <summary>Every request, as <c>METHOD path</c>, in order.</summary>
    public IReadOnlyList<string> Requests => [.. _requests];

    /// <summary>How many reads of a key-value secret or an Azure secret were answered.</summary>
    public int SecretReads => _requests.Count(r => r.StartsWith("GET ", StringComparison.Ordinal) && (r.Contains("/data/", StringComparison.Ordinal) || r.Contains("/secrets/", StringComparison.Ordinal)));

    /// <summary>The fake's own TLS certificate (https only): what a member's check of a node's certificate is given.</summary>
    public X509Certificate2? ServerCertificate => _certificate;

    /// <summary>The zone the fake stands for as a suite-run vault node (https only).</summary>
    public const string Zone = "main";

    /// <summary>
    /// A member's check of a node, as the suite's makes it, with the fake as the one vault node of <see cref="Zone"/>: null when <paramref name="node"/> is the fake's
    /// certificate and <paramref name="zone"/> is its zone, otherwise what is wrong.
    /// </summary>
    public string? NodeProblem(X509Certificate2 node, string zone) =>
        _certificate is null || node.GetCertHashString(HashAlgorithmName.SHA256) != _certificate.GetCertHashString(HashAlgorithmName.SHA256) ? "not a suite certificate of the kind vault"
        : zone != Zone ? $"a vault node of the zone '{Zone}', not '{zone}'" : null;

    /// <summary>A client certificate the certificate sign-in takes, as the role <paramref name="role"/>; its token reads <paramref name="mount"/> only when given.</summary>
    public FakeVault TrustCertificate(X509Certificate2 certificate, string role = "default", string? mount = null) { _certificates[certificate.GetCertHashString(HashAlgorithmName.SHA256)] = (role, mount); return this; }

    /// <summary>A Microsoft Entra ID application with a federated credential: it takes a client assertion from <paramref name="issuer"/> for <paramref name="subject"/>, signed with a key of <paramref name="jwks"/> (RS256), as Entra checks one.</summary>
    public FakeVault AddFederatedClient(string clientId, string issuer, string subject, string jwks) { _federated[clientId] = (issuer, subject, jwks); return this; }

    /// <summary>Writes a new version of a key-value secret (the first is version 1).</summary>
    public FakeVault Put(string mount, string path, IReadOnlyDictionary<string, string> fields) { _kv.GetOrAdd(mount + "/" + path, _ => []).Add(new(fields, StringComparer.Ordinal)); return this; }

    /// <summary>The newest version of a key-value secret, or null.</summary>
    public IReadOnlyDictionary<string, string>? Get(string mount, string path) => _kv.TryGetValue(mount + "/" + path, out var f) && f.Count > 0 ? f[^1] : null;

    /// <summary>Writes a new version of an Azure Key Vault secret; its versions are named <c>v1</c>, <c>v2</c>, ...</summary>
    public FakeVault PutAzure(string name, string value) { _azure.GetOrAdd(name, _ => []).Add(value); return this; }

    public static async Task<FakeVault> StartAsync(bool https = false)
    {
        var certificate = https ? MakeCertificate() : null;
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0, listen =>   // the fake binds port 0 itself and keeps the listener while it runs
        {
            if (certificate is not null)
                listen.UseHttps(certificate, h =>
                {
                    h.ClientCertificateMode = ClientCertificateMode.AllowCertificate;
                    h.AllowAnyClientCertificate();
                });
        }));
        var app = builder.Build();
        var fake = new FakeVault(app, certificate);
        app.Run(fake.HandleAsync);
        await app.StartAsync().ConfigureAwait(false);
        fake.Address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().Replace("[::1]", "127.0.0.1", StringComparison.Ordinal);
        if (certificate is not null)
        {
            fake.CaFile = Path.Combine(Path.GetTempPath(), $"fake-vault-{Guid.NewGuid():N}.pem");
            await File.WriteAllTextAsync(fake.CaFile, certificate.ExportCertificatePem()).ConfigureAwait(false);
        }
        return fake;
    }

    /// <summary>A client certificate for the certificate sign-in, made fresh (with its key) for a test.</summary>
    public static X509Certificate2 MakeClientCertificate(string subject = "CN=test-client")
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.2")], false));
        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12, "fake"), "fake", X509KeyStorageFlags.Exportable);
    }

    private static X509Certificate2 MakeCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=fake-vault", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        names.AddDnsName("localhost");
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pkcs12, "fake"), "fake", X509KeyStorageFlags.Exportable);
    }

    private async Task HandleAsync(HttpContext context)
    {
        var request = context.Request;
        var path = request.Path.Value ?? "";
        _requests.Enqueue($"{request.Method} {path}");
        var response = context.Response;

        if (path == "/metadata/identity/oauth2/token")
        {
            if (request.Headers["Metadata"] != "true") { response.StatusCode = 400; return; }
            var token = NewToken();
            _azureTokens[token] = 0;
            await response.WriteAsJsonAsync(new JsonObject { ["access_token"] = token, ["expires_in"] = "3600", ["token_type"] = "Bearer" }).ConfigureAwait(false);
            return;
        }
        if (path.EndsWith("/oauth2/v2.0/token", StringComparison.Ordinal) && request.Method == "POST")
        {
            var form = await request.ReadFormAsync().ConfigureAwait(false);
            var id = (string?)form["client_id"];
            if (id is not null && _federated.TryGetValue(id, out var trust))
            {
                if ((string?)form["client_assertion_type"] != "urn:ietf:params:oauth:client-assertion-type:jwt-bearer" || !Federated((string?)form["client_assertion"], trust))
                { response.StatusCode = 401; await response.WriteAsJsonAsync(new JsonObject { ["error"] = "invalid_client", ["error_description"] = "AADSTS700213: No matching federated identity record found." }).ConfigureAwait(false); return; }
                var federatedToken = NewToken();
                _azureTokens[federatedToken] = 0;
                await response.WriteAsJsonAsync(new JsonObject { ["access_token"] = federatedToken, ["expires_in"] = 3600, ["token_type"] = "Bearer" }).ConfigureAwait(false);
                return;
            }
            response.StatusCode = 401;
            await response.WriteAsJsonAsync(new JsonObject { ["error"] = "invalid_client" }).ConfigureAwait(false);
            return;
        }
        if (path == "/secrets" && request.Method == "GET")
        {
            var bearer = request.Headers.Authorization.ToString();
            if (!bearer.StartsWith("Bearer ", StringComparison.Ordinal) || !_azureTokens.ContainsKey(bearer[7..])) { response.StatusCode = 401; return; }
            await response.WriteAsJsonAsync(new JsonObject { ["value"] = new JsonArray([.. _azure.Keys.Take(1).Select(k => (JsonNode)new JsonObject { ["id"] = $"{Address}/secrets/{k}" })]) }).ConfigureAwait(false);
            return;
        }
        if (path == "/v1/auth/token/lookup-self" && request.Method == "GET")
        {
            if (!_tokens.ContainsKey(request.Headers["X-Vault-Token"].ToString())) { response.StatusCode = 403; return; }
            await response.WriteAsJsonAsync(new JsonObject { ["data"] = new JsonObject { ["ttl"] = 3600 } }).ConfigureAwait(false);
            return;
        }
        if (path.StartsWith("/secrets/", StringComparison.Ordinal))
        {
            var bearer = request.Headers.Authorization.ToString();
            if (!bearer.StartsWith("Bearer ", StringComparison.Ordinal) || !_azureTokens.ContainsKey(bearer[7..])) { response.StatusCode = 401; return; }
            var parts = path["/secrets/".Length..].Split('/');
            var name = parts[0];
            if (request.Method == "PUT")
            {
                var body = await request.ReadFromJsonAsync<JsonObject>().ConfigureAwait(false);
                var versions = _azure.GetOrAdd(name, _ => []);
                versions.Add(body?["value"]?.GetValue<string>() ?? "");
                await response.WriteAsJsonAsync(new JsonObject { ["id"] = $"{Address}/secrets/{name}/v{versions.Count}" }).ConfigureAwait(false);
                return;
            }
            if (!_azure.TryGetValue(name, out var all) || all.Count == 0) { response.StatusCode = 404; return; }
            var index = parts.Length > 1 && parts[1].StartsWith('v') && int.TryParse(parts[1][1..], out var n) ? n : all.Count;
            if (index < 1 || index > all.Count) { response.StatusCode = 404; return; }
            await response.WriteAsJsonAsync(new JsonObject { ["value"] = all[index - 1], ["id"] = $"{Address}/secrets/{name}/v{index}" }).ConfigureAwait(false);
            return;
        }
        if (path.StartsWith("/v1/auth/", StringComparison.Ordinal) && path.EndsWith("/login", StringComparison.Ordinal) && request.Method == "POST")
        {
            var body = await request.ReadFromJsonAsync<JsonObject>().ConfigureAwait(false) ?? [];
            var presented = await context.Connection.GetClientCertificateAsync().ConfigureAwait(false);
            // a role is matched by its exact name, as the suite's rules name a certificate's role
            var trusted = (Role: "", Mount: (string?)null);
            var ok = presented is not null && _certificates.TryGetValue(presented.GetCertHashString(HashAlgorithmName.SHA256), out trusted) && (body["name"] is null || body["name"]!.GetValue<string>() == trusted.Role);
            if (!ok) { response.StatusCode = 400; await response.WriteAsJsonAsync(new JsonObject { ["errors"] = new JsonArray("invalid credentials") }).ConfigureAwait(false); return; }
            var token = NewToken();
            _tokens[token] = trusted.Mount;
            await response.WriteAsJsonAsync(new JsonObject { ["auth"] = new JsonObject { ["client_token"] = token, ["lease_duration"] = 3600, ["renewable"] = true } }).ConfigureAwait(false);
            return;
        }
        if (path.StartsWith("/v1/", StringComparison.Ordinal) && path.Contains("/data/", StringComparison.Ordinal))
        {
            var given = request.Headers["X-Vault-Token"].ToString();
            var at = path.IndexOf("/data/", StringComparison.Ordinal);
            var mount = path[4..at];
            var key = mount + "/" + path[(at + 6)..];
            if (!_tokens.TryGetValue(given, out var only) || only is not null && only != mount) { response.StatusCode = 403; await response.WriteAsJsonAsync(new JsonObject { ["errors"] = new JsonArray("permission denied") }).ConfigureAwait(false); return; }
            switch (request.Method)
            {
                case "GET":
                    var wanted = int.TryParse(request.Query["version"], out var w) ? w : 0;
                    if (!_kv.TryGetValue(key, out var history) || history.Count == 0 || wanted > history.Count || wanted < 0) { response.StatusCode = 404; await response.WriteAsJsonAsync(new JsonObject { ["errors"] = new JsonArray() }).ConfigureAwait(false); return; }
                    var version = wanted == 0 ? history.Count : wanted;
                    var data = new JsonObject();
                    foreach (var (k, v) in history[version - 1]) data[k] = v;
                    await response.WriteAsJsonAsync(new JsonObject { ["data"] = new JsonObject { ["data"] = data, ["metadata"] = new JsonObject { ["version"] = version } } }).ConfigureAwait(false);
                    return;
                case "POST" or "PUT":
                    var body = await request.ReadFromJsonAsync<JsonObject>().ConfigureAwait(false);
                    var written = _kv.GetOrAdd(key, _ => []);
                    written.Add((body?["data"] as JsonObject ?? []).ToDictionary(p => p.Key, p => p.Value?.ToString() ?? "", StringComparer.Ordinal));
                    await response.WriteAsJsonAsync(new JsonObject { ["data"] = new JsonObject { ["version"] = written.Count } }).ConfigureAwait(false);
                    return;
                case "DELETE":
                    _kv.TryRemove(key, out _);
                    response.StatusCode = 204;
                    return;
            }
        }
        response.StatusCode = 404;
    }

    /// <summary>What Entra checks of a federated client assertion: RS256 with a key of the trusted set, the issuer, the subject, the audience and the times.</summary>
    private static bool Federated(string? jwt, (string Issuer, string Subject, string Jwks) trust)
    {
        var parts = jwt?.Split('.');
        if (parts is not { Length: 3 }) return false;
        var header = JsonNode.Parse(System.Buffers.Text.Base64Url.DecodeFromChars(parts[0]))!;
        var claims = JsonNode.Parse(System.Buffers.Text.Base64Url.DecodeFromChars(parts[1]))!;
        if ((string?)header["alg"] != "RS256") return false;
        var key = JsonNode.Parse(trust.Jwks)!["keys"]!.AsArray().FirstOrDefault(k => (string?)k!["kid"] == (string?)header["kid"]);
        if (key is null) return false;
        using var rsa = RSA.Create(new RSAParameters { Modulus = System.Buffers.Text.Base64Url.DecodeFromChars((string)key["n"]!), Exponent = System.Buffers.Text.Base64Url.DecodeFromChars((string)key["e"]!) });
        if (!rsa.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), System.Buffers.Text.Base64Url.DecodeFromChars(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)) return false;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        return (string?)claims["iss"] == trust.Issuer && (string?)claims["sub"] == trust.Subject && (string?)claims["aud"] == "api://AzureADTokenExchange" && (long)claims["exp"]! > now;
    }

    private static string NewToken() => "s." + Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await _app.StopAsync().ConfigureAwait(false);
        await _app.DisposeAsync().ConfigureAwait(false);
        _certificate?.Dispose();
        if (CaFile is not null) File.Delete(CaFile);
    }
}
