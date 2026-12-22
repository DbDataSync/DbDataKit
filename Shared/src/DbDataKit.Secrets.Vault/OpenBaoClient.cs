using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Connections;
using DbDataKit.Connections.Http;

namespace DbDataKit.Secrets.Vault;

/// <summary>
/// Reads OpenBao's and HashiCorp Vault's key-value engine (version 2): <c>GET /v1/&lt;mount&gt;/data/&lt;path&gt;</c> with the token in <c>X-Vault-Token</c> (and the
/// namespace in <c>X-Vault-Namespace</c>). The token is the connection's (<c>token</c>), or one got by signing in with the certificate (<c>client_certificate</c>, the
/// <c>cert</c> method) or AppRole (<c>approle</c>), kept until shortly before its lease ends and got again once when the vault refuses it.
/// Design: docs/vaults.md#openbao-and-hashicorp-vault
/// </summary>
internal sealed class OpenBaoClient : IVaultClient
{
    private static readonly TimeSpan Skew = TimeSpan.FromSeconds(30);

    private readonly ConnectionDefinition _d;
    private readonly ISecretResolver _secrets;
    private readonly VaultProviderOptions _options;
    private readonly HttpConnectionClient _http;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _token;
    private DateTimeOffset _until;

    public OpenBaoClient(ConnectionDefinition definition, ISecretResolver secrets, VaultProviderOptions options)
    {
        _d = definition;
        _secrets = secrets;
        _options = options;
        var spec = definition.SignIn ?? new SignInSpec();
        // the shared client does the TLS part (a client certificate is offered to the vault's host only); the token is this client's
        var http = spec.Method == "client_certificate"
            ? new SignInSpec { Method = "client_certificate", CertificateFile = spec.CertificateFile, CertificateSecret = spec.CertificateSecret, CertificatePasswordSecret = spec.CertificatePasswordSecret }
            : new SignInSpec { Method = "none" };
        _http = VaultHttp.Create(definition, http, secrets, options);
    }

    public async Task<IReadOnlyDictionary<string, string>> ReadAsync(string reference, string path, CancellationToken ct)
    {
        var address = $"v1/{_d.Vault?.MountName ?? VaultSpec.DefaultMount}/data/{path}";
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                var token = await TokenAsync(reference, path, stale: null, ct).ConfigureAwait(false);
                using var request = new HttpRequestMessage(HttpMethod.Get, address);
                Headers(request, token);
                using var response = await _http.Client.SendAsync(request, ct).ConfigureAwait(false);
                // a token that ended (or was revoked) is got again once: the sign-in of the connection, not the person's
                if (response.StatusCode == HttpStatusCode.Forbidden && attempt == 0 && SignsIn) { Stale(token); continue; }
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
        const string reference = "(test)";
        try
        {
            var token = await TokenAsync(reference, "auth/token/lookup-self", stale: null, ct).ConfigureAwait(false);
            using var request = new HttpRequestMessage(HttpMethod.Get, "v1/auth/token/lookup-self");
            Headers(request, token);
            using var response = await _http.Client.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) throw VaultHttp.Refused(reference, _d, "auth/token/lookup-self", response.StatusCode);
            return $"Signed in to the vault ({_d.SignIn!.Method}).";
        }
        catch (Exception e) when (e is not VaultReadException and not OperationCanceledException || e is TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw VaultHttp.Failure(reference, _d, "auth/token/lookup-self", e);
        }
    }

    private bool SignsIn => _d.SignIn?.Method is "client_certificate" or "approle";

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
        var spec = _d.SignIn!;
        if (spec.Method == "token") return await ReadSecretAsync(spec.KeySecret!, ct).ConfigureAwait(false);
        if (_token is { } cached && cached != stale && _options.Time.GetUtcNow() < _until - Skew) return cached;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_token is { } current && current != stale && _options.Time.GetUtcNow() < _until - Skew) return current;
            JsonObject login;
            string mount;
            if (spec.Method == "approle")
            {
                mount = _d.Vault?.AuthMount ?? "approle";
                login = new JsonObject { ["role_id"] = spec.ClientId, ["secret_id"] = await ReadSecretAsync(spec.ClientSecretSecret!, ct).ConfigureAwait(false) };
            }
            else
            {
                mount = _d.Vault?.AuthMount ?? "cert";
                login = _d.Vault?.Role is { } role ? new JsonObject { ["name"] = role } : [];
            }
            using var request = new HttpRequestMessage(HttpMethod.Post, $"v1/auth/{mount}/login") { Content = JsonContent.Create(login) };
            if (_d.Vault?.Namespace is { } ns) request.Headers.Add("X-Vault-Namespace", ns);
            using var response = await _http.Client.SendAsync(request, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw (int)response.StatusCode is 400 or 401 or 403
                    ? new VaultReadException(reference, _d.Name, path, $"The vault connection '{_d.Name}' was refused signing in ({spec.Method}, at auth/{mount}; HTTP {(int)response.StatusCode}).", temporary: false)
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

    private async Task<string> ReadSecretAsync(string reference, CancellationToken ct)
    {
        try
        {
            using var value = await _secrets.ResolveAsync(SecretRef.Parse(reference), ct).ConfigureAwait(false);
            return value.RevealString();
        }
        catch (SecretNotFoundException e) { throw new SecretNotSetException(reference, e); }
    }

    public void Dispose()
    {
        _http.Dispose();
        _gate.Dispose();
    }
}
