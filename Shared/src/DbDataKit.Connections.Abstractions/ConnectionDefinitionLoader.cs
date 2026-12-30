using DbDataKit.Config;
using DbDataKit.Config.Yaml;
using DbDataKit.Secrets;

namespace DbDataKit.Connections;

public sealed class ConnectionLoadResult(ConnectionDefinition? definition, IReadOnlyList<ConfigDiagnostic> diagnostics)
{
    public ConnectionDefinition? Definition { get; } = definition;
    public IReadOnlyList<ConfigDiagnostic> Diagnostics { get; } = diagnostics;
    public bool Ok => Definition is not null && !Diagnostics.HasErrors();

    /// <summary>The definition, or an exception listing every error.</summary>
    public ConnectionDefinition Require() =>
        Ok ? Definition! : throw new FormatException(string.Join(Environment.NewLine, Diagnostics.Where(d => d.Severity == ConfigSeverity.Error)));
}

/// <summary>
/// Strict loader for <c>schema: connection/1</c> and <c>connection/2</c> (the second adds the sections <c>cache</c> and <c>checks</c>, plan 24a UC03): unknown keys are errors (with a suggestion), then the rules a binder cannot express are
/// checked: address XOR connection string, no write login on a read-only connection, no plaintext credentials, no credential
/// properties, valid secret references, login completeness. TLS opt-outs are reported as warnings.
/// </summary>
public static class ConnectionDefinitionLoader
{
    public const string BadSchema = "DBD-CONN-001";
    public const string BadAddress = "DBD-CONN-002";
    public const string WriteLoginOnReadonly = "DBD-CONN-003";
    public const string PlaintextCredential = "DBD-CONN-004";
    public const string DeniedProperty = "DBD-CONN-005";
    public const string BadSecretRef = "DBD-CONN-006";
    public const string BadLogin = "DBD-CONN-007";
    public const string TlsOptOut = "DBD-CONN-008";
    public const string SectionNotInThisFormat = "DBD-CONN-009";
    public const string CannotBeCached = "DBD-CONN-010";
    public const string BadCache = "DBD-CONN-011";
    public const string BadGrants = "DBD-CONN-012";
    public const string BadKind = "DBD-CONN-013";
    public const string KindNotKept = "DBD-CONN-014";
    public const string BadOutside = "DBD-CONN-015";
    public const string AddressHidden = "DBD-CONN-016";
    public const string WebhookFormatMismatch = "DBD-CONN-017";
    public const string ReachesAnyHost = "DBD-CONN-018";

    /// <summary>JSON Schema for editor aids, generated from the type.</summary>
    public static string JsonSchema() => JsonSchemaGenerator.ToJson(typeof(ConnectionDefinition), "https://dbdata.dev/schema/connection/1.json");

    // ---- what a program accepts: a typed group of kinds, never a default (owner decision 2026-11-11) ----

    /// <summary>Database connections only (Gateway, Sync, Build, Store, the runner's database slots): a file of another kind is refused naming the connection, its kind and the accepted group.</summary>
    public static ConnectionLoadResult LoadDatabaseConnection(string yaml, string file = "connection.yml", bool addressRequired = true) => Load(yaml, file, ConnectionKindGroup.Database, addressRequired);

    public static ConnectionLoadResult LoadDatabaseFile(string path) => LoadDatabaseConnection(File.ReadAllText(path), path);

    /// <summary>A database connection, or one reached through an ODBC proxy (<c>odbc_proxy:</c>): what a program that opens its connections through the connection API keeps (the Runner).</summary>
    public static ConnectionLoadResult LoadDatabaseOrProxyFile(string path) => Load(File.ReadAllText(path), path, ConnectionKindGroup.Database | ConnectionKindGroup.OdbcProxy);

    /// <summary>A connection a delivery channel sends through: <c>kind: smtp</c>, or <c>kind: http</c> with a <c>webhook:</c> section.</summary>
    public static ConnectionLoadResult LoadDeliveryConnection(string yaml, string file = "connection.yml", bool addressRequired = false) => Load(yaml, file, ConnectionKindGroup.Delivery, addressRequired);

    /// <summary>A chat model provider (<c>kind: model-provider</c>, purpose <c>chat</c>).</summary>
    public static ConnectionLoadResult LoadModelConnection(string yaml, string file = "connection.yml", bool addressRequired = false) => Load(yaml, file, ConnectionKindGroup.Model, addressRequired);

    /// <summary>An embedding model provider (<c>kind: model-provider</c>, purpose <c>embeddings</c>).</summary>
    public static ConnectionLoadResult LoadEmbeddingConnection(string yaml, string file = "connection.yml", bool addressRequired = false) => Load(yaml, file, ConnectionKindGroup.Embedding, addressRequired);

    /// <summary>An HTTP API a task or an agent calls as a client (<c>kind: http</c>, a webhook included).</summary>
    public static ConnectionLoadResult LoadHttpConnection(string yaml, string file = "connection.yml", bool addressRequired = false) => Load(yaml, file, ConnectionKindGroup.Http, addressRequired);

    /// <summary>A file of any kind: only for the program that keeps every connection (the console's Connections page) and for tests of the format.</summary>
    /// <summary>A vault connection (kinds <c>openbao</c>, <c>hashicorp-vault</c>, <c>azure-key-vault</c>): what a <c>vault:</c> reference names.</summary>
    public static ConnectionLoadResult LoadVaultConnection(string yaml, string file = "connection.yml") => Load(yaml, file, ConnectionKindGroup.Vault, addressRequired: false);

    public static ConnectionLoadResult LoadConnectionOfAnyKind(string yaml, string file = "connection.yml", bool addressRequired = false) => Load(yaml, file, ConnectionKindGroup.Any, addressRequired);

    public static ConnectionLoadResult LoadFileOfAnyKind(string path) => LoadConnectionOfAnyKind(File.ReadAllText(path), path);

    /// <param name="accepts">The groups of kinds this program accepts (there is no default: say which); a file of another group is refused naming the connection, its kind and what is accepted (<see cref="KindNotKept"/>).</param>
    /// <param name="addressRequired">False for a product whose connection files carry no address because the login comes from its environment (DbDataBuild: plan 13, E03); every other rule still applies.</param>
    public static ConnectionLoadResult Load(string yaml, string file, ConnectionKindGroup accepts, bool addressRequired = true)
    {
        var diags = new List<ConfigDiagnostic>();
        var root = StrictYamlReader.Read(yaml, file, diags);
        if (diags.HasErrors() || root is null) return new(null, diags);
        var declared = 1;

        // the schema key is checked first so a wrong kind is one clear error, not a cascade of unknown keys
        if (root is YamlMapping map)
        {
            var schema = map.Get("schema");
            if (schema is not YamlScalar { Value: var schemaText } || FormatOf(schemaText) is not { } format)
            {
                var at = schema ?? map;
                diags.Add(Diag(BadSchema, file, at, schema is null ? "`schema` is missing." : $"`schema` is `{(schema as YamlScalar)?.Value}`.", $"Use `schema: {ConnectionDefinition.SchemaId}`."));
                return new(null, diags);
            }
            if (format > ConnectionDefinition.CurrentVersion)
            {
                diags.Add(DefaultDiagnosticCatalog.Instance.Create(SharedCodes.SchemaVersionNewer, file, schema.Line, schema.Column,
                    $"`schema` is `{schemaText}`, but this tool understands `connection` files up to version {ConnectionDefinition.CurrentVersion}.", "Upgrade the tool; this file was written by a newer version."));
                return new(null, diags);
            }
            declared = format;
        }

        var bound = new ConfigBinder().Bind<ConnectionDefinition>(root, file);
        diags.AddRange(bound.Diagnostics);
        if (bound.Value is null || diags.HasErrors()) return new(null, diags);
        bound.Value.SchemaVersion = declared;
        Validate(bound.Value, file, bound.Sources, diags, addressRequired, accepts);
        // format 2's checks are check/1 entries (23a FQ01); format 1 has none, and a file that has them was refused above
        if (declared >= 2 && root is YamlMapping { } whole && whole.Get("checks") is { } checksNode)
            bound.Value.CheckDefinitions = DbDataKit.Quality.CheckSection.Read(checksNode, file, diags);
        return new(bound.Value, diags);
    }

