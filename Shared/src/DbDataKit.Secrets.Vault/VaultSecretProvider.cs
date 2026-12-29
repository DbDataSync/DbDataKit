using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using DbDataKit.Config.Yaml;
using DbDataKit.Connections;
using DbDataKit.Monitoring;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Secrets.Vault;

/// <summary>How the vault provider reaches its vaults, for a host that changes it (a test's fake, the time).</summary>
public sealed record VaultProviderOptions
{
    /// <summary>The handler every request goes through instead of the network (a test's fake); null: the connection's own TLS rules over sockets.</summary>
    public HttpMessageHandler? InnerHandler { get; init; }

    public TimeProvider Time { get; init; } = TimeProvider.System;

    /// <summary>The address of the machine's managed identity (Azure's instance metadata service), which an <c>integrated</c> Azure Key Vault connection gets its token from.</summary>
    public Uri ManagedIdentityEndpoint { get; init; } = new("http://169.254.169.254/metadata/identity/oauth2/token");

    /// <summary>Where what was read is kept; null: <see cref="MemoryVaultCache"/> (memory only, no fallback).</summary>
    public IVaultCache? Cache { get; init; }

    /// <summary>The service's suite certificate, its check of a vault node's certificate and its policy's age; null where it holds none (it then reaches no <c>openbao</c> or <c>hashicorp-vault</c> connection).</summary>
    public VaultPeerTrust? Peer { get; init; }

    /// <summary>Where each vault read is recorded as the health of the link to that vault connection (<see cref="LinkNames.Vault"/>); null records nothing.</summary>
    public LinkBook? Links { get; init; }

    /// <summary>Where a failure to drop kept copies after a policy change is logged; null logs nothing.</summary>
    public ILogger? Log { get; init; }
}

/// <summary>What Test of a vault connection found: whether the vault was reached and accepted the sign-in, in words; never a secret.</summary>
public sealed record VaultTestResult(bool Ok, bool Reached, string Message, bool Temporary, long Milliseconds);

/// <summary>A <c>vault:</c> reference could not be read: the vault was not reached, refused the sign-in, or has no such secret. Names the connection and the path, never a value.</summary>
public sealed class VaultReadException(string reference, string connection, string path, string detail, bool temporary, Exception? inner = null, bool reached = true)
    : SecretNotFoundException(reference, detail, inner)
{
    public string Connection { get; } = connection;

    public string Path { get; } = path;

    /// <summary>True when trying again later may work (the vault was not reached, or answered 5xx or 429).</summary>
    public bool IsTemporary { get; } = temporary;

    /// <summary>False when nothing answered at the vault's address (refused, timed out, an unknown host, a certificate not trusted).</summary>
    public bool Reached { get; } = reached;
}

/// <summary>
/// The provider of <c>vault:&lt;connection&gt;/&lt;path&gt;[#&lt;field&gt;]</c> references: it finds the vault connection by name, signs in to it as the service (its suite
/// certificate, or in Azure its managed identity: no secret is kept for the sign-in), reads the secret (at the version the reference pins) and keeps what it read in memory for the connection's
/// <c>vault.cache</c> time. The provider writes nothing to disk; a cache the service gives may (<see cref="LastReadVaultCache"/>). One client per connection speaks OpenBao's API (OpenBao and HashiCorp Vault) or Azure Key Vault's.
/// Each time a vault is asked, the link's health is recorded (<see cref="VaultProviderOptions.Links"/>).
/// Design: docs/vaults.md
/// </summary>
public sealed class VaultSecretProvider : ISecretProvider, IDisposable
{
    private readonly IVaultConnections connections;
    private readonly VaultProviderOptions _options;
    private readonly IDisposable? _policyChanges;

    public VaultSecretProvider(IVaultConnections connections, VaultProviderOptions? options = null)
    {
        this.connections = connections;
        _options = options ?? new();
        _cache = _options.Cache ?? new MemoryVaultCache();
        // copies kept under an earlier policy are looked at when the service starts and whenever it keeps a newer one
        if (_options.Peer is not { } peer) return;
        _policyChanges = peer.WhenPolicyChanges(DropUngranted);
        DropUngranted();
    }

    /// <summary>The drop of kept copies the policy no longer grants that the last policy change started; a test waits for it.</summary>
    public Task Dropping { get; private set; } = Task.CompletedTask;

    private void DropUngranted()
    {
        var peer = _options.Peer!;
        Dropping = Task.Run(async () =>
        {
            try
            {
                await _cache.DropAsync(k => k.Zone is { } zone && peer.Grants(zone, k.SecretPath) == false, CancellationToken.None).ConfigureAwait(false);
            }
            // retry: a copy that could not be dropped is not served (each read checks the grant), and the next policy drops it
            catch (Exception e)
            {
                _options.Log?.LogError(e, "The kept copies of secrets the policy no longer grants could not be dropped: {Problem}", e.Message);
            }
        });
    }

