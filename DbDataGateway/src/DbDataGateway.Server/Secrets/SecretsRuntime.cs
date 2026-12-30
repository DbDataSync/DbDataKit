using System.Collections.Concurrent;
using System.Text;
using DbDataKit.Secrets;
using DbDataKit.Secrets.Store;
using DbDataKit.Secrets.Windows;
using DbDataGateway.Server.Configuration;
using Microsoft.Extensions.Options;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataGateway.Server.Secrets;

/// <summary>A secret reference in configuration cannot be used (unresolvable, unreadable). Names keys and references, never values.</summary>
public class SecretConfigurationException(string configKey, string message, Exception? inner = null) : InvalidOperationException(message, inner)
{
    public string ConfigKey { get; } = configKey;
}

/// <summary>A literal secret was found in configuration while <c>Gateway:RequireReferencedSecrets</c> is on.</summary>
public sealed class PlainSecretNotAllowedException(string configKey, string message) : SecretConfigurationException(configKey, message);

/// <summary>
/// Resolves secret references in configuration values at the point where the options snapshot is consumed, keeps the
/// process-wide <see cref="Redactor"/> informed of every resolved value, and reports literal secrets by config key
/// (once per key, never with the value). Nothing resolved is cached here; callers keep a value no longer than the
/// options snapshot it came from.
/// </summary>
public sealed class SecretsRuntime
{
    /// <summary>Entropy for DPAPI blobs written by <c>dbdatakit-gateway secret protect</c> (machine scope).</summary>
    public static readonly byte[] DpapiEntropy = Encoding.UTF8.GetBytes("DbDataGateway");

    private readonly Redactor _redactor;
    private readonly IOptionsMonitor<GatewayOptions> _options;
    private readonly ILogger _log;
    private readonly ISecretResolver _resolver;
    private readonly DbDataKit.Secrets.Vault.VaultProviderOptions? _vault;
    private readonly ConcurrentDictionary<string, byte> _warned = new(StringComparer.Ordinal);

    public SecretsRuntime(Redactor redactor, IOptionsMonitor<GatewayOptions> options, ILoggerFactory loggerFactory, GroupSecretStore? group = null, DbDataKit.Secrets.Vault.VaultProviderOptions? vault = null)
    {
        _redactor = redactor;
        _options = options;
        _log = loggerFactory.CreateLogger("DbDataGateway.Secrets");
        _vault = vault;
        var providers = CreateProviders(options.CurrentValue, vault: vault);
        // a group's clients' secrets (plan 20 O04b) are the group's: asked first for their names, and only for them
        if (group is not null) providers.Insert(0, group);
        _resolver = new SecretResolverChain(providers,
            new DelegateSecretAudit(line => _log.LogDebug("{Audit}", line)), redactor);
    }

    /// <summary>The providers in the order they answer: the store, inline DPAPI (Windows), the environment, the credentials directory, the vaults. The server and the <c>secret</c> command use the same list.</summary>
    public static List<ISecretProvider> CreateProviders(GatewayOptions options, EncryptedFileSecretStore? store = null, DbDataKit.Secrets.Vault.VaultProviderOptions? vault = null,
        DbDataKit.Secrets.Vault.IVaultConnections? handedOver = null)
    {
        // secret:<name> is the encrypted store's first; the environment and the credentials directory answer what it does not have
        var own = store ?? OpenStore(options);
        var providers = new List<ISecretProvider> { own };
        if (OperatingSystem.IsWindows()) providers.Add(new DpapiInlineProvider(DpapiEntropy));      // dpapi:<blob> inline, from `secret protect`
        providers.Add(new EnvSecretProvider());

        // systemd LoadCredential= and container secret mounts: secret:<name> resolves to a file in that directory.
        var credentials = Environment.GetEnvironmentVariable("CREDENTIALS_DIRECTORY");
        providers.Add(new FileSecretProvider(new FileSecretOptions { SecretsDirectory = string.IsNullOrWhiteSpace(credentials) ? null : credentials }));
        // vault:<connection>/<path>: the vault connections in vaults/ of the data directory, signed in to as the Gateway itself (no provider holds a vault's sign-in)
        var folder = new DbDataKit.Secrets.Vault.VaultConnectionFolder(DbDataKit.Secrets.Vault.VaultChains.FolderIn(Hosting.GatewayHost.ResolveDataDirectory(options)));
        DbDataKit.Secrets.Vault.IVaultConnections vaults = handedOver is null ? folder : new DbDataKit.Secrets.Vault.LayeredVaultConnections(folder, handedOver);
        return DbDataKit.Secrets.Vault.VaultChains.With(providers, vaults, DbDataKit.Secrets.Vault.VaultChains.LastReadIn(own, vault));
    }

