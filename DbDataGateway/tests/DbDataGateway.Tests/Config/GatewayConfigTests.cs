using DbDataKit.Config;
using DbDataKit.Config.Testing;
using DbDataKit.Config.Yaml;
using DbDataGateway.Data;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Data;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataGateway.Tests.Config;

/// <summary>The golden configuration corpus: every valid shape validates, every invalid class fails with the key path and a precise message.</summary>
public sealed class GoldenCorpusTests
{
    public static IEnumerable<object[]> Valid() => ConfigTestSupport.GoldenCases("valid-");
    public static IEnumerable<object[]> Invalid() => ConfigTestSupport.GoldenCases("invalid-");

    [Fact]
    public void Corpus_is_present() => Assert.True(ConfigTestSupport.GoldenCases("").Count() >= 30);

    [Theory]
    [MemberData(nameof(Valid))]
    public void Valid_files_validate(string name)
    {
        var load = ConfigTestSupport.LoadFile(Path.Combine(ConfigTestSupport.GoldenDirectory, name + ".json"));
        // Off Windows a 32-bit (Bitness x86) source and Windows password sign-in are refused (WindowsOnlySettingsTests); those are the only errors a valid file may have.
        bool onlyWindowsOnly = !OperatingSystem.IsWindows() && load.Diagnostics.Where(d => d.Severity == ConfigSeverity.Error).All(d => (d.KeyPath ?? "").EndsWith(".Bitness", StringComparison.Ordinal) || d.KeyPath == "Auth.Windows");
        Assert.True(load.Ok || onlyWindowsOnly, ConfigTestSupport.Format(load));
    }

    [Theory]
    [MemberData(nameof(Invalid))]
    public void Invalid_files_fail_with_the_expected_messages(string name)
    {
        var load = ConfigTestSupport.LoadFile(Path.Combine(ConfigTestSupport.GoldenDirectory, name + ".json"));
        string text = ConfigTestSupport.Format(load);
        Assert.False(load.Ok, "expected errors, got:\n" + text);
        foreach (var line in File.ReadAllLines(Path.Combine(ConfigTestSupport.GoldenDirectory, name + ".expected")).Where(l => l.Length > 0))
            Assert.True(text.Contains(line, StringComparison.Ordinal), $"'{line}' not found in:\n{text}");
        Assert.Throws<GatewayConfigException>(() => load.ValueOrThrow());
    }

    [Fact]
    public void Unknown_keys_name_the_file_and_line()
    {
        var load = ConfigTestSupport.LoadFile(Path.Combine(ConfigTestSupport.GoldenDirectory, "invalid-unknown-key.json"));
        var d = Assert.Single(load.Diagnostics, x => x.Code == "DBP-104");
        Assert.EndsWith("invalid-unknown-key.json", d.Path);
        Assert.Equal(3, d.Line);
        Assert.Equal("Management.Enabld", d.KeyPath);
    }

    [Fact]
    public void Every_problem_is_reported_in_one_pass()
    {
        var load = ConfigTestSupport.LoadFile(Path.Combine(ConfigTestSupport.GoldenDirectory, "invalid-multiple-errors-reported-together.json"));
        Assert.True(load.Diagnostics.Count(d => d.Severity == ConfigSeverity.Error) >= 2);
    }

    [Fact]
    public void Unknown_keys_are_tolerated_only_when_asked_for()
    {
        const string json = """{ "Gateway": { "FlightSql": { "Listen": "https://127.0.0.1:9100" }, "Management": { "Enabld": 1 }, "FromTheFuture": true } }""";
        Assert.False(ConfigTestSupport.LoadJson(json).Ok);

        foreach (var load in new[]
        {
            ConfigTestSupport.LoadJson(json, new GatewayConfigLoadOptions { AllowUnknownKeys = true }),
            ConfigTestSupport.LoadJson("""{ "Gateway": { "AllowUnknownKeys": true, "FromTheFuture": 1, "Management": { "Enabld": 1 } } }"""),
        })
        {
            Assert.True(load.Ok, ConfigTestSupport.Format(load));
            Assert.Contains(load.Diagnostics, d => d.Code == "DBP-104" && d.Severity == ConfigSeverity.Warning);
        }
    }

