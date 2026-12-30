using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DbDataKit.Secrets;
using DbDataKit.Secrets.Windows;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Secrets;
using DbDataGateway.Server.Tls;
using DbDataGateway.Tests.Support;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataGateway.Tests.Auth;

/// <summary>Each reference scheme, the plain-value warning and the RequireReferencedSecrets switch.</summary>
public sealed class SecretReferenceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dbgateway-secrets-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> _envVars = [];
    private readonly CaptureLoggerProvider _logs = new();

    public SecretReferenceTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        foreach (var v in _envVars) Environment.SetEnvironmentVariable(v, null);
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private string Env(string value, string? name = null)
    {
        name ??= "DBDATAKIT_TEST_" + Guid.NewGuid().ToString("N");
        Environment.SetEnvironmentVariable(name, value);
        _envVars.Add(name);
        return name;
    }

    private string SecretFile(string value)
    {
        string path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllText(path, value + Environment.NewLine);
        return path;
    }

    private (SecretsRuntime Runtime, Redactor Redactor) Runtime(bool require = false, DbDataKit.Secrets.Vault.VaultProviderOptions? vault = null)
    {
        var options = new GatewayOptions { DataDirectory = _dir, RequireReferencedSecrets = require };
        var redactor = new Redactor();
        var factory = LoggerFactory.Create(b => b.AddProvider(_logs));
        return (new SecretsRuntime(redactor, new StaticMonitor(options), factory, vault: vault), redactor);
    }

    [Fact]
    public void Env_reference_as_the_whole_connection_string()
    {
        var (runtime, redactor) = Runtime();
        string name = Env("Server=db;Password=whole-env-pw;Database=d");
        Assert.Equal("Server=db;Password=whole-env-pw;Database=d", runtime.ResolveConnectionString("k", "env:" + name, EngineNames.SqlServer));
        Assert.Equal("failed with ***", redactor.Redact("failed with whole-env-pw")); // the password inside a whole-string secret is registered too
    }

    [Fact]
    public void Env_reference_as_the_password_part()
    {
        var (runtime, redactor) = Runtime();
        string name = Env("part-env-pw");
        string resolved = runtime.ResolveConnectionString("k", $"Server=db;User Id=u;Password=env:{name};Database=d", EngineNames.SqlServer);
        Assert.Equal("Server=db;User Id=u;Password=part-env-pw;Database=d", resolved);
        Assert.Equal("login failed ***", redactor.Redact("login failed part-env-pw"));
    }

    [Fact]
    public async Task A_vault_read_that_fails_says_why_in_the_error_and_the_log()
    {
        await using var vault = await DbDataKit.Testing.Vault.FakeVault.StartAsync();
        Directory.CreateDirectory(Path.Combine(_dir, "vaults"));
        File.WriteAllText(Path.Combine(_dir, "vaults", "corp.yaml"), $"schema: connection/2\nkind: azure-key-vault\nname: corp\nendpoint: {vault.Address}\nsign_in:\n  method: integrated\n");
        var (runtime, _) = Runtime(vault: new() { ManagedIdentityEndpoint = new Uri(vault.Address + "/metadata/identity/oauth2/token") });

        var refused = Assert.Throws<SecretConfigurationException>(() => runtime.ResolveSecret("k", "vault:corp/no-such-secret"));

        var why = Assert.IsType<DbDataKit.Secrets.Vault.VaultReadException>(refused.InnerException);
        Assert.Contains(why.Message, refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Vault_reference_as_the_password_part_reads_a_vault_connection_in_the_data_directory()
    {
        await using var vault = await DbDataKit.Testing.Vault.FakeVault.StartAsync();
        vault.PutAzure("db-erp", "vault-pw");
        Directory.CreateDirectory(Path.Combine(_dir, "vaults"));
        File.WriteAllText(Path.Combine(_dir, "vaults", "corp.yaml"), $"schema: connection/2\nkind: azure-key-vault\nname: corp\nendpoint: {vault.Address}\nsign_in:\n  method: integrated\n");
        var (runtime, redactor) = Runtime(vault: new() { ManagedIdentityEndpoint = new Uri(vault.Address + "/metadata/identity/oauth2/token") });

        Assert.Equal("Server=db;User Id=u;Password=vault-pw;Database=d", runtime.ResolveConnectionString("k", "Server=db;User Id=u;Password=vault:corp/db-erp;Database=d", EngineNames.SqlServer));
        Assert.Equal("login failed ***", redactor.Redact("login failed vault-pw"));
    }

    [Fact]
    public void File_reference_whole_string_and_password_part()
    {
        var (runtime, _) = Runtime();
        string whole = SecretFile("Server=db;Pwd=from-file");
        string pw = SecretFile("file-pw");
        Assert.Equal("Server=db;Pwd=from-file", runtime.ResolveConnectionString("k", "file:" + whole, EngineNames.SqlServer));
        Assert.Equal("Driver={X};PWD=file-pw", runtime.ResolveConnectionString("k", $"Driver={{X}};PWD=file:{pw}", EngineNames.Odbc));
    }

    [Fact]
    public void Secret_name_reference_maps_to_an_environment_variable()
    {
        var (runtime, _) = Runtime();
        Env("named-pw", EnvSecretProvider.VariableNameFor("dbdatakit:gateway:datasource:erp"));
        Assert.Equal("Server=db;Password=named-pw",
            runtime.ResolveConnectionString("k", "Server=db;Password=secret:dbdatakit:gateway:datasource:erp", EngineNames.SqlServer));
    }

    [Fact]
    public void Dpapi_reference_inline_blob()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "DPAPI is Windows only");
        var (runtime, _) = Runtime();
        string blob = ProtectForTest("dpapi-pw");
        Assert.Equal("Server=db;Password=dpapi-pw", runtime.ResolveConnectionString("k", "Server=db;Password=" + blob, EngineNames.SqlServer));
        Assert.Equal("dpapi-pw", runtime.ResolveSecret("k", blob));
    }

    private static string ProtectForTest(string secret)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        using var value = SecretValue.From(secret);
        return DpapiProtector.ToInlineRef(value, SecretsRuntime.DpapiEntropy, DataProtectionScope.LocalMachine);
    }

    [Fact]
    public void Values_that_need_quoting_are_quoted_for_the_provider()
    {
        var (runtime, _) = Runtime();
        string name = Env("a;b=c");
        Assert.Equal("Driver={X};PWD={a;b=c}", runtime.ResolveConnectionString("k", $"Driver={{X}};PWD=env:{name}", EngineNames.Odbc));
        Assert.Equal("Server=s;Password=\"a;b=c\"", runtime.ResolveConnectionString("k", $"Server=s;Password=env:{name}", EngineNames.SqlServer));
    }

    [Fact]
    public void Plain_values_keep_working_and_warn_once_naming_the_key_but_not_the_value()
    {
        var (runtime, _) = Runtime();
        const string cs = "Server=db;User Id=u;Password=literal-sentinel-pw";
        Assert.Equal(cs, runtime.ResolveConnectionString("Gateway:DataSources:erp:ConnectionString", cs, EngineNames.SqlServer));
        Assert.Equal(cs, runtime.ResolveConnectionString("Gateway:DataSources:erp:ConnectionString", cs, EngineNames.SqlServer));
        Assert.Equal("pfx-pw", runtime.ResolveSecret("Gateway:Tls:CertificatePassword", "pfx-pw"));

        var warnings = _logs.Lines.Where(l => l.Level == LogLevel.Warning).Select(l => l.Text).ToList();
        Assert.Equal(2, warnings.Count);
        Assert.Contains("Gateway:DataSources:erp:ConnectionString (Password)", warnings[0]);
        Assert.Contains("Gateway:Tls:CertificatePassword", warnings[1]);
        Assert.DoesNotContain(_logs.Lines, l => l.Text.Contains("literal-sentinel-pw") || l.Text.Contains("pfx-pw"));
    }

    [Fact]
    public void Connection_strings_without_a_password_do_not_warn()
    {
        var (runtime, _) = Runtime();
        runtime.ResolveConnectionString("k", "Server=db;Trusted_Connection=yes;Authentication=ActiveDirectoryPassword", EngineNames.SqlServer);
        Assert.Empty(_logs.Lines);
    }

    [Fact]
    public void RequireReferencedSecrets_turns_the_warning_into_a_failure()
    {
        var (runtime, _) = Runtime(require: true);
        var ex = Assert.Throws<PlainSecretNotAllowedException>(() =>
            runtime.ResolveConnectionString("Gateway:DataSources:erp:ConnectionString", "Server=db;Password=literal-sentinel-pw", EngineNames.SqlServer));
        Assert.Contains("Gateway:DataSources:erp:ConnectionString", ex.Message);
        Assert.DoesNotContain("literal-sentinel-pw", ex.Message);
        Assert.Throws<PlainSecretNotAllowedException>(() => runtime.ResolveSecret("Gateway:Tls:CertificatePassword", "x-pw"));

        string name = Env("fine");
        Assert.Equal("Server=db;Password=fine", runtime.ResolveConnectionString("k", $"Server=db;Password=env:{name}", EngineNames.SqlServer));
        Assert.Equal("fine", runtime.ResolveSecret("k", "env:" + name));
    }

    [Fact]
    public void Unresolvable_references_name_the_reference_and_the_key()
    {
        var (runtime, _) = Runtime();
        var ex = Assert.Throws<SecretConfigurationException>(() =>
            runtime.ResolveConnectionString("Gateway:DataSources:erp:ConnectionString", "Server=db;Password=env:DBDATAKIT_TEST_DOES_NOT_EXIST", EngineNames.SqlServer));
        Assert.Equal("Gateway:DataSources:erp:ConnectionString", ex.ConfigKey);
        Assert.Contains("env:DBDATAKIT_TEST_DOES_NOT_EXIST", ex.Message);
    }

    [Fact]
    public void Startup_validation_lists_every_literal_when_references_are_required()
    {
        var (runtime, _) = Runtime(require: true);
        var options = new GatewayOptions
        {
            RequireReferencedSecrets = true,
            DataSources =
            {
                ["a"] = new DataSourceOptions { Provider = EngineNames.SqlServer, ConnectionString = "Server=s;Password=lit-a" },
                ["b"] = new DataSourceOptions { Provider = EngineNames.SqlServer, ConnectionString = "Server=s;Trusted_Connection=yes" },
            },
            Tls = { CertificatePassword = "lit-pfx" },
        };
        var ex = Assert.Throws<PlainSecretNotAllowedException>(() => runtime.ValidateStartup(options));
        Assert.Contains("Gateway:DataSources:a:ConnectionString", ex.Message);
        Assert.Contains("Gateway:Tls:CertificatePassword", ex.Message);
        Assert.DoesNotContain("Gateway:DataSources:b", ex.Message);
        Assert.DoesNotContain("lit-a", ex.Message);
        Assert.DoesNotContain("lit-pfx", ex.Message);
    }

    [Fact]
    public void Certificate_password_may_be_a_reference()
    {
        var (runtime, _) = Runtime();
        string name = Env("pfx-reference-pw");
        string pfx = Path.Combine(_dir, "t.pfx");
        using (var key = System.Security.Cryptography.RSA.Create(2048))
        {
            var request = new CertificateRequest("CN=localhost", key, System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1);
            using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
            File.WriteAllBytes(pfx, cert.Export(X509ContentType.Pfx, "pfx-reference-pw"));
        }

        var options = new GatewayOptions { DataDirectory = _dir, Tls = { Mode = TlsMode.File, CertificatePath = pfx, CertificatePassword = "env:" + name } };
        using var loaded = GatewayTls.Load(options, _dir, NullLogger.Instance, secrets: runtime)!;
        Assert.True(loaded.HasPrivateKey);
    }
}
