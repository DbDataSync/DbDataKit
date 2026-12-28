using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Connections;
using DbDataKit.Connections.Http;

namespace DbDataKit.Secrets.Vault;

/// <summary>
/// Reads OpenBao's and HashiCorp Vault's key-value engine (version 2): <c>GET /v1/&lt;mount&gt;/data/&lt;path&gt;[?version=n]</c> with the token in <c>X-Vault-Token</c>
/// (and the namespace in <c>X-Vault-Namespace</c>). The token is got by signing in with the service's suite certificate (the <c>cert</c> method), kept until shortly
/// before its lease ends and got again once when the vault refuses it. No token or secret for the vault is kept anywhere: the certificate is the sign-in.
/// Design: docs/vaults.md#openbao-and-hashicorp-vault
/// </summary>
internal sealed class OpenBaoClient : IVaultClient
{
    private static readonly TimeSpan Skew = TimeSpan.FromSeconds(30);

    // what a check of the connection's link reads in place of a reference
    private const string TestReference = "(test)";

    private readonly ConnectionDefinition _d;
    private readonly VaultProviderOptions _options;
    private readonly HttpConnectionClient _http;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _token;
    private DateTimeOffset _until;

    private readonly X509Certificate2 _certificate;
    private readonly X509Certificate2 _issuing;

    /// <summary>
    /// A client of <paramref name="definition"/> that signs in with <paramref name="certificate"/> (the service's suite certificate with its key) and
    /// <paramref name="issuing"/>, the issuing certificate it was issued under, both owned by the client, and checks nodes with <paramref name="peer"/>.
    /// </summary>
    public OpenBaoClient(ConnectionDefinition definition, ISecretResolver secrets, VaultProviderOptions options, VaultPeerTrust peer, X509Certificate2 certificate, X509Certificate2 issuing)
    {
        _d = definition;
        _options = options;
        _certificate = certificate;
        _issuing = issuing;
        // the shared client does the TLS part: the service's certificate with its chain, and for a suite-run node the check of the node's certificate and zone
        _http = VaultHttp.Create(definition, secrets, options, peer, certificate, issuing);
    }

    public async Task<IReadOnlyDictionary<string, string>> ReadAsync(string reference, string path, string? version, CancellationToken ct)
    {
        var address = $"v1/{_d.Vault?.MountName ?? VaultSpec.DefaultMount}/data/{path}" + (version is null ? "" : $"?version={version}");
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                var token = await TokenAsync(reference, path, stale: null, ct).ConfigureAwait(false);
                using var request = new HttpRequestMessage(HttpMethod.Get, address);
                Headers(request, token);
                using var response = await _http.Client.SendAsync(request, ct).ConfigureAwait(false);
                // a token that ended (or was revoked) is got again once: the sign-in of the connection, not the person's
                if (response.StatusCode == HttpStatusCode.Forbidden && attempt == 0) { Stale(token); continue; }
                if (!response.IsSuccessStatusCode) throw VaultHttp.Refused(reference, _d, path, response.StatusCode);
                var body = await response.Content.ReadFromJsonAsync<JsonObject>(ct).ConfigureAwait(false);
                if (body?["data"]?["data"] is not JsonObject data)
                    throw new VaultReadException(reference, _d.Name, path, $"The vault connection '{_d.Name}' answered '{path}' without key-value data: is `vault.mount` a key-value engine of version 2?", temporary: false);
                return data.Where(p => p.Value is JsonValue).ToDictionary(p => p.Key, p => p.Value!.GetValueKind() == JsonValueKind.String ? p.Value.GetValue<string>() : p.Value.ToJsonString(), StringComparer.Ordinal);
            }
        }
        catch (Exception e) when (e is not VaultReadException and not OperationCanceledException || e is TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw VaultHttp.Failure(reference, _d, path, e);
        }
    }

    public async Task<string> TestAsync(CancellationToken ct)
    {
        const string reference = TestReference;
        try
        {
            var token = await TokenAsync(reference, "auth/token/lookup-self", stale: null, ct).ConfigureAwait(false);
            using var request = new HttpRequestMessage(HttpMethod.Get, "v1/auth/token/lookup-self");
            Headers(request, token);
            using var response = await _http.Client.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw VaultHttp.Refused(reference, _d, "auth/token/lookup-self", response.StatusCode);
            return "Signed in to the vault with this service's suite certificate.";
        }
        catch (Exception e) when (e is not VaultReadException and not OperationCanceledException || e is TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw VaultHttp.Failure(reference, _d, "auth/token/lookup-self", e);
        }
    }

    private void Headers(HttpRequestMessage request, string token)
    {
        request.Headers.Add("X-Vault-Token", token);
        if (_d.Vault?.Namespace is { } ns) request.Headers.Add("X-Vault-Namespace", ns);
    }

    private void Stale(string token)
    {
        if (_token == token) _token = null;
    }

    private async Task<string> TokenAsync(string reference, string path, string? stale, CancellationToken ct)
    {
        if (_token is { } cached && cached != stale && _options.Time.GetUtcNow() < _until - Skew) return cached;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_token is { } current && current != stale && _options.Time.GetUtcNow() < _until - Skew) return current;
            var mount = _d.Vault?.AuthMount ?? DbDataKit.Trust.TrustZoneVault.CertificateMount;
            var login = _d.Vault?.Role is { } role ? new JsonObject { ["name"] = role } : [];
            using var request = new HttpRequestMessage(HttpMethod.Post, $"v1/auth/{mount}/login") { Content = JsonContent.Create(login) };
            if (_d.Vault?.Namespace is { } ns) request.Headers.Add("X-Vault-Namespace", ns);
            using var response = await _http.Client.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw (int)response.StatusCode is 400 or 401 or 403
                    ? new VaultReadException(reference, _d.Name, path, $"The vault connection '{_d.Name}' was refused signing in with this service's suite certificate{(reference != TestReference ? $" to read '{path}'" : "")} (at auth/{mount}; HTTP {(int)response.StatusCode}): no role of the vault takes this service's certificate (in a suite-run zone: no rule lets its group read a secret there, or the certificate was revoked).", temporary: false)
                    : VaultHttp.Refused(reference, _d, path, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonObject>(ct).ConfigureAwait(false);
            var token = body?["auth"]?["client_token"]?.GetValue<string>()
                ?? throw new VaultReadException(reference, _d.Name, path, $"The vault connection '{_d.Name}' signed in and got no token.", temporary: false);
            var lease = body["auth"]?["lease_duration"]?.GetValue<long>() ?? 0;
            _token = token;
            _until = _options.Time.GetUtcNow() + (lease > 0 ? TimeSpan.FromSeconds(lease) : TimeSpan.FromMinutes(5));
            return token;
        }
        finally { _gate.Release(); }
    }

    public void Dispose()
    {
        _http.Dispose();
        _gate.Dispose();
        _certificate.Dispose();
        _issuing.Dispose();
    }
}