    /// <summary>
    /// How long one client of a connection is used: a new one signs in again with the service's certificate as it is then, so a renewed certificate is
    /// used within the hour and no sign-in outlives it.
    /// </summary>
    public static readonly TimeSpan ClientLifetime = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<string, (string Stamp, DateTimeOffset Made, IVaultClient Client)> _clients = new(StringComparer.Ordinal);
    private readonly IVaultCache _cache;

    public string Name => "vault";

    public bool CanHandle(SecretRef reference) => reference.Kind == SecretRefKind.Vault;

    /// <summary>How many times a vault was asked for a secret (a read the cache answered is not counted): what a test counts.</summary>
    public int Reads => _reads;

    private int _reads;

    public async ValueTask<SecretValue?> TryResolveAsync(SecretRef reference, CancellationToken ct = default)
    {
        if (reference.Kind != SecretRefKind.Vault) return null;
        var target = VaultReference.Parse(reference.Target);
        var text = reference.ToAuditString();
        // a service whose policy is past the staleness ceiling reads no secret, cached or not, until the console is reached again
        if (_options.Peer?.Expired() is { } expired)
            throw new VaultReadException(text, target.Connection, target.Path, $"This service reads no secret now, so '{target.Path}' of the vault connection '{target.Connection}' is not read: {expired}.", temporary: true, reached: false);
        if (connections.Find(target.Connection) is not { } found)
            throw new VaultReadException(text, target.Connection, target.Path, $"This service has no vault connection '{target.Connection}'.", temporary: false);
        ConnectionDefinition definition;
        try { definition = VaultConnectionReader.Read(target.Connection, found); }
        catch (InvalidDataException e) { throw new VaultReadException(text, target.Connection, target.Path, e.Message, temporary: false, e); }

        var stamp = Stamp(found.Yaml);
        var zone = definition.KindName == ConnectionKinds.OpenBao ? definition.Vault?.Zone : null;
        var cacheKey = new VaultCacheKey(target.Connection, stamp, target.Version is null ? target.Path : $"{target.Path}@{target.Version}", zone);
        var cacheFor = CacheTime(definition);
        // a secret the policy no longer grants is not served from a kept copy, and no copy of it is kept; the vault still answers the read
        var kept = zone is null || _options.Peer?.Grants(zone, target.Path) != false;
        if (!kept) await _cache.DropAsync(k => k.Connection == target.Connection && k.SecretPath == target.Path, ct).ConfigureAwait(false);
        IReadOnlyDictionary<string, string>? fields = kept && cacheFor > TimeSpan.Zero ? await _cache.FreshAsync(cacheKey, _options.Time.GetUtcNow(), ct).ConfigureAwait(false) : null;
        if (fields is null)
        {
            Interlocked.Increment(ref _reads);
            try
            {
                var client = await ClientAsync(target.Connection, stamp, definition, text, target.Path, ct).ConfigureAwait(false);
                fields = await client.ReadAsync(text, target.Path, target.Version, ct).ConfigureAwait(false);
                if (kept) await _cache.PutAsync(cacheKey, fields, _options.Time.GetUtcNow(), cacheFor, ct).ConfigureAwait(false);
                Reached(target.Connection);
            }
            // a vault that does not answer: what the cache keeps for that case, if it keeps anything; otherwise the failure, naming the connection and the path
            catch (VaultReadException e) when (e.IsTemporary)
            {
                Failed(target.Connection, e);
                var held = kept ? await _cache.FallbackAsync(cacheKey, _options.Time.GetUtcNow(), ct).ConfigureAwait(false) : null;
                if (held is null) throw;
                fields = held.Fields;
                KeptUntil(target.Connection, target.Path, held.Until);
            }
            catch (VaultReadException e)
            {
                Failed(target.Connection, e);
                throw;
            }
        }

        if (target.Field is { } field)
            return fields.TryGetValue(field, out var value) ? SecretValue.From(value)
                : throw new VaultReadException(text, target.Connection, target.Path, $"The secret '{target.Path}' in the vault connection '{target.Connection}' has no field '{field}' (its fields: {string.Join(", ", fields.Keys.Order(StringComparer.Ordinal))}).", temporary: false);
        if (fields.Count == 1) return SecretValue.From(fields.Values.First());
        throw new VaultReadException(text, target.Connection, target.Path, $"The secret '{target.Path}' in the vault connection '{target.Connection}' has {fields.Count} fields ({string.Join(", ", fields.Keys.Order(StringComparer.Ordinal))}): name one after '#'.", temporary: false);
    }

    private void Reached(string connection)
    {
        if (_options.Links is not { } links) return;
        links.Succeeded(LinkNames.Vault, connection);
        // the vault answers again: no value read before the outage is being used, so nothing stops at a deadline
        links.Deadline(LinkNames.Vault, connection, null, null);
    }

    // the link's deadline is the first time a value in use from before the outage becomes too old
    private void KeptUntil(string connection, string path, DateTimeOffset until)
    {
        if (_options.Links is not { } links) return;
        var held = links.All().FirstOrDefault(l => l.Link == LinkNames.Vault && l.Peer == connection)?.Deadline;
        if (held is { } earlier && earlier <= until) return;
        links.Deadline(LinkNames.Vault, connection, until, $"reads of '{path}' stop");
    }

