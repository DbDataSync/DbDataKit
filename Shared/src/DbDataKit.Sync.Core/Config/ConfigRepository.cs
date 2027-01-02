using DbDataKit.Quality;
using DbDataKit.Config.Git;
using DbDataKit.Scripting.Abstractions;
using DbDataKit.Sync.Core.Secrets;

namespace DbDataKit.Sync.Core.Config;

/// <summary>
/// The single read/write path for replication config: validates, serializes to YAML, writes to disk
/// under <c>configRoot</c>, auto-commits via <see cref="GitCommitService"/>, and — for
/// connections — resolves credentials through <see cref="SecretStore"/> so a plaintext password is
/// never the thing that gets serialized.
/// </summary>
public sealed class ConfigRepository
{
    private readonly string _configRoot;
    private readonly GitCommitService? _git;
    private readonly SecretStore _secrets;
    private readonly IReadOnlyDictionary<string, ConnectionConfig>? _bound;

    public ConfigRepository(string configRoot, GitCommitService git, SecretStore secrets)
    {
        _configRoot = configRoot;
        _git = git;
        _secrets = secrets;

        Directory.CreateDirectory(ConfigPaths.ConnectionsDir(_configRoot));
        Directory.CreateDirectory(ConfigPaths.ReplicationsDir(_configRoot));
    }

    /// <summary>
    /// A repository that is only read (plan 28c ED8): the definition view of a published package, which is read-only. It has no git service and creates no directory; a commit throws
    /// <see cref="InvalidOperationException"/> naming the root (a save fails before it on a view that is really read-only), and a directory the definition does not have lists as empty.
    /// </summary>
    public static ConfigRepository ReadOnly(string configRoot, SecretStore secrets) => new(configRoot, secrets, null);

    /// <summary>
    /// <see cref="ReadOnly(string, SecretStore)"/> with the connections of <paramref name="bound"/> as a Runner's channel binds them: each loads as given (a copy), with the bound connection's
    /// address, login, timeouts and properties and its shared definition (<see cref="ConnectionConfig.Bound"/>), and a replication's endpoints and a mapping's sides on it follow the bound
    /// database (<see cref="FollowsBinding"/>). A connection not named keeps its file. The files are not changed.
    /// Design: DbDataRunner/README.md#how-a-sync-sets-tasks-open-their-connections
    /// </summary>
    public static ConfigRepository ReadOnly(string configRoot, SecretStore secrets, IReadOnlyDictionary<string, ConnectionConfig> bound) => new(configRoot, secrets, bound);

    private ConfigRepository(string configRoot, SecretStore secrets, IReadOnlyDictionary<string, ConnectionConfig>? bound)
    {
        _configRoot = configRoot;
        _secrets = secrets;
        _bound = bound;
    }

    private GitCommitService Git => _git ?? throw new InvalidOperationException($"The configuration at '{_configRoot}' is read-only (a published definition is immutable); change it where it is authored and publish it again.");

    // ---- Connections ----

