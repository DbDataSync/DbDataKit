using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DbDataKit.Connections;
using DbDataKit.Testing;
using DbDataKit.Testing.Vault;

namespace DbDataKit.Secrets.Vault.Tests;

public sealed class VaultProviderTests : IAsyncLifetime
{
    private readonly string _dir = Directory.CreateTempSubdirectory("vault-tests-").FullName;
    private readonly X509Certificate2 _member = FakeVault.MakeClientCertificate("CN=dbdatakit runner");
    private FakeVault _vault = null!;
    private FakeVault _azure = null!;

    public async ValueTask InitializeAsync()
    {
        _vault = await FakeVault.StartAsync(https: true);
        _azure = await FakeVault.StartAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _vault.DisposeAsync();
        await _azure.DisposeAsync();
        _member.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    /// <summary>The member's suite certificate, and its check of a node: the fake's own certificate is the vault node of the zone <c>main</c>.</summary>
    private VaultMemberTrust Member(string nodeZone = "main") => new(() => _member, (node, zone) =>
        node.GetCertHashString(HashAlgorithmName.SHA256) != _vault.ServerCertificate!.GetCertHashString(HashAlgorithmName.SHA256) ? "not a suite certificate of the kind vault"
        : zone != nodeZone ? $"a vault node of the zone '{nodeZone}', not '{zone}'" : null);

    /// <summary>A chain as a member builds it: its own providers, then the vault provider over a folder of vault connections.</summary>
    private (SecretResolverChain Chain, VaultSecretProvider Vault) Chain(VaultProviderOptions? options = null)
    {
        var vault = new VaultSecretProvider(new VaultConnectionFolder(Path.Combine(_dir, "vaults")), (options ?? new VaultProviderOptions()) with { Member = options?.Member ?? Member() });
        return (new SecretResolverChain([new FileSecretProvider(), vault]), vault);
    }

    private void WriteConnection(string name, string yaml)
    {
        Directory.CreateDirectory(Path.Combine(_dir, "vaults"));
        File.WriteAllText(Path.Combine(_dir, "vaults", name + ".yaml"), yaml);
    }

    private void Connection(string name = "corp", string cache = "5m", string? endpoint = null, string zone = "main", string mount = "secret") =>
        WriteConnection(name, $"""
            schema: connection/2
            kind: openbao
            name: {name}
            endpoint: {endpoint ?? _vault.Address}
            vault:
              zone: {zone}
              mount: {mount}
              cache: {cache}
            sign_in:
              method: client_certificate
            """);

    private static async Task<string> Read(SecretResolverChain chain, string reference)
    {
        using var value = await chain.ResolveAsync(SecretRef.Parse(reference));
        return value.RevealString();
    }

    [Fact]
    public async Task A_field_is_read_signed_in_with_the_member_s_certificate_and_kept_in_memory_for_its_cache_time()
    {
        _vault.TrustCertificate(_member, "runner-work").Put("secret", "db/orders", new Dictionary<string, string> { ["user"] = "orders", ["password"] = "p4ss-word" });
        Connection();
        var (chain, vault) = Chain();

        Assert.Equal("p4ss-word", await Read(chain, "vault:corp/db/orders#password"));
        Assert.Equal("orders", await Read(chain, "vault:corp/db/orders#user"));
        Assert.Equal(1, _vault.SecretReads);
        Assert.Equal(1, vault.Reads);
        Assert.Single(_vault.Requests, r => r == "POST /v1/auth/cert/login");
    }

    [Fact]
    public async Task A_member_s_check_of_its_link_signs_in_and_says_so_in_words()
    {
        _vault.TrustCertificate(_member);
        Connection();
        var definition = VaultConnectionReader.Read("corp", new VaultConnectionFolder(Path.Combine(_dir, "vaults")).Find("corp")!);

        var ok = await VaultSecretProvider.TestAsync(definition, new VaultProviderOptions { Member = Member() });
        Assert.True(ok.Ok, ok.Message);
        Assert.Equal("Signed in to the vault with this member's certificate.", ok.Message);

        var none = await VaultSecretProvider.TestAsync(definition);
        Assert.False(none.Ok);
        Assert.Contains("this member holds none", none.Message);
    }

    [Fact]
    public async Task A_node_whose_certificate_names_another_zone_is_not_signed_in_to()
    {
        _vault.TrustCertificate(_member).Put("secret", "app", new Dictionary<string, string> { ["key"] = "k" });
        Connection();
        var (chain, _) = Chain(new VaultProviderOptions { Member = Member(nodeZone: "dmz") });

        var e = await Assert.ThrowsAsync<VaultReadException>(() => Read(chain, "vault:corp/app"));
        Assert.Contains("not a vault node's of the zone 'main'", e.Message);
        Assert.DoesNotContain(_vault.Requests, r => r.Contains("login", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_member_with_no_suite_certificate_says_so()
    {
        Connection();
        var vault = new VaultSecretProvider(new VaultConnectionFolder(Path.Combine(_dir, "vaults")));
        var e = await Assert.ThrowsAsync<VaultReadException>(() => Read(new SecretResolverChain([vault]), "vault:corp/app"));
        Assert.Contains("this member holds none", e.Message);
    }

    [Fact]
    public async Task A_pinned_version_is_read_at_that_version_and_the_newest_otherwise()
    {
        _vault.TrustCertificate(_member)
            .Put("secret", "copies/orders", new Dictionary<string, string> { ["password"] = "first" })
            .Put("secret", "copies/orders", new Dictionary<string, string> { ["password"] = "changed at the target" });
        _azure.PutAzure("orders", "az-1").PutAzure("orders", "az-2");
        Connection(cache: "off");
        WriteConnection("cloud", $"""
            schema: connection/2
            kind: azure-key-vault
            name: cloud
            endpoint: {_azure.Address}
            vault:
              cache: off
            sign_in:
              method: integrated
            """);
        var (chain, _) = Chain(new VaultProviderOptions { ManagedIdentityEndpoint = new Uri(_azure.Address + "/metadata/identity/oauth2/token") });

        Assert.Equal("first", await Read(chain, "vault:corp/copies/orders@1#password"));
        Assert.Equal("changed at the target", await Read(chain, "vault:corp/copies/orders#password"));
        Assert.Equal("az-1", await Read(chain, "vault:cloud/orders@v1"));
        Assert.Equal("az-2", await Read(chain, "vault:cloud/orders"));
        Assert.Contains("has no secret at 'copies/orders'", (await Assert.ThrowsAsync<VaultReadException>(() => Read(chain, "vault:corp/copies/orders@9#password"))).Message);
    }

    [Fact]
    public async Task A_connection_with_cache_off_reads_the_vault_every_time_and_a_changed_value_is_seen()
    {
        _vault.TrustCertificate(_member).Put("secret", "app", new Dictionary<string, string> { ["key"] = "one" });
        Connection(cache: "off");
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
        _vault.TrustCertificate(_member).Put("secret", "app", new Dictionary<string, string> { ["key"] = "one" });
        Connection(cache: "90s");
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
        _vault.TrustCertificate(_member).Put("secret", "db/orders", new Dictionary<string, string> { ["user"] = "orders", ["password"] = "p4ss-word" });
        Connection();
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
        Connection(endpoint: $"https://127.0.0.1:{port}");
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
    public async Task A_missing_secret_a_refused_read_a_refused_sign_in_and_an_unknown_connection_are_each_said_in_words()
    {
        _vault.TrustCertificate(_member, mount: "other");
        Connection();
        var (chain, _) = Chain();

        var refused = await Assert.ThrowsAsync<VaultReadException>(() => Read(chain, "vault:corp/app#x"));
        Assert.Contains("refused reading 'app' (HTTP 403)", refused.Message);
        Connection(mount: "other");
        var missing = await Assert.ThrowsAsync<VaultReadException>(() => Read(chain, "vault:corp/nothing#x"));
        Assert.Contains("has no secret at 'nothing'", missing.Message);
        Assert.False(missing.IsTemporary);
        var unknown = await Assert.ThrowsAsync<VaultReadException>(() => Read(chain, "vault:nowhere/app#x"));
        Assert.Contains("no vault connection 'nowhere'", unknown.Message);

        using var stranger = FakeVault.MakeClientCertificate("CN=stranger");
        var (other, _) = Chain(new VaultProviderOptions { Member = new VaultMemberTrust(() => stranger, (_, _) => null) });
        Assert.Contains("refused signing in with this member's certificate", (await Assert.ThrowsAsync<VaultReadException>(() => Read(other, "vault:corp/app#x"))).Message);
    }

    [Fact]
    public async Task A_customer_s_HashiCorp_Vault_is_checked_by_its_authority_and_takes_the_member_s_certificate_in_a_namespace()
    {
        _vault.TrustCertificate(_member, "runner-work").Put("kv", "app", new Dictionary<string, string> { ["key"] = "k-123" });
        WriteConnection("corp", $"""
            schema: connection/2
            kind: hashicorp-vault
            name: corp
            endpoint: {_vault.Address}
            tls:
              ca_file: {_vault.CaFile}
            vault:
              mount: kv
              namespace: team-a
              role: runner-work
              cache: off
            sign_in:
              method: client_certificate
            """);
        var (chain, _) = Chain();

        Assert.Equal("k-123", await Read(chain, "vault:corp/app"));
        Assert.Equal("k-123", await Read(chain, "vault:corp/app#key"));
        Assert.Single(_vault.Requests, r => r == "POST /v1/auth/cert/login");
    }

    [Fact]
    public async Task Azure_Key_Vault_is_read_with_the_machine_s_managed_identity()
    {
        _azure.PutAzure("orders-password", "az-value");
        WriteConnection("managed", $"""
            schema: connection/2
            kind: azure-key-vault
            name: managed
            endpoint: {_azure.Address}
            vault:
              cache: off
            sign_in:
              method: integrated
            """);
        var (chain, _) = Chain(new VaultProviderOptions { ManagedIdentityEndpoint = new Uri(_azure.Address + "/metadata/identity/oauth2/token") });

        Assert.Equal("az-value", await Read(chain, "vault:managed/orders-password"));
        Assert.Equal("az-value", await Read(chain, "vault:managed/orders-password#value"));
        Assert.Single(_azure.Requests, r => r == "GET /metadata/identity/oauth2/token");
    }

    [Fact]
    public async Task A_changed_connection_file_is_used_by_the_next_read()
    {
        _vault.TrustCertificate(_member).Put("secret", "app", new Dictionary<string, string> { ["key"] = "one" });
        using var unanswered = TestPorts.Unanswered(out var port);
        Connection(endpoint: $"https://127.0.0.1:{port}");
        var (chain, _) = Chain();
        await Assert.ThrowsAsync<VaultReadException>(() => Read(chain, "vault:corp/app"));

        Connection();
        Assert.Equal("one", await Read(chain, "vault:corp/app"));
    }

    [Fact]
    public async Task Azure_Key_Vault_is_read_by_workload_identity_with_a_token_the_suite_issues_and_no_secret_in_the_file()
    {
        using var rsa = System.Security.Cryptography.RSA.Create();
        rsa.ImportPkcs8PrivateKey(WorkloadTokenIssuer.NewKey(), out _);
        using var issuer = new WorkloadTokenIssuer(new Uri("https://issuer.example.com/dbdatakit/"), rsa);
        var subject = WorkloadTokens.Subject("runner", "work");
        _azure.AddFederatedClient("app-id", issuer.Issuer, subject, issuer.Jwks()).PutAzure("orders-password", "az-value");
        WriteConnection("azure", $"""
            schema: connection/2
            kind: azure-key-vault
            name: azure
            endpoint: {_azure.Address}
            sign_in:
              method: workload_identity
              token_url: {_azure.Address}/tenant/oauth2/v2.0/token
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
        _vault.TrustCertificate(_member).Put("secret", "db/orders", new Dictionary<string, string> { ["password"] = "kept-value" });
        var storeDir = Path.Combine(_dir, "store");
        Directory.CreateDirectory(storeDir);
        var store = new DbDataKit.Secrets.Store.EncryptedFileSecretStore(DbDataKit.Secrets.Store.SecretKeys.StoreDirectory(storeDir), DbDataKit.Secrets.Store.SecretKeys.Open(storeDir, new DbDataKit.Secrets.Store.SecretKeyOptions()));
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.Parse("2026-12-22T10:00:00Z"));
        TimeSpan? limit = TimeSpan.FromHours(2);
        var cache = new LastReadVaultCache(store, store, _ => limit);
        var (chain, _) = Chain(new VaultProviderOptions { Cache = cache, Time = time });
        Connection(cache: "off");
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
        _vault.TrustCertificate(_member).Put("secret", "app", new Dictionary<string, string> { ["key"] = "kept" });
        var storeDir = Path.Combine(_dir, "store");
        Directory.CreateDirectory(storeDir);
        var store = new DbDataKit.Secrets.Store.EncryptedFileSecretStore(DbDataKit.Secrets.Store.SecretKeys.StoreDirectory(storeDir), DbDataKit.Secrets.Store.SecretKeys.Open(storeDir, new DbDataKit.Secrets.Store.SecretKeyOptions()));
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.Parse("2026-12-22T10:00:00Z"));
        var cache = new LastReadVaultCache(store, store, _ => TimeSpan.FromDays(30));
        var (chain, _) = Chain(new VaultProviderOptions { Cache = cache, Time = time });
        Connection(cache: "off");
        Assert.Equal("kept", await Read(chain, "vault:corp/app"));
        await _vault.DisposeAsync();
        time.Advance(VaultCacheLimits.Ceiling + TimeSpan.FromMinutes(1));
        Assert.Contains("older than its limit of 72h", (await Assert.ThrowsAsync<VaultReadException>(() => Read(chain, "vault:corp/app"))).Message);

        await cache.DropAsync("corp", "app", TestContext.Current.CancellationToken);
        Assert.Empty(await store.ListInfoAsync("dbdatakit:server:vault-cache:"));
    }
}
