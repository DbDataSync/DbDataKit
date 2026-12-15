using System.Text;

namespace DbDataKit.Secrets;

/// <summary>Maps a <c>secret:</c> target to an environment variable name, or null when not applicable.</summary>
public delegate string? EnvMapping(string secretTarget);

/// <summary>
/// <c>env:NAME</c> always; <c>secret:&lt;name&gt;</c> via an optional mapping (default
/// <c>DBDATAKIT_SECRET_&lt;NAME&gt;</c> with every non-alphanumeric character replaced by '_', upper-cased).
/// </summary>
public sealed class EnvSecretProvider(Func<string, string?>? env = null, string? secretPrefix = "DBDATAKIT_SECRET_", EnvMapping? mapping = null)
    : ISecretProvider
{
    private readonly Func<string, string?> _env = env ?? Environment.GetEnvironmentVariable;
    private readonly EnvMapping? _mapping = mapping ?? (secretPrefix is null ? null : t => secretPrefix + EnvNames.Sanitize(t));

    /// <summary>The variable a <c>secret:&lt;target&gt;</c> reference reads with the default mapping, for docs and tooling.</summary>
    public static string VariableNameFor(string secretTarget, string prefix = "DBDATAKIT_SECRET_") => prefix + EnvNames.Sanitize(secretTarget);

    public string Name => "env";

    public bool CanHandle(SecretRef r) => r.Kind == SecretRefKind.Env || (r.Kind == SecretRefKind.Secret && _mapping is not null);

    public ValueTask<SecretValue?> TryResolveAsync(SecretRef r, CancellationToken ct = default)
    {
        var variable = r.Kind == SecretRefKind.Env ? r.Target : _mapping?.Invoke(r.Target);
        var value = variable is null ? null : _env(variable);
        return ValueTask.FromResult(string.IsNullOrEmpty(value) ? null : SecretValue.From(value));
    }
}

internal static class EnvNames
{
    public static string Sanitize(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text) sb.Append(char.IsAsciiLetterOrDigit(c) ? char.ToUpperInvariant(c) : '_');
        return sb.ToString();
    }
}

public sealed class FileSecretOptions
{
    /// <summary>Files larger than this are refused (not read). Default 64 KiB.</summary>
    public long MaxBytes { get; set; } = 64 * 1024;

    /// <summary>
    /// When set, <c>secret:&lt;name&gt;</c> resolves to a file in this directory (e.g. <c>$CREDENTIALS_DIRECTORY</c>
    /// for systemd, <c>/run/secrets</c> for Docker); the name's ':' characters become '_'.
    /// </summary>
    public string? SecretsDirectory { get; set; }
}

/// <summary><c>file:&lt;path&gt;</c>: the file's contents, trimmed. Missing file yields null; oversized file throws.</summary>
public sealed class FileSecretProvider(FileSecretOptions? options = null) : ISecretProvider
{
    private readonly FileSecretOptions _options = options ?? new();

    public string Name => "file";

    public bool CanHandle(SecretRef r) =>
        r.Kind == SecretRefKind.File || (r.Kind == SecretRefKind.Secret && _options.SecretsDirectory is not null);

    public async ValueTask<SecretValue?> TryResolveAsync(SecretRef r, CancellationToken ct = default)
    {
        string path;
        if (r.Kind == SecretRefKind.File) path = r.Target;
        else
        {
            var file = r.Target.Replace(':', '_');
            if (file.IndexOfAny(['/', '\\']) >= 0 || file.Contains("..", StringComparison.Ordinal)) return null;
            path = Path.Combine(_options.SecretsDirectory!, file);
        }

        var info = new FileInfo(path);
        if (!info.Exists) return null;
        if (info.Length > _options.MaxBytes)
            throw new InvalidDataException($"Secret file '{path}' is {info.Length} bytes; the limit is {_options.MaxBytes}.");
        var text = (await File.ReadAllTextAsync(path, ct).ConfigureAwait(false)).Trim();
        return text.Length == 0 ? null : SecretValue.From(text);
    }
}

/// <summary>
/// A provider made on first use: <paramref name="open"/> runs the first time a <c>secret:</c> reference is asked about, never for an <c>env:</c> one. A
/// command that reads a service's state with a password in the environment then never opens the service's store, which another account may own (root
/// reading a service's files on Linux, where the key ring refuses a key file another user owns).
/// </summary>
public sealed class LazySecretProvider(string name, Func<ISecretProvider> open) : ISecretProvider
{
    private readonly Lazy<ISecretProvider> _provider = new(open, LazyThreadSafetyMode.ExecutionAndPublication);

    public string Name => name;

    public bool CanHandle(SecretRef reference) => reference.Kind == SecretRefKind.Secret && _provider.Value.CanHandle(reference);

    public ValueTask<SecretValue?> TryResolveAsync(SecretRef reference, CancellationToken ct = default) => _provider.Value.TryResolveAsync(reference, ct);
}
