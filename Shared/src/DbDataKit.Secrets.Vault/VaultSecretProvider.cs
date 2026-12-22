using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using DbDataKit.Config.Yaml;
using DbDataKit.Connections;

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

    /// <summary>The member's suite certificate and its check of a vault node's certificate; null where this member holds none (it then reaches no <c>openbao</c> or <c>hashicorp-vault</c> connection).</summary>
    public VaultMemberTrust? Member { get; init; }

    /// <summary>The tokens the suite issues for this member, which a vault that federates with the suite's issuer takes as the member's sign-in (<c>workload_identity</c>); null where this member has none.</summary>
    public IWorkloadIdentity? WorkloadIdentity { get; init; }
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
/// The provider of <c>vault:&lt;connection&gt;/&lt;path&gt;[#&lt;field&gt;]</c> references: it finds the vault connection by name, signs in to it as the member (its suite
/// certificate, or in Azure its managed identity or the suite's token: no secret is kept for the sign-in), reads the secret (at the version the reference pins) and keeps what it read in memory for the connection's
/// <c>vault.cache</c> time. Nothing is written to disk. One client per connection speaks OpenBao's API (OpenBao and HashiCorp Vault) or Azure Key Vault's.
/// Design: docs/vaults.md
/// </summary>
public sealed class VaultSecretProvider(IVaultConnections connections, VaultProviderOptions? options = null) : ISecretProvider, IDisposable
{
    private readonly VaultProviderOptions _options = options ?? new();
    private readonly ConcurrentDictionary<string, (string Stamp, IVaultClient Client)> _clients = new(StringComparer.Ordinal);
    private readonly IVaultCache _cache = options?.Cache ?? new MemoryVaultCache();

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
        if (connections.Find(target.Connection) is not { } found)
            throw new VaultReadException(text, target.Connection, target.Path, $"This member has no vault connection '{target.Connection}'.", temporary: false);
        ConnectionDefinition definition;
        try { definition = VaultConnectionReader.Read(target.Connection, found); }
        catch (InvalidDataException e) { throw new VaultReadException(text, target.Connection, target.Path, e.Message, temporary: false, e); }

        var stamp = Stamp(found.Yaml);
        var client = Client(target.Connection, stamp, definition);
        var cacheKey = new VaultCacheKey(target.Connection, stamp, target.Version is null ? target.Path : $"{target.Path}@{target.Version}");
        var cacheFor = CacheTime(definition);
        IReadOnlyDictionary<string, string>? fields = cacheFor > TimeSpan.Zero ? await _cache.FreshAsync(cacheKey, _options.Time.GetUtcNow(), ct).ConfigureAwait(false) : null;
        if (fields is null)
        {
            Interlocked.Increment(ref _reads);
            try
            {
                fields = await client.ReadAsync(text, target.Path, target.Version, ct).ConfigureAwait(false);
                await _cache.PutAsync(cacheKey, fields, _options.Time.GetUtcNow(), cacheFor, ct).ConfigureAwait(false);
            }
            // a vault that does not answer: what the cache keeps for that case, if it keeps anything; otherwise the failure, naming the connection and the path
            catch (VaultReadException e) when (e.IsTemporary)
            {
                fields = await _cache.FallbackAsync(cacheKey, _options.Time.GetUtcNow(), ct).ConfigureAwait(false);
                if (fields is null) throw;
            }
        }

        if (target.Field is { } field)
            return fields.TryGetValue(field, out var value) ? SecretValue.From(value)
                : throw new VaultReadException(text, target.Connection, target.Path, $"The secret '{target.Path}' in the vault connection '{target.Connection}' has no field '{field}' (its fields: {string.Join(", ", fields.Keys.Order(StringComparer.Ordinal))}).", temporary: false);
        if (fields.Count == 1) return SecretValue.From(fields.Values.First());
        throw new VaultReadException(text, target.Connection, target.Path, $"The secret '{target.Path}' in the vault connection '{target.Connection}' has {fields.Count} fields ({string.Join(", ", fields.Keys.Order(StringComparer.Ordinal))}): name one after '#'.", temporary: false);
    }

    /// <summary>
    /// A member's check of its link to a vault: it signs in as itself and asks the vault one question that needs the sign-in (OpenBao: the token's own lookup; Azure Key
    /// Vault: a list of one secret). The answer says in words whether the vault was reached and accepted the sign-in; it never holds a secret.
    /// </summary>
    public static async Task<VaultTestResult> TestAsync(ConnectionDefinition definition, VaultProviderOptions? options = null, CancellationToken ct = default)
    {
        options ??= new();
        var started = options.Time.GetTimestamp();
        try
        {
            using var client = Make(definition, "(test)", "auth", options);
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
        foreach (var (_, (_, client)) in _clients) client.Dispose();
        _clients.Clear();
    }

    /// <summary>How long a value read through <paramref name="definition"/> is kept in memory: its <c>vault.cache</c> (five minutes when left out), zero for <c>off</c>.</summary>
    public static TimeSpan CacheTime(ConnectionDefinition definition)
    {
        var text = definition.Vault?.Cache ?? "5m";
        if (text == "off") return TimeSpan.Zero;
        return CacheSection.TryParseTtl(text, out var ttl, out _) ? ttl : CacheSection.DefaultTtl;
    }

    private IVaultClient Client(string name, string stamp, ConnectionDefinition definition)
    {
        if (_clients.TryGetValue(name, out var existing) && existing.Stamp == stamp) return existing.Client;
        var made = Make(definition, $"vault:{name}", "", _options);
        var entry = _clients.AddOrUpdate(name, (stamp, made), (_, old) =>
        {
            if (old.Stamp == stamp) { made.Dispose(); return old; }
            old.Client.Dispose();
            return (stamp, made);
        });
        return entry.Client;
    }

    private static readonly ISecretResolver NoSecrets = new SecretResolverChain([]);

    /// <summary>The client of a connection's kind; a member with no suite certificate reaches no OpenBao or HashiCorp Vault connection, and says so.</summary>
    private static IVaultClient Make(ConnectionDefinition definition, string reference, string path, VaultProviderOptions options)
    {
        if (!ConnectionKinds.SpeaksOpenBao(definition.KindName)) return new AzureKeyVaultClient(definition, NoSecrets, options);
        var member = options.Member
            ?? throw new VaultReadException(reference, definition.Name, path, $"The vault connection '{definition.Name}' signs in with this member's suite certificate, and this member holds none.", temporary: false);
        return new OpenBaoClient(definition, NoSecrets, options, member);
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