    /// <summary>The number of a <c>connection/&lt;n&gt;</c> id; null for anything else (another kind, no number, zero).</summary>
    public static int? FormatOf(string? schema) =>
        schema is not null && schema.StartsWith("connection/", StringComparison.Ordinal) && int.TryParse(schema["connection/".Length..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) && n >= 1 ? n : null;

    /// <summary>The format a file's text says it is in (its <c>schema:</c> line), 1 when it does not say; used to record the format of a published data source (24a UC01).</summary>
    public static int FormatOfText(string text) =>
        System.Text.RegularExpressions.Regex.Match(text, "^schema:\\s*[\"']?(connection/[0-9]+)", System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.CultureInvariant) is { Success: true } m
            ? FormatOf(m.Groups[1].Value) ?? 1 : 1;

    /// <summary>
    /// <paramref name="text"/> with its <c>schema:</c> line set to <see cref="ConnectionDefinition.CurrentSchemaId"/>, the rest as written: what a save or a publish of a connection file that loads writes (plan 33 6d, rules 3 and 5),
    /// so a file read as <c>connection/1</c> never leaves as 1. A text with no such line is unchanged.
    /// </summary>
    public static string WithCurrentVersion(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text, "^schema:[ \\t]*[\"']?connection/[0-9]+[\"']?", "schema: " + ConnectionDefinition.CurrentSchemaId,
            System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>The semantic rules on their own, for definitions built in code.</summary>
    public static IReadOnlyList<ConfigDiagnostic> Validate(ConnectionDefinition d)
    {
        var diags = new List<ConfigDiagnostic>();
        Validate(d, "connection", new Dictionary<string, SourceInfo>(), diags);
        return diags;
    }

    private static void Validate(ConnectionDefinition d, string file, IReadOnlyDictionary<string, SourceInfo> src, List<ConfigDiagnostic> diags, bool addressRequired = true, ConnectionKindGroup accepts = ConnectionKindGroup.Any)
    {
        void Err(string code, string path, string message, string? fix = null) => diags.Add(Diag(code, file, src, path, message, fix, ConfigSeverity.Error));
        void Warn(string code, string path, string message, string? fix = null) => diags.Add(Diag(code, file, src, path, message, fix, ConfigSeverity.Warning));

        // the kind first (plan 27a IX01): a file of a kind this program does not know, or does not keep, is refused naming the file, before any rule of another kind misreads it
        if (d.Kind is not null && d.SchemaVersion < 2)
        {
            Err(SectionNotInThisFormat, "kind", "`kind` is a key of format 2 (connection/2), and this file says `schema: connection/1`.", "Set `schema: connection/2`. A program that reads only connection/1 then refuses the file by its version instead of misreading it as a database.");
            return;
        }
        if (!ConnectionKinds.IsKnown(d.KindName))
        {
            Err(BadKind, "kind", $"The connection file '{file}' is of kind `{d.Kind}`, which this program does not know.", $"The kinds are {string.Join(", ", ConnectionKinds.All.Select(k => $"`{k}`"))}; a database is the default.");
            return;
        }
        if (d.IsOutside)
        {
            if (!ConnectionKindGroups.Accepts(accepts, d))
                Err(KindNotKept, "kind", ConnectionKindGroups.Refusal(d, file, accepts), "Keep it where a program of that group keeps it (the console's Connections page keeps every kind).");
            else
                ValidateOutside(d, file, src, diags);
            return;
        }
        if (!accepts.HasFlag(ConnectionKindGroup.Database))
        {
            Err(KindNotKept, "kind", ConnectionKindGroups.Refusal(d, file, accepts), "Keep it where a program of that group keeps it (the console's Connections page keeps every kind).");
            return;
        }
        if (d.Engine.Length == 0) Err(SharedCodes.MissingKey, "engine", "Required key `engine` is missing: a database connection says which engine it is.", "Add `engine: postgres` (or sqlserver, mysql, oracle, duckdb, odbc, flightsql).");
        foreach (var (key, present) in new[] { ("endpoint", d.Endpoint is not null), ("sign_in", d.SignIn is not null), ("test_path", d.TestPath is not null), ("model_provider", d.ModelProvider is not null),
            ("endpoint_secrets", d.EndpointSecrets.Count > 0), ("webhook", d.Webhook is not null), ("smtp", d.Smtp is not null), ("file_server", d.FileServer is not null), ("object_store", d.ObjectStore is not null), ("report_catalog", d.ReportCatalog is not null), ("hosts", d.Hosts is not null), ("vault", d.Vault is not null) })
            if (present) Err(BadOutside, key, $"`{key}` belongs to an outside kind (`http`, `model-provider`, `smtp`), not to a database.", "Remove it, or say `kind: http` (and drop the database keys).");

        var logins = new (string Path, LoginSpec? Spec)[] { ("auth", d.Auth), ("read_login", d.ReadLogin), ("write_login", d.WriteLogin) };
        var viaProxy = d.OdbcProxy is not null;
        if (viaProxy) CheckOdbcProxy();

        // `address` may stand beside a connection string: it is then the host and port the string goes to (read from it when the connection is saved), which an outbound list is checked against
        int strings = (d.ConnectionString is not null ? 1 : 0) + (d.ConnectionStringSecret is not null ? 1 : 0);
        bool loginHoldsString = logins.Any(l => l.Spec?.ConnectionStringSecret is not null);
        if (strings > 1)
            Err(BadAddress, "connection_string", "Give either `connection_string` or `connection_string_secret`, not both.", "Remove one of them.");
        else if (strings == 0 && d.Address is null && !loginHoldsString && addressRequired && !viaProxy)
            Err(BadAddress, "", "The connection has no address.", "Add `address:` (host, port, database), `connection_string:` or `connection_string_secret:`.");
        if (d.Address is { Host: null, Database: null })
            Err(BadAddress, "address", "`address` needs at least a `host` or a `database`.");
        else if (d.Address is { Host: null } && strings > 0)
            Err(BadAddress, "address", "Beside a connection string, `address` is where the string goes: it needs the `host` the string names.", "Add `host` (and `port`), or remove `address`.");

        if (d.Access == AccessMode.Readonly && d.WriteLogin is not null)
            Err(WriteLoginOnReadonly, "write_login", "A read-only connection cannot have a write login.", "Remove `write_login`, or set `access: readwrite`.");

        if (d.ConnectionString is not null)
            foreach (var f in CredentialKeyDetector.FindInConnectionString(d.ConnectionString))
                Err(PlaintextCredential, "connection_string", $"The connection string contains a plaintext credential (`{f.Key}`).", "Move it to a secret and use `auth.password_secret` or `connection_string_secret`.");

        foreach (var (key, value) in d.Properties)
        {
            try { CredentialPolicy.ValidateProperties([new KeyValuePair<string, string>(key, value)]); }
            catch (ConnectionPolicyException e) { Err(DeniedProperty, "properties." + key, e.Message, "Use `address`, `auth`, `tls` or `timeouts` for this."); }
        }

        if (d.ConnectionStringSecret is not null) CheckRef(d.ConnectionStringSecret, "connection_string_secret");
        foreach (var (path, spec) in logins)
        {
            if (spec is null) continue;
            if (spec.PasswordSecret is not null) CheckRef(spec.PasswordSecret, path + ".password_secret");
            if (spec.ConnectionStringSecret is not null) CheckRef(spec.ConnectionStringSecret, path + ".connection_string_secret");
            if (spec.TokenSecret is not null) CheckRef(spec.TokenSecret, path + ".token_secret");
            CheckLogin(path, spec);
        }

        // the sections of format 2 (24a UC03): refused in a format-1 file, checked in a format-2 one
        if (d.SchemaVersion < 2)
        {
            if (d.Cache is not null) Err(SectionNotInThisFormat, "cache", "`cache` is a section of format 2 (connection/2), and this file says `schema: connection/1`.", "Set `schema: connection/2`. A program that reads only connection/1 then refuses the file by its version, which keeps it from serving the data source without the section.");
            if (d.Checks is not null) Err(SectionNotInThisFormat, "checks", "`checks` is a section of format 2 (connection/2), and this file says `schema: connection/1`.", "Set `schema: connection/2`.");
            if (d.Grants is not null) Err(SectionNotInThisFormat, "grants", "`grants` is a section of format 2 (connection/2), and this file says `schema: connection/1`.", "Set `schema: connection/2`. A program that reads only connection/1 then refuses the file by its version instead of serving the data source without the grants the definition names.");
        }
        else if (d.Cache is { } cache)
        {
            if (!CacheSection.TryParseTtl(cache.Ttl, out _, out var ttlProblem)) Err(BadCache, "cache.ttl", ttlProblem!.Replace("`ttl`", "`cache.ttl`", StringComparison.Ordinal), "Write a whole number and `s`, `m` or `h`, at most `24h`.");
            if (!CacheSection.TryParseScope(cache.Scope, out _)) Err(BadCache, "cache.scope", $"`cache.scope` is `{cache.Scope}`; it is one of {string.Join(", ", CacheSection.ScopeNames.Select(n => $"`{n}`"))}.");
            // a data source with no identity of its own (no server, no database, no connection string to read them from) has no lineage identity, which the cache's expiry on a data change is keyed by
            if (cache.Enabled && d.Address is not { Host.Length: > 0 } and not { Database.Length: > 0 } && d.ConnectionString is not { Length: > 0 })
                Err(CannotBeCached, "cache.enabled", "The cache cannot be turned on for this data source: it names no server and no database (`address`, or a `connection_string`), so it has no lineage identity to expire entries by when its data changes.",
                    "Give it an `address` (host or database) or a `connection_string`, or leave the cache off.");
        }

        if (d.SchemaVersion >= 2 && d.Grants is { } grants) CheckGrants(grants);

        if (!d.Tls.Verify) Warn(TlsOptOut, "tls.verify", "Certificate verification is off for this connection.");
        if (d.Tls.TrustServerCertificate) Warn(TlsOptOut, "tls.trust_server_certificate", "The server certificate is trusted without verification.");
        if (!d.Tls.Encrypt) Warn(TlsOptOut, "tls.encrypt", "Encryption is off for this connection.");

        // a database connection reached through an ODBC proxy keeps its engine, dialect and connection API; the proxy holds the source's address and login, so the connection's own are refused by name, and the proxy never writes
        void CheckOdbcProxy()
        {
            var p = d.OdbcProxy!;
            if (!accepts.HasFlag(ConnectionKindGroup.OdbcProxy))
            {
                Err(KindNotKept, "odbc_proxy", $"The connection '{d.Name}' (file '{file}') is reached through an ODBC proxy (`odbc_proxy`), and this program accepts the {ConnectionKindGroups.Describe(accepts)} group only: it does not read from or write to a proxy source.", "Keep it where a program that reads through the proxy keeps it (a Runner's task reads it as a database).");
                return;
            }
            if (d.SchemaVersion < 2) Err(SectionNotInThisFormat, "odbc_proxy", "`odbc_proxy` is a section of format 2 (connection/2), and this file says `schema: connection/1`.", "Set `schema: connection/2`.");
            if (!string.Equals(d.Engine, DbDataKit.Dialect.EngineNames.Odbc, StringComparison.OrdinalIgnoreCase))
                Err(BadAddress, "engine", $"The connection '{d.Name}' says `odbc_proxy`, and its engine is `{d.Engine}`: the proxy reads data sources through ODBC drivers.", "Say `engine: odbc`, or remove `odbc_proxy`.");
            if (d.Access != AccessMode.Readonly)
                Err(BadAddress, "access", $"The connection '{d.Name}' is reached through an ODBC proxy, which only reads: `access` must be `readonly`.", "Write `access: readonly`.");
            foreach (var (key, present) in new[] { ("address", d.Address is not null), ("connection_string", d.ConnectionString is not null), ("connection_string_secret", d.ConnectionStringSecret is not null),
                ("auth", d.Auth is not null), ("read_login", d.ReadLogin is not null), ("write_login", d.WriteLogin is not null) })
                if (present) Err(BadAddress, key, $"The connection '{d.Name}' is reached through an ODBC proxy, which holds the source's address and login: `{key}` is not used with `odbc_proxy`.", $"Remove `{key}`; the source and its login are on the proxy (its screen in the console).");
            // the proxy is named by the console's list of joined proxies, which gives its address and the peer its certificate names; a section written for
            // the address, the group or the pin is refused by key, so the file is changed rather than read some other way
            foreach (var (key, present) in new[] { ("address", p.Address is not null), ("group", p.Group is not null), ("certificate", p.Certificate is not null) })
                if (present)
                    Err(BadAddress, "odbc_proxy." + key, $"`odbc_proxy.{key}` of the connection '{d.Name}' (file '{file}') is no longer read: the connection names the joined proxy with `proxy:`, and the Runner takes its address from the console's list of joined servers and takes only that proxy's suite certificate.",
                        $"Remove `{key}` and write `proxy: <name>`, the name the console's Servers page lists the proxy under (such as `proxy: winsrv01`).");
        }

        void CheckGrants(GrantsSpec grants)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < grants.Groups.Count; i++)
            {
                var group = grants.Groups[i];
                if (string.IsNullOrWhiteSpace(group) || group != group.Trim() || group.Any(char.IsControl))
                    Err(BadGrants, $"grants.groups[{i}]", "A group name in `grants.groups` is empty, has leading or trailing spaces, or has control characters.", "Name a group of the identity home exactly as the home shows it.");
                else if (!seen.Add(group))
                    Err(BadGrants, $"grants.groups[{i}]", $"The group `{group}` is listed twice in `grants.groups` (names match ignoring case).", "Remove the repeated name.");
            }
            if (grants.Everyone && grants.Groups.Count > 0)
                Err(BadGrants, "grants.everyone", "`grants` opens the data source to everyone and also names groups; the groups would mean nothing.", "Remove `everyone`, or remove `groups`.");
        }

        void CheckRef(string text, string path)
        {
            if (!SecretRef.TryParse(text, out _, out string? error)) Err(BadSecretRef, path, $"`{path}` is not a secret reference: {error}", "Use secret:, env:, file:, keyring: or dpapi:.");
        }

        void CheckLogin(string path, LoginSpec spec)
        {
            switch (spec.Mode)
            {
                case AuthMode.Sql:
                    if (spec.ConnectionStringSecret is null && (string.IsNullOrWhiteSpace(spec.User) || spec.PasswordSecret is null))
                        Err(BadLogin, path, "A `sql` login needs `user` and `password_secret` (or `connection_string_secret`).");
                    break;
                case AuthMode.Token:
                    if (spec.TokenSecret is null) Err(BadLogin, path, "A `token` login needs `token_secret`.");
                    break;
                default:
                    if (spec.PasswordSecret is not null || spec.TokenSecret is not null)
                        Err(BadLogin, path, $"A `{spec.Mode.ToString().ToLowerInvariant()}` login does not take a password or token.");
                    break;
            }
            if (spec.KerberosAccount is not null)
            {
                if (spec.Mode != AuthMode.Integrated)
                    Err(BadLogin, path + ".kerberos_account", $"`kerberos_account` names the Kerberos account an `integrated` login signs in as; this login is `{spec.Mode.ToString().ToLowerInvariant()}`.", "Write `mode: integrated`, or remove `kerberos_account`.");
                else if (DbDataKit.Dialect.EngineNames.Canonical(d.Engine) is not (DbDataKit.Dialect.EngineNames.SqlServer or DbDataKit.Dialect.EngineNames.Postgres))
                    Err(BadLogin, path + ".kerberos_account", $"A Kerberos account signs in to SQL Server and PostgreSQL; this connection's engine is `{d.Engine}`.", "Remove `kerberos_account`, or use a login of the engine's own.");
                if (spec.ConnectionStringSecret is not null)
                    Err(BadLogin, path + ".kerberos_account", "A login with `kerberos_account` signs in with the account's ticket; a whole connection string brings its own login.", "Remove `connection_string_secret` from this login.");
            }
        }
    }

