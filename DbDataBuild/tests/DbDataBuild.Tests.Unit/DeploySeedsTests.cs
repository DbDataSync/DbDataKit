using DbDataBuild.Cli;
using DbDataBuild.Models;
using DbDataKit.SampleData;

namespace DbDataBuild.Tests.Unit;

/// <summary>The seeds of a Build project (`connection deploy --seeds`): what is checked and picked before a connection is opened.</summary>
public class DeploySeedsTests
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

    [Fact]
    public void A_seed_runs_against_its_mapped_model_and_is_picked_for_the_connections_the_model_is_on()
    {
        var root = NewStarter();
        try
        {
            Put(root, "seeds/raw/customers.yaml", "columns: [id, first_name, last_name, email]\nrows:\n  - [1, Ann, Lee, ~]\n  - [2, Bo, Ng, bo@example.com]\n");
            var config = ProjectConfigLoader.LoadFromProject(root, []);
            using (var here = DeploySeedsCommand.Prepare(root, config, "sqlserver", TextWriter.Null))
            {
                Assert.NotNull(here);
                Assert.Equal(["raw.customers: 2"], here!.Here.Tables.Select(t => $"{t.Name}: {t.Rows}"));
            }
            using (var elsewhere = DeploySeedsCommand.Prepare(root, config, "postgres", TextWriter.Null))
                Assert.Empty(elsewhere!.Here.Tables);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void A_seed_for_a_table_that_is_no_mapped_model_is_refused_naming_the_file()
    {
        var root = NewStarter();
        try
        {
            Put(root, "seeds/ref/country.yaml", "columns: [code]\nrows:\n  - [US]\n");
            var config = ProjectConfigLoader.LoadFromProject(root, []);
            var ex = Assert.Throws<SampleDataException>(() => DeploySeedsCommand.Prepare(root, config, "sqlserver", TextWriter.Null));
            Assert.Contains("seeds/ref/country.yaml", ex.Message);
            Assert.Contains("not a mapped model", ex.Message);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void A_dry_run_without_the_write_login_checks_the_seeds_and_changes_nothing()
    {
        var root = NewStarter();
        try
        {
            Put(root, "seeds/raw/customers.yaml", "columns: [id, first_name, last_name, email]\nrows:\n  - [1, Ann, Lee, ~]\n");
            var (exit, output, error) = Run("connection", "deploy", "sqlserver", "--seeds", "--dry-run", "--project", root);
            Assert.True(exit == 0, output + error);
            Assert.Contains("raw.customers", output);
            Assert.Contains("Nothing was changed.", output);

            // a seed may not read `seed` or `scale`: the deploy refuses it before it connects
            Put(root, "seeds/raw/orders.sql", "SELECT i AS id, 1 AS user_id, DATE '2024-01-01' AS order_date, 'open' AS status FROM range(1, getvariable('scale')) t(i)");
            (exit, output, error) = Run("connection", "deploy", "sqlserver", "--seeds", "--dry-run", "--project", root);
            Assert.NotEqual(0, exit);
            Assert.Contains("seeds/raw/orders.sql", error);
        }
        finally { Directory.Delete(root, true); }
    }
}
