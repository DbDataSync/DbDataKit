using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using DbDataKit.Connections;
using DbDataKit.Connections.Api;
using DbDataKit.OdbcProxy;
using DbDataKit.Secrets;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataOdbcProxy;

/// <summary>A source as the proxy keeps it: its name, its file's version, its connection string (secret references, never a value) and each login it names with whether the proxy holds it.</summary>
public sealed record ProxySourceView(string Name, string Version, string? ConnectionString, IReadOnlyList<ProxySourceLogin> Logins, IReadOnlyList<string> Problems)
{
    public bool Valid => Problems.Count == 0;
}

/// <summary>One login a source's connection string names: the reference and whether the proxy's store holds it.</summary>
public sealed record ProxySourceLogin(string Reference, bool Held);

/// <summary>What a console sends to make or change a source.</summary>
/// <param name="ConnectionString">The ODBC connection string; every credential key holds a reference into the proxy's store for this source.</param>
/// <param name="Version">The version the change is made over (the file read before); null makes a new source.</param>
/// <param name="Logins">Values to keep in the proxy's store, by the reference the connection string names; a reference left out keeps what the store holds.</param>
public sealed record ProxySourceWrite(string? ConnectionString, string? Version, IReadOnlyDictionary<string, string>? Logins);

/// <summary>Why a write was not made: the HTTP status and a sentence that names what to change.</summary>
public sealed class ProxySourceRefusedException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>
/// The sources the proxy serves, as a console published them: one <c>connection/2</c> file each under <c>sources/</c> of the data folder (engine
/// <c>odbc</c>, <c>access: readonly</c>), with the logins in the proxy's own secret store. A source's file is read on each call, so a change applies
/// to the next read without a restart, and the proxy serves its sources after a restart without asking the console.
/// <para>
/// A login is never in a file: each credential key of the connection string holds a reference into the store under the source's own names
/// (<see cref="LoginPrefix"/>), and the value comes with the console's call and goes only into the store. A literal password, a reference to another
/// source's login and a reference to anything outside the store are refused naming the key.
/// </para>
/// Design: docs/odbc-proxy.md#its-sources
/// </summary>
public sealed partial class ProxySources(string directory, ProxySecretStore secrets, Func<ConnectionDefinition, IDbProvider?>? providerFor = null) : IOdbcProxySources
{
    /// <summary>
    /// The proxy's copy of its configuration folder in the console's configuration repository: the folder <c>sources/</c> and the file <c>proxy.yaml</c> (the proxy's
    /// <c>logs:</c> section, <see cref="DbDataKit.Web.Trust.ProxyConfig"/>), which the console keeps in <c>servers/&lt;instance id&gt;/</c> of its repository with their
    /// history and sends back after each change. A change made through the management API is recorded in it with the person who made it, so the console commits it
    /// in that person's name.
    /// </summary>
    public DbDataKit.Config.Git.LocalConfigCopy Copy { get; } = new(directory, [FolderName + "/", DbDataKit.Web.Trust.ProxyConfig.FileName]);

    /// <summary>
    /// Why the proxy cannot run from these files of its copy, or null: <c>proxy.yaml</c> is a file of <see cref="DbDataKit.Web.Trust.ProxyConfig"/>'s format, and every other
    /// file is <c>sources/&lt;name&gt;.yaml</c>, loads as a read-only database connection of engine <c>odbc</c> named for its file, and its credential keys hold references into
    /// the proxy's store under its own name, never a value.
    /// </summary>
    public static string? Check(IReadOnlyDictionary<string, string> files)
    {
        var problems = new List<string>();
        foreach (var (path, text) in files.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            if (path == DbDataKit.Web.Trust.ProxyConfig.FileName)
            {
                if (DbDataKit.Web.Trust.ProxyConfig.Check(text, path) is { } settings) problems.Add(settings);
                continue;
            }
            var name = path.StartsWith(FolderName + "/", StringComparison.Ordinal) && path.EndsWith(".yaml", StringComparison.Ordinal) ? path[(FolderName.Length + 1)..^5] : null;
            if (!IsName(name)) { problems.Add($"{path}: a source is a file sources/<name>.yaml, its name a letter, then letters, digits, '.', '_' or '-'."); continue; }
            var loaded = ConnectionDefinitionLoader.LoadDatabaseConnection(text, path);
            if (!loaded.Ok || loaded.Definition is not { } definition)
            {
                problems.Add($"{path}: " + string.Join(" ", loaded.Diagnostics.Where(d => d.Severity == DbDataKit.Config.Yaml.ConfigSeverity.Error).Select(d => d.Line > 0 ? $"line {d.Line}: {d.Message}" : d.Message)));
                continue;
            }
            if (definition.Name != name) { problems.Add($"{path}: the source is named '{definition.Name}'; it is named for its file, '{name}'."); continue; }
            if (!string.Equals(definition.Engine, EngineNames.Odbc, StringComparison.OrdinalIgnoreCase) && !string.Equals(definition.Engine, DbDataKit.Semantic.Ssas.SsasSource.Engine, StringComparison.OrdinalIgnoreCase))
            { problems.Add($"{path}: a source of the proxy has the engine {EngineNames.Odbc} (an ODBC data source) or {DbDataKit.Semantic.Ssas.SsasSource.Engine} (an Analysis Services database)."); continue; }
            if (definition.Access != AccessMode.Readonly) { problems.Add($"{path}: a source of the proxy is read-only (access: readonly)."); continue; }
            try { References(name!, definition.ConnectionString ?? ""); }
            catch (ProxySourceRefusedException ex) { problems.Add($"{path}: {ex.Message}"); }
        }
        return problems.Count == 0 ? null : "The proxy cannot run from these files: " + string.Join("; ", problems);
    }