    public ConnectionConfig SaveConnection(ConnectionInput input, GitAuthor author)
    {
        ConfigValidation.ValidateName(input.Name, nameof(input.Name));
        SyncConnectionFile.ValidateName(input.Name);
        // Before anything with a side effect. This used to sit after the credential block, which meant
        // a save rejected for having a password in its connection string had already written that
        // password to the secret store on the way to being rejected.
        if (input.OdbcProxy is null) ConfigValidation.ValidateAddressing(input.Host, input.ConnectionString, input.Name);
        else ValidateOdbcProxy(input);

        string? secretRef = null;
        if (input.AuthMode == AuthMode.SqlAuth)
        {
            if (string.IsNullOrEmpty(input.UserId))
                throw new ConfigValidationException("UserId is required when AuthMode is SqlAuth.");

            secretRef = SecretRefs.ForConnection(input.Name);
            if (input.Password is not null)
            {
                _secrets.Store(secretRef, input.Password);
            }
            else if (!_secrets.TryResolve(secretRef, out _))
            {
                // Names the exact ref and the env var SecretStore would have fallen back to, not just
                // the connection name, since this is often the first place an operator
                // learns anything is missing at all.
                throw new ConfigValidationException(
                    $"No password was provided and no existing credential is stored for connection " +
                    $"'{input.Name}' (secret ref '{secretRef}', environment variable '{_secrets.EnvName(secretRef)}').");
            }
        }

        // The second login (plan 28c, E20): a name of its own in the store, `...:<name>:run`. It is stored or checked before anything is written, like the first.
        string? runSecretRef = null, runUserId = null;
        if (input.RunLogin is { } runLogin)
        {
            if (input.AuthMode != AuthMode.SqlAuth)
                throw new ConfigValidationException("A second (run) login is a user and a password, so it needs AuthMode SqlAuth.");
            runSecretRef = SecretRefs.ForConnectionRun(input.Name);
            runUserId = string.IsNullOrWhiteSpace(runLogin.UserId) ? null : runLogin.UserId;
            if (runLogin.Password is not null)
                _secrets.Store(runSecretRef, runLogin.Password);
            else if (!_secrets.TryResolve(runSecretRef, out _))
                throw new ConfigValidationException(
                    $"No password was provided for the run login and none is stored for connection '{input.Name}' " +
                    $"(secret ref '{runSecretRef}', environment variable '{_secrets.EnvName(runSecretRef)}').");
        }
        else if (File.Exists(ConfigPaths.ConnectionFile(_configRoot, input.Name)))
        {
            // the run login was taken away: its stored password goes with it
            var before = SyncConnectionFile.TryReadRunCredentialRef(ReadAllTextAllowingConcurrentReplace(ConfigPaths.ConnectionFile(_configRoot, input.Name)));
            if (before is not null) _secrets.Delete(before);
        }

        var config = new ConnectionConfig
        {
            Name = input.Name,
            DriverType = input.DriverType,
            Host = input.Host,
            ConnectionString = input.ConnectionString,
            OdbcProxy = input.OdbcProxy,
            Port = input.Port,
            Database = input.Database,
            AuthMode = input.AuthMode,
            UserId = input.UserId,
            CredentialSecretRef = secretRef,
            RunUserId = runUserId,
            RunCredentialSecretRef = runSecretRef,
            ConnectTimeoutSeconds = input.ConnectTimeoutSeconds,
            CommandTimeoutSeconds = input.CommandTimeoutSeconds,
            SegmentOrder = input.SegmentOrder,
            Properties = input.Properties,
            Scripts = input.Scripts,
            Hooks = input.Hooks,
            TestQuery = input.TestQuery,
        };

        ValidateHooks(config.Hooks);

        var path = ConfigPaths.ConnectionFile(_configRoot, input.Name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        WriteAtomically(path, SyncConnectionFile.Write(config));
        Git.CommitChanges([path], $"Save connection '{input.Name}'", author);

        return config;
    }

    public ConnectionConfig LoadConnection(string name)
    {
        var definition = LoadDefinedConnection(name);
        return _bound is not null && _bound.TryGetValue(name, out var bound) ? bound.ForRole(CredentialRole.Read) : definition;
    }

    /// <summary>The connection as its file has it, whatever a channel binds.</summary>
    private ConnectionConfig LoadDefinedConnection(string name)
    {
        var path = ConfigPaths.ConnectionFile(_configRoot, name);
        var text = TryReadAllTextAllowingConcurrentReplace(path)
            ?? throw new FileNotFoundException($"Connection '{name}' was not found.", path);

        return SyncConnectionFile.Read(text, path, name);
    }

    /// <summary>The database an endpoint on <paramref name="connection"/> uses where the channel binds the connection (<see cref="FollowsBinding"/>); the endpoint's own when the connection is not bound.</summary>
    private string? BoundDatabase(string? connection, string? database) =>
        _bound is not null && !string.IsNullOrWhiteSpace(connection) && _bound.TryGetValue(connection, out var bound)
            ? FollowsBinding(database, LoadDefinedConnection(connection).Database, bound.Database)
            : database;

    /// <summary>
    /// The database an endpoint uses on a connection a channel binds: the bound connection's (<paramref name="boundDatabase"/>) when the endpoint names the database of the definition's connection and the
    /// bound connection names another; else the endpoint's own. So a mapping that writes <c>dw</c> on a connection whose database is <c>dw</c> writes <c>dw_test</c> when the slot is bound to a connection
    /// whose database is <c>dw_test</c>, and an endpoint that names another database of the same server keeps it.
    /// </summary>
    public static string? FollowsBinding(string? endpointDatabase, string? definitionDatabase, string? boundDatabase) =>
        !string.IsNullOrWhiteSpace(endpointDatabase) && !string.IsNullOrWhiteSpace(definitionDatabase) && !string.IsNullOrWhiteSpace(boundDatabase)
            && string.Equals(endpointDatabase, definitionDatabase, StringComparison.OrdinalIgnoreCase)
            ? boundDatabase
            : endpointDatabase;

    /// <summary>
    /// Every connection, or one <see cref="ConfigFileException"/> naming each file that cannot be read (plan 13, E01: a repository holding connections in the form of earlier releases fails as a whole, with every such file named, not at the first).
    /// </summary>
    public IReadOnlyList<ConnectionConfig> LoadAllConnections()
    {
        var loaded = new List<ConnectionConfig>();
        var failures = new List<ConfigFileException>();
        foreach (var name in ListConnections())
        {
            try { loaded.Add(LoadConnection(name)); }
            catch (ConfigFileException ex) { failures.Add(ex); }
        }
        if (failures.Count == 1) throw failures[0];
        if (failures.Count > 1)
            throw new ConfigFileException(ConfigPaths.ConnectionsDir(_configRoot), [.. failures.SelectMany(f => f.Diagnostics)]);
        return loaded;
    }

    /// <summary>
    /// The text of a connection's file as it is kept, or null when there is none (plan 13, E05: the console copies a connection to another server as the <c>connection/1</c> file it is). The name is checked first, so it cannot name another path.
    /// </summary>
    public string? ReadConnectionFileText(string name)
    {
        SyncConnectionFile.ValidateName(name);
        return TryReadAllTextAllowingConcurrentReplace(ConfigPaths.ConnectionFile(_configRoot, name));
    }

    /// <summary>A connection read through the ODBC proxy is an <c>odbc</c> connection with the proxy's name and the source's, and no address or login of its own: the proxy holds them.</summary>
    private static void ValidateOdbcProxy(ConnectionInput input)
    {
        if (input.DriverType != DriverIds.Odbc)
            throw new ConfigValidationException($"Connection '{input.Name}' names an ODBC proxy, and only an odbc connection is read through one.");
        if (string.IsNullOrWhiteSpace(input.OdbcProxy!.Proxy) || string.IsNullOrWhiteSpace(input.OdbcProxy.Source))
            throw new ConfigValidationException($"Connection '{input.Name}' names an ODBC proxy, and needs both the proxy's name and the source's.");
        if (!string.IsNullOrWhiteSpace(input.Host) || !string.IsNullOrWhiteSpace(input.ConnectionString) || input.AuthMode != AuthMode.None)
            throw new ConfigValidationException($"Connection '{input.Name}' is read through the ODBC proxy, which holds its address and login: remove the host, the connection string and the login.");
    }

    /// <summary>
    /// A <c>connection/1</c> file read as a save of the connection called <paramref name="name"/> (plan 13, E05): the same strict reading a file on disk gets (<see cref="ConfigFileException"/> naming each fault with its line), and the checks a save makes.
    /// The password is never in a file; a login names <c>secret:dbdatakit:sync:connection:&lt;name&gt;</c>, the one reference Sync reads, so a file naming another connection's secret is refused rather than saved under the wrong one.
    /// </summary>
    public ConnectionInput ConnectionInputFromFile(string text, string name, string? password, string? runPassword = null)
    {
        SyncConnectionFile.ValidateName(name);
        var config = SyncConnectionFile.Read(text, ConfigPaths.ConnectionFile(_configRoot, name), name);
        if (config.CredentialSecretRef is { } secretRef && secretRef != SecretRefs.ForConnection(name))
            throw new ConfigValidationException($"`auth.password_secret` is `secret:{secretRef}`; Sync keeps this connection's password as `secret:{SecretRefs.ForConnection(name)}`.");
        if (config.RunCredentialSecretRef is { } runRef && runRef != SecretRefs.ForConnectionRun(name))
            throw new ConfigValidationException($"`extensions.sync.run_password_secret` is `secret:{runRef}`; Sync keeps this connection's run password as `secret:{SecretRefs.ForConnectionRun(name)}`.");
        return new ConnectionInput
        {
            RunLogin = config.HasRunLogin ? new RunLoginInput { UserId = config.RunUserId, Password = runPassword } : null,
            Name = config.Name,
            DriverType = config.DriverType,
            Host = config.Host,
            Port = config.Port,
            ConnectionString = config.ConnectionString,
            OdbcProxy = config.OdbcProxy,
            Database = config.Database,
            AuthMode = config.AuthMode,
            UserId = config.UserId,
            Password = password,
            ConnectTimeoutSeconds = config.ConnectTimeoutSeconds,
            CommandTimeoutSeconds = config.CommandTimeoutSeconds,
            SegmentOrder = config.SegmentOrder,
            Properties = config.Properties,
            Scripts = config.Scripts,
            Hooks = config.Hooks,
            TestQuery = config.TestQuery,
        };
    }

    public IReadOnlyList<string> ListConnections() =>
        ListFileNamesWithoutExtension(ConfigPaths.ConnectionsDir(_configRoot));

    public void DeleteConnection(string name, GitAuthor author)
    {
        var path = ConfigPaths.ConnectionFile(_configRoot, name);
        if (!File.Exists(path))
            return;

        // read as leniently as possible: a file that can no longer be loaded can still be deleted
        var credentialRef = SyncConnectionFile.TryReadCredentialRef(ReadAllTextAllowingConcurrentReplace(path));
        if (credentialRef is not null)
            _secrets.Delete(credentialRef);
        if (SyncConnectionFile.TryReadRunCredentialRef(ReadAllTextAllowingConcurrentReplace(path)) is { } runRef)
            _secrets.Delete(runRef);

        File.Delete(path);
        Git.CommitChanges([path], $"Delete connection '{name}'", author);
    }

    // ---- Scripts ----

    /// <summary>The folder the scripts and their manifests are in; the compiler lets <c>#load</c> reach files here and nowhere else.</summary>
    public string ScriptsDirectory => ConfigPaths.ScriptsDir(_configRoot);

    /// <summary>
    /// Manifest and code are written and committed **together**, so history never shows a manifest
    /// describing code that was not yet there, or code with no manifest to say what it implements.
    /// </summary>
    /// <param name="packageLock">The content of the script's <c>.lock</c> file (<c>ScriptCompilation.PackageLock</c> of the compilation that validated the code being saved): written beside the script and committed with it, only when it differs from what is there. Null leaves an existing lock file as it is.</param>
    public ScriptDefinition SaveScript(ScriptDefinition script, GitAuthor author, string? packageLock = null)
    {
        ConfigValidation.ValidateName(script.Manifest.Name, nameof(script.Manifest.Name));

        // Computed here, once, rather than on every later read — see ScriptConfig.ContentHash's own
        // doc comment for why a long-lived process needs this written down instead of rehashed per use.
        script.Manifest.ContentHash = ScriptConfig.ComputeHash(script.Code);

        var manifestPath = ConfigPaths.ScriptManifestFile(_configRoot, script.Manifest.Name);
        var codePath = ConfigPaths.ScriptCodeFile(_configRoot, script.Manifest.Name, script.Manifest.Language);
        Directory.CreateDirectory(ConfigPaths.ScriptsDir(_configRoot));

        script.Manifest.SchemaVersion = ConfigSchema.ScriptCurrent;   // a save writes the current format, never the one that was read (plan 33 6d)
        WriteAtomically(manifestPath, YamlConfigSerializer.Serialize(script.Manifest));
        WriteAtomically(codePath, script.Code);

        // A script whose Language changed leaves its old code file behind under the other extension —
        // clean it up so a stale .cs doesn't linger beside a script that is now SQL, or vice versa.
        var otherLanguage = script.Manifest.Language == ScriptLanguage.Sql ? ScriptLanguage.CSharp : ScriptLanguage.Sql;
        var stalePath = ConfigPaths.ScriptCodeFile(_configRoot, script.Manifest.Name, otherLanguage);
        if (File.Exists(stalePath))
            File.Delete(stalePath);

        // the lock file of the script's packages (S12) is written here, when the script is saved, and committed with it; validating a script never writes it
        var lockPath = ConfigPaths.ScriptLockFile(_configRoot, script.Manifest.Name);
        if (packageLock is not null && (!File.Exists(lockPath) || File.ReadAllText(lockPath) != packageLock))
            WriteAtomically(lockPath, packageLock);
        Git.CommitChanges(File.Exists(lockPath) ? [manifestPath, codePath, lockPath] : [manifestPath, codePath], $"Save script '{script.Manifest.Name}'", author);

        return script;
    }

    public ScriptDefinition LoadScript(string name)
    {
        var manifest = LoadScriptManifest(name);
        var codePath = ConfigPaths.ScriptCodeFile(_configRoot, name, manifest.Language);
        if (manifest.Language == ScriptLanguage.CSharp && !File.Exists(codePath))
        {
            // the format before .csx: a class with an entry type in a .cs file; refused by name, never read as if it were current
            var oldPath = Path.ChangeExtension(codePath, ".cs");
            if (File.Exists(oldPath))
                throw new InvalidDataException(
                    $"'{oldPath}' is the old script format and is no longer read. A script is now a .csx file that may #r \"nuget:\" packages and ends with an expression, without a final semicolon, that is the slot's implementation (for example `new MyTransform()`); " +
                    $"move the code to '{codePath}' and add that last line.");
        }
        return new ScriptDefinition
        {
            Manifest = manifest,
            // A manifest with no code beside it is a broken script, not an empty one — but it fails at
            // compile/validate with a message about the code rather than here with one about the file.
            Code = TryReadAllTextAllowingConcurrentReplace(codePath) ?? "",
        };
    }

    /// <summary>
    /// The manifest alone, without touching the code file beside it — the cheap half of
    /// <see cref="LoadScript"/>. <c>ScriptHost</c>'s per-pass freshness check reads only this: a small
    /// YAML file carrying <see cref="ScriptConfig.ContentHash"/>, not the code that hash describes.
    /// </summary>
    public ScriptConfig LoadScriptManifest(string name)
    {
        var manifestPath = ConfigPaths.ScriptManifestFile(_configRoot, name);
        var text = TryReadAllTextAllowingConcurrentReplace(manifestPath)
            ?? throw new FileNotFoundException($"Script '{name}' was not found.", manifestPath);

        return StrictConfigFile.Load(text, manifestPath, YamlConfigSerializer.Deserialize<ScriptConfig>);
    }

    public IReadOnlyList<string> ListScripts() => ListFileNamesWithoutExtension(ConfigPaths.ScriptsDir(_configRoot));

    public void DeleteScript(string name, GitAuthor author)
    {
        var manifestPath = ConfigPaths.ScriptManifestFile(_configRoot, name);
        if (!File.Exists(manifestPath))
            return;

        var csPath = ConfigPaths.ScriptCodeFile(_configRoot, name, ScriptLanguage.CSharp);
        var sqlPath = ConfigPaths.ScriptCodeFile(_configRoot, name, ScriptLanguage.Sql);

        File.Delete(manifestPath);
        if (File.Exists(csPath))
            File.Delete(csPath);
        if (File.Exists(sqlPath))
            File.Delete(sqlPath);
        var lockPath = ConfigPaths.ScriptLockFile(_configRoot, name);
        if (File.Exists(lockPath))
            File.Delete(lockPath);

        Git.CommitChanges([manifestPath, csPath, sqlPath, lockPath], $"Delete script '{name}'", author);
    }

    // ---- Replication tasks ----

    /// <summary>The driver of the replication's own target connection, or null when the file names none at its level or the connection is not (yet) there: what the tracking check needs.</summary>
    private string? TargetEngineOf(ReplicationTaskConfig task)
    {
        if (task.Endpoints.Target?.ConnectionName is not { Length: > 0 } connection) return null;
        try { return LoadConnection(connection).DriverType; }
        catch (FileNotFoundException) { return null; }
    }

    public ReplicationTaskConfig SaveReplicationTask(ReplicationTaskConfig task, GitAuthor author)
    {
        ConfigValidation.ValidateName(task.Name, nameof(task.Name));
        ConfigValidation.ValidateScheduling(task.Scheduling, task.Name);
        ConfigValidation.ValidateChangeProcessing(task.ChangeProcessing, task.Name);
        ValidateHooks(task.Hooks);
        TrackingResolution.Validate(task.Tracking, task.Name, TargetEngineOf(task));

        var path = ConfigPaths.TaskFile(_configRoot, task.Name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        task.SchemaVersion = ConfigSchema.TaskCurrent;   // a save writes the current format, never the one that was read (plan 33 6d)
        var yaml = YamlConfigSerializer.Serialize(task);
        // the checks section is not part of the model a screen edits: what the file has is kept as written (FQ04)
        if (TryReadAllTextAllowingConcurrentReplace(path) is { } existing) yaml = ReplicationChecks.Carry(existing, yaml);
        WriteAtomically(path, yaml);
        Git.CommitChanges([path], $"Save replication task '{task.Name}'", author);

        return task;
    }

    public ReplicationTaskConfig LoadReplicationTask(string replicationName)
    {
        var path = ConfigPaths.TaskFile(_configRoot, replicationName);
        var text = TryReadAllTextAllowingConcurrentReplace(path)
            ?? throw new FileNotFoundException($"Replication task '{replicationName}' was not found.", path);

        var task = PipelineResolution.ApplyDefaults(StrictConfigFile.Load(text, path, YamlConfigSerializer.Deserialize<ReplicationTaskConfig>));
        task.Checks = ReplicationChecks.Read(text, path);
        if (_bound is not null)
            foreach (var endpoint in new[] { task.Endpoints.Source, task.Endpoints.Target })
                if (endpoint is not null) endpoint.Database = BoundDatabase(endpoint.ConnectionName, endpoint.Database);
        return task;
    }

    /// <summary>
    /// The <c>checks:</c> of a replication as a screen edits them (plan 33 UE07): each check as a <see cref="CheckForm"/>, the section as the file has it (<see cref="ReplicationChecksDocument.Text"/>, comments included) and its version.
    /// A section that does not read is a <see cref="ConfigFileException"/> naming the file and line, as everywhere a task is loaded.
    /// </summary>
    /// <exception cref="FileNotFoundException">There is no such replication.</exception>
    public ReplicationChecksDocument LoadReplicationChecks(string replicationName)
    {
        var path = ConfigPaths.TaskFile(_configRoot, replicationName);
        var text = TryReadAllTextAllowingConcurrentReplace(path)
            ?? throw new FileNotFoundException($"Replication task '{replicationName}' was not found.", path);
        return ReplicationChecksDocument.Of(text, path);
    }

    /// <summary>
    /// Replaces the <c>checks:</c> section of a replication with <paramref name="checks"/> and commits. The section is written from the forms, then the whole file is read again with the strict reader, so what is saved is what a load will accept
    /// and a fault is a <see cref="ConfigFileException"/> with file, line and a suggestion, with nothing written. <paramref name="version"/> is the one <see cref="LoadReplicationChecks"/> gave: a section changed since is refused with
    /// <see cref="ReplicationChecksConflictException"/> carrying the current one. The rest of the file, its comments included, stays as written; comments inside the old section are not carried.
    /// </summary>
    public ReplicationChecksDocument SaveReplicationChecks(string replicationName, IReadOnlyList<CheckForm> checks, string version, GitAuthor author)
    {
        var path = ConfigPaths.TaskFile(_configRoot, replicationName);
        var previous = TryReadAllTextAllowingConcurrentReplace(path)
            ?? throw new FileNotFoundException($"Replication task '{replicationName}' was not found.", path);
        if (!string.Equals(ReplicationChecks.Version(previous), version, StringComparison.Ordinal))
            throw new ReplicationChecksConflictException(ReplicationChecksDocument.Of(previous, path));

        var text = ReplicationChecks.WithCurrentVersion(ReplicationChecks.Replace(previous, CheckForms.ToYaml(checks)));
        // the strict check of the whole file: a bad check, a task that no longer reads
        StrictConfigFile.Load(text, path, YamlConfigSerializer.Deserialize<ReplicationTaskConfig>);
        var saved = ReplicationChecksDocument.Of(text, path);
        WriteAtomically(path, text);
        Git.CommitChanges([path], $"Save the checks of replication '{replicationName}'", author);
        return saved;
    }

    public IReadOnlyList<string> ListReplications()
    {
        var dir = ConfigPaths.ReplicationsDir(_configRoot);
        if (!Directory.Exists(dir))
            return [];

        return Directory.GetDirectories(dir)
            .Select(Path.GetFileName)
            .Where(n => n is not null)
            .Select(n => n!)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Read-only git history for everything under this replication's config directory —
    /// the SPA's Config History view. Relies on the fixed configRoot == &lt;repoRoot&gt;/config
    /// convention used throughout (see ConfigPaths) to know the path relative to the repo root.</summary>
    public IReadOnlyList<CommitInfo> GetReplicationHistory(string replicationName, int limit = 50) =>
        Git.GetHistory(ReplicationPrefix(replicationName), limit);

    public void DeleteReplicationTask(string replicationName, GitAuthor author)
    {
        var dir = ConfigPaths.ReplicationDir(_configRoot, replicationName);
        if (!Directory.Exists(dir))
            return;

        var files = Directory.GetFiles(dir, "*.yaml", SearchOption.AllDirectories);
        Directory.Delete(dir, recursive: true);
        Git.CommitChanges(files, $"Delete replication task '{replicationName}'", author);
    }

    // ---- Table mappings ----

    public TableMappingConfig SaveTableMapping(string replicationName, TableMappingConfig mapping, GitAuthor author)
    {
        var text = TableMappingText(replicationName, mapping);
        var path = ConfigPaths.TableMappingFile(_configRoot, replicationName, mapping.Name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        WriteAtomically(path, text);
        Git.CommitChanges([path], $"Save table mapping '{mapping.Name}' on replication '{replicationName}'", author);

        return mapping;
    }

    /// <summary>
    /// The text <see cref="SaveTableMapping"/> would write for <paramref name="mapping"/>, after the same checks against its replication, without
    /// writing it: for a caller that hands the file to someone else to save (an authoring screen keeps it as an unsaved edit). A mapping the
    /// checks refuse throws <see cref="ConfigValidationException"/>, as a save does.
    /// </summary>
    public string TableMappingText(string replicationName, TableMappingConfig mapping)
    {
        ConfigValidation.ValidateName(replicationName, nameof(replicationName));
        ConfigValidation.ValidateName(mapping.Name, nameof(mapping.Name));

        var task = LoadReplicationTask(replicationName);
        ValidateTableMapping(task, mapping);
        mapping.SchemaVersion = ConfigSchema.MappingCurrent;   // a save writes the current format, never the one that was read
        return YamlConfigSerializer.Serialize(mapping);
    }

    /// <summary>A table mapping read from its file's text, as <see cref="LoadTableMapping"/> reads the file: the strict check first, so an unknown key or a bad value is named with <paramref name="file"/> and its position.</summary>
    public static TableMappingConfig ReadTableMapping(string text, string file) =>
        StrictConfigFile.Load(text, file, YamlConfigSerializer.Deserialize<TableMappingConfig>);

    public TableMappingConfig LoadTableMapping(string replicationName, string mappingName)
    {
        var path = ConfigPaths.TableMappingFile(_configRoot, replicationName, mappingName);
        var text = TryReadAllTextAllowingConcurrentReplace(path)
            ?? throw new FileNotFoundException(
                $"Table mapping '{mappingName}' was not found on replication '{replicationName}'.", path);

        var mapping = StrictConfigFile.Load(text, path, YamlConfigSerializer.Deserialize<TableMappingConfig>);
        return _bound is null ? mapping : FollowBinding(LoadReplicationTask(replicationName), mapping);
    }

    /// <summary>
    /// <paramref name="mapping"/> of <paramref name="task"/> with each side that names its database itself following the binding of its own connection, or of the replication's endpoint it inherits the
    /// connection from (<see cref="FollowsBinding"/>); unchanged where no connection is bound. A mapping read from a draft's text goes through it as a mapping of the version does.
    /// </summary>
    public TableMappingConfig FollowBinding(ReplicationTaskConfig task, TableMappingConfig mapping)
    {
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(mapping);
        if (_bound is null) return mapping;
        var endpoints = task.Endpoints;
        foreach (var source in mapping.Sources) source.Database = BoundDatabase(string.IsNullOrWhiteSpace(source.ConnectionName) ? endpoints.Source?.ConnectionName : source.ConnectionName, source.Database);
        foreach (var target in mapping.Targets) target.Database = BoundDatabase(string.IsNullOrWhiteSpace(target.ConnectionName) ? endpoints.Target?.ConnectionName : target.ConnectionName, target.Database);
        return mapping;
    }

    public void DeleteTableMapping(string replicationName, string mappingName, GitAuthor author)
    {
        var path = ConfigPaths.TableMappingFile(_configRoot, replicationName, mappingName);
        if (!File.Exists(path))
            return;

        File.Delete(path);
        Git.CommitChanges([path], $"Delete table mapping '{mappingName}' on replication '{replicationName}'", author);
    }

    public IReadOnlyList<string> ListTableMappings(string replicationName) =>
        ListFileNamesWithoutExtension(ConfigPaths.TableMappingsDir(_configRoot, replicationName));

    private static IReadOnlyList<string> ListFileNamesWithoutExtension(string dir)
    {
        if (!Directory.Exists(dir))
            return [];

        return Directory.GetFiles(dir, "*.yaml")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(n => n is not null)
            .Select(n => n!)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();
    }

    // ---- Hooks ----

    /// <summary>
    /// Everything that has to be true of a mapping before it is written. Extracted from
    /// <see cref="SaveTableMapping"/> for the config restore, which needs the identical checks against a mapping
    /// it is about to restore rather than one it was handed — "a revert that produces config the tool
    /// would reject on save must not be reachable through a different door" is only a guarantee if the
    /// two doors run the same check, rather than two copies of it that can drift.
    /// </summary>
    private void ValidateTableMapping(ReplicationTaskConfig task, TableMappingConfig mapping)
    {
        // A mapping that resolves to no connection or database cannot run. Catch it here rather than
        // at the first run, where it surfaces as a failed run instead of a rejected edit.
        ConfigValidation.ValidateSources(mapping);
        ConfigValidation.ValidatePrimaryKey(mapping);
        EndpointResolution.Validate(task, mapping);
        ConfigValidation.ValidateSourceColumn(task, mapping);
        ConfigValidation.ValidateSourceMismatch(mapping);
        ValidateHooks(mapping.Hooks);
        ConfigValidation.ValidateRelationships(mapping);
        var primaryReader = PipelineResolution.Reader(task, mapping);
        ConfigValidation.ValidateQuerySourceReader(mapping, primaryReader.Kind);
        ConfigValidation.ValidateTargets(task, mapping, primaryReader.Kind, primaryReader.Options);

        // The mapping's own primary writer — computed once and reused below, both for the
        // already-existing historized-target check and for the Scd2-specific reconcile checks,
        // which need to know Kind *and* Options (a stated naturalKey) to validate a KeyReconcileScd2Close
        // pairing.
        var primaryWriter = PipelineResolution.Writer(task, mapping);
        ConfigValidation.ValidateIncrementalReconcilePairing(mapping, primaryReader.Kind, primaryWriter.Kind);
        ConfigValidation.ValidateReconcileScopeColumn(mapping, primaryReader.Kind, primaryWriter.Kind, primaryReader.Options);

        // Same reasoning, one step further: a historizing writer pointed at its own source grows the
        // table on every pass, and finding out at run time means finding out after it has.
        foreach (var source in mapping.Sources)
            foreach (var target in mapping.Targets)
                ConfigValidation.ValidateHistorizedTarget(
                    primaryWriter.Kind,
                    EndpointResolution.ResolveSource(task, source),
                    EndpointResolution.ResolveTarget(task, target),
                    mapping.Name);

        ConfigValidation.ValidateKeyReconcilePairing(
            PipelineResolution.Reader(task, mapping).Kind, PipelineResolution.Writer(task, mapping).Kind, mapping,
            primaryWriter.Kind, primaryWriter.Options);

        ConfigValidation.ValidateReconcile(
            PipelineResolution.Reconcile(task, mapping), mapping,
            PipelineResolution.ReconcileReaderKind(task, mapping), PipelineResolution.ReconcileWriterKind(task, mapping),
            primaryWriter.Kind, primaryWriter.Options);
    }


    /// <summary>Where this replication's config lives in the repository. One expression, because the
    /// history, both diffs and the restore all have to mean the same directory.</summary>
    private static string ReplicationPrefix(string replicationName) =>
        $"config/replications/{replicationName}";

    /// <summary>The patch one commit made to this replication — the "View changes".</summary>
    public ConfigDiff GetReplicationCommitDiff(
        string replicationName, string sha, int maxContentBytes = GitCommitService.DefaultMaxContentBytes) =>
        Git.GetCommitDiff(ReplicationPrefix(replicationName), sha, maxContentBytes);

    /// <summary>What <see cref="RestoreReplication"/> would change — the diff from now to then, which
    /// is what a confirmation has to show and is not the same set as the commit's own patch.</summary>
    public ConfigDiff GetReplicationRestoreDiff(
        string replicationName, string sha, int maxContentBytes = GitCommitService.DefaultMaxContentBytes) =>
        Git.GetRestoreDiff(ReplicationPrefix(replicationName), sha, maxContentBytes);

    /// <summary>
    /// Puts this replication's config back the way it was at <paramref name="sha"/>, and records that
    /// as a **new** commit.
    ///
    /// <para>
    /// **A restore, not a `git revert`.** A revert computes an inverse patch and conflicts if anything
    /// touched the same lines since. Restoring the tree at a commit cannot conflict, and it is what an
    /// operator means by "put it back the way it was". History is never rewritten: the log shows what
    /// happened, including the undo.
    /// </para>
    ///
    /// <para>
    /// **Validated before anything is written.** A commit that predates a mapping restores to a state
    /// without it; one that predates a connection rename restores config naming a connection that no
    /// longer exists. So the whole restored set is parsed and put through the same validation a save
    /// would — a restore that produces config this tool would reject on save must not be reachable
    /// through a different door — and a refusal leaves the working tree untouched, because nothing has
    /// been written yet when it happens.
    /// </para>
    ///
    /// <para>
    /// **A dangling connection is a warning, not a refusal**, and that asymmetry is deliberate. Saving
    /// a mapping that names a connection which does not exist is allowed today — the connection may be
    /// about to be created — so refusing it here would make the restore stricter than the save it is
    /// restoring, which is the opposite of the rule above. It is still worth saying out loud, so it
    /// comes back as a warning the confirmation can show.
    /// </para>
    /// </summary>
    public ConfigRestoreResult RestoreReplication(string replicationName, string sha, GitAuthor author)
    {
        ConfigValidation.ValidateName(replicationName, nameof(replicationName));

        var prefix = ReplicationPrefix(replicationName);
        var restored = Git.GetTextFilesAt(prefix, sha);
        if (restored.Count == 0)
            throw new ConfigValidationException(
                $"Replication '{replicationName}' did not exist at commit '{sha}', so there is nothing " +
                "to restore it to. Restoring to a commit from before a replication was created would " +
                "mean deleting it, which is what the Delete action is for.");

        var taskPath = $"{prefix}/task.yaml";
        if (!restored.TryGetValue(taskPath, out var taskYaml))
            throw new ConfigValidationException(
                $"The config at commit '{sha}' has no {taskPath}, so replication '{replicationName}' " +
                "cannot be rebuilt from it.");

        var task = PipelineResolution.ApplyDefaults(YamlConfigSerializer.Deserialize<ReplicationTaskConfig>(taskYaml));
        if (!string.Equals(task.Name, replicationName, StringComparison.Ordinal))
            throw new ConfigValidationException(
                $"The task.yaml at commit '{sha}' is for replication '{task.Name}', not " +
                $"'{replicationName}'. Restoring it here would leave a replication whose directory and " +
                "declared name disagree.");

        ValidateHooks(task.Hooks);

        var mappingPrefix = $"{prefix}/table-mappings/";
        var mappings = restored
            .Where(f => f.Key.StartsWith(mappingPrefix, StringComparison.Ordinal)
                        && f.Key.EndsWith(".yaml", StringComparison.Ordinal))
            .Select(f => YamlConfigSerializer.Deserialize<TableMappingConfig>(f.Value))
            .ToList();

        foreach (var mapping in mappings)
        {
            ConfigValidation.ValidateName(mapping.Name, nameof(mapping.Name));
            ValidateTableMapping(task, mapping);
        }

        // Read before writing, so the answer describes the restore rather than its aftermath.
        var diff = Git.GetRestoreDiff(prefix, sha);
        var warnings = DanglingConnectionWarnings(task, mappings);

        // Everything that has to be staged: what the restore writes, and what it removes. A file on
        // disk that is not in the restored set is one created after that commit, and leaving it would
        // make the result neither the old state nor the new one.
        var root = Git.RepositoryRoot;
        var touched = new List<string>();

        var replicationDir = ConfigPaths.ReplicationDir(_configRoot, replicationName);
        if (Directory.Exists(replicationDir))
        {
            // *.yaml, which is everything this layer writes — deliberately not every file. Making the
            // directory match the tree exactly would also delete whatever else happens to be sitting
            // there (an editor backup, a note somebody left), and deleting a file this tool never
            // created is not what "put the config back" asks for.
            foreach (var existing in Directory.GetFiles(replicationDir, "*.yaml", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(root, existing).Replace('\\', '/');
                if (restored.ContainsKey(relative))
                    continue;

                File.Delete(existing);
                touched.Add(existing);
            }
        }

        foreach (var (relative, content) in restored)
        {
            var absolute = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(absolute)!);
            WriteAtomically(absolute, content);
            touched.Add(absolute);
        }

        // diff.Sha rather than the caller's, which may have been an abbreviation — the message an
        // operator later reads in the log should name the commit, not however much of it was typed.
        var commitSha = Git.CommitChanges(
            touched, $"Restore replication '{replicationName}' to {Short(diff.Sha)}", author);

        return new ConfigRestoreResult(diff.Sha, commitSha, diff.Changes, warnings);
    }

    /// <summary>
    /// Connections a restored mapping names that no connection file exists for. Not a refusal — see
    /// <see cref="RestoreReplication"/> — but the single most likely way a restore lands a replication
    /// that cannot run, so it is worth a sentence in the confirmation rather than a surprise at the
    /// next pass.
    /// </summary>
    private List<string> DanglingConnectionWarnings(ReplicationTaskConfig task, IReadOnlyList<TableMappingConfig> mappings)
    {
        var known = ListConnections().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var referenced = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var mapping in mappings)
        {
            foreach (var source in mapping.Sources)
                referenced.Add(EndpointResolution.ResolveSource(task, source).ConnectionName);
            foreach (var target in mapping.Targets)
                referenced.Add(EndpointResolution.ResolveTarget(task, target).ConnectionName);
        }

        return [.. referenced
            .Where(name => !known.Contains(name))
            .Select(name =>
                $"The restored config references connection '{name}', which does not exist. Mappings " +
                "using it cannot run until it is created.")];
    }

    private static string Short(string sha) => sha.Length > 8 ? sha[..8] : sha;

    /// <summary>
    /// Catches the same class of mistake <c>EndpointResolution.Validate</c> catches for endpoints: a
    /// hook that cannot run is rejected here, while the operator is still looking at the edit, rather
    /// than discovered as a failed run. Checks every point's list: exactly one of <c>Sql</c>/<c>Hook</c>
    /// per entry, every token/parameter reference available at that point (<see cref="HookValidation"/>),
    /// and — for a reference to a named hook — that it resolves to a <see cref="ScriptLanguage.Sql"/>
    /// script, every required declared parameter is supplied, and no undeclared one is.
    /// </summary>
    private void ValidateHooks(Dictionary<string, List<HookConfig>?> hooks)
    {
        foreach (var (point, list) in hooks)
        {
            if (list is null)
                continue;

            if (!HookPoints.IsKnown(point))
                throw new ConfigValidationException(
                    $"'{point}' is not a hook point this build knows about. Known points: {string.Join(", ", HookPoints.All)}.");

            foreach (var hook in list)
                ValidateHook(point, hook);
        }
    }

    private void ValidateHook(string point, HookConfig hook)
    {
        var label = hook.Name ?? hook.Hook ?? "inline";

        if (hook.Sql is not null && hook.Hook is not null)
            throw new ConfigValidationException($"Hook '{label}' at '{point}' sets both 'sql' and 'hook' — exactly one is allowed.");
        if (hook.Sql is null && hook.Hook is null)
            throw new ConfigValidationException($"Hook '{label}' at '{point}' sets neither 'sql' nor 'hook' — exactly one is required.");

        if (hook.Sql is { } inlineSql)
        {
            var errors = HookValidation.ValidateAtPoint(point, inlineSql, []);
            if (errors.Count > 0)
                throw new ConfigValidationException($"Hook '{label}' at '{point}': {string.Join(" ", errors)}");
            return;
        }

        ScriptDefinition script;
        try
        {
            script = LoadScript(hook.Hook!);
        }
        catch (FileNotFoundException ex)
        {
            throw new ConfigValidationException($"Hook '{label}' at '{point}' references unknown script '{hook.Hook}'.", ex);
        }

        if (script.Manifest.Language != ScriptLanguage.Sql)
            throw new ConfigValidationException(
                $"Hook '{label}' at '{point}' references script '{hook.Hook}', which is not a SQL hook.");

        var declaredNames = script.Manifest.Parameters.Select(p => p.Name).ToList();
        var bodyErrors = HookValidation.ValidateAtPoint(point, script.Code, declaredNames);
        if (bodyErrors.Count > 0)
            throw new ConfigValidationException($"Hook '{label}' at '{point}': {string.Join(" ", bodyErrors)}");

        foreach (var required in script.Manifest.Parameters.Where(p => p.Required))
            if (!hook.Parameters.ContainsKey(required.Name))
                throw new ConfigValidationException(
                    $"Hook '{label}' at '{point}' is missing required parameter '{required.Name}'.");

        foreach (var suppliedName in hook.Parameters.Keys)
            if (!declaredNames.Contains(suppliedName, StringComparer.Ordinal))
                throw new ConfigValidationException(
                    $"Hook '{label}' at '{point}' supplies parameter '{suppliedName}', which '{hook.Hook}' does not declare.");
    }

    /// <summary>
    /// Writes a config file so a concurrent reader sees either the old contents or the new, never a
    /// half-written file.
    /// <para>
    /// <see cref="File.WriteAllText(string, string?)"/> truncates and then writes, and this API serves
    /// reads straight off disk while other requests write — a GET landing inside that window returns
    /// an empty or truncated document. It is a small window and it is real: a Playwright poll caught
    /// one as <c>Unexpected end of JSON input</c>. Writing to a sibling temp file and renaming makes
    /// the swap atomic, because a rename within one directory is.
    /// </para>
    /// </summary>
    private static void WriteAtomically(string path, string contents)
    {
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, contents);
        ReplaceAllowingConcurrentReaders(temporary, path);
    }

    /// <summary>
    /// The write half's own Windows problem, and the mirror image of
    /// <see cref="ReadAllTextAllowingConcurrentReplace"/>: granting readers
    /// <see cref="FileShare.Delete"/> was necessary but not sufficient.
    /// <para>
    /// <see cref="File.Move(string, string, bool)"/> with <c>overwrite</c> becomes <c>MoveFileEx</c>
    /// with <c>MOVEFILE_REPLACE_EXISTING</c> on Windows, and that call replaces the destination by
    /// *deleting* it first. Deleting a file on Windows only ever marks it for deletion — the name stays
    /// in the directory until the last handle closes — so the rename that follows finds the name still
    /// taken and fails with <c>ERROR_ACCESS_DENIED</c>. A reader holding the file open with every share
    /// flag there is cannot prevent that, which is why the read-side fix did not finish the job. POSIX
    /// <c>rename()</c> has no such step, so Linux never sees this and the guarantee read as complete.
    /// </para>
    /// <para>
    /// Measured rather than assumed: with one thread replacing the file as fast as it can and another
    /// reading it as fast as it can, an unretried move fails on its very first attempt, and this loop
    /// completed 352 replacements against 9,208 concurrent reads without one failure. A reader holds the
    /// file for microseconds, so the window this is waiting for opens almost immediately; the budget is
    /// generous only so that a pathological burst degrades into a pause rather than a failed config save.
    /// Each individual attempt is still an atomic replace, so a reader continues to see one whole version
    /// or the other — nothing here weakens the promise the method name makes.
    /// </para>
    /// <para>
    /// Not gated to Windows: on Linux the first attempt always succeeds and the loop costs nothing, and
    /// a platform check here would be a second thing to be wrong about.
    /// </para>
    /// </summary>
    private static void ReplaceAllowingConcurrentReaders(string temporary, string path)
    {
        // Exclusive, so no read in this process overlaps the replace (see FileGate).
        FileGate.EnterWriteLock();
        try
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    SwapIn(temporary, path);
                    return;
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
                {
                    if (DateTime.UtcNow >= deadline)
                        throw;

                    // Spin briefly before yielding: the common case is a reader that is already most of the
                    // way through a file of a few hundred bytes, and sleeping a whole millisecond for that
                    // would make a burst of saves far slower than it needs to be.
                    if (attempt < 20)
                        Thread.SpinWait(50);
                    else
                        Thread.Sleep(1);
                }
            }
        }
        finally
        {
            FileGate.ExitWriteLock();
        }
    }