    [Fact]
    public void Errors_never_print_secret_values()
    {
        const string secret = "TOPSECRET-VALUE-91c";
        var load = ConfigTestSupport.LoadJson($$"""{ "Gateway": { "Tls": { "Mode": "File", "CertificatePassword": "{{secret}}" }, "Auth": { "Jwt": { "SigningKey": "{{secret}}" } }, "Bogus": "{{secret}}" } }""");
        Assert.False(load.Ok);
        Assert.DoesNotContain(secret, ConfigTestSupport.Format(load));
    }
}

public sealed class ShippedFilesTests
{
    private static string Shipped(string name) => Path.Combine(AppContext.BaseDirectory, name);

    [Fact]
    public void The_starter_settings_file_install_writes_validates_with_schema_2()
    {
        using var config = TempConfig.Create(("server.yaml", GatewayConfigFile.Starter));
        var load = LoadDirectory(config.Directory);
        Assert.True(load.Ok, ConfigTestSupport.Format(load));
        Assert.Equal(2, load.Value!.SchemaVersion);
        Assert.Empty(load.Diagnostics);
    }

    private static GatewayConfigLoad LoadDirectory(string directory) =>
        ConfigTestSupport.LoadDirectory(directory);

    [Fact]
    public void Shipped_example_directory_validates_file_by_file()
    {
        // The example is written for the Windows service (C:\data\parquet, ...), and the shared absolute-path check rejects a
        // Windows path elsewhere. Windows validates it; the starter settings file is validated on every platform above.
        Assert.SkipUnless(OperatingSystem.IsWindows(), "The shipped example uses Windows paths");
        var load = LoadDirectory(Shipped("config.example"));
        Assert.True(load.Ok, ConfigTestSupport.Format(load));
        var o = load.Value!;
        Assert.Equal(2, o.SchemaVersion);
        Assert.Equal(["erp", "lake", "legacy", "scratch", "warehouse"], o.DataSources.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("x86", o.DataSources["legacy"].Bitness);
        Assert.Equal(ClassifierMode.Strict, o.DataSources["erp"].Classifier);
        Assert.Equal(20, o.DataSources["erp"].MaxConcurrentQueries);
        Assert.Equal([@"C:\data\parquet"], o.DataSources["lake"].AllowedDirectories);
        Assert.Equal(@"Data Source=C:\data\scratch.duckdb", o.DataSources["scratch"].ConnectionString);
        Assert.Equal(["finance-reporting"], o.DataSources["erp"].Groups);
        Assert.True(o.DataSources["erp"].Default);
        Assert.True(o.DataSources["scratch"].Everyone);
        Assert.Empty(o.DataSources["warehouse"].Groups);   // pass-through: the database decides
        Assert.Equal(30, o.Auth.SessionIdleMinutes);
    }

    [Fact]
    public void Shipped_example_directory_reads_on_every_platform_and_names_its_files()
    {
        // Off Windows the path check rejects the example's Windows paths; those are the only errors it may have.
        var load = LoadDirectory(Shipped("config.example"));
        Assert.All(load.Diagnostics.Where(d => d.Severity == ConfigSeverity.Error), d => Assert.True((d.Path ?? "").EndsWith("lake.yaml", StringComparison.Ordinal) || (d.KeyPath ?? "").EndsWith(".Bitness", StringComparison.Ordinal), d.Path + " " + d.KeyPath));
        Assert.NotNull(load.Value);
        Assert.Equal(["erp", "lake", "legacy", "scratch", "warehouse"], load.Value!.DataSources.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["finance-reporting"], load.Value.DataSources["erp"].Groups);
        Assert.True(load.Value.DataSources["scratch"].Everyone);
        Assert.Equal(30, load.Value.Auth.SessionIdleMinutes);
        Assert.Equal(@"Data Source=C:\data\scratch.duckdb", load.Value.DataSources["scratch"].ConnectionString);
        Assert.Equal([@"C:\data\parquet"], load.Value.DataSources["lake"].AllowedDirectories);
    }

    [Fact]
    public void A_pascal_case_file_without_a_version_is_read_as_the_current_version_with_the_strict_classifier()
    {
        // PascalCase keys and no SchemaVersion; Flight SQL's listener is under FlightSql
        // (a top-level Listen is refused, which ListenerPinningTests checks).
        var load = ConfigTestSupport.LoadJson("""
            { "Gateway": {
                "FlightSql": { "Listen": "https://0.0.0.0:8815" },
                "Tls": { "Mode": "SelfSigned" },
                "Compression": { "Mode": "Arrow", "Codec": "zstd", "Level": 3, "AllowClientOverride": true },
                "Auth": { "SessionIdleMinutes": 30, "SessionMaxHours": 12, "AllowPassThrough": true },
                "DataSources": { "erp": { "Provider": "sqlserver", "ConnectionString": "Server=a;Password=env:P", "CommandTimeoutSeconds": 300, "Groups": [ "finance-reporting" ] } }
            } }
            """);
        Assert.True(load.Ok, ConfigTestSupport.Format(load));
        Assert.Equal(GatewayConfig.LatestSchemaVersion, load.Value!.SchemaVersion);
        Assert.Equal(ClassifierMode.Strict, load.Value.DataSources["erp"].Classifier);
        Assert.Equal(3, load.Value.Compression.Level);
        Assert.Equal(TlsMode.SelfSigned, load.Value.Tls.Mode);
    }
}

public sealed class CaseInsensitiveBindingTests
{
    [Fact]
    public void Keys_and_values_match_ignoring_case_and_booleans_may_be_capitalised()
    {
        var root = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["gateway:FLIGHTSQL:LISTEN:0"] = "https://127.0.0.1:9100",
            ["GATEWAY:auth:allowpassthrough"] = "False",   // the stock provider spelled booleans like this
            ["Gateway:LogSql"] = "TRUE",
            ["Gateway:DataSources:Erp:PROVIDER"] = "DuckDb",
            ["Gateway:DataSources:Erp:ConnectionString"] = "Data Source=:memory:",
        }).Build();
        var load = GatewayConfig.Load(root);
        Assert.True(load.Ok, ConfigTestSupport.Format(load));
        Assert.Equal(9100, DbDataGateway.Server.Hosting.GatewayListeners.Parsed(load.Value!.FlightSql.Listen).First().Port);
        Assert.False(load.Value.Auth.AllowPassThrough);
        Assert.True(load.Value.LogSql);
        Assert.True(load.Value.DataSources.ContainsKey("erp"));   // lookups stay case-insensitive
        Assert.Equal("memory", load.Detail.Merged.Origins().First(o => o.Path == "FlightSql.Listen[0]").File);
    }

    [Fact]
    public void Later_sources_win_and_the_origin_says_which()
    {
        using var file = TempFile.Create("""{ "Gateway": { "FlightSql": { "Listen": "https://127.0.0.1:9001" } } }""");
        var root = new ConfigurationBuilder()
            .AddJsonFile(file.Path, false, false)
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Gateway:FlightSql:Listen:0"] = "https://127.0.0.1:9002" })
            .Build();
        var load = GatewayConfig.Load(root);
        Assert.Equal(9002, DbDataGateway.Server.Hosting.GatewayListeners.Parsed(load.Value!.FlightSql.Listen).First().Port);
        Assert.Equal("127.0.0.1", DbDataGateway.Server.Hosting.GatewayListeners.Parsed(load.Value!.FlightSql.Listen).First().Address.ToString());
        var origins = GatewayConfig.Show(load).ToDictionary(e => e.Path);
        Assert.Equal("memory", origins["FlightSql.Listen[0]"].Source);
    }
}