    /// <summary>The rules of the kinds that are not a database (plan 27a IX01): an endpoint, secret references for what signs in, and for a model provider its section.</summary>
    private static void ValidateOutside(ConnectionDefinition d, string file, IReadOnlyDictionary<string, SourceInfo> src, List<ConfigDiagnostic> diags)
    {
        void Err(string path, string message, string? fix = null) => diags.Add(Diag(BadOutside, file, src, path, message, fix, ConfigSeverity.Error));
        void Warn(string path, string message, string? fix = null, string code = TlsOptOut) => diags.Add(Diag(code, file, src, path, message, fix, ConfigSeverity.Warning));
        void CheckRef(string? text, string path)
        {
            if (text is not null && !SecretRef.TryParse(text, out _, out var error))
                diags.Add(Diag(BadSecretRef, file, src, path, $"`{path}` is not a secret reference: {error}", "Use secret:, env:, file:, dpapi: or vault: (a key is never written in the file).", ConfigSeverity.Error));
        }

        foreach (var (key, present) in new[]
        {
            ("engine", d.Engine.Length > 0), ("dialect", d.Dialect is not null), ("address", d.Address is not null), ("connection_string", d.ConnectionString is not null), ("connection_string_secret", d.ConnectionStringSecret is not null),
            ("auth", d.Auth is not null), ("read_login", d.ReadLogin is not null), ("write_login", d.WriteLogin is not null), ("cache", d.Cache is not null), ("checks", d.Checks is not null), ("grants", d.Grants is not null),
        })
            if (present) Err(key, $"`{key}` is a key of a database connection; a `{d.KindName}` connection has an `endpoint` and `sign_in`.", $"Remove `{key}`.");

        // an address is an http(s) one with no user name, password or query: a key is never part of it
        if (ConnectionKinds.IsFileServer(d.KindName))
        {
            foreach (var (key, present) in new[] { ("endpoint", d.Endpoint is not null), ("endpoint_secrets", d.EndpointSecrets.Count > 0), ("webhook", d.Webhook is not null), ("model_provider", d.ModelProvider is not null), ("test_path", d.TestPath is not null), ("smtp", d.Smtp is not null) })
                if (present) Err(key, $"`{key}` does not belong to a `{d.KindName}` connection: the server is `file_server.host`.", $"Remove `{key}`.");
            CheckFileServer();
        }
        else if (d.KindName == ConnectionKinds.Smtp)
        {
            foreach (var (key, present) in new[] { ("endpoint", d.Endpoint is not null), ("endpoint_secrets", d.EndpointSecrets.Count > 0), ("webhook", d.Webhook is not null), ("model_provider", d.ModelProvider is not null), ("test_path", d.TestPath is not null) })
                if (present) Err(key, $"`{key}` does not belong to a `smtp` connection: the mail server is `smtp.host`.", $"Remove `{key}`.");
            CheckSmtp();
        }
        else
        {
            if (d.OdbcProxy is not null) Err("odbc_proxy", "`odbc_proxy` belongs to a database connection of engine `odbc`, not to an outside kind.", "Remove it.");
            if (d.Smtp is not null) Err("smtp", "`smtp` belongs to the kind `smtp`.", "Remove it, or say `kind: smtp`.");
            if (d.FileServer is not null) Err("file_server", "`file_server` belongs to the kinds `sftp`, `scp`, `ftps` and `smb`.", "Remove it, or say `kind: sftp`.");
            if (d.ReportCatalog is not null && d.KindName != ConnectionKinds.ReportCatalog) Err("report_catalog", "`report_catalog` belongs to the kind `report-catalog`.", "Remove it, or say `kind: report-catalog`.");
            if (d.ObjectStore is not null && !ConnectionKinds.IsObjectStore(d.KindName)) Err("object_store", "`object_store` belongs to the kinds `s3` and `azure-blob`.", "Remove it, or say `kind: s3`.");
            if (d.Vault is not null && !ConnectionKinds.IsVault(d.KindName)) Err("vault", "`vault` belongs to the kinds `openbao`, `hashicorp-vault` and `azure-key-vault`.", "Remove it, or say `kind: openbao`.");
            string? endpoint = d.Endpoint ?? (d.ModelProvider is { Provider: var p } ? ModelProviderSpec.DefaultEndpoint(p) : null);
            if (d.KindName == ConnectionKinds.ModelProvider && d.ModelProvider?.Provider == ModelProviderSpec.External)
            {
                // the model of an external connection runs in the outside agent, which the console never calls: the connection has no address
                if (d.Endpoint is not null) Err("endpoint", "An external model connection has no `endpoint`: its model runs in the outside agent, which the console never calls.", "Remove `endpoint`.");
                if (d.EndpointSecrets.Count > 0) Err("endpoint_secrets", "An external model connection has no `endpoint`, so there is nothing to bind.", "Remove `endpoint_secrets`.");
            }
            else if (d.KindName == ConnectionKinds.ModelProvider && d.ModelProvider?.Provider == ModelProviderSpec.BuiltIn)
            {
                // the built-in model runs in the process of the server that holds its files: nothing is called over the network
                if (d.Endpoint is not null) Err("endpoint", "A built-in model connection has no `endpoint`: its model runs in the process of the server that holds its files.", "Remove `endpoint`.");
                if (d.EndpointSecrets.Count > 0) Err("endpoint_secrets", "A built-in model connection has no `endpoint`, so there is nothing to bind.", "Remove `endpoint_secrets`.");
            }
            else if (endpoint is null)
            {
                if (d.EndpointSecrets.Count > 0) Err("endpoint_secrets", "`endpoint_secrets` binds the placeholders of `endpoint`, and there is none.", "Write the address as a template: `endpoint: https://hooks.example.com/services/{token}`.");
                Err("endpoint", d.KindName == ConnectionKinds.Http ? "A `http` connection needs an `endpoint`." : d.KindName == ConnectionKinds.ReportCatalog ? "A `report-catalog` connection needs an `endpoint`: the address of the report server's web portal (`https://reports.example.com/Reports`)." : ConnectionKinds.IsObjectStore(d.KindName) ? $"A `{d.KindName}` connection needs an `endpoint`: the address of the service (`https://s3.eu-west-1.amazonaws.com`, `https://account.blob.core.windows.net`)." : ConnectionKinds.IsVault(d.KindName) ? $"A `{d.KindName}` connection needs an `endpoint`: the address of the vault (`https://vault.example.com:8200`, `https://myvault.vault.azure.net`)." : "A model provider of this kind has no default address: write `endpoint`.", "Write the address, such as `endpoint: https://api.example.com/v1`; a secret part of it is a `{placeholder}` bound in `endpoint_secrets`.");
            }
            else if (EndpointTemplate.IsHidden(endpoint))
            {
                if (d.EndpointSecrets.Count > 0) Err("endpoint_secrets", "`endpoint` is wholly a secret reference, so there is no placeholder to bind.", "Remove `endpoint_secrets`, or write the visible address with `{placeholders}`.");
                Warn("endpoint", "The whole address is a secret (shown as \"address hidden\"): what the connection reaches cannot be read, and the private-address check cannot see it. Prefer the address with its secret part as a `{placeholder}` bound in `endpoint_secrets`.", null, AddressHidden);
            }
            else
            {
                foreach (var (path, message) in EndpointTemplate.Problems(endpoint)) Err(path, message, "A key, token or signature is never written in the address: bind it in `endpoint_secrets` (or `sign_in`).");
                if (d.Endpoint is not null)
                    foreach (var (path, message) in EndpointTemplate.BindingProblems(endpoint, d.EndpointSecrets)) Err(path, message);
            }
        }

        if (d.SignIn is { } s) CheckSignIn(s);
        if (d.TestPath is { } testPath && (testPath.Contains("://", StringComparison.Ordinal) || testPath.Contains('?', StringComparison.Ordinal) || testPath.Contains('#', StringComparison.Ordinal) || testPath.Contains("..", StringComparison.Ordinal) || testPath.Any(char.IsWhiteSpace)))
            Err("test_path", "`test_path` is an address beneath the endpoint, such as `/v1/ping`: no scheme, no query, no `..`, no spaces.", "A key is never part of an address: it is `sign_in.key_secret`.");
        if (d.KindName == ConnectionKinds.Http)
        {
            if (d.ModelProvider is not null) Err("model_provider", "`model_provider` belongs to the kind `model-provider`.", "Remove it.");
            CheckWebhook();
            CheckHosts();
        }
        else if (d.Hosts is not null) Err("hosts", "`hosts` belongs to the kind `http`: the other kinds reach the one server their file names.", "Remove it.");
        else if (d.KindName == ConnectionKinds.ModelProvider)
        {
            if (d.Webhook is not null) Err("webhook", "`webhook` belongs to the kind `http`.", "Remove it.");
            CheckModelProvider();
        }
        else if (d.Webhook is not null) Err("webhook", "`webhook` belongs to the kind `http`.", "Remove it.");
        if (d.KindName == ConnectionKinds.ReportCatalog)
        {
            if (d.TestPath is not null) Err("test_path", "`test_path` belongs to the kind `http`; Test of a report catalog reads the catalog's folders.", "Remove it.");
            if (d.ModelProvider is not null) Err("model_provider", "`model_provider` belongs to the kind `model-provider`.", "Remove it.");
            CheckReportCatalog();
        }
        if (ConnectionKinds.IsVault(d.KindName))
        {
            if (d.TestPath is not null) Err("test_path", "`test_path` belongs to the kind `http`; Test of a vault signs in to it.", "Remove it.");
            if (d.ModelProvider is not null) Err("model_provider", "`model_provider` belongs to the kind `model-provider`.", "Remove it.");
            CheckVault();
        }
        if (ConnectionKinds.IsObjectStore(d.KindName))
        {
            if (d.TestPath is not null) Err("test_path", "`test_path` belongs to the kind `http`; Test of an object store lists the bucket.", "Remove it.");
            if (d.ModelProvider is not null) Err("model_provider", "`model_provider` belongs to the kind `model-provider`.", "Remove it.");
            CheckObjectStore();
        }

        if (!d.Tls.Verify) diags.Add(Diag(TlsOptOut, file, src, "tls.verify", "Certificate verification is off for this connection.", null, ConfigSeverity.Warning));
        if (d.Tls.TrustServerCertificate) diags.Add(Diag(TlsOptOut, file, src, "tls.trust_server_certificate", "The server certificate is trusted without verification.", null, ConfigSeverity.Warning));
        if (!d.Tls.Encrypt) diags.Add(Diag(TlsOptOut, file, src, "tls.encrypt", "Encryption is off for this connection.", null, ConfigSeverity.Warning));

        void CheckSignIn(SignInSpec s)
        {
            CheckRef(s.KeySecret, "sign_in.key_secret");
            CheckRef(s.PasswordSecret, "sign_in.password_secret");
            CheckRef(s.ClientSecretSecret, "sign_in.client_secret_secret");
            CheckRef(s.CertificateSecret, "sign_in.certificate_secret");
            CheckRef(s.CertificatePasswordSecret, "sign_in.certificate_password_secret");
            CheckRef(s.RefreshTokenSecret, "sign_in.refresh_token_secret");
            CheckRef(s.PrivateKeySecret, "sign_in.private_key_secret");
            CheckRef(s.PassphraseSecret, "sign_in.passphrase_secret");
            if (s.Method != "ssh_key")
                foreach (var (key, present) in new[] { ("private_key_secret", s.PrivateKeySecret is not null), ("passphrase_secret", s.PassphraseSecret is not null) })
                    if (present) Err("sign_in." + key, $"`{key}` belongs to `sign_in.method: ssh_key`.", $"Remove `{key}`.");
            if (s.KerberosAccount is not null && s.Method != "integrated")
                Err("sign_in.kerberos_account", $"`kerberos_account` names the Kerberos account `sign_in.method: integrated` signs in as; this connection signs in with `{s.Method}`.", "Write `method: integrated`, or remove `kerberos_account`.");
            if (s.Method != "oauth2_authorization_code")
                foreach (var (key, present) in new[] { ("authorize_url", s.AuthorizeUrl is not null), ("revoke_url", s.RevokeUrl is not null), ("refresh_token_secret", s.RefreshTokenSecret is not null) })
                    if (present) Err("sign_in." + key, $"`{key}` belongs to `sign_in.method: oauth2_authorization_code`.", $"Remove `{key}`.");
            void Needs(string key, bool given) { if (!given) Err("sign_in." + key, $"`sign_in.method: {s.Method}` needs `{key}`."); }
            void NoOthers(params (string Key, bool Present)[] keys)
            {
                foreach (var (key, present) in keys) if (present) Err("sign_in." + key, $"`{key}` does not belong to `sign_in.method: {s.Method}`.", $"Remove `{key}`.");
            }
            switch (s.Method)
            {
                case "none":
                    NoOthers(("key_secret", s.KeySecret is not null), ("user", s.User is not null), ("password_secret", s.PasswordSecret is not null), ("token_url", s.TokenUrl is not null), ("client_id", s.ClientId is not null),
                        ("client_secret_secret", s.ClientSecretSecret is not null), ("certificate_file", s.CertificateFile is not null), ("certificate_secret", s.CertificateSecret is not null));
                    break;
                case "api_key":
                    Needs("key_secret", s.KeySecret is not null);
                    NoOthers(("user", s.User is not null), ("password_secret", s.PasswordSecret is not null), ("token_url", s.TokenUrl is not null), ("client_secret_secret", s.ClientSecretSecret is not null), ("certificate_file", s.CertificateFile is not null));
                    if (s.Name is { } n && (n.Length == 0 || n.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c == ':'))) Err("sign_in.name", "`name` is a header or query parameter name: no spaces, no colon.");
                    if (s.In == "query" && s.Prefix is not null) Err("sign_in.prefix", "`prefix` is for a header; a query parameter holds the key as it is.");
                    break;
                case "basic":
                    Needs("user", !string.IsNullOrWhiteSpace(s.User));
                    Needs("password_secret", s.PasswordSecret is not null);
                    NoOthers(("key_secret", s.KeySecret is not null), ("token_url", s.TokenUrl is not null), ("client_secret_secret", s.ClientSecretSecret is not null), ("certificate_file", s.CertificateFile is not null));
                    break;
                case "oauth2_client_credentials":
                    Needs("token_url", s.TokenUrl is not null);
                    Needs("client_id", !string.IsNullOrWhiteSpace(s.ClientId));
                    Needs("client_secret_secret", s.ClientSecretSecret is not null);
                    if (s.TokenUrl is not null && !IsSafeAddress(s.TokenUrl)) Err("sign_in.token_url", "`token_url` is an http or https address with no user name, password or query in it.");
                    NoOthers(("key_secret", s.KeySecret is not null), ("password_secret", s.PasswordSecret is not null), ("certificate_file", s.CertificateFile is not null));
                    break;
                case "oauth2_authorization_code":
                    Needs("authorize_url", s.AuthorizeUrl is not null);
                    Needs("token_url", s.TokenUrl is not null);
                    Needs("client_id", !string.IsNullOrWhiteSpace(s.ClientId));
                    Needs("refresh_token_secret", s.RefreshTokenSecret is not null);
                    foreach (var (key, url) in new[] { ("authorize_url", s.AuthorizeUrl), ("token_url", s.TokenUrl), ("revoke_url", s.RevokeUrl) })
                        if (url is not null && !IsSafeAddress(url)) Err("sign_in." + key, $"`{key}` is an http or https address with no user name, password or query in it.");
                    NoOthers(("key_secret", s.KeySecret is not null), ("user", s.User is not null), ("password_secret", s.PasswordSecret is not null), ("certificate_file", s.CertificateFile is not null), ("certificate_secret", s.CertificateSecret is not null));
                    break;
                case "access_key":
                    if (d.KindName != ConnectionKinds.S3) Err("sign_in.method", "`access_key` signs in to the kind `s3`.", "Use another method for this kind.");
                    Needs("user", !string.IsNullOrWhiteSpace(s.User));
                    Needs("password_secret", s.PasswordSecret is not null);
                    NoOthers(("key_secret", s.KeySecret is not null), ("token_url", s.TokenUrl is not null), ("client_secret_secret", s.ClientSecretSecret is not null), ("certificate_file", s.CertificateFile is not null));
                    break;
                case "shared_key":
                    if (d.KindName != ConnectionKinds.AzureBlob) Err("sign_in.method", "`shared_key` signs in to the kind `azure-blob`.", "Use another method for this kind.");
                    Needs("user", !string.IsNullOrWhiteSpace(s.User));
                    Needs("key_secret", s.KeySecret is not null);
                    NoOthers(("password_secret", s.PasswordSecret is not null), ("token_url", s.TokenUrl is not null), ("client_secret_secret", s.ClientSecretSecret is not null), ("certificate_file", s.CertificateFile is not null));
                    break;
                case "sas_token":
                    if (d.KindName != ConnectionKinds.AzureBlob) Err("sign_in.method", "`sas_token` signs in to the kind `azure-blob`.", "Use another method for this kind.");
                    Needs("key_secret", s.KeySecret is not null);
                    NoOthers(("user", s.User is not null), ("password_secret", s.PasswordSecret is not null), ("token_url", s.TokenUrl is not null), ("client_secret_secret", s.ClientSecretSecret is not null), ("certificate_file", s.CertificateFile is not null));
                    break;
                case "windows":
                    if (d.KindName != ConnectionKinds.ReportCatalog) Err("sign_in.method", "`windows` signs in to the kind `report-catalog`.", "Use another method for this kind.");
                    Needs("user", !string.IsNullOrWhiteSpace(s.User));
                    Needs("password_secret", s.PasswordSecret is not null);
                    NoOthers(("key_secret", s.KeySecret is not null), ("token_url", s.TokenUrl is not null), ("client_secret_secret", s.ClientSecretSecret is not null), ("certificate_file", s.CertificateFile is not null), ("certificate_secret", s.CertificateSecret is not null));
                    break;
                case "integrated":
                    if (d.KindName is not (ConnectionKinds.ReportCatalog or ConnectionKinds.Http or ConnectionKinds.AzureKeyVault)) Err("sign_in.method", "`integrated` signs in to the kinds `http`, `report-catalog` and `azure-key-vault`.", "Use another method for this kind.");
                    NoOthers(("key_secret", s.KeySecret is not null), ("user", s.User is not null), ("password_secret", s.PasswordSecret is not null), ("token_url", s.TokenUrl is not null), ("client_secret_secret", s.ClientSecretSecret is not null), ("certificate_file", s.CertificateFile is not null), ("certificate_secret", s.CertificateSecret is not null));
                    break;
                case "kerberos":
                    if (d.KindName != ConnectionKinds.Smb) Err("sign_in.method", "`kerberos` signs in to the kind `smb`.", "Use another method for this kind.");
                    NoOthers(("key_secret", s.KeySecret is not null), ("user", s.User is not null), ("password_secret", s.PasswordSecret is not null), ("token_url", s.TokenUrl is not null), ("client_secret_secret", s.ClientSecretSecret is not null), ("certificate_file", s.CertificateFile is not null), ("certificate_secret", s.CertificateSecret is not null));
                    break;
                case "ssh_key":
                    if (!ConnectionKinds.IsFileServer(d.KindName)) Err("sign_in.method", "`ssh_key` signs in to the kinds `sftp` and `scp`.", "Use another method for this kind.");
                    Needs("user", !string.IsNullOrWhiteSpace(s.User));
                    Needs("private_key_secret", s.PrivateKeySecret is not null);
                    NoOthers(("key_secret", s.KeySecret is not null), ("password_secret", s.PasswordSecret is not null), ("token_url", s.TokenUrl is not null), ("client_secret_secret", s.ClientSecretSecret is not null), ("certificate_file", s.CertificateFile is not null), ("certificate_secret", s.CertificateSecret is not null));
                    break;
                case "signed_webhook":
                    Needs("key_secret", s.KeySecret is not null);
                    NoOthers(("user", s.User is not null), ("password_secret", s.PasswordSecret is not null), ("token_url", s.TokenUrl is not null), ("client_secret_secret", s.ClientSecretSecret is not null), ("certificate_file", s.CertificateFile is not null), ("certificate_secret", s.CertificateSecret is not null));
                    if (s.Name is { } hn && (hn.Length == 0 || hn.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c == ':'))) Err("sign_in.name", "`name` is a header name: no spaces, no colon.");
                    break;
                case "client_certificate" when ConnectionKinds.IsVault(d.KindName):
                    // a service signs in to a vault with its own suite certificate: the file names no certificate and no secret
                    NoOthers(("certificate_file", s.CertificateFile is not null), ("certificate_secret", s.CertificateSecret is not null), ("certificate_password_secret", s.CertificatePasswordSecret is not null), ("key_secret", s.KeySecret is not null), ("user", s.User is not null), ("password_secret", s.PasswordSecret is not null), ("token_url", s.TokenUrl is not null), ("client_secret_secret", s.ClientSecretSecret is not null));
                    break;
                case "client_certificate":
                    if ((s.CertificateFile is null) == (s.CertificateSecret is null)) Err("sign_in", "`sign_in.method: client_certificate` needs one of `certificate_file` and `certificate_secret`.", "Give the PKCS#12 file, or a secret that holds it as Base64.");
                    NoOthers(("key_secret", s.KeySecret is not null), ("user", s.User is not null), ("password_secret", s.PasswordSecret is not null), ("token_url", s.TokenUrl is not null), ("client_secret_secret", s.ClientSecretSecret is not null));
                    break;
            }
        }

        void CheckWebhook()
        {
            if (d.Webhook is not { } w)
            {
                if (d.SignIn?.Method == "signed_webhook") Err("sign_in.method", "`signed_webhook` signs what a delivery channel posts: it needs a `webhook:` section (`format: signed`).", "Add `webhook: { format: signed }`.");
                return;
            }
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < w.AllowPrivate.Count; i++)
            {
                var entry = w.AllowPrivate[i];
                if (string.IsNullOrWhiteSpace(entry) || entry != entry.Trim() || entry.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))) Err($"webhook.allow_private[{i}]", "An entry of `allow_private` is a host name, an address or a range such as `10.1.0.0/16`, with no spaces.");
                else if (entry.Contains('/', StringComparison.Ordinal) && !CidrOk(entry)) Err($"webhook.allow_private[{i}]", $"`{entry}` is not a range such as `10.1.0.0/16`.");
                else if (!seen.Add(entry)) Err($"webhook.allow_private[{i}]", $"`{entry}` is listed twice.");
            }
            if (d.Endpoint is { } shown && !EndpointTemplate.IsHidden(shown) && Uri.TryCreate(System.Text.RegularExpressions.Regex.Replace(shown, @"\{[A-Za-z][A-Za-z0-9_]*\}", "x"), UriKind.Absolute, out var shownUri)
                && WebhookPatterns.ServiceOfHost(shownUri.Host) is { Format: { } expected } known && expected != w.Format)
                Warn("webhook.format", $"The address is {known.Service}'s, which takes `format: {expected}`, and this webhook says `format: {w.Format}`.", $"Set `format: {expected}`, or check the address.", WebhookFormatMismatch);
            var method = d.SignIn?.Method ?? "none";
            if (w.Format == "signed" && method != "signed_webhook") Err("sign_in.method", "A `signed` webhook is signed with the shared secret: `sign_in: { method: signed_webhook, key_secret: ... }`.", "Store the shared secret and write its reference.");
            if (w.Format is "slack" or "teams" && method != "none") Err("sign_in.method", $"A `{w.Format}` webhook takes no sign-in: the token is in its address (a placeholder of `endpoint`).", "Remove `sign_in`.");
        }

        // the hosts an API connection reaches besides its endpoint's (Design: docs/integrations.md#which-hosts-an-http-connection-may-reach)
        void CheckHosts()
        {
            if (d.Hosts is not { } h) return;
            if (d.Webhook is not null) { Err("hosts", "`hosts` belongs to an API connection; a webhook posts to its one address.", "Remove `hosts`."); return; }
            Uri? endpoint = d.Endpoint is { } e && !EndpointTemplate.IsHidden(e) && Uri.TryCreate(System.Text.RegularExpressions.Regex.Replace(e, @"\{[A-Za-z][A-Za-z0-9_]*\}", "x"), UriKind.Absolute, out var u) ? u : null;
            List<HttpAddressPattern> Entries(string key, List<string> list, bool anyAllowed)
            {
                var read = new List<HttpAddressPattern>();
                for (var i = 0; i < list.Count; i++)
                {
                    var (pattern, problem) = HttpAddressPattern.Parse(list[i], anyAllowed);
                    if (problem is not null) Err($"hosts.{key}[{i}]", problem, "An entry is a full address pattern: `https://files.vendor-cdn.net`, `https://*.blob.core.windows.net`, `https://files.vendor-cdn.net:8443/exports/*`.");
                    else if (read.Contains(pattern!)) Err($"hosts.{key}[{i}]", $"`{list[i]}` is listed twice in `hosts.{key}`.");
                    else read.Add(pattern!);
                }
                return read;
            }
            var extra = Entries("extra", h.Extra, anyAllowed: true);
            Entries("deny", h.Deny, anyAllowed: false);
            Entries("sign_in", h.SignIn, anyAllowed: false);
            for (var i = 0; i < h.Deny.Count; i++)
                if (endpoint is not null && HttpAddressPattern.Parse(h.Deny[i], false).Pattern is { } denied && denied.Covers(endpoint))
                    Err($"hosts.deny[{i}]", $"`{h.Deny[i]}` denies the endpoint's own address `{endpoint.GetLeftPart(UriPartial.Path)}`, so the connection could reach nothing.", "Remove the entry, or narrow it.");
            var endpointPattern = endpoint is null ? null : new HttpAddressPattern(endpoint.Scheme, HttpHostList.Normal(endpoint.Host), endpoint.IsDefaultPort ? null : endpoint.Port, null);
            for (var i = 0; i < h.SignIn.Count; i++)
            {
                if (HttpAddressPattern.Parse(h.SignIn[i], false).Pattern is not { } signIn) continue;
                var reached = endpointPattern?.Contains(signIn) == true || extra.Any(x => x.Contains(signIn));
                if (!reached) Err($"hosts.sign_in[{i}]", $"`{h.SignIn[i]}` gets the sign-in but is not an address the connection reaches.", $"Add `{h.SignIn[i]}` to `hosts.extra` too, or remove it from `hosts.sign_in`.");
            }
            if (HttpHostList.IsOpenSpec(h))
                Warn("hosts.extra", "This connection reaches any host (`*`). It opens only where an administrator allows open connections: on a Runner, `connections.allow_any_host: true` in its `server.yaml`.",
                    "List the addresses the API sends the job to instead, such as `extra: [\"https://files.vendor-cdn.net\"]`.", ReachesAnyHost);
        }

        void CheckVault()
        {
            var openBao = ConnectionKinds.SpeaksOpenBao(d.KindName);
            if (d.Vault is { } v)
            {
                if (!openBao)
                    foreach (var (key, present) in new[] { ("mount", v.Mount is not null), ("namespace", v.Namespace is not null), ("auth_mount", v.AuthMount is not null), ("role", v.Role is not null) })
                        if (present) Err("vault." + key, $"`{key}` belongs to the kinds `openbao` and `hashicorp-vault`; an Azure Key Vault keeps its secrets by name.", $"Remove `{key}`.");
                if (v.Role is not null && d.SignIn?.Method != "client_certificate") Err("vault.role", "`role` is the role of the certificate sign-in (`sign_in.method: client_certificate`).", "Remove `role`.");
                if (v.Cache != "off" && !CacheSection.TryParseTtl(v.Cache, out _, out var problem)) Err("vault.cache", $"`cache` is `off` or a time such as `5m`: {problem}");
            }
            if (d.EndpointSecrets.Count > 0) Err("endpoint_secrets", "The address of a vault has no secret part.", "Remove `endpoint_secrets`; the vault's sign-in is `sign_in`.");
            if (d.Endpoint is { } address)
            {
                if (EndpointTemplate.IsHidden(address)) Err("endpoint", "The address of a vault is written as itself, not as a secret.", "Write the vault's address, such as `https://vault.example.com:8200`.");
                else if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") || uri.UserInfo.Length > 0 || uri.Query.Length > 1 || uri.Fragment.Length > 1)
                    Err("endpoint", "The address of a vault is an https address with no user name, password, query or fragment.", "Write it as `https://vault.example.com:8200`.");
                else if (uri.Scheme == "http" && !IsLoopbackHost(uri.Host))
                    Err("endpoint", "The address of a vault is https: a token or a secret read over plain http travels in clear text. Plain http is taken only on this machine's loopback address.", "Write `https://`.");
            }
            var method = d.SignIn?.Method ?? "none";
            // a service signs in with what it is, never with a secret kept for the vault: its suite certificate, or in Azure its managed identity
            if (openBao && method != "client_certificate")
                Err("sign_in.method", $"A `{d.KindName}` connection signs in with `client_certificate`: the service's own suite certificate, which the vault's certificate sign-in trusts. A token, an AppRole secret or a password kept for the vault is not taken.", "Write `sign_in: {{ method: client_certificate }}`.");
            if (!openBao && method != "integrated")
                Err("sign_in.method", $"An `azure-key-vault` connection signs in with `integrated`: the managed identity of the Azure machine the service runs on. A client secret kept for the vault is not taken, not `{method}`.", "Write `sign_in: {{ method: integrated }}`.");
            if (d.KindName == ConnectionKinds.OpenBao && d.Vault?.Zone is null)
                Err("vault.zone", "An `openbao` connection names its zone: a node's certificate must name the same zone, or the service does not connect.", "Write `vault: { zone: main }`.");
            if (d.KindName != ConnectionKinds.OpenBao && d.Vault?.Zone is not null)
                Err("vault.zone", "`zone` belongs to the kind `openbao`: the vaults the suite runs.", "Remove `zone`.");
        }

        void CheckReportCatalog()
        {
            if (d.ReportCatalog is not { } r) { Err("report_catalog", "A `report-catalog` connection needs a `report_catalog` section: which report server it is.", "Write `report_catalog: { provider: ssrs }`."); return; }
            if (r.Provider is not ("ssrs" or "pbirs")) Err("report_catalog.provider", $"`provider` is `ssrs` or `pbirs`, not `{r.Provider}`.");
            if (r.Name is { } n && !System.Text.RegularExpressions.Regex.IsMatch(n, "^[A-Za-z][A-Za-z0-9_-]{0,31}$")) Err("report_catalog.name", "`name` prefixes the keys of the items: a letter, then letters, digits, dashes and underscores (at most 32).");
            if (r.ReportServerAddress is { } ra && !IsSafeAddress(ra)) Err("report_catalog.report_server_address", "`report_server_address` is an http or https address with no user name, password or query in it.");
            if (d.Endpoint is { } address && !EndpointTemplate.IsHidden(address) && Uri.TryCreate(address, UriKind.Absolute, out var addressUri) && (addressUri.Query.Length > 1 || addressUri.Fragment.Length > 1))
                Err("endpoint", "The address of a report server has no query or fragment: a key is `sign_in`.", "Remove everything from the `?`.");
            var method = d.SignIn?.Method ?? "none";
            if (method is not ("none" or "basic" or "api_key" or "oauth2_client_credentials" or "client_certificate" or "windows" or "integrated"))
                Err("sign_in.method", $"A `report-catalog` connection signs in with `windows` (NTLM or Negotiate: the service account's `user` and `password_secret`), `integrated` (the identity the host runs as, no key), `basic`, `api_key`, `oauth2_client_credentials`, `client_certificate`, or `none`, not `{method}`.");
            if (d.Endpoint is { } ep && !EndpointTemplate.IsHidden(ep) && Uri.TryCreate(ep, UriKind.Absolute, out var uri) && uri.Scheme == "http" && !IsLoopbackHost(uri.Host) && method != "none")
                Warn("endpoint", method is "windows" or "integrated" ? "The address is plain http: NTLM and Negotiate protect the password, but the catalog itself travels in clear text." : "The address is plain http: the service account's credentials travel in clear text.", null, TlsOptOut);
        }

        void CheckObjectStore()
        {
            if (d.ObjectStore is not { } o) { Err("object_store", $"A `{d.KindName}` connection needs an `object_store` section: the {(d.KindName == ConnectionKinds.S3 ? "bucket" : "container")}.", "Write `object_store: { bucket: my-bucket }`."); return; }
            var s3 = d.KindName == ConnectionKinds.S3;
            if (string.IsNullOrWhiteSpace(o.Bucket) || o.Bucket.Any(c => char.IsWhiteSpace(c) || c is '/' or '\\' or '?' or '#' or ':')) Err("object_store.bucket", $"`bucket` is the name of the {(s3 ? "bucket" : "container")}, nothing else.");
            if (o.Prefix.StartsWith('/') || o.Prefix.Split('/').Contains("..") || o.Prefix.Any(char.IsControl)) Err("object_store.prefix", "`prefix` is a folder in the bucket (`incoming/`): not starting with `/`, no `..`.");
            if (!s3 && (o.PathStyle || o.Region != "us-east-1")) Err("object_store", "`region` and `path_style` belong to the kind `s3`.", "Remove them.");
            if (d.Endpoint is { } address && !EndpointTemplate.IsHidden(address) && Uri.TryCreate(address, UriKind.Absolute, out var addressUri) && (addressUri.Query.Length > 1 || addressUri.Fragment.Length > 1))
                Err("endpoint", "The address of an object store has no query or fragment: a key or token is `sign_in` (a SAS token is `sign_in.key_secret`).", "Remove everything from the `?`.");
            var method = d.SignIn?.Method ?? "none";
            if (s3 && method is not ("access_key" or "none")) Err("sign_in.method", $"An `s3` connection signs in with `access_key` (the access key id as `user`, the secret access key as `password_secret`), or `none` for a public bucket, not `{method}`.");
            if (!s3 && method is not ("shared_key" or "sas_token" or "none")) Err("sign_in.method", $"An `azure-blob` connection signs in with `shared_key` (the account name as `user`, the account key as `key_secret`), `sas_token` (the token as `key_secret`), or `none` for a public container, not `{method}`.");
            if (d.Endpoint is { } ep && !EndpointTemplate.IsHidden(ep) && Uri.TryCreate(ep, UriKind.Absolute, out var uri) && uri.Scheme == "http" && !IsLoopbackHost(uri.Host) && method != "none")
                Warn("endpoint", "The address is plain http: the keys sign each request, but the data and the signature travel in clear text.", null, TlsOptOut);
        }

        void CheckFileServer()
        {
            if (d.FileServer is not { } f) { Err("file_server", $"A `{d.KindName}` connection needs a `file_server` section: the host, and what the server is pinned to.", "Write `file_server: { host: files.example.com }`."); return; }
            if (string.IsNullOrWhiteSpace(f.Host) || f.Host.Any(c => char.IsWhiteSpace(c) || c is '/' or '@' or ':'))
                Err("file_server.host", "`file_server.host` is the server's name or address, nothing else (the port is `file_server.port`).");
            if (!f.Root.StartsWith('/') || f.Root.Split('/').Contains("..") || f.Root.Any(char.IsControl)) Err("file_server.root", "`file_server.root` is an absolute folder such as `/` or `/upload`, with no `..`.");
            var ssh = d.KindName is ConnectionKinds.Sftp or ConnectionKinds.Scp;
            var smb = d.KindName == ConnectionKinds.Smb;
            if (f.Share is not null && !smb) Err("file_server.share", "`share` belongs to the kind `smb`.", "Remove it.");
            if (smb)
            {
                if (string.IsNullOrWhiteSpace(f.Share) || f.Share.Any(c => char.IsWhiteSpace(c) || c is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|'))
                    Err("file_server.share", "An SMB connection names the share on the server (`share: data`): no slashes, no spaces.", "The address is `\\\\host\\share`; `root` is the folder in it.");
                if (f.Port is not null) Err("file_server.port", "A Windows share is reached on port 445: a UNC address has no port.", "Remove `port`.");
                if (f.HostKeys.Count > 0 || f.CertificateSha256.Count > 0 || f.FtpsMode != "explicit") Err("file_server", "`host_keys`, `certificate_sha256` and `ftps_mode` do not belong to an SMB connection: the server is known by Windows (its name, and Kerberos proving it).", "Remove them.");
                if (System.Net.IPAddress.TryParse(f.Host, out _))
                    diags.Add(Diag(BadOutside, file, src, "file_server.host", "An address makes Windows sign in with NTLM instead of Kerberos (a Kerberos ticket is for a server's name). Use the server's DNS name.", null, ConfigSeverity.Warning));
            }
            else if (ssh)
            {
                for (var i = 0; i < f.HostKeys.Count; i++)
                    if (!System.Text.RegularExpressions.Regex.IsMatch(f.HostKeys[i], "^SHA256:[A-Za-z0-9+/]{43}$"))
                        Err($"file_server.host_keys[{i}]", "A host key is pinned by its fingerprint as `ssh-keygen -lf` prints it: `SHA256:` and 43 base64 characters.", "Run Test without a pin: it names the fingerprint the server shows.");
                if (f.HostKeys.Count == 0 && d.Tls.EffectiveVerify)
                    Err("file_server.host_keys", "An SSH server is known by its host key: pin it, or a changed (or forged) server cannot be told from the real one.", "Write `host_keys: [\"SHA256:...\"]` (Test shows the fingerprint the server presents), or `tls: { verify: false }` to take any key on purpose.");
                if (f.CertificateSha256.Count > 0) Err("file_server.certificate_sha256", "`certificate_sha256` belongs to the kind `ftps`.", "Pin an SSH server with `host_keys`.");
                if (f.FtpsMode != "explicit") Err("file_server.ftps_mode", "`ftps_mode` belongs to the kind `ftps`.", "Remove it.");
            }
            else
            {
                for (var i = 0; i < f.CertificateSha256.Count; i++)
                    if (!System.Text.RegularExpressions.Regex.IsMatch(f.CertificateSha256[i], "^[0-9A-Fa-f]{64}$"))
                        Err($"file_server.certificate_sha256[{i}]", "A certificate is pinned by its SHA-256: 64 hex digits.", "Run Test without a pin: it names the fingerprint the server shows.");
                if (f.HostKeys.Count > 0) Err("file_server.host_keys", "`host_keys` belongs to the kinds `sftp` and `scp`.", "Pin an FTPS server with `certificate_sha256`, or `tls.ca_file`.");
            }

            var method = d.SignIn?.Method ?? "none";
            if (smb && method != "kerberos") Err("sign_in.method", $"An `smb` connection signs in with `kerberos`: the Windows identity of the process that runs it (no secret), not `{method}`.", "Write `sign_in: { method: kerberos }`.");
            if (ssh && method is not ("basic" or "ssh_key")) Err("sign_in.method", $"A `{d.KindName}` connection signs in with `ssh_key` (a private key held as a secret) or `basic` (user and `password_secret`), not `{method}`.");
            if (!ssh && !smb && method is not ("basic" or "none")) Err("sign_in.method", $"An `ftps` connection signs in with `basic` (user and `password_secret`), or `none` for an anonymous server, not `{method}`.");
        }

        void CheckSmtp()
        {
            if (d.Smtp is not { } m) { Err("smtp", "A `smtp` connection needs an `smtp` section: the host and the sender address.", "Write `smtp: { host: smtp.example.com, sender: noreply@example.com }`."); return; }
            if (string.IsNullOrWhiteSpace(m.Host) || m.Host.Any(c => char.IsWhiteSpace(c) || c is '/' or '@')) Err("smtp.host", "`smtp.host` is the mail server's name or address, nothing else.");
            if (!System.Net.Mail.MailAddress.TryCreate(m.Sender, out _)) Err("smtp.sender", "`smtp.sender` is an address: `ana@example.com` or `Name <ana@example.com>`.");
            if (m.Tls == "none" && !m.AllowPlainText && !IsLoopbackHost(m.Host))
                Err("smtp.tls", "`tls: none` sends mail, and a login, in clear text; it is allowed only to this machine (`localhost`, `127.0.0.1`, `::1`).", "Use `starttls` or `implicit`, or say `allow_plain_text: true` for a relay on a network you trust.");
            if (m.AllowPlainText && m.Tls != "none") Err("smtp.allow_plain_text", "`allow_plain_text` goes with `tls: none`.", "Remove it.");
            if (m.TrustedCertificate is { } cert && string.IsNullOrWhiteSpace(cert)) Err("smtp.trusted_certificate", "`smtp.trusted_certificate` is the path of a certificate file.");
            var method = d.SignIn?.Method ?? "none";
            if (method is not ("none" or "basic")) Err("sign_in.method", $"A mail server signs in with `basic` (user and `password_secret`) or `none`, not `{method}`.");
            if (m.Tls == "none" && method == "basic" && !IsLoopbackHost(m.Host)) Warn("smtp.tls", "A login is sent without TLS.");
        }

        void CheckModelProvider()
        {
            if (d.TestPath is not null) Err("test_path", "`test_path` belongs to the kind `http`; a model provider is tested per model.", "Remove it.");
            if (d.ModelProvider is not { } m) { Err("model_provider", "A `model-provider` connection needs a `model_provider` section: the provider, and the models it allows.", "Write `model_provider: { provider: anthropic, models: [ { id: ..., window: 200000 } ] }`."); return; }
            if (m.Provider == ModelProviderSpec.External) { CheckExternal(m); return; }
            if (m.Provider == ModelProviderSpec.BuiltIn) { CheckBuiltIn(m); return; }
            if (m.Provider == "openai-compatible" && m.Locality is null) Err("model_provider.locality", "`locality` is missing: say whether this server is `cloud` or `local`.", "The install policy treats a cloud provider differently (data rules, fallback).");
            if (m.Models.Count == 0) Err("model_provider.models", "`models` is a list of at least one model the provider allows.", "Write `models: [ { id: <the provider's model id>, window: 200000 } ]`.");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < m.Models.Count; i++)
            {
                var id = m.Models[i].Id;
                if (id.Length > 120 || id.Any(char.IsWhiteSpace)) Err($"model_provider.models[{i}].id", "A model id is the provider's own name for it, with no spaces.");
                else if (!seen.Add(id)) Err($"model_provider.models[{i}].id", $"`{id}` is listed more than once.");
            }
            var auth = d.SignIn?.Method ?? "none";
            if (auth is not ("none" or "api_key")) Err("sign_in.method", $"A model provider signs in with `api_key` or `none`, not `{auth}`.");
            if (auth == "api_key" && m.AuthStyle == "none") Err("sign_in.method", "`auth_style: none` and an api key contradict each other.");
            if (auth == "none" && m.Provider is "anthropic" or "openai" or "foundry" && m.AuthStyle != "none")
                Err("sign_in", $"A {m.Provider} provider needs `sign_in: {{ method: api_key, key_secret: ... }}`: the reference of the key (`secret:<name>` or `env:<NAME>`).", "Store the key with the console's secrets and write its reference; a key is never typed into the file.");
        }

        // a built-in model connection: the product runs the model from files it keeps, so it has no address and no key, and today's built-in models embed only
        void CheckBuiltIn(ModelProviderSpec m)
        {
            if (m.Purpose != "embeddings") Err("model_provider.purpose", "A built-in model connection is for embeddings: the built-in models embed text and do not chat.", "Write `purpose: embeddings`.");
            if (m.Locality == "cloud") Err("model_provider.locality", "A built-in model runs in the product's own process, so it is `local`.", "Remove `locality`, or write `local`.");
            if (m.AuthStyle is not null) Err("model_provider.auth_style", "A built-in model connection has no key, so no `auth_style`.", "Remove `auth_style`.");
            if (d.SignIn is not null) Err("sign_in", "A built-in model connection has no `sign_in`: nothing outside the product is called.", "Remove `sign_in`.");
            if (m.Models.Count == 0) Err("model_provider.models", "`models` lists the built-in models the connection allows.", "Write `models: [ { id: all-minilm-l6-v2 } ]`.");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < m.Models.Count; i++)
                if (!seen.Add(m.Models[i].Id)) Err($"model_provider.models[{i}].id", $"`{m.Models[i].Id}` is listed more than once.");
        }

        // an external model connection: a person registers an outside agent's MCP client through it, and it says only where that agent's model runs
        void CheckExternal(ModelProviderSpec m)
        {
            if (m.Locality is null) Err("model_provider.locality", "`locality` is missing: say whether the model of the outside agents that connect through this connection runs in the cloud (`cloud`) or on your own machines (`local`).", "The agent data rules match an outside agent by its connection's locality (`model-location`).");
            if (m.Models.Count > 0) Err("model_provider.models", "An external model connection lists no models: the outside agent picks its own.", "Remove `models`.");
            if (m.Purpose != "chat") Err("model_provider.purpose", "An external model connection is for outside agents, not for embeddings.", "Remove `purpose`.");
            if (m.AuthStyle is not null) Err("model_provider.auth_style", "An external model connection has no key, so no `auth_style`.", "Remove `auth_style`.");
            if (d.SignIn is not null) Err("sign_in", "An external model connection has no `sign_in`: an outside agent signs in with a token of the MCP client a person registers through this connection.", "Remove `sign_in`.");
        }
    }

    private static bool IsLoopbackHost(string host) =>
        string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase) || (System.Net.IPAddress.TryParse(host.Trim('[', ']'), out var address) && System.Net.IPAddress.IsLoopback(address));

    private static bool CidrOk(string entry)
    {
        var slash = entry.IndexOf('/', StringComparison.Ordinal);
        return System.Net.IPAddress.TryParse(entry[..slash], out var network) && int.TryParse(entry[(slash + 1)..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var bits)
            && bits <= (network.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork ? 32 : 128);
    }

    /// <summary>An http or https address with no user name, password or query: where a key never belongs.</summary>
    public static bool IsSafeAddress(string text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query);

    private static ConfigDiagnostic Diag(string code, string file, YamlNode at, string message, string? fix) =>
        new(code, ConfigSeverity.Error, file, at.Line, at.Column, message, fix);

    private static ConfigDiagnostic Diag(string code, string file, IReadOnlyDictionary<string, SourceInfo> src, string path, string message, string? fix, ConfigSeverity severity)
    {
        // a key that is not in the document (a default) falls back to its parent, then to the top
        var p = path;
        while (true)
        {
            if (src.TryGetValue(p + "#key", out var k)) return new(code, severity, file, k.Line, k.Column, message, fix) { KeyPath = path };
            if (src.TryGetValue(p, out var s)) return new(code, severity, file, s.Line, s.Column, message, fix) { KeyPath = path };
            int i = p.LastIndexOf('.');
            if (i < 0) break;
            p = p[..i];
        }
        return new(code, severity, file, 0, 0, message, fix) { KeyPath = path };
    }
}