    /// <summary>
    /// Puts <paramref name="temporary"/> at <paramref name="path"/> so that a reader sees the old file or the new one and never no file.
    /// <para>
    /// <see cref="File.Move(string, string, bool)"/> with <c>overwrite</c> does not do that on Windows: it deletes the destination and
    /// then renames, and in between the path does not exist. A load landing there found <c>File.Exists</c> false and reported a task that
    /// exists as "not found" (<c>ConcurrentConfigReadTests</c>, Windows CI, 2026-10-18; over the API that is a 404 for a task being saved).
    /// <see cref="File.Replace(string, string, string?)"/> (<c>ReplaceFile</c>) swaps the contents in place, so the name is never
    /// absent. It needs the destination to exist, so the first write of a file is a plain move, and a destination removed between the check
    /// and the call falls back to one too.
    /// </para>
    /// </summary>
    private static void SwapIn(string temporary, string path)
    {
        if (!File.Exists(path))
        {
            File.Move(temporary, path);
            return;
        }

        try
        {
            File.Replace(temporary, path, destinationBackupFileName: null);
        }
        catch (FileNotFoundException) when (!File.Exists(path))
        {
            File.Move(temporary, path);
        }
    }

    /// <summary>
    /// Every read of a config file shares this gate and every replace of one holds it exclusively, so within a process (the API serves reads
    /// while other requests save) a read can never overlap a replace. Windows cannot make a replace that keeps the name present and
    /// unlocked at every instant, even with <see cref="File.Replace(string, string, string?)"/>: a read in that instant finds the file missing
    /// or fails with "being used by another process" (<c>ConcurrentConfigReadTests</c> failed both ways in Windows CI). The gate removes the
    /// race for the readers that matter; <see cref="TryReadAllTextAllowingConcurrentReplace"/>'s wait covers a reader in another process
    /// (the worker), which no lock here can reach.
    /// </summary>
    private static readonly ReaderWriterLockSlim FileGate = new();