public sealed class SchemaVersionTests
{
    private const string Sources = """
        "DataSources": {
          "ro": { "Provider": "duckdb", "ConnectionString": "x", "Everyone": true },
          "ro_warn": { "Provider": "duckdb", "ConnectionString": "x", "Classifier": "warn", "Everyone": true },
          "rw": { "Provider": "duckdb", "ConnectionString": "x", "AllowWrites": true, "Everyone": true }
        }
        """;

    [Fact]
    public void No_version_means_the_current_one_and_a_source_without_a_classifier_is_strict()
    {
        var load = ConfigTestSupport.LoadJson("{ \"Gateway\": { " + Sources + " } }");
        Assert.True(load.Ok, ConfigTestSupport.Format(load));
        Assert.Equal(GatewayConfig.LatestSchemaVersion, load.Value!.SchemaVersion);
        Assert.Equal(ClassifierMode.Strict, load.Value.DataSources["ro"].Classifier);
        Assert.Equal(ClassifierMode.Warn, load.Value.DataSources["ro_warn"].Classifier);
        Assert.Empty(load.Diagnostics);
    }

    [Fact]
    public void An_older_version_is_refused_naming_the_file_and_the_version_expected()
    {
        using var config = TempConfig.Create(("server.yaml", "schemaVersion: 1\nnonsense: 1\n"));
        var load = ConfigTestSupport.LoadDirectory(config.Directory);
        Assert.False(load.Ok);
        var d = Assert.Single(load.Diagnostics);   // nothing else is reported: the version comes first
        Assert.Equal("DBP-111", d.Code);
        Assert.Contains(Path.Combine(config.Directory, "server.yaml"), d.Message);
        Assert.Contains($"reads version {GatewayConfig.LatestSchemaVersion} only", d.Message);
        Assert.Contains($"schemaVersion: {GatewayConfig.LatestSchemaVersion}", d.Fix);
    }