/// <summary>
/// The groups of connection kinds a program accepts when it loads a connection (owner decision 2026-11-11): a loader names its group, and a file of another group is refused naming the connection, its kind and the group accepted. A kind belongs to one group;
/// an <c>http</c> connection with a <c>webhook:</c> section is a <see cref="Delivery"/> connection and is also an <see cref="Http"/> one.
/// </summary>
[Flags]
public enum ConnectionKindGroup
{
    None = 0,

    /// <summary>A database (the default <c>kind</c>).</summary>
    Database = 1,

    /// <summary>Something a delivery channel sends through: <c>smtp</c>, or <c>http</c> with a <c>webhook:</c> section.</summary>
    Delivery = 2,

    /// <summary>A model provider whose purpose is <c>chat</c>.</summary>
    Model = 4,

    /// <summary>A model provider whose purpose is <c>embeddings</c>.</summary>
    Embedding = 8,

    /// <summary>An HTTP API used as a client.</summary>
    Http = 16,

    /// <summary>A place that keeps files (plan 27a IX04 to IX06): <c>sftp</c>, <c>scp</c>, <c>ftps</c>, later SMB and object storage.</summary>
    FileStore = 32,

    /// <summary>An external report server (plan 32 RC01): <c>report-catalog</c>.</summary>
    ReportCatalog = 64,

