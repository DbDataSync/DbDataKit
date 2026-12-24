using DbDataKit.Connections.DuckDb;
using DbDataKit.Connections.MySql;
using DbDataKit.Connections.Odbc;
using DbDataKit.Connections.Oracle;
using DbDataKit.Connections.Postgres;
using DbDataKit.Connections.SqlServer;
using DbDataKit.Dialect;

namespace DbDataKit.Connections.Descriptor.Tests;

/// <summary>The registry (plan 14 R5, plan 19 J06) is one list of engines: what it says about dialects, providers and catalog readers is what the code has.</summary>
public class EngineRegistryTests
{
    private static readonly EngineRegistry Registry = EngineRegistry.Builtin;

    private static IEnumerable<IDbProvider> Providers() =>
        [new SqlServerProvider(), new PostgresProvider(), new MySqlProvider(), new OracleProvider(), new DuckDbProvider(), new OdbcProvider()];

    [Fact]
    public void EverySharedDialectHasADescriptorAndEveryDescriptorsDialectExists()
    {
        foreach (var dialect in DialectCatalog.Builtin.Ids)
            Assert.NotNull(Registry.Find(dialect));
        foreach (var engine in Registry.Engines)
            Assert.True(DialectCatalog.Builtin.TryGet(new EngineId(engine.Dialect), out _), $"{engine.Id}: dialect {engine.Dialect}");
    }