    /// <summary>
    /// How long a load waits for a file that is not there before it believes it. Windows has no replace that leaves the name in place: even
    /// <see cref="File.Replace(string, string, string?)"/> (<c>ReplaceFile</c>) briefly leaves the path absent, so a load landing in that
    /// instant used to report a task that exists as "not found" (<c>ConcurrentConfigReadTests</c>, Windows CI, which still failed after
    /// <see cref="SwapIn"/>). The window is microseconds to milliseconds; this is generous because it only costs time for a file that really
    /// is missing. Elsewhere <c>rename()</c> never leaves the name absent, so there is nothing to wait for.
    /// </summary>
    private static readonly TimeSpan MissingFileGrace = OperatingSystem.IsWindows() ? TimeSpan.FromMilliseconds(250) : TimeSpan.Zero;

    /// <summary>
    /// The file's text, or null if there is no such file. One attempt to open it, not a check followed by an open (the file can vanish
    /// between the two). For a reader in another process, a file that is missing, or that is locked by the replace, is retried for
    /// <see cref="MissingFileGrace"/> in case it is only mid-replace.
    /// </summary>
    private static bool IsSharingViolation(Exception ex) =>
        ex is IOException io && (io.HResult & 0xFFFF) is 32 or 33;   // ERROR_SHARING_VIOLATION, ERROR_LOCK_VIOLATION

