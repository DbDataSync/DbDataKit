using System.Security.Cryptography.X509Certificates;
using DbDataKit.Connections;
using DbDataKit.Testing;
using DbDataKit.Testing.Vault;

namespace DbDataKit.Secrets.Vault.Tests;

public sealed class VaultProviderTests : IAsyncLifetime
{
    private readonly string _dir = Directory.CreateTempSubdirectory("vault-tests-").FullName;
    private FakeVault _vault = null!;

    public async ValueTask InitializeAsync() => _vault = await FakeVault.StartAsync();

    public async ValueTask DisposeAsync()
    {
        await _vault.DisposeAsync();
        Directory.Delete(_dir, recursive: true);
    }

    /// <summary>A chain as a member builds it: a file provider for the sign-in secrets, then the vault provider over a folder of vault connections.</summary>
    private (SecretResolverChain Chain, VaultSecretProvider Vault) Chain(VaultProviderOptions? options = null)
    {
        var files = new FileSecretProvider();
        var vault = new VaultSecretProvider(new VaultConnectionFolder(Path.Combine(_dir, "vaults")), new SecretResolverChain([files]), options);
        return (new SecretResolverChain([files, vault]), vault);
    }

    private string WriteSecret(string name, string value)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, value);
        return "file:" + path;
    }

    private void WriteConnection(string name, string yaml)
    {
        Directory.CreateDirectory(Path.Combine(_dir, "vaults"));
        File.WriteAllText(Path.Combine(_dir, "vaults", name + ".yaml"), yaml);
    }

    private void TokenConnection(string name = "corp", string cache = "5m", string? endpoint = null, string token = "s.root") =>
        WriteConnection(name, $"""
            schema: connection/2
            kind: openbao
            name: {name}
            endpoint: {endpoint ?? _vault.Address}
            vault:
              cache: {cache}
            sign_in:
              method: token
              key_secret: {WriteSecret(name + "-token", token)}
            """);

    private static async Task<string> Read(SecretResolverChain chain, string reference)
    {
        using var value = await chain.ResolveAsync(SecretRef.Parse(reference));
        return value.RevealString();
    }

    [Fact]
    public async Task A_field_of_a_key_value_secret_is_read_with_the_connection_s_token_and_kept_in_memory_for_its_cache_time()
    {
        _vault.AddToken("s.root").Put("secret", "db/orders", new Dictionary<string, string> { ["user"] = "orders", ["password"] = "p4ss-word" });
        TokenConnection();
        var (chain, vault) = Chain();

        Assert.Equal("p4ss-word", await Read(chain, "vault:corp/db/orders#password"));
        Assert.Equal("orders", await Read(chain, "vault:corp/db/orders#user"));
        Assert.Equal(1, _vault.SecretReads);
        Assert.Equal(1, vault.Reads);
    }

    [Fact]
    public async Task A_connection_with_cache_off_reads_the_vault_every_time_and_a_changed_value_is_seen()
    {
        _vault.AddToken("s.root").Put("secret", "app", new Dictionary<string, string> { ["key"] = "one" });
        TokenConnection(cache: "off");
        var (chain, _) = Chain();

        Assert.Equal("one", await Read(chain, "vault:corp/app"));
        _vault.Put("secret", "app", new Dictionary<string, string> { ["key"] = "two" });
        Assert.Equal("two", await Read(chain, "vault:corp/app"));
        Assert.Equal(2, _vault.SecretReads);
    }

    [Fact]
    public async Task A_cached_value_is_read_again_once_its_time_is_over()
    {
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.UtcNow);
        _vault.AddToken("s.root").Put("secret", "app", new Dictionary<string, string> { ["key"] = "one" });
        TokenConnection(cache: "90s");
        var (chain, _) = Chain(new VaultProviderOptions { Time = time });

        await Read(chain, "vault:corp/app");
        time.Advance(TimeSpan.FromSeconds(60));
        await Read(chain, "vault:corp/app");
        Assert.Equal(1, _vault.SecretReads);
        time.Advance(TimeSpan.FromSeconds(31));
        await Read(chain, "vault:corp/app");
        Assert.Equal(2, _vault.SecretReads);
    }

    [Fact]
    public async Task A_secret_with_several_fields_needs_one_named_and_a_field_it_lacks_is_named_without_a_value()
    {
        _vault.AddToken("s.root").Put("secret", "db/orders", new Dictionary<string, string> { ["user"] = "orders", ["password"] = "p4ss-word" });
        TokenConnection();
        var (chain, _) = Chain();

        var several = await Assert.ThrowsAsync<VaultReadException>(() => Read(chain, "vault:corp/db/orders"));
        Assert.Contains("name one after '#'", several.Message);
        var missing = await Assert.ThrowsAsync<VaultReadException>(() => Read(chain, "vault:corp/db/orders#pwd"));
        Assert.Contains("has no field 'pwd'", missing.Message);
        Assert.Contains("password, user", missing.Message);
        Assert.DoesNotContain("p4ss-word", missing.Message);
    }

    [Fact]
    public async Task A_vault_that_is_not_reached_fails_naming_the_connection_and_the_path()
    {
        using var unanswered = TestPorts.Unanswered(out var port);
        TokenConnection(endpoint: $"http://127.0.0.1:{port}");
        var (chain, _) = Chain();

        var e = await Assert.ThrowsAsync<VaultReadException>(() => Read(chain, "vault:corp/db/orders#password"));
        Assert.Contains("'corp'", e.Message);
        Assert.Contains("'db/orders'", e.Message);
        Assert.Contains("could not be reached", e.Message);
        Assert.True(e.IsTemporary);
        Assert.Equal("corp", e.Connection);
        Assert.Equal("db/orders", e.Path);
    }

    [Fact]
    public async Task A_missing_secret_a_refused_token_and_an_unknown_connection_are_each_said_in_words()
    {
        _vault.AddToken("s.other", mount: "other").AddToken("s.root");
        TokenConnection();
        TokenConnection("narrow", token: "s.other");
        var (chain, _) = Chain();

        var missing = await Assert.ThrowsAsync<VaultReadException>(() => Read(chain, "vault:corp/nothing#x"));
        Assert.Contains("has no secret at 'nothing'", missing.Message);
        Assert.False(missing.IsTemporary);
        var refused = await Assert.ThrowsAsync<VaultReadException>(() => Read(chain, "vault:narrow/app#x"));
        Assert.Contains("refused reading 'app' (HTTP 403)", refused.Message);
        var unknown = await Assert.ThrowsAsync<VaultReadException>(() => Read(chain, "vault:nowhere/app#x"));
        Assert.Contains("no vault connection 'nowhere'", unknown.Message);
    }

    [Fact]
    public async Task A_token_that_is_not_set_is_named_by_its_reference()
    {
        WriteConnection("corp", $"""
            schema: connection/2
            kind: hashicorp-vault
            name: corp
            endpoint: {_vault.Address}
            sign_in:
              method: token
              key_secret: file:{Path.Combine(_dir, "absent")}
            """);
        var (chain, _) = Chain();

        var e = await Assert.ThrowsAsync<VaultReadException>(() => Read(chain, "vault:corp/app#x"));
        Assert.Contains("is not set", e.Message);
        Assert.Contains("absent", e.Message);
    }

    [Fact]
    public async Task AppRole_signs_in_once_and_its_token_reads_the_namespace_s_engine()
    {
        _vault.AddAppRole("role-1", "secret-1").Put("kv", "app", new Dictionary<string, string> { ["key"] = "k-123" });
        WriteConnection("corp", $"""
            schema: connection/2
            kind: hashicorp-vault
            name: corp
            endpoint: {_vault.Address}
            vault:
              mount: kv
              namespace: team-a
              cache: off
            sign_in:
              method: approle
              client_id: role-1
              client_secret_secret: {WriteSecret("secret-id", "secret-1")}
            """);
        var (chain, _) = Chain();

        Assert.Equal("k-123", await Read(chain, "vault:corp/app"));
        Assert.Equal("k-123", await Read(chain, "vault:corp/app#key"));
        Assert.Single(_vault.Requests, r => r == "POST /v1/auth/approle/login");
    }

    [Fact]
    public async Task The_certificate_sign_in_presents_the_client_certificate_over_TLS_trusted_by_the_connection_s_authority()
    {
        await using var tls = await FakeVault.StartAsync(https: true);
        using var client = FakeVault.MakeClientCertificate();
        tls.TrustCertificate(client, "runner").Put("secret", "app", new Dictionary<string, string> { ["key"] = "over-tls" });
        var pfx = Path.Combine(_dir, "client.pfx");
        File.WriteAllBytes(pfx, client.Export(X509ContentType.Pkcs12, "pw"));
        WriteConnection("suite", $"""
            schema: connection/2
            kind: openbao
            name: suite
            endpoint: {tls.Address}
            tls:
              ca_file: {tls.CaFile}
            vault:
              role: runner
            sign_in:
              method: client_certificate
              certificate_file: {pfx}
              certificate_password_secret: {WriteSecret("pfx-password", "pw")}
            """);
        var (chain, _) = Chain();

        Assert.Equal("over-tls", await Read(chain, "vault:suite/app#key"));
        Assert.Contains("POST /v1/auth/cert/login", tls.Requests);
    }

    [Fact]
    public async Task Azure_Key_Vault_is_read_with_client_credentials_and_with_the_machine_s_managed_identity()
    {
        _vault.AddAzureClient("app-id", "app-secret").PutAzure("orders-password", "az-value");
        WriteConnection("azure", $"""
            schema: connection/2
            kind: azure-key-vault
            name: azure
            endpoint: {_vault.Address}
            sign_in:
              method: oauth2_client_credentials
              token_url: {_vault.Address}/tenant-1/oauth2/v2.0/token
              client_id: app-id
              client_secret_secret: {WriteSecret("azure-secret", "app-secret")}
            """);
        WriteConnection("managed", $"""
            schema: connection/2
            kind: azure-key-vault
            name: managed
            endpoint: {_vault.Address}
            vault:
              cache: off
            sign_in:
              method: integrated
            """);
        var (chain, _) = Chain(new VaultProviderOptions { ManagedIdentityEndpoint = new Uri(_vault.Address + "/metadata/identity/oauth2/token") });

        Assert.Equal("az-value", await Read(chain, "vault:azure/orders-password"));
        Assert.Equal("az-value", await Read(chain, "vault:azure/orders-password#value"));
        Assert.Equal("az-value", await Read(chain, "vault:managed/orders-password"));
        Assert.Equal("az-value", await Read(chain, "vault:managed/orders-password"));
        Assert.Single(_vault.Requests, r => r == "GET /metadata/identity/oauth2/token");
    }

    [Fact]
    public async Task A_changed_connection_file_is_used_by_the_next_read()
    {
        _vault.AddToken("s.root").Put("secret", "app", new Dictionary<string, string> { ["key"] = "one" });
        using var unanswered = TestPorts.Unanswered(out var port);
        TokenConnection(endpoint: $"http://127.0.0.1:{port}");
        var (chain, _) = Chain();
        await Assert.ThrowsAsync<VaultReadException>(() => Read(chain, "vault:corp/app"));

        TokenConnection();
        Assert.Equal("one", await Read(chain, "vault:corp/app"));
    }

    [Fact]
    public async Task Azure_Key_Vault_is_read_by_workload_identity_with_a_token_the_suite_issues_and_no_secret_in_the_file()
    {
        using var rsa = System.Security.Cryptography.RSA.Create();
        rsa.ImportPkcs8PrivateKey(WorkloadTokenIssuer.NewKey(), out _);
        using var issuer = new WorkloadTokenIssuer(new Uri("https://issuer.example.com/dbdatakit/"), rsa);
        var subject = WorkloadTokens.Subject("runner", "work");
        _vault.AddFederatedClient("app-id", issuer.Issuer, subject, issuer.Jwks()).PutAzure("orders-password", "az-value");
        WriteConnection("azure", $"""
            schema: connection/2
            kind: azure-key-vault
            name: azure
            endpoint: {_vault.Address}
            sign_in:
              method: workload_identity
              token_url: {_vault.Address}/tenant/oauth2/v2.0/token
              client_id: app-id
            """);
        var (chain, _) = Chain(new VaultProviderOptions { WorkloadIdentity = issuer.For(subject) });
        Assert.Equal("az-value", await Read(chain, "vault:azure/orders-password"));

        // a token for another group is not the federated credential's subject
        var (other, _) = Chain(new VaultProviderOptions { WorkloadIdentity = issuer.For(WorkloadTokens.Subject("gateway", "dmz")) });
        var refused = await Assert.ThrowsAsync<VaultReadException>(() => Read(other, "vault:azure/orders-password"));
        Assert.Contains("workload identity", refused.Message);
        Assert.Contains("'azure'", refused.Message);

        // a member with no issuer says so
        var (none, _) = Chain();
        Assert.Contains("no token issuer", (await Assert.ThrowsAsync<VaultReadException>(() => Read(none, "vault:azure/orders-password"))).Message);

        var folder = Path.Combine(_dir, "issuer");
        issuer.WriteDocuments(folder);
        Assert.Contains("https://issuer.example.com/dbdatakit/openid/v1/jwks", File.ReadAllText(Path.Combine(folder, ".well-known", "openid-configuration")));
        Assert.Contains("RS256", File.ReadAllText(Path.Combine(folder, "openid", "v1", "jwks")));
    }

    [Fact]
    public async Task The_last_read_cache_answers_while_the_vault_is_stopped_and_fails_naming_the_secret_past_its_limit()
    {
        _vault.AddToken("s.root").Put("secret", "db/orders", new Dictionary<string, string> { ["password"] = "kept-value" });
        var storeDir = Path.Combine(_dir, "store");
        Directory.CreateDirectory(storeDir);
        var store = new DbDataKit.Secrets.Store.EncryptedFileSecretStore(DbDataKit.Secrets.Store.SecretKeys.StoreDirectory(storeDir), DbDataKit.Secrets.Store.SecretKeys.Open(storeDir, new DbDataKit.Secrets.Store.SecretKeyOptions()));
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.Parse("2026-12-22T10:00:00Z"));
        TimeSpan? limit = TimeSpan.FromHours(2);
        var cache = new LastReadVaultCache(store, store, _ => limit);
        var (chain, _) = Chain(new VaultProviderOptions { Cache = cache, Time = time });
        TokenConnection(cache: "off");
        Assert.Equal("kept-value", await Read(chain, "vault:corp/db/orders#password"));
        Assert.DoesNotContain("kept-value", File.ReadAllText(store.FilePath));

        await _vault.DisposeAsync();
        time.Advance(TimeSpan.FromMinutes(90));
        Assert.Equal("kept-value", await Read(chain, "vault:corp/db/orders#password"));

        time.Advance(TimeSpan.FromMinutes(31));
        var old = await Assert.ThrowsAsync<VaultReadException>(() => Read(chain, "vault:corp/db/orders#password"));
        Assert.Contains("'db/orders'", old.Message);
        Assert.Contains("older than its limit of 2h", old.Message);

        // a rule that no longer lets the secret be kept: the copy goes at the next read
        limit = null;
        await Assert.ThrowsAsync<VaultReadException>(() => Read(chain, "vault:corp/db/orders#password"));
        Assert.Empty(await store.ListInfoAsync("dbdatakit:server:vault-cache:"));
    }

    [Fact]
    public async Task A_limit_above_the_ceiling_is_held_to_the_ceiling_and_drop_forgets_one_secret()
    {
        _vault.AddToken("s.root").Put("secret", "app", new Dictionary<string, string> { ["key"] = "kept" });
        var storeDir = Path.Combine(_dir, "store");
        Directory.CreateDirectory(storeDir);
        var store = new DbDataKit.Secrets.Store.EncryptedFileSecretStore(DbDataKit.Secrets.Store.SecretKeys.StoreDirectory(storeDir), DbDataKit.Secrets.Store.SecretKeys.Open(storeDir, new DbDataKit.Secrets.Store.SecretKeyOptions()));
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.Parse("2026-12-22T10:00:00Z"));
        var cache = new LastReadVaultCache(store, store, _ => TimeSpan.FromDays(30));
        var (chain, _) = Chain(new VaultProviderOptions { Cache = cache, Time = time });
        TokenConnection(cache: "off");
        Assert.Equal("kept", await Read(chain, "vault:corp/app"));
        await _vault.DisposeAsync();
        time.Advance(VaultCacheLimits.Ceiling + TimeSpan.FromMinutes(1));
        Assert.Contains("older than its limit of 72h", (await Assert.ThrowsAsync<VaultReadException>(() => Read(chain, "vault:corp/app"))).Message);

        await cache.DropAsync("corp", "app", TestContext.Current.CancellationToken);
        Assert.Empty(await store.ListInfoAsync("dbdatakit:server:vault-cache:"));
    }
}