    /// <summary>
    /// The encrypted secret store of this installation: <c>&lt;DataDirectory&gt;/secrets/secrets.yaml</c>, its key in <c>secrets/keys</c> (DPAPI on Windows, a 0600 file elsewhere, created on first use)
    /// or the key file the options or <c>DBDATAKIT_SECRETS_KEY_FILE</c> name. Refuses a key file that others can read.
    /// </summary>
    public static EncryptedFileSecretStore OpenStore(GatewayOptions options, Func<string, string?>? environment = null) =>
        OpenStore(options, Hosting.GatewayHost.ResolveDataDirectory(options), environment);

    /// <summary>The encrypted secret store in <paramref name="dataDirectory"/>, with the key the options name: the store of the certificate kept in that directory.</summary>
    public static EncryptedFileSecretStore OpenStore(GatewayOptions options, string dataDirectory, Func<string, string?>? environment = null)
    {
        IKeyProtector? protector = KeyProtectors.ForService(DpapiEntropy, environment);
        var keys = SecretKeys.Open(dataDirectory, new SecretKeyOptions { KeyFile = options.Secrets.KeyFile }, protector, environment);
        return new EncryptedFileSecretStore(SecretKeys.StoreDirectory(dataDirectory), keys);
    }

    /// <summary>Every secret reference the options hold, for <c>secret check</c>: whole connection strings, credential keys inside them, the TLS password, the JWT signing key and the identity home's Entra client secret.</summary>
    public static IReadOnlyList<SecretRef> ConfiguredReferences(GatewayOptions options)
    {
        var references = new List<SecretRef>();
        void Add(string? text) { if (SecretRef.TryParse(text, out var r)) references.Add(r); }
        foreach (var source in options.DataSources.Values)
        {
            if (ConnectionStringReferences.IsWholeReference(source.ConnectionString, out var whole)) references.Add(whole!);
            else references.AddRange(ConnectionStringReferences.Find(source.ConnectionString).Select(f => f.Reference));
        }
        Add(options.Tls.CertificatePassword);
        Add(options.Auth.Jwt.SigningKey);
        Add(options.Identity.Entra.ClientSecret);
        return references;
    }

    /// <summary>The configuration key of the identity home's Entra client secret, as messages name it.</summary>
    public const string EntraSecretKey = "Gateway:Identity:Entra:ClientSecret";

    /// <summary>The configuration key of the apps host's client secret at the identity home.</summary>
    public const string AppsHomeSecretKey = "Gateway:Apps:Home:ClientSecret";

    private bool Require => _options.CurrentValue.RequireReferencedSecrets;

    /// <summary>
    /// A chain like the Gateway's own that also reads <c>vault:</c> references through the vault connections <paramref name="handedOver"/> (after the files in <c>vaults/</c>): what the
    /// Gateway's alert channels, whose connections the console hands it, resolve with.
    /// </summary>
    public ISecretResolver ResolverWith(DbDataKit.Secrets.Vault.IVaultConnections handedOver) =>
        new SecretResolverChain(CreateProviders(_options.CurrentValue, vault: _vault, handedOver: handedOver), new DelegateSecretAudit(line => _log.LogDebug("{Audit}", line)), _redactor);