    // a missing field or a secret the vault does not have is the author's mistake, not the link's: only what the vault or the way to it did counts
    private void Failed(string connection, VaultReadException e) =>
        _options.Links?.Failed(LinkNames.Vault, connection, !e.Reached ? (e.InnerException is HttpRequestException { InnerException: System.Security.Authentication.AuthenticationException } ? LinkFailure.Certificate : LinkFailure.Network)
            : e.IsTemporary ? LinkFailure.Answer : LinkFailure.Refused, e.Detail ?? e.Message);

    /// <summary>
    /// A service's check of its link to a vault: it signs in as itself and asks the vault one question that needs the sign-in (OpenBao: the token's own lookup; Azure Key
    /// Vault: a list of one secret). The answer says in words whether the vault was reached and accepted the sign-in; it never holds a secret.
    /// </summary>
    public static async Task<VaultTestResult> TestAsync(ConnectionDefinition definition, VaultProviderOptions? options = null, CancellationToken ct = default)
    {
        options ??= new();
        var started = options.Time.GetTimestamp();
        try
        {
            using var client = await MakeAsync(definition, "(test)", "auth", options, ct).ConfigureAwait(false);
            var message = await client.TestAsync(ct).ConfigureAwait(false);
            return new VaultTestResult(true, true, message, false, (long)options.Time.GetElapsedTime(started).TotalMilliseconds);
        }
        catch (VaultReadException e)
        {
            return new VaultTestResult(false, e.Reached, e.Detail ?? e.Message, e.IsTemporary, (long)options.Time.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    /// <summary>Forgets every value the cache keeps (a person changed a secret and wants it read now).</summary>
    public ValueTask ForgetAsync(CancellationToken ct = default) => _cache.ForgetAsync(ct);

    public void Dispose()
    {
        _policyChanges?.Dispose();
        foreach (var (_, (_, _, client)) in _clients) client.Dispose();
        _clients.Clear();
    }

    /// <summary>How long a value read through <paramref name="definition"/> is kept in memory: its <c>vault.cache</c> (five minutes when left out), zero for <c>off</c>.</summary>
    public static TimeSpan CacheTime(ConnectionDefinition definition)
    {
        var text = definition.Vault?.Cache ?? "5m";
        if (text == "off") return TimeSpan.Zero;
        return CacheSection.TryParseTtl(text, out var ttl, out _) ? ttl : CacheSection.DefaultTtl;
    }

    private async Task<IVaultClient> ClientAsync(string name, string stamp, ConnectionDefinition definition, string reference, string path, CancellationToken ct)
    {
        var now = _options.Time.GetUtcNow();
        if (_clients.TryGetValue(name, out var existing) && existing.Stamp == stamp && now - existing.Made < ClientLifetime) return existing.Client;
        var made = await MakeAsync(definition, reference, path, _options, ct).ConfigureAwait(false);
        var entry = _clients.AddOrUpdate(name, (stamp, now, made), (_, old) =>
        {
            if (old.Stamp == stamp && now - old.Made < ClientLifetime) { made.Dispose(); return old; }
            old.Client.Dispose();
            return (stamp, now, made);
        });
        return entry.Client;
    }

    private static readonly ISecretResolver NoSecrets = new SecretResolverChain([]);

    /// <summary>The client of a connection's kind; a service with no suite certificate reaches no OpenBao or HashiCorp Vault connection, and says so.</summary>
    private static async Task<IVaultClient> MakeAsync(ConnectionDefinition definition, string reference, string path, VaultProviderOptions options, CancellationToken ct)
    {
        if (!ConnectionKinds.SpeaksOpenBao(definition.KindName)) return new AzureKeyVaultClient(definition, NoSecrets, options);
        var peer = options.Peer
            ?? throw new VaultReadException(reference, definition.Name, path, $"The vault connection '{definition.Name}' signs in with this service's suite certificate, and this service holds none.", temporary: false);
        var certificate = await peer.CertificateAsync(ct).ConfigureAwait(false)
            ?? throw new VaultReadException(reference, definition.Name, path, $"The vault connection '{definition.Name}' signs in with this service's suite certificate, and this service has not joined yet, so it holds none.", temporary: true, reached: false);
        return new OpenBaoClient(definition, NoSecrets, options, peer, certificate.Certificate, certificate.Issuing);
    }

    private static string Stamp(string yaml) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(yaml)))[..16];
}

/// <summary>One vault connection's client: reads a secret's fields by path.</summary>
internal interface IVaultClient : IDisposable
{
    /// <summary>The fields of the secret at <paramref name="path"/>, at <paramref name="version"/> when given (the newest otherwise).</summary>
    Task<IReadOnlyDictionary<string, string>> ReadAsync(string reference, string path, string? version, CancellationToken ct);

    /// <summary>Signs in as the connection says and asks the vault one question that needs the sign-in; throws <see cref="VaultReadException"/> when either fails.</summary>
    Task<string> TestAsync(CancellationToken ct);
}
