using DbDataKit.Build.Runner;
using DbDataKit.Build.Core;
using DbDataKit.Jobs.Testing;
using DbDataKit.Monitoring;
using Xunit;
using DbDataKit.Build.Commands;
using DbDataKit.Build.Commands.Runner;

namespace DbDataBuild.Tests.Conformance;

/// <summary>
/// (A part of the apply group.) A Build project's seeds on real engines: each version's operations package carries `seeds/`, and the task `seeds` (<see cref="SeedsJob"/>, run through the DbDataKit.Jobs library's run simulator
/// in this process, the package's folder and the slot's write login in the environment as a runner gives them) makes the seed table hold exactly that version's rows: created from its mapped model the first time, then
/// rows added, changed and removed by key. A dry run creates and changes nothing.
/// </summary>
public partial class ApplyConformanceTests
{
    private const string CountryYaml = "name: ref.country\nkind: mapped\ngrain: [code]\ncolumns:\n  - {name: code, type: VARCHAR(2), nullable: false}\n  - {name: name, type: VARCHAR(40)}\n";

    /// <summary>The operations package of the project as it is now, written to <paramref name="directory"/> as `project publish --operations` writes it; returns its `files/`, the package's files as a runner lays them out for a task.</summary>
    private static string PublishOperations(Run run, string directory)
    {
        var diagnostics = new List<Diagnostic>();
        var built = OperationsPackage.Build(run.Dir, "sales-ops", "0.4.x", diagnostics);
        Assert.True(built is not null, string.Join("\n", diagnostics.Select(DiagnosticFormatter.Format)));
        RunnerProject.Write(built!, directory);
        return Path.Combine(directory, "files");
    }

    /// <summary>Runs the seeds task; a run that writes carries the person's approval of <paramref name="approved"/>, as a runner starts a task that declares <c>ddl</c>. Returns the statements the run reported (<c>statementText</c>).</summary>
    private static async Task<string> RunSeedsAsync(string package, string name, string connectionString, bool dryRun = false, string approved = "", bool fails = false)
    {
        using var env = new TaskEnvironment(package, name, connectionString, Person);
        using var simulator = new RunSimulator<SeedsJob>(new SeedsInput(name), package: "sales-ops", channel: "prod", dryRun: dryRun,
            approvedStatements: dryRun ? null : DbDataKit.Runner.RunnerProtocol.StatementsDigest(approved));
        var attempt = await simulator.RunAsync();
        if (fails)
        {
            Assert.Equal(RunOutcome.Failed, attempt.Outcome);
            Assert.Contains("not the ones the person approved", attempt.Result!.End.Failure!.Message, StringComparison.Ordinal);
            return "";
        }
        Assert.True(attempt.Outcome == RunOutcome.Succeeded, attempt.Result?.End.Failure?.Message ?? attempt.Outcome.ToString());
        var step = Assert.Single(simulator.StoredSteps(), s => s.Name == BuildOperations.StepName);
        return (string)System.Text.Json.Nodes.JsonNode.Parse(step.ResultJson!)!["statementText"]!;
    }

    [SkippableTheory, MemberData(nameof(Engines))]
    public async Task Each_published_version_s_seeds_are_loaded_by_the_seeds_task_and_the_target_matches_that_version(string name)
    {
        var run = await SetUp(name);
        await using var engine = run.Engine;
        var packages = Directory.CreateTempSubdirectory("ddb-seeds-packages-").FullName;
        try
        {
            async Task<List<string>> Countries() => await engine.RowsAsync($"SELECT {run.Q("code")}, {run.Q("name")} FROM {run.Q("ref")}.{run.Q("country")}");
            async Task<int> CountryTables() => await CountAsync(run, "information_schema.tables", "table_schema = 'ref' AND table_name = 'country'");

            run.Write("models/ref/country.yml", CountryYaml);
            run.Write("seeds/ref/country.yaml", "columns: [code, name]\nrows:\n  - [DE, Germany]\n  - [FR, France]\n  - [US, United States]\n");
            var v1 = PublishOperations(run, Path.Combine(packages, "1"));
            Assert.True(File.Exists(Path.Combine(v1, "seeds", "ref", "country.yaml")));

            // a dry run counts and changes nothing: the table it would create is not created, and its statements are reported for a person to approve
            var create = await RunSeedsAsync(v1, name, engine.ConnectionString, dryRun: true);
            Assert.Contains("country", create, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(0, await CountryTables());

            // a run approved for other statements (none) creates nothing
            await RunSeedsAsync(v1, name, engine.ConnectionString, fails: true);
            Assert.Equal(0, await CountryTables());

            // version 1, with the dry run's statements approved: the table is created from its mapped model and holds the seed's rows
            Assert.Equal(create, await RunSeedsAsync(v1, name, engine.ConnectionString, approved: create));
            Assert.Equal(1, await CountryTables());
            Assert.Equal(["DE|Germany", "FR|France", "US|United States"], await Countries());

            // version 2: one row added (MX), one changed (DE), one removed (US)
            run.Write("seeds/ref/country.yaml", "columns: [code, name]\nrows:\n  - [DE, Deutschland]\n  - [FR, France]\n  - [MX, Mexico]\n");
            var v2 = PublishOperations(run, Path.Combine(packages, "2"));
            // the table exists, so the load creates nothing and there is no statement to approve
            Assert.Equal("", await RunSeedsAsync(v2, name, engine.ConnectionString, dryRun: true));
            Assert.Equal(["DE|Germany", "FR|France", "US|United States"], await Countries());
            await RunSeedsAsync(v2, name, engine.ConnectionString);
            Assert.Equal(["DE|Deutschland", "FR|France", "MX|Mexico"], await Countries());

            // the same version again changes nothing
            await RunSeedsAsync(v2, name, engine.ConnectionString);
            Assert.Equal(["DE|Deutschland", "FR|France", "MX|Mexico"], await Countries());
        }
        finally
        {
            if (Directory.Exists(run.Dir)) Directory.Delete(run.Dir, true);
            Directory.Delete(packages, true);
        }
    }
}