    /// <summary>A vault the suite reads secrets from: <c>openbao</c>, <c>hashicorp-vault</c>, <c>azure-key-vault</c>.</summary>
    Vault = 256,

    /// <summary>A database connection reached through an ODBC proxy (<c>odbc_proxy:</c>), which a program accepts besides the database group when it opens connections through the connection API (the Runner's hosted connections). Sync, Build, the Store and the Gateway's data sources do not.</summary>
    OdbcProxy = 128,

    /// <summary>Every outside system.</summary>
    Outside = Delivery | Model | Embedding | Http | FileStore | ReportCatalog | Vault,

    /// <summary>Every kind: the program that keeps all connections.</summary>
    Any = Database | Outside | OdbcProxy,
}

public static class ConnectionKindGroups
{
    /// <summary>The group a definition belongs to (for an <c>http</c> webhook, <see cref="ConnectionKindGroup.Delivery"/>; see <see cref="Accepts"/> for the rule that it is an HTTP client too).</summary>
    public static ConnectionKindGroup Of(ConnectionDefinition d) => d.KindName switch
    {
        ConnectionKinds.Smtp => ConnectionKindGroup.Delivery,
        ConnectionKinds.Sftp or ConnectionKinds.Scp or ConnectionKinds.Ftps or ConnectionKinds.Smb or ConnectionKinds.S3 or ConnectionKinds.AzureBlob => ConnectionKindGroup.FileStore,
        ConnectionKinds.ReportCatalog => ConnectionKindGroup.ReportCatalog,
        ConnectionKinds.OpenBao or ConnectionKinds.HashiCorpVault or ConnectionKinds.AzureKeyVault => ConnectionKindGroup.Vault,
        ConnectionKinds.Http => d.Webhook is not null ? ConnectionKindGroup.Delivery : ConnectionKindGroup.Http,
        ConnectionKinds.ModelProvider => d.ModelProvider?.Purpose == "embeddings" ? ConnectionKindGroup.Embedding : ConnectionKindGroup.Model,
        _ => ConnectionKindGroup.Database,
    };