    /// <summary>The folder of the data folder that holds the sources' files.</summary>
    public const string FolderName = "sources";

    /// <summary>The product and kind of a source's login in the proxy's store: <c>dbdatakit:proxy:source:&lt;source&gt;[:&lt;part&gt;]</c>.</summary>
    public const string LoginProduct = "proxy";

    public const string LoginKind = "source";

    private readonly object _gate = new();

    public string Folder => Path.Combine(directory, FolderName);

    private string FileOf(string name) => Path.Combine(Folder, name + ".yaml");

    /// <summary>The names every login of <paramref name="source"/> starts with in the store.</summary>
    public static string LoginPrefix(string source) => $"{SecretName.Root}:{LoginProduct}:{LoginKind}:{source}";

    /// <summary>The reference a connection string writes for the login of <paramref name="source"/>: <c>secret:dbdatakit:proxy:source:sales</c>.</summary>
    public static string LoginReference(string source) => "secret:" + LoginPrefix(source);

    /// <summary>A source's name: a letter, then letters, digits, <c>.</c>, <c>_</c> or <c>-</c>, at most 64.</summary>
    public static bool IsName(string? name) => name is not null && NamePattern().IsMatch(name);

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9._-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();

    /// <summary>The version of a source's file: the SHA-256 of its text, which a change names.</summary>
    public static string VersionOf(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    /// <summary>Every source, by name.</summary>
    public async Task<IReadOnlyList<ProxySourceView>> ListAsync(CancellationToken ct)
    {
        if (!Directory.Exists(Folder)) return [];
        var views = new List<ProxySourceView>();
        foreach (var file in Directory.EnumerateFiles(Folder, "*.yaml").OrderBy(f => f, StringComparer.Ordinal))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (IsName(name)) views.Add(await ViewAsync(name, ReadText(file), ct).ConfigureAwait(false));
        }
        return views;
    }

    /// <summary>One source, or null when the proxy has none of that name.</summary>
    public async Task<ProxySourceView?> GetAsync(string name, CancellationToken ct) =>
        IsName(name) && File.Exists(FileOf(name)) ? await ViewAsync(name, ReadText(FileOf(name)), ct).ConfigureAwait(false) : null;

