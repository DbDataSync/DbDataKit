using DbDataBuild.Cli;
using DbDataKit.Build.Models;
using DbDataKit.Build.Sample;
using DbDataKit.SampleData;
using DbDataKit.Build.Commands;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataBuild.Tests.Unit;

/// <summary>The seeds of a Build project (<see cref="SeedLoad"/>): what is checked and picked before a connection is opened. The load itself is in the conformance suite, on SQL Server and PostgreSQL.</summary>
public class SeedLoadTests
{
    private static (int Exit, string Out, string Err) Run(params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        return (CliApp.Run(args, o, e, environment: _ => null), o.ToString(), e.ToString());
    }

    private static string NewStarter()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ddb-seeds-" + Guid.NewGuid().ToString("N"));
        Assert.Equal(0, Run("project", "create", "starter", dir).Exit);
        return dir;
    }

    private static void Put(string root, string path, string text)
    {
        var full = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private static (SeedData? All, IReadOnlyList<DeclaredModel> Mapped, ProjectConfig Config) Prepare(string root)
    {
        var mapped = ProjectValidator.Validate(root).MappedModels;
        return (SeedLoad.Run(Seeds.Load(root), mapped), mapped, ProjectConfigLoader.LoadFromProject(root, []));
    }

    [Fact]
    public void A_seed_runs_against_its_mapped_model_and_is_picked_for_the_connections_the_model_is_on()
    {
        var root = NewStarter();
        try
        {
            Put(root, "seeds/raw/customers.yaml", "columns: [id, first_name, last_name, email]\nrows:\n  - [1, Ann, Lee, ~]\n  - [2, Bo, Ng, bo@example.com]\n");
            var (all, mapped, config) = Prepare(root);
            using var _ = all;
            Assert.NotNull(all);
            using (var here = SeedLoad.On(all!, mapped, config.DefaultConnections, EngineNames.SqlServer))
                Assert.Equal(["raw.customers: 2"], here.Tables.Select(t => $"{t.Name}: {t.Rows}"));
            using (var elsewhere = SeedLoad.On(all!, mapped, config.DefaultConnections, EngineNames.Postgres))
                Assert.Empty(elsewhere.Tables);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void A_project_without_seeds_has_nothing_to_load()
    {
        var root = NewStarter();
        try { Assert.Null(Prepare(root).All); }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void A_seed_for_a_table_that_is_no_mapped_model_is_refused_naming_the_file()
    {
        var root = NewStarter();
        try
        {
            Put(root, "seeds/ref/country.yaml", "columns: [code]\nrows:\n  - [US]\n");
            var ex = Assert.Throws<SampleDataException>(() => Prepare(root));
            Assert.Contains("seeds/ref/country.yaml", ex.Message);
            Assert.Contains("not a mapped model", ex.Message);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void A_seed_that_reads_scale_is_refused_naming_the_file_before_anything_connects()
    {
        var root = NewStarter();
        try
        {
            Put(root, "seeds/raw/orders.sql", "SELECT i AS id, 1 AS user_id, DATE '2024-01-01' AS order_date, 'open' AS status FROM range(1, getvariable('scale')) t(i)");
            var ex = Assert.Throws<SampleDataException>(() => Prepare(root));
            Assert.Contains("seeds/raw/orders.sql", ex.Message);
        }
        finally { Directory.Delete(root, true); }
    }
}