    /// <summary>
    /// Resolves a single-value secret (certificate password, signing key). A literal is returned as is after a one-time
    /// warning naming <paramref name="configKey"/>; with <c>RequireReferencedSecrets</c> it is refused instead.
    /// </summary>
    public string? ResolveSecret(string configKey, string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured)) return configured;
        if (SecretRef.TryParse(configured, out var reference)) return ResolveReference(configKey, reference);
        NotePlain(configKey, null);
        return configured;
    }

    /// <summary>
    /// Resolves references in a connection string: the whole string (<c>secret:...</c>) or the value of a credential key
    /// (<c>Password=env:DB_PASSWORD</c>). Literal credentials are reported through <see cref="NotePlain"/>.
    /// </summary>
    public string ResolveConnectionString(string configKey, string connectionString, string provider)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return connectionString;

        if (!ConnectionStringReferences.IsWholeReference(connectionString, out _))
        {
            foreach (var finding in CredentialKeyDetector.FindInConnectionString(connectionString))
            {
                if (finding.Kind != CredentialFindingKind.PasswordAuthenticationMode) NotePlain(configKey, finding.Key);
            }
        }

        ConnectionStringReferences.QuoteValue quote = provider.Equals(EngineNames.Odbc, StringComparison.OrdinalIgnoreCase) || provider.Equals(EngineNames.FlightSql, StringComparison.OrdinalIgnoreCase)   // both are written in braces
            ? ConnectionStringReferences.QuoteBraces
            : ConnectionStringReferences.QuoteDouble;
        try
        {
            string resolved = ConnectionStringReferences.ResolveAsync(connectionString, _resolver, quote).AsTask().GetAwaiter().GetResult();
            // A whole-string secret is registered as one value; also register the passwords inside it, so a driver message
            // that quotes only the password is scrubbed too.
            if (!ReferenceEquals(resolved, connectionString))
                foreach (var credential in ConnectionStringReferences.CredentialValues(resolved)) _redactor.Register(credential);
            return resolved;
        }
        catch (SecretNotFoundException ex)
        {
            throw Fail(Unresolvable(configKey, ex.Reference));
        }
        catch (Exception ex) when (IsReadFailure(ex))
        {
            throw Fail(Unreadable(configKey, ex));
        }
    }

    private string ResolveReference(string configKey, SecretRef reference)
    {
        try
        {
            using var value = _resolver.ResolveAsync(reference).AsTask().GetAwaiter().GetResult();
            return value.RevealString();
        }
        catch (DbDataKit.Secrets.Vault.VaultReadException ex)
        {
            // the vault's answer says why (not reached, refused, no such secret) and never holds a value
            throw Fail(new SecretConfigurationException(configKey, $"The secret reference {reference.ToAuditString()} in {configKey} could not be resolved: {ex.Message}", ex));
        }
        catch (SecretNotFoundException)
        {
            throw Fail(Unresolvable(configKey, reference.ToAuditString()));
        }
        catch (Exception ex) when (IsReadFailure(ex))
        {
            throw Fail(Unreadable(configKey, ex));
        }
    }

    private static bool IsReadFailure(Exception ex) =>
        ex is IOException or InvalidDataException or FormatException or System.Security.Cryptography.CryptographicException or UnauthorizedAccessException or SecretStoreException;

    private SecretConfigurationException Fail(SecretConfigurationException ex)
    {
        _log.LogError("{Message}", ex.Message);
        return ex;
    }

    private static SecretConfigurationException Unresolvable(string configKey, string reference) =>
        new(configKey, $"The secret reference {reference} in {configKey} could not be resolved.");

    private static SecretConfigurationException Unreadable(string configKey, Exception ex) =>
        // the store's messages name the secret and the key, never a value, and say what to do
        new(configKey, ex is SecretStoreException ? $"A secret reference in {configKey} could not be read: {ex.Message}" : $"A secret reference in {configKey} could not be read ({ex.GetType().Name}).");

    /// <summary>One-time warning (or, with RequireReferencedSecrets, an exception) for a literal secret at <paramref name="configKey"/>.</summary>
    private void NotePlain(string configKey, string? detail)
    {
        string where = detail is null ? configKey : $"{configKey} ({detail})";
        if (Require)
            throw Fail(new PlainSecretNotAllowedException(configKey,
                $"{where} holds a literal secret and Gateway:RequireReferencedSecrets is true; use a secret reference (secret:, env:, file: or dpapi:)."));
        if (_warned.TryAdd(where, 0))
            _log.LogWarning("Config key {Key} holds a literal secret; replace it with a secret reference (secret:, env:, file: or dpapi:). Set Gateway:RequireReferencedSecrets=true to refuse literal secrets.", where);
    }

    /// <summary>
    /// Startup check: resolves every secret the options mention (which also registers the values for redaction), warns about
    /// literals and, when <c>RequireReferencedSecrets</c> is on, fails with every offending key listed.
    /// </summary>
    public void ValidateStartup(GatewayOptions options)
    {
        var plain = new List<string>();
        void Check(Action resolve)
        {
            try { resolve(); }
            catch (PlainSecretNotAllowedException ex) { plain.Add(ex.Message); }
            catch (SecretConfigurationException) { /* already logged; requests fail until the reference resolves */ }
        }

        foreach (var (name, source) in options.DataSources)
        {
            string key = $"Gateway:DataSources:{name}:ConnectionString";
            Check(() => ResolveConnectionString(key, source.ConnectionString, source.Provider));
        }
        Check(() => ResolveSecret("Gateway:Tls:CertificatePassword", options.Tls.CertificatePassword));
        Check(() => ResolveSecret("Gateway:Auth:Jwt:SigningKey", options.Auth.Jwt.SigningKey));
        Check(() => ResolveSecret(EntraSecretKey, options.Identity.Entra.ClientSecret));
        Check(() => ResolveSecret(AppsHomeSecretKey, options.Apps.Home.ClientSecret));

        if (plain.Count > 0)
            throw new PlainSecretNotAllowedException("Gateway", "Literal secrets are not allowed (Gateway:RequireReferencedSecrets is true): " + string.Join(" ", plain));
    }

    /// <summary>Scrubs registered secrets, credential fragments and, optionally, one caller-supplied password.</summary>
    public string Redact(string? text, string? extraSecret = null)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        text = _redactor.Redact(text);
        if (!string.IsNullOrEmpty(extraSecret))
        {
            // Caller passwords are not registered process-wide (unbounded input); they only scrub this one text.
            var local = new Redactor();
            local.Register(extraSecret);
            text = local.Redact(text);
        }
        return text;
    }
}