    /// <summary>
    /// Makes or changes a source: checks the connection string and its references, keeps the logins it was given in the store, then writes the file.
    /// A new source needs no version; a change names the version it was read at, and a change over another version is refused.
    /// </summary>
    /// <exception cref="ProxySourceRefusedException">The write was refused; nothing was written.</exception>
    public async Task<ProxySourceView> WriteAsync(string name, ProxySourceWrite write, CancellationToken ct, DbDataKit.Config.Git.GitAuthor? author = null)
    {
        if (!IsName(name)) throw new ProxySourceRefusedException(400, "A source's name is a letter, then letters, digits, '.', '_' or '-' (at most 64).");
        if (string.IsNullOrWhiteSpace(write.ConnectionString)) throw new ProxySourceRefusedException(400, "A source needs its ODBC connection string.");
        // the logins first: the proxy's own words say where a login goes, before the loader's
        var references = References(name, write.ConnectionString);
        var text = FileText(name, write.ConnectionString);
        var loaded = ConnectionDefinitionLoader.LoadDatabaseConnection(text, $"{FolderName}/{name}.yaml");
        if (!loaded.Ok || loaded.Definition is null)
            throw new ProxySourceRefusedException(400, "The source does not load: " + string.Join(" ", loaded.Diagnostics.Where(d => d.Severity == DbDataKit.Config.Yaml.ConfigSeverity.Error).Select(d => d.Message)));
        foreach (var given in (write.Logins ?? new Dictionary<string, string>()).Keys)
            if (!references.Contains(given, StringComparer.Ordinal))
                throw new ProxySourceRefusedException(400, $"A login was given for '{given}', which the connection string does not name; write it as a credential key's value, such as PWD={LoginReference(name)}.");

        lock (_gate)
        {
            var current = File.Exists(FileOf(name)) ? ReadText(FileOf(name)) : null;
            if (current is null && write.Version is not null) throw new ProxySourceRefusedException(409, $"The source '{name}' is gone; read the list again.");
            if (current is not null && write.Version is null) throw new ProxySourceRefusedException(409, $"The proxy has a source '{name}' already; change it from its own row.");
            if (current is not null && VersionOf(current) != write.Version) throw new ProxySourceRefusedException(409, $"The source '{name}' was changed since it was read; read it again and make the change over that.");
        }

        var store = secrets.Open();
        foreach (var (reference, value) in write.Logins ?? new Dictionary<string, string>())
        {
            if (string.IsNullOrEmpty(value)) continue;
            using var secret = SecretValue.From(value);
            await store.SetAsync(SecretName.Parse(SecretRef.Parse(reference).Target), secret, ct).ConfigureAwait(false);
        }
        var view = await ViewAsync(name, text, ct).ConfigureAwait(false);
        lock (_gate)
        {
            Directory.CreateDirectory(Folder);
            var temporary = FileOf(name) + ".tmp";
            File.WriteAllText(temporary, text);
            File.Move(temporary, FileOf(name), overwrite: true);
        }
        if (author is not null) Copy.CommitChanges([FileOf(name)], $"Publish the source '{name}'", author);
        // a login the new connection string no longer names leaves the store with it
        await ForgetLoginsAsync(name, keep: references, ct).ConfigureAwait(false);
        return view;
    }