    private static string? TryReadAllTextAllowingConcurrentReplace(string path)
    {
        var deadline = DateTime.UtcNow + MissingFileGrace;
        while (true)
        {
            try
            {
                return ReadAllTextAllowingConcurrentReplace(path);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                if (DateTime.UtcNow >= deadline)
                    return null;

                Thread.Sleep(1);
            }
            catch (Exception ex) when (OperatingSystem.IsWindows() && (ex is UnauthorizedAccessException || IsSharingViolation(ex)))
            {
                // The replace holds the file for an instant (a delete-pending name refuses access, an open handle refuses sharing).
                if (DateTime.UtcNow >= deadline)
                    throw;

                Thread.Sleep(1);
            }
        }
    }

    /// <summary>
    /// The read half of the same atomicity <see cref="WriteAtomically"/> promises — found missing by a
    /// real, reproducible Windows-only failure in <c>ConcurrentConfigReadTests</c>:
    /// <see cref="File.ReadAllText(string)"/> opens with the BCL default <see cref="FileShare.Read"/>,
    /// which does not include <see cref="FileShare.Delete"/>. POSIX <c>rename()</c> (what
    /// <see cref="File.Move(string, string, bool)"/> becomes on Linux) can always replace a path even
    /// while another process holds it open — existing handles just keep pointing at the old inode — but
    /// Windows' <c>MoveFileEx</c> refuses to replace a file that has any open handle lacking
    /// <c>FILE_SHARE_DELETE</c>, throwing "being used by another process." A reader that merely opened
    /// with the default share mode was, without meaning to, blocking the exact atomic swap this class
    /// exists to make safe. Explicit <see cref="FileShare.ReadWrite"/> alongside <see cref="FileShare.Delete"/>
    /// matches what a concurrent atomic write needs to still succeed while this read is in flight.
    /// </summary>
    private static string ReadAllTextAllowingConcurrentReplace(string path)
    {
        // Shared with other reads, exclusive against a replace (see FileGate).
        FileGate.EnterReadLock();
        try
        {
            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        finally
        {
            FileGate.ExitReadLock();
        }
    }
}