    [Fact]
    public void EveryEnginesDefaultPortIsItsUsualPortAndNoBuiltInFileWritesItAgain()
    {
        foreach (var engine in Registry.Engines)
            Assert.True(EnginePorts.Usual(engine.Id) == engine.DefaultPort, $"{engine.Id}: {engine.DefaultPort}");
        var assembly = typeof(EngineRegistry).Assembly;
        var files = assembly.GetManifestResourceNames().Where(n => n.EndsWith(".engine.yaml", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(file)!);
            Assert.DoesNotContain("default_port:", reader.ReadToEnd(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ADescriptorThatNamesItsOwnPortKeepsIt()
    {
        var assembly = typeof(EngineRegistry).Assembly;
        using var reader = new StreamReader(assembly.GetManifestResourceStream($"DbDataKit.Connections.Descriptor.engines.{EngineNames.Postgres}.engine.yaml")!);
        var result = DescriptorLoader.Load(reader.ReadToEnd() + "default_port: 6432\n", "postgres.engine.yaml");
        Assert.True(result.Ok, string.Join("; ", result.Diagnostics));
        Assert.Equal(6432, result.Descriptor!.DefaultPort);
    }

    [Fact]
    public void AnIdAnAliasAndAnOdbcNameFindTheirEngine()
    {
        foreach (var (alias, name) in EngineNames.Aliases)
            Assert.Equal(name, Registry.Find(alias.ToUpperInvariant())!.Id);
        Assert.Equal(EngineNames.Odbc, Registry.Find("odbc:legacy_dsn")!.Id);
        Assert.Null(Registry.Find("nosuchengine"));
    }

    [Fact]
    public void EveryDescriptorsProviderIsTheOneThatServesItAndEveryProviderHasADescriptor()
    {
        var providers = Providers().ToList();
        foreach (var provider in providers)
        {
            var engine = Registry.Find(provider.Engine.Value);
            Assert.NotNull(engine);
            Assert.Equal(provider.Engine.Value, engine!.Provider);
            // the dialect a provider writes for the engine is the dialect the descriptor names
            Assert.Equal(engine.Dialect, provider.Dialect(new ConnectionDefinition { Name = "x", Engine = engine.Id }).Id.Value);
        }
        foreach (var engine in Registry.Engines.Where(e => e.Provider is not null))
            Assert.Contains(providers, p => p.Engine.Value == engine.Provider);
    }

    [Fact]
    public void TheProviderRegistrysAliasesAreTheDescriptorsAliases()
    {
        var providers = new ProviderRegistry(Providers());
        foreach (var engine in Registry.Engines.Where(e => e.Provider is not null))
            foreach (var alias in engine.Aliases)
            {
                Assert.True(providers.TryGet(alias, out var provider), alias);
                Assert.Equal(engine.Provider, provider!.Engine.Value);
            }
        // the descriptors and the code's constants name the same engines by the same aliases
        Assert.Equal(EngineNames.Aliases.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => $"{a.Key}={a.Value}"),
            Registry.Engines.SelectMany(e => e.Aliases.Select(a => $"{a}={e.Id}")).Order(StringComparer.Ordinal));
        foreach (var engine in Registry.Engines)
            Assert.True(EngineNames.IsName(engine.Id), $"{engine.Id}: a descriptor's id is one of EngineNames");
    }

    [Fact]
    public void EveryCatalogReaderNamedExistsInMetadata()
    {
        var types = typeof(DbDataKit.Metadata.InformationSchemaCatalogReader).Assembly.GetTypes().Select(t => t.Name).ToHashSet();
        var names = new Dictionary<string, string>
        {
            [EngineNames.SqlServer] = "SqlServerCatalogReader", [EngineNames.Postgres] = "PostgresCatalogReader", [EngineNames.MySql] = "MySqlCatalogReader", [EngineNames.Oracle] = "OracleCatalogReader",
            [EngineNames.DuckDb] = "DuckDbCatalogReader", [EngineNames.Odbc] = "OdbcCatalogReader", ["information_schema"] = "InformationSchemaCatalogReader",
        };
        foreach (var engine in Registry.Engines.Where(e => e.CatalogReader is not null))
        {
            Assert.True(names.TryGetValue(engine.CatalogReader!, out var type), $"{engine.Id}: reader {engine.CatalogReader} is not one the registry knows");
            Assert.Contains(type, types);
        }
    }

    [Fact]
    public void TheRolesTheDescriptorsClaimAreTheOnesTheProductsDocument()
    {
        // what the products' READMEs and plan 14 say, as a table: the engines the registry lists in each role
        Assert.Equal([EngineNames.DuckDb, EngineNames.FlightSql, EngineNames.MySql, EngineNames.Oracle, EngineNames.Postgres, EngineNames.SqlServer], Registry.Supporting(EngineRoles.SyncSource).Select(e => e.Id).Order());
        Assert.Equal([EngineNames.MySql, EngineNames.Oracle, EngineNames.Postgres, EngineNames.SqlServer], Registry.Supporting(EngineRoles.SyncTarget).Select(e => e.Id).Order());
        Assert.Equal([EngineNames.Fabric, EngineNames.Postgres, EngineNames.SqlServer], Registry.Supporting(EngineRoles.BuildTarget).Select(e => e.Id).Order());
        Assert.Equal([EngineNames.DuckDb, EngineNames.Odbc, EngineNames.Postgres, EngineNames.SqlServer], Registry.Supporting(EngineRoles.GatewaySource).Select(e => e.Id).Order());
        Assert.Equal([EngineNames.DuckDb, EngineNames.Postgres, EngineNames.SqlServer], Registry.Supporting(EngineRoles.SemanticEmitter).Select(e => e.Id).Order());
        Assert.Equal([EngineNames.Fabric], Registry.Supporting(EngineRoles.BuildTarget, EngineSupport.Unverified).Where(e => e.Role(EngineRoles.BuildTarget).Status == EngineSupport.Unverified).Select(e => e.Id));
    }

    // ---- the files are checked as strictly as a connection file ----

    private const string Minimal = "schema: engine/1\nid: {0}\ndisplay_name: X\nlibrary: none\ndialect: {1}\n";

    private static EngineRegistryException Rejects(params (string File, string Yaml)[] docs) =>
        Assert.Throws<EngineRegistryException>(() => EngineRegistry.Load(docs));

    [Fact]
    public void ADialectWithoutADescriptorIsAnError()
    {
        var e = Rejects(("ansi.engine.yaml", string.Format(Minimal, EngineNames.Ansi, EngineNames.Ansi)));
        Assert.Contains(e.Diagnostics, d => d.Code == "DBD-ENG-010" && d.Message.Contains("`sqlserver`"));
    }

    [Fact]
    public void AnUnknownRoleNamesTheFileAndTheLine()
    {
        var yaml = string.Format(Minimal, "x", EngineNames.Ansi) + "roles:\n  teleport: { status: supported }\n";
        var e = Assert.Throws<EngineRegistryException>(() => EngineRegistry.Load([("x.engine.yaml", yaml)]));
        var d = Assert.Single(e.Diagnostics, x => x.Code == DescriptorLoader.UnknownRole);
        Assert.Equal("x.engine.yaml", d.Path);
        Assert.Equal(7, d.Line);
    }

    [Fact]
    public void APlannedOrUnverifiedRoleNeedsItsNote()
    {
        var yaml = string.Format(Minimal, "x", EngineNames.Ansi) + "roles:\n  sync_source: { status: planned }\n";
        var e = Assert.Throws<EngineRegistryException>(() => EngineRegistry.Load([("x.engine.yaml", yaml)]));
        Assert.Contains(e.Diagnostics, d => d.Code == DescriptorLoader.RoleNeedsNote);
    }

    [Fact]
    public void AnAliasIsOneEnginesOnly()
    {
        var all = DialectCatalog.Builtin.Ids.Select(id => ($"{id}.engine.yaml", string.Format(Minimal, id, id) + (id == EngineNames.Postgres ? "aliases: [pg]\n" : id == EngineNames.MySql ? "aliases: [pg]\n" : ""))).ToArray();
        var e = Rejects(all);
        Assert.Contains(e.Diagnostics, d => d.Code == "DBD-ENG-009" && d.Message.Contains("`pg`"));
    }

    [Fact]
    public void ADescriptorWithoutARolesBlockIsStillAnEngine()
    {
        var all = DialectCatalog.Builtin.Ids.Select(id => ($"{id}.engine.yaml", string.Format(Minimal, id, id))).ToArray();
        var registry = EngineRegistry.Load(all);
        Assert.All(registry.Engines, e => Assert.Equal(EngineSupport.No, e.Role(EngineRoles.SyncSource).Status));
    }
}