    /// <summary>Whether a program that accepts <paramref name="accepts"/> accepts the definition (a webhook is accepted by a delivery group and by an HTTP one).</summary>
    public static bool Accepts(ConnectionKindGroup accepts, ConnectionDefinition d) =>
        accepts.HasFlag(Of(d)) || (d.KindName == ConnectionKinds.Http && accepts.HasFlag(ConnectionKindGroup.Http));

    public static string Describe(ConnectionKindGroup group)
    {
        var names = new List<string>();
        if (group.HasFlag(ConnectionKindGroup.Database)) names.Add("database");
        if (group.HasFlag(ConnectionKindGroup.Delivery)) names.Add("delivery (`kind: smtp`, or `kind: http` with a `webhook:` section)");
        if (group.HasFlag(ConnectionKindGroup.Model)) names.Add("chat model provider");
        if (group.HasFlag(ConnectionKindGroup.Embedding)) names.Add("embedding model provider");
        if (group.HasFlag(ConnectionKindGroup.Http)) names.Add("HTTP API (`kind: http`)");
        if (group.HasFlag(ConnectionKindGroup.FileStore)) names.Add("file store (`kind: sftp`, `scp`, `ftps`, `smb`, `s3`, `azure-blob`)");
        if (group.HasFlag(ConnectionKindGroup.ReportCatalog)) names.Add("report catalog (`kind: report-catalog`)");
        if (group.HasFlag(ConnectionKindGroup.Vault)) names.Add("vault (`kind: openbao`, `hashicorp-vault`, `azure-key-vault`)");
        if (group.HasFlag(ConnectionKindGroup.OdbcProxy)) names.Add("database reached through an ODBC proxy (`odbc_proxy:`)");
        return names.Count == 0 ? "none" : string.Join(" or ", names);
    }

    public static string Refusal(ConnectionDefinition d, string file, ConnectionKindGroup accepts) =>
        $"The connection '{d.Name}' (file '{file}') is of kind `{d.KindName}`{(d.KindName == ConnectionKinds.ModelProvider ? $" (purpose {d.ModelProvider?.Purpose ?? "chat"})" : "")}, and this program accepts the {Describe(accepts)} group only.";
}