    [Fact]
    public void The_version_key_is_case_insensitive()
    {
        var root = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Gateway:schemaversion"] = "1",
            ["Gateway:DataSources:ro:Provider"] = EngineNames.DuckDb,
            ["Gateway:DataSources:ro:ConnectionString"] = "x",
        }).Build();
        Assert.False(GatewayConfig.Load(root).Ok);

        root = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Gateway:SCHEMAVERSION"] = "2",
            ["Gateway:DataSources:ro:Provider"] = EngineNames.DuckDb,
            ["Gateway:DataSources:ro:ConnectionString"] = "x",
        }).Build();
        Assert.Equal(ClassifierMode.Strict, GatewayConfig.Load(root).Value!.DataSources["ro"].Classifier);
    }

    [Fact]
    public void A_newer_version_is_refused_with_an_upgrade_message_and_nothing_else()
    {
        var load = ConfigTestSupport.LoadJson("""{ "Gateway": { "SchemaVersion": 99, "Nonsense": 1 } }""");
        Assert.False(load.Ok);
        var d = Assert.Single(load.Diagnostics);
        Assert.Equal("DBP-110", d.Code);
        Assert.Contains("Upgrade DbDataGateway", d.Fix);
    }
}

public sealed class ConfigSchemaTests
{
    [Fact]
    public void Versions_agree_between_the_schema_and_the_constant()
    {
        Assert.Equal(GatewayConfig.LatestSchemaVersion, SchemaModel.ForObject<GatewayOptions>().Version);
        Assert.Equal(GatewayConfig.Kind, SchemaModel.ForObject<GatewayOptions>().Kind);
    }

    [Fact]
    public void The_binder_schema_and_the_json_schema_agree()
    {
        SchemaAgreement.Assert<GatewayOptions>();
        Assert.Contains("SchemaVersion", JsonSchemaGenerator.ToJson(typeof(GatewayOptions)), StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class ProviderTableTests
{
    [Fact]
    public void Known_and_pass_through_provider_lists_match_the_registered_providers()
    {
        var registry = Support.TestSources.Registry();
        Assert.Equal(GatewayConfigValidator.KnownProviders.Order(), registry.Engines.Order());

        var passThrough = GatewayConfigValidator.KnownProviders.Where(name =>
        {
            try { registry.Get(name).Composer.ApplyPassThroughCredentials(name == EngineNames.Odbc ? "Driver={X};Server=a" : "Server=a;Database=b", "u", DbDataKit.Secrets.SecretValue.From("p")); return true; }
            catch (DbDataKit.Connections.ConnectionPolicyException) { return false; }
        });
        Assert.Equal(GatewayConfigValidator.PassThroughProviders.Order(), passThrough.Order());
    }
}
