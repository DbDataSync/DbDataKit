using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DbDataKit.Connections;
using DbDataKit.Connections.Http;

namespace DbDataKit.Secrets.Vault;

/// <summary>
/// Reads Azure Key Vault: <c>GET /secrets/&lt;name&gt;[/&lt;version&gt;]?api-version=7.4</c> with a bearer token for <c>https://vault.azure.net</c>, got with the client
/// credentials of a Microsoft Entra ID application (<c>oauth2_client_credentials</c>, through the shared HTTP client), from the machine's managed identity (<c>integrated</c>),
/// or by workload identity federation (<c>workload_identity</c>): a token the suite issues for this member is the application's client assertion, so no secret is kept for the sign-in.
/// A secret of Azure Key Vault is one value: its only field is <c>value</c>.
/// Design: docs/vaults.md#azure-key-vault
/// </summary>
internal sealed class AzureKeyVaultClient : IVaultClient
{
    public const string ApiVersion = "7.4";
    public const string Resource = "https://vault.azure.net";
    private static readonly TimeSpan Skew = TimeSpan.FromSeconds(30);

    private readonly ConnectionDefinition _d;
    private readonly VaultProviderOptions _options;
    private readonly HttpConnectionClient _http;
    private readonly HttpMessageInvoker? _identity;
    private readonly bool _federated;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _token;
    private DateTimeOffset _until;

    public AzureKeyVaultClient(ConnectionDefinition definition, ISecretResolver secrets, VaultProviderOptions options)
    {
        _d = definition;
        _options = options;
        var spec = definition.SignIn ?? new SignInSpec();
        var http = spec.Method == "oauth2_client_credentials"
            ? new SignInSpec { Method = spec.Method, TokenUrl = spec.TokenUrl, ClientId = spec.ClientId, ClientSecretSecret = spec.ClientSecretSecret, ClientAuth = spec.ClientAuth, Scope = spec.Scope ?? Resource + "/.default" }
            : new SignInSpec { Method = "none" };
        _http = VaultHttp.Create(definition, http, secrets, options);
        _federated = spec.Method == "workload_identity";
        if (spec.Method is "integrated" or "workload_identity") _identity = new HttpMessageInvoker(options.InnerHandler ?? new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(definition.Timeouts.ConnectS) }, disposeHandler: options.InnerHandler is null);
    }

    public async Task<IReadOnlyDictionary<string, string>> ReadAsync(string reference, string path, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"secrets/{path}?api-version={ApiVersion}");
            if (_identity is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await IdentityTokenAsync(reference, path, ct).ConfigureAwait(false));
            using var response = await _http.Client.SendAsync(request, ct).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Unauthorized && _identity is not null) _token = null;
            if (!response.IsSuccessStatusCode) throw VaultHttp.Refused(reference, _d, path, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonObject>(ct).ConfigureAwait(false);
            var value = body?["value"]?.GetValue<string>()
                ?? throw new VaultReadException(reference, _d.Name, path, $"The vault connection '{_d.Name}' answered '{path}' without a value.", temporary: false);
            return new Dictionary<string, string>(StringComparer.Ordinal) { ["value"] = value };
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
            using var request = new HttpRequestMessage(HttpMethod.Get, $"secrets?api-version={ApiVersion}&maxresults=1");
            if (_identity is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await IdentityTokenAsync(reference, "secrets", ct).ConfigureAwait(false));
            using var response = await _http.Client.SendAsync(request, ct).ConfigureAwait(false);
            // listing needs its own permission: a sign-in that may read secrets by name and not list them is still a working sign-in
            if (response.StatusCode == HttpStatusCode.Forbidden) return "Signed in to the vault; this identity may not list secrets (reading one by name may still be allowed).";
            if (!response.IsSuccessStatusCode) throw VaultHttp.Refused(reference, _d, "secrets", response.StatusCode);
            return $"Signed in to the vault ({_d.SignIn!.Method}).";
        }
        catch (Exception e) when (e is not VaultReadException and not OperationCanceledException || e is TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw VaultHttp.Failure(reference, _d, "secrets", e);
        }
    }

    /// <summary>The token for Key Vault, from the machine's instance metadata service or, federated, from the tenant's token address in exchange for the suite's token; kept until shortly before it ends.</summary>
    private async Task<string> IdentityTokenAsync(string reference, string path, CancellationToken ct)
    {
        if (_token is { } cached && _options.Time.GetUtcNow() < _until - Skew) return cached;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_token is { } current && _options.Time.GetUtcNow() < _until - Skew) return current;
            using var response = _federated ? await FederatedAsync(reference, path, ct).ConfigureAwait(false) : await ManagedIdentityAsync(ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new VaultReadException(reference, _d.Name, path, _federated
                    ? $"The vault connection '{_d.Name}' signs in by workload identity, and Microsoft Entra ID refused the suite's token (HTTP {(int)response.StatusCode}): the issuer, subject and audience of the application's federated credential must match the suite's token for this member exactly."
                    : $"The vault connection '{_d.Name}' signs in with the machine's managed identity, and the identity service refused it (HTTP {(int)response.StatusCode}): does this machine have a managed identity with access to the vault?", temporary: (int)response.StatusCode >= 500);
            var body = await response.Content.ReadFromJsonAsync<JsonObject>(ct).ConfigureAwait(false);
            var token = body?["access_token"]?.GetValue<string>()
                ?? throw new VaultReadException(reference, _d.Name, path, $"The vault connection '{_d.Name}' got no token for the vault.", temporary: false);
            var expires = body["expires_in"] is { } e && long.TryParse(e.ToString(), out var seconds) ? TimeSpan.FromSeconds(seconds) : TimeSpan.FromMinutes(5);
            _token = token;
            _until = _options.Time.GetUtcNow() + expires;
            return token;
        }
        finally { _gate.Release(); }
    }

    private Task<HttpResponseMessage> ManagedIdentityAsync(CancellationToken ct)
    {
        var address = new UriBuilder(_options.ManagedIdentityEndpoint) { Query = $"api-version=2018-02-01&resource={Uri.EscapeDataString(Resource)}" }.Uri;
        var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Add("Metadata", "true");
        return SendDisposingAsync(request, ct);
    }

    /// <summary>The client credentials grant with the suite's token as the client assertion (RFC 7523): Entra checks it against the application's federated credential.</summary>
    private async Task<HttpResponseMessage> FederatedAsync(string reference, string path, CancellationToken ct)
    {
        var identity = _options.WorkloadIdentity
            ?? throw new VaultReadException(reference, _d.Name, path, $"The vault connection '{_d.Name}' signs in by workload identity, and this member has no token issuer to sign in with.", temporary: false);
        var spec = _d.SignIn!;
        var assertion = await identity.TokenAsync(WorkloadTokens.EntraAudience, ct).ConfigureAwait(false);
        var request = new HttpRequestMessage(HttpMethod.Post, spec.TokenUrl)
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials",
                ["client_id"] = spec.ClientId!,
                ["scope"] = spec.Scope ?? Resource + "/.default",
                ["client_assertion_type"] = WorkloadTokens.AssertionType,
                ["client_assertion"] = assertion,
            }),
        };
        return await SendDisposingAsync(request, ct).ConfigureAwait(false);
    }

    private async Task<HttpResponseMessage> SendDisposingAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using (request) return await _identity!.SendAsync(request, ct).ConfigureAwait(false);
    }

    public void Dispose()
    {
        _http.Dispose();
        _identity?.Dispose();
        _gate.Dispose();
    }
}
