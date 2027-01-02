using System.Security.Cryptography.X509Certificates;
using DbDataKit.Connections;
using DbDataKit.Testing;
using DbDataKit.Testing.Vault;
using DbDataKit.Trust;
using DbDataKit.Monitoring;

namespace DbDataKit.Secrets.Vault.Tests;

public sealed class VaultProviderTests : IAsyncLifetime
{
    private readonly string _dir = Directory.CreateTempSubdirectory("vault-tests-").FullName;
    private readonly LocalSuiteIssuer _suite = new();
    private SuiteCredential _service = null!;
    private X509Certificate2 _serviceCertificate = null!;
    private FakeVault _vault = null!;
    private FakeVault _azure = null!;

    public async ValueTask InitializeAsync()
    {
        _service = _suite.Peer(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Runner, "work", "runner-1"));
        _serviceCertificate = _service.WithKey();
        // the fake stands for a vault node of the zone main: it serves a suite certificate of the kind vault, issued by the same authority
        using var node = _suite.Peer(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Vault, "main", "node-1"), "127.0.0.1", "localhost");
        _vault = await FakeVault.StartAsync(https: true, node.WithKey());
        _azure = await FakeVault.StartAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _vault.DisposeAsync();
        await _azure.DisposeAsync();
        _serviceCertificate.Dispose();
        _service.Dispose();
        _suite.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    /// <summary>The service's trust: its suite certificate and its check of peers against the suite's root and issuing key.</summary>
    private VaultPeerTrust Peer(SuiteCredential? credential = null, Func<string?>? expired = null) =>
        VaultPeerTrust.Of(credential ?? _service, new SuitePeers(_suite.Authority.Root, () => [_suite.Authority.Issuing]), expired);

    /// <summary>A chain as a service builds it: its own providers, then the vault provider over a folder of vault connections.</summary>
    private (SecretResolverChain Chain, VaultSecretProvider Vault) Chain(VaultProviderOptions? options = null)
    {
        var vault = new VaultSecretProvider(new VaultConnectionFolder(Path.Combine(_dir, "vaults")), (options ?? new VaultProviderOptions()) with { Peer = options?.Peer ?? Peer() });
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
    public async Task A_field_is_read_signed_in_with_the_service_s_suite_certificate_and_kept_in_memory_for_its_cache_time()
    {
        _vault.TrustCertificate(_serviceCertificate, "runner-work").Put("secret", "db/orders", new Dictionary<string, string> { ["user"] = "orders", ["password"] = "p4ss-word" });
        Connection();
        var (chain, vault) = Chain();

        Assert.Equal("p4ss-word", await Read(chain, "vault:corp/db/orders#password"));
        Assert.Equal("orders", await Read(chain, "vault:corp/db/orders#user"));
        Assert.Equal(1, _vault.SecretReads);
        Assert.Equal(1, vault.Reads);
        Assert.Single(_vault.Requests, r => r == "POST /v1/auth/cert/login");
    }

    [Fact]
    public async Task A_service_s_check_of_its_link_signs_in_and_says_so_in_words()
    {
        _vault.TrustCertificate(_serviceCertificate);
        Connection();
        var definition = VaultConnectionReader.Read("corp", new VaultConnectionFolder(Path.Combine(_dir, "vaults")).Find("corp")!);

        var ok = await VaultSecretProvider.TestAsync(definition, new VaultProviderOptions { Peer = Peer() });
        Assert.True(ok.Ok, ok.Message);
        Assert.Equal("Signed in to the vault with this service's suite certificate.", ok.Message);

        var none = await VaultSecretProvider.TestAsync(definition);
        Assert.False(none.Ok);
        Assert.Contains("this service holds none", none.Message);
    }

    [Fact]
    public async Task A_node_whose_certificate_names_another_zone_is_not_signed_in_to()
    {
        _vault.TrustCertificate(_serviceCertificate).Put("secret", "app", new Dictionary<string, string> { ["key"] = "k" });
        Connection(zone: "dmz");
        var (chain, _) = Chain();

        var e = await Assert.ThrowsAsync<VaultReadException>(() => Read(chain, "vault:corp/app"));
        Assert.Contains("not a vault node's of the zone 'dmz'", e.Message);
        Assert.DoesNotContain(_vault.Requests, r => r.Contains("login", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_service_with_no_suite_certificate_says_so()
    {
        Connection();
        var vault = new VaultSecretProvider(new VaultConnectionFolder(Path.Combine(_dir, "vaults")));
        var e = await Assert.ThrowsAsync<VaultReadException>(() => Read(new SecretResolverChain([vault]), "vault:corp/app"));
        Assert.Contains("this service holds none", e.Message);
    }

    [Fact]
    public async Task A_pinned_version_is_read_at_that_version_and_the_newest_otherwise()
    {
        _vault.TrustCertificate(_serviceCertificate)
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
        _vault.TrustCertificate(_serviceCertificate).Put("secret", "app", new Dictionary<string, string> { ["key"] = "one" });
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
        _vault.TrustCertificate(_serviceCertificate).Put("secret", "app", new Dictionary<string, string> { ["key"] = "one" });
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
        _vault.TrustCertificate(_serviceCertificate).Put("secret", "db/orders", new Dictionary<string, string> { ["user"] = "orders", ["password"] = "p4ss-word" });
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
        _vault.TrustCertificate(_serviceCertificate, mount: "other");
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

        using var stranger = _suite.Peer(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Gateway, "dmz", "gateway-1"));
        var (other, _) = Chain(new VaultProviderOptions { Peer = Peer(stranger) });
        Assert.Contains("refused signing in with this service's suite certificate", (await Assert.ThrowsAsync<VaultReadException>(() => Read(other, "vault:corp/app#x"))).Message);
    }

    [Fact]
    public async Task A_customer_s_HashiCorp_Vault_is_checked_by_its_authority_and_takes_the_service_s_certificate_in_a_namespace()
    {
        // the organisation's own vault, with a certificate of its own authority
        await using var customer = await FakeVault.StartAsync(https: true);
        customer.TrustCertificate(_serviceCertificate, "runner-work").Put("kv", "app", new Dictionary<string, string> { ["key"] = "k-123" });
        WriteConnection("corp", $"""
            schema: connection/2
            kind: hashicorp-vault
            name: corp
            endpoint: {customer.Address}
            tls:
              ca_file: {customer.CaFile}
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
        Assert.Single(customer.Requests, r => r == "POST /v1/auth/cert/login");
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
        _vault.TrustCertificate(_serviceCertificate).Put("secret", "app", new Dictionary<string, string> { ["key"] = "one" });
        using var unanswered = TestPorts.Unanswered(out var port);
        Connection(endpoint: $"https://127.0.0.1:{port}");
        var (chain, _) = Chain();
        await Assert.ThrowsAsync<VaultReadException>(() => Read(chain, "vault:corp/app"));

        Connection();
        Assert.Equal("one", await Read(chain, "vault:corp/app"));
    }

    [Fact]
    public async Task The_last_read_cache_answers_while_the_vault_is_stopped_and_fails_naming_the_secret_past_its_limit()
    {
        _vault.TrustCertificate(_serviceCertificate).Put("secret", "db/orders", new Dictionary<string, string> { ["password"] = "kept-value" });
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
        _vault.TrustCertificate(_serviceCertificate).Put("secret", "app", new Dictionary<string, string> { ["key"] = "kept" });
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

        await cache.DropAsync(k => k.Connection == "corp" && k.SecretPath == "app", TestContext.Current.CancellationToken);
        Assert.Empty(await store.ListInfoAsync("dbdatakit:server:vault-cache:"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_kept_copy_goes_when_a_policy_that_no_longer_grants_it_arrives_and_is_not_served_while_the_vault_does_not_answer(bool zoned)
    {
        var ct = TestContext.Current.CancellationToken;
        _vault.Put("secret", "db/orders", new Dictionary<string, string> { ["password"] = "kept-value" });
        _vault.Put("secret", "db/stock", new Dictionary<string, string> { ["password"] = "other-value" });
        TrustPolicy Granting(string paths) => TrustPolicy.Read((zoned ? "schema: trust-policy/1\nzones:\n  - name: main\n    groups: [runner/work]\n    secrets: [db/*]\n    vault: {nodes: [{machine: vault-1.example.com}]}\n" : "schema: trust-policy/1\n")
            + $"rules:\n  - caller: runner/work\n    read_secrets: [{paths}]\n", TrustPolicy.FileName);
        _suite.Rules = Granting("db/orders, db/stock");
        var folder = new SuiteTrustFolder(SuiteTrustFolder.In(_dir), new FileSuiteKeys(Path.Combine(_dir, "key.pem")));
        await _suite.AdmitAsync(folder, SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Runner, "work", "runner-2"), [], [], ct);
        using (var credential = await folder.CredentialAsync(ct))
        using (var certificate = credential!.WithKey())
            _vault.TrustCertificate(certificate);
        var storeDir = Path.Combine(_dir, "store");
        Directory.CreateDirectory(storeDir);
        var store = new DbDataKit.Secrets.Store.EncryptedFileSecretStore(DbDataKit.Secrets.Store.SecretKeys.StoreDirectory(storeDir), DbDataKit.Secrets.Store.SecretKeys.Open(storeDir, new DbDataKit.Secrets.Store.SecretKeyOptions()));
        var options = VaultChains.LastReadIn(store, VaultChains.Of(folder, new LinkBook()));
        using var vault = new VaultSecretProvider(new VaultConnectionFolder(Path.Combine(_dir, "vaults")), options);
        var chain = new SecretResolverChain([vault]);
        Connection(cache: "off");
        Assert.Equal("kept-value", await Read(chain, "vault:corp/db/orders#password"));
        Assert.Equal("other-value", await Read(chain, "vault:corp/db/stock#password"));
        Assert.Equal(2, (await store.ListInfoAsync("dbdatakit:server:vault-cache:")).Count);

        // the policy that takes db/orders away arrives: its copy goes, the other stays
        _suite.Rules = Granting("db/stock");
        _suite.Publish(folder);
        await vault.Dropping;
        Assert.Single(await store.ListInfoAsync("dbdatakit:server:vault-cache:"));

        // the vault still answers a read it allows, and no copy of it is kept
        Assert.Equal("kept-value", await Read(chain, "vault:corp/db/orders#password"));
        Assert.Single(await store.ListInfoAsync("dbdatakit:server:vault-cache:"));

        await _vault.DisposeAsync();
        await Assert.ThrowsAsync<VaultReadException>(() => Read(chain, "vault:corp/db/orders#password"));
        Assert.Equal("other-value", await Read(chain, "vault:corp/db/stock#password"));
    }

    [Fact]
    public async Task A_copy_kept_under_an_earlier_policy_goes_when_the_service_starts()
    {
        var ct = TestContext.Current.CancellationToken;
        _vault.Put("secret", "db/orders", new Dictionary<string, string> { ["password"] = "kept-value" });
        _suite.Rules = TrustPolicy.Read("schema: trust-policy/1\nrules:\n  - caller: runner/work\n    read_secrets: [db/orders]\n", TrustPolicy.FileName);
        var folder = new SuiteTrustFolder(SuiteTrustFolder.In(_dir), new FileSuiteKeys(Path.Combine(_dir, "key.pem")));
        await _suite.AdmitAsync(folder, SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Runner, "work", "runner-2"), [], [], ct);
        using (var credential = await folder.CredentialAsync(ct))
        using (var certificate = credential!.WithKey())
            _vault.TrustCertificate(certificate);
        var storeDir = Path.Combine(_dir, "store");
        Directory.CreateDirectory(storeDir);
        var store = new DbDataKit.Secrets.Store.EncryptedFileSecretStore(DbDataKit.Secrets.Store.SecretKeys.StoreDirectory(storeDir), DbDataKit.Secrets.Store.SecretKeys.Open(storeDir, new DbDataKit.Secrets.Store.SecretKeyOptions()));
        var options = VaultChains.LastReadIn(store, VaultChains.Of(folder, new LinkBook()));
        Connection(cache: "off");
        using (var before = new VaultSecretProvider(new VaultConnectionFolder(Path.Combine(_dir, "vaults")), options))
            Assert.Equal("kept-value", await Read(new SecretResolverChain([before]), "vault:corp/db/orders#password"));

        _suite.Rules = TrustPolicy.Empty;
        _suite.Publish(folder);
        Assert.Single(await store.ListInfoAsync("dbdatakit:server:vault-cache:"));
        using var after = new VaultSecretProvider(new VaultConnectionFolder(Path.Combine(_dir, "vaults")), options);
        await after.Dropping;
        Assert.Empty(await store.ListInfoAsync("dbdatakit:server:vault-cache:"));
    }

    [Fact]
    public async Task A_service_whose_policy_is_past_the_staleness_ceiling_reads_no_secret_cached_or_not()
    {
        _vault.TrustCertificate(_serviceCertificate).Put("secret", "app", new Dictionary<string, string> { ["key"] = "kept" });
        string? expired = null;
        Connection(cache: "1h");
        var (chain, _) = Chain(new VaultProviderOptions { Peer = Peer(expired: () => expired) });
        Assert.Equal("kept", await Read(chain, "vault:corp/app"));

        expired = "this peer's policy was made 8 days ago, more than the 7 days a policy is used for";
        var e = await Assert.ThrowsAsync<VaultReadException>(() => Read(chain, "vault:corp/app"));
        Assert.Contains("reads no secret now", e.Message);
        Assert.Contains("8 days ago", e.Message);
        Assert.Equal(1, _vault.SecretReads);
    }

    [Fact]
    public async Task Each_read_records_the_health_of_the_link_to_the_vault_and_a_kept_value_sets_its_deadline()
    {
        _vault.TrustCertificate(_serviceCertificate).Put("secret", "db/orders", new Dictionary<string, string> { ["password"] = "kept-value" });
        var storeDir = Path.Combine(_dir, "store");
        Directory.CreateDirectory(storeDir);
        var store = new DbDataKit.Secrets.Store.EncryptedFileSecretStore(DbDataKit.Secrets.Store.SecretKeys.StoreDirectory(storeDir), DbDataKit.Secrets.Store.SecretKeys.Open(storeDir, new DbDataKit.Secrets.Store.SecretKeyOptions()));
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.Parse("2026-12-22T10:00:00Z"));
        var links = new LinkBook(time);
        var (chain, _) = Chain(new VaultProviderOptions { Cache = new LastReadVaultCache(store, store, _ => VaultCacheLimits.Default), Time = time, Links = links });
        Connection(cache: "off");

        await Read(chain, "vault:corp/db/orders#password");
        var link = Assert.Single(links.All());
        Assert.Equal((LinkNames.Vault, "corp"), (link.Link, link.Peer));
        Assert.NotNull(link.LastSuccess);
        Assert.Null(link.Deadline);

        await _vault.DisposeAsync();
        time.Advance(TimeSpan.FromHours(1));
        Assert.Equal("kept-value", await Read(chain, "vault:corp/db/orders#password"));
        link = Assert.Single(links.All());
        Assert.Equal(LinkFailure.Network, link.Reason);
        Assert.Equal(DateTimeOffset.Parse("2026-12-23T10:00:00Z"), link.Deadline);
        Assert.Contains("'db/orders'", link.AtDeadline);
    }
}
