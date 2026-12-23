using DbDataBuild.Cli;
using DbDataKit.Build.Commands;

namespace DbDataBuild.Tests.Unit;

/// <summary>A source's sample rows in a table file, and a sample query that reads a data file under `samples/files/`.</summary>
public class SampleTableFileTests
{
    private static (int Exit, string Out, string Err) Run(params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        return (CliApp.Run(args, o, e, environment: _ => null), o.ToString(), e.ToString());
    }

    private static string NewStarter()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ddb-tablefile-" + Guid.NewGuid().ToString("N"));
        Assert.Equal(0, Run("project", "create", "starter", dir).Exit);
        File.Delete(Path.Combine(dir, "samples", "raw", "customers.sql"));
        return dir;
    }

    [Fact]
    public void A_table_file_fills_a_source_with_its_rows_and_the_generator_tops_it_up()
    {
        var dir = NewStarter();
        try
        {
            File.WriteAllText(Path.Combine(dir, "samples", "raw", "customers.yaml"), """
                columns: [id, first_name, last_name, email]
                rows:
                  - [1, Zoë, "O'Brien", ~]
                  - [2, Ben, Baker, b@example.com]
                hints: {}
                """);
            var (exit, output, err) = Run("project", "sample-data", "--project", dir, "--scale", "12");
            Assert.True(exit == 0, output + err);
            Assert.Matches(@"raw\.customers\s+12 row\(s\)\s+samples/raw/customers\.yaml", output);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void A_source_with_a_query_and_a_table_file_is_refused_naming_both()
    {
        var dir = NewStarter();
        try
        {
            File.WriteAllText(Path.Combine(dir, "samples", "raw", "customers.sql"), "SELECT 1 AS id, 'a' AS first_name, 'b' AS last_name, 'c' AS email");
            File.WriteAllText(Path.Combine(dir, "samples", "raw", "customers.yaml"), "columns: [id]\nrows: [[1]]\n");
            var (exit, _, err) = Run("project", "sample-data", "--project", dir);
            Assert.NotEqual(0, exit);
            Assert.Contains("samples/raw/customers.sql, and a table file, samples/raw/customers.yaml", err);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void A_sample_query_reads_a_data_file_inside_samples_and_nothing_outside()
    {
        var dir = NewStarter();
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "samples", "files"));
            File.WriteAllText(Path.Combine(dir, "samples", "files", "customers.csv"), "id,first_name,last_name,email\n1,Ava,Adams,a@example.com\n2,Ben,Baker,\n3,Cleo,Chen,c@example.com\n");
            File.WriteAllText(Path.Combine(dir, "samples", "raw", "customers.sql"), "SELECT * FROM read_csv('samples/files/customers.csv')");
            var (exit, output, err) = Run("project", "sample-data", "--project", dir);
            Assert.True(exit == 0, output + err);
            Assert.Matches(@"raw\.customers\s+3 row\(s\)", output);

            File.WriteAllText(Path.Combine(dir, "customers.csv"), "id\n1\n");
            File.WriteAllText(Path.Combine(dir, "samples", "raw", "customers.sql"), "SELECT id, 'a' AS first_name, 'b' AS last_name, 'c' AS email FROM read_csv('customers.csv')");
            (exit, _, err) = Run("project", "sample-data", "--project", dir);
            Assert.NotEqual(0, exit);
            Assert.Contains("Permission Error", err);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