    /// <summary>Removes a source and every login of it; false when the proxy has none of that name.</summary>
    public async Task<bool> DeleteAsync(string name, CancellationToken ct, DbDataKit.Config.Git.GitAuthor? author = null)
    {
        if (!IsName(name)) return false;
        lock (_gate)
        {
            if (!File.Exists(FileOf(name))) return false;
            File.Delete(FileOf(name));
        }
        if (author is not null) Copy.CommitChanges([FileOf(name)], $"Remove the source '{name}'", author);
        await ForgetLoginsAsync(name, keep: [], ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// The source to read, with its login resolved from the store: the connection string with each reference replaced by its value, as the login's
    /// whole connection string, so the file's text never holds it.
    /// </summary>
    /// <exception cref="ConnectionApiException">The file does not load, or a login it names is not in the store (<see cref="ConnectionApiFailureKind.Login"/>).</exception>
    public OdbcProxySource? Find(string name)
    {
        if (!IsName(name) || !File.Exists(FileOf(name))) return null;
        var loaded = ConnectionDefinitionLoader.LoadDatabaseConnection(ReadText(FileOf(name)), FileOf(name));
        if (!loaded.Ok || loaded.Definition is not { } definition)
            throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Other, "source-invalid"),
                $"The source '{name}' does not load: " + string.Join(" ", loaded.Diagnostics.Select(d => d.Message)));
        string resolved;
        try
        {
            resolved = ConnectionStringReferences.ResolveAsync(definition.ConnectionString ?? "", new StoreResolver(secrets)).AsTask().GetAwaiter().GetResult();
        }
        catch (SecretNotFoundException ex)
        {
            throw new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Login, "login-missing"),
                $"The proxy holds no login '{ex.Reference}' for the source '{name}'; set it again from the console.", ex);
        }
        var login = new ResolvedLogin(LoginRole.Default, AuthMode.Sql, $"proxy:{LoginKind}:{name}") { ConnectionString = SecretValue.From(resolved) };
        return new OdbcProxySource(name, new ConnectionContext { Definition = definition, Login = login, Role = LoginRole.Read }, providerFor?.Invoke(definition));
    }

    /// <summary>The source's file as the proxy writes it: a <c>connection/2</c> database connection of engine <c>odbc</c>, read-only.</summary>
    public static string FileText(string name, string connectionString) =>
        $"# A source of the ODBC proxy, published by its console. Its logins are in the proxy's secret store.\nschema: connection/2\nname: {name}\nengine: {EngineNames.Odbc}\naccess: readonly\nconnection_string: '{connectionString.Replace("'", "''", StringComparison.Ordinal)}'\n";

    /// <summary>
    /// The references the connection string's credential keys hold, each checked: a literal value is refused, and so is a reference that is not into
    /// the proxy's store under this source's names.
    /// </summary>
    /// <exception cref="ProxySourceRefusedException">A credential key holds a literal value or another reference.</exception>
    public static IReadOnlyList<string> References(string name, string connectionString)
    {
        if (ConnectionStringReferences.IsWholeReference(connectionString, out _))
            throw new ProxySourceRefusedException(400, "The connection string is written out, with a reference in each credential key; a reference for the whole string is not taken.");
        if (ConnectionStringReferences.CredentialValues(connectionString).Count > 0)
            throw new ProxySourceRefusedException(400, $"A credential key of the connection string holds a value; the proxy keeps logins in its secret store, so write PWD={LoginReference(name)} and give the password beside it.");
        var prefix = LoginPrefix(name);
        var found = new List<string>();
        foreach (var each in ConnectionStringReferences.Find(connectionString))
        {
            var target = each.Reference.Kind == SecretRefKind.Secret ? each.Reference.Target : null;
            if (target is null || !(target == prefix || target.StartsWith(prefix + ":", StringComparison.Ordinal)) || !SecretName.TryParse(target, out _))
                throw new ProxySourceRefusedException(400, $"The key '{each.Key}' names {each.Reference.ToAuditString()}; a source reads its logins from the proxy's store under its own name, such as {LoginReference(name)} (or {LoginReference(name)}:<part>).");
            found.Add(each.Reference.ToString());
        }
        return found;
    }

    private async Task<ProxySourceView> ViewAsync(string name, string text, CancellationToken ct)
    {
        var loaded = ConnectionDefinitionLoader.LoadDatabaseConnection(text, $"{FolderName}/{name}.yaml");
        var problems = loaded.Diagnostics.Where(d => d.Severity == DbDataKit.Config.Yaml.ConfigSeverity.Error).Select(d => d.Message).ToList();
        var logins = new List<ProxySourceLogin>();
        var connectionString = loaded.Definition?.ConnectionString;
        if (connectionString is not null)
        {
            var store = secrets.Open();
            foreach (var each in ConnectionStringReferences.Find(connectionString))
            {
                var held = each.Reference.Kind == SecretRefKind.Secret && SecretName.TryParse(each.Reference.Target, out var secretName) && await store.ExistsAsync(secretName, ct).ConfigureAwait(false);
                logins.Add(new ProxySourceLogin(each.Reference.ToString(), held));
                if (!held) problems.Add($"The proxy holds no login '{each.Reference}'.");
            }
        }
        return new ProxySourceView(name, VersionOf(text), connectionString is null ? null : ConnectionStringReferences.Mask(connectionString), logins, problems);
    }

    /// <summary>Removes from the store the logins of every source that has no file any more: after the console's configuration folder removed a source.</summary>
    public async Task ForgetLoginsOfRemovedSourcesAsync(CancellationToken ct)
    {
        var store = secrets.Open();
        var root = $"{SecretName.Root}:{LoginProduct}:{LoginKind}:";
        var gone = new HashSet<string>(StringComparer.Ordinal);
        await foreach (var each in store.ListAsync(root, ct).ConfigureAwait(false))
        {
            var source = each.ToString()[root.Length..].Split(':')[0];
            if (IsName(source) && !File.Exists(FileOf(source))) gone.Add(source);
        }
        foreach (var source in gone) await ForgetLoginsAsync(source, keep: [], ct).ConfigureAwait(false);
    }

    private async Task ForgetLoginsAsync(string name, IReadOnlyList<string> keep, CancellationToken ct)
    {
        var store = secrets.Open();
        var prefix = LoginPrefix(name);
        var held = new List<SecretName>();
        await foreach (var each in store.ListAsync(prefix, ct).ConfigureAwait(false))
        {
            var text = each.ToString();
            if ((text == prefix || text.StartsWith(prefix + ":", StringComparison.Ordinal)) && !keep.Contains("secret:" + text, StringComparer.Ordinal)) held.Add(each);
        }
        foreach (var each in held) await store.DeleteAsync(each, ct).ConfigureAwait(false);
    }

    /// <summary>A file a reader opens while a write may move a new one over it.</summary>
    private static string ReadText(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>Resolves from the proxy's own store; each value it gives is registered with the process's redactor.</summary>
    private sealed class StoreResolver(ProxySecretStore secrets) : ISecretResolver
    {
        public async ValueTask<SecretValue> ResolveAsync(SecretRef reference, CancellationToken ct = default)
        {
            var value = await secrets.Open().TryResolveAsync(reference, ct).ConfigureAwait(false) ?? throw new SecretNotFoundException(reference.ToString());
            Redactor.Process.Register(value);
            return value;
        }
    }
}
