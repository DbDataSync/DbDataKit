using System.Text.RegularExpressions;
using DbDataKit.Transfer;
using DbDataKit.Build.Commands;

namespace DbDataBuild.Tests.Unit;

/// <summary>
/// DESIGN.md 9.3: "A test enumerates call paths to ExecuteNonQuery and fails on any path not routed through the gate."
/// This is a source scan, not a call-graph analysis: it pins the places that may hand text to a database driver, and the only project that may reference one.
/// </summary>
public class GateInvariantTests
{
    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "DbDataBuild.slnf"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }

    /// <summary>The folders of Build's source: the program's (src/) and the engine's and commands' projects in the shared libraries (Shared/src/DbDataKit.Build.*).</summary>
    private static IEnumerable<string> SourceFolders() =>
        [Path.Combine(Root(), "src"), .. Directory.EnumerateDirectories(Path.Combine(Root(), "..", "Shared", "src"), "DbDataKit.Build.*").Order(StringComparer.Ordinal)];

    private static IEnumerable<string> SourceFiles() =>
        SourceFolders().SelectMany(folder => Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    private static IEnumerable<string> ProjectFiles() => SourceFolders().SelectMany(folder => Directory.EnumerateFiles(folder, "*.csproj", SearchOption.AllDirectories));

    // the only files that may touch a command object: the write executor and the read session
    // BuildRunsModule (UI09) keeps the runs of the scheduled plans in the same state database: the state layer's statements, never a target's
    // BuildTrackingStore (the copy of the tracking tables, plan 28c E16) moved to the shared library DbDataKit.Tracking.Build; it writes only to a state database
    private static readonly string[] DriverFiles = ["DbDataKit.Build.Execution/MutationGate.cs", "DbDataKit.Build.Execution/ReadSession.cs", "DbDataKit.Build.State/BuildRunsModule.cs"];

    /// <summary>A file's path below its project's parent folder: <c>DbDataKit.Build.Execution/ReadSession.cs</c>, <c>DbDataBuild.Cli/CliApp.cs</c>.</summary>
    private static string Rel(string f) =>
        Path.GetRelativePath(SourceFolders().Where(s => Path.GetFullPath(f).StartsWith(Path.GetFullPath(s) + Path.DirectorySeparatorChar, StringComparison.Ordinal)).Select(s => Path.GetFileName(s) == "src" ? s : Path.GetDirectoryName(s)!).First(), f).Replace('\\', '/');

    [Fact]
    public void Commands_are_created_and_executed_only_in_the_gate_and_the_read_session()
    {
        // the scan is the shared one (DbDataKit.Transfer.SourceInvariants), which the shared suite also runs on this source (Shared/tests/DbDataKit.Transfer.Tests/GateInvariantTests.cs): one rule, two suites
        string[] allowed = [.. DriverFiles, "DbDataKit.Build.Targets.DuckDb/", "DbDataKit.Build.Sample/"];       // the in-memory DuckDB describer and sample runner have no target connection
        var offenders = SourceInvariants.FindOffenders(Path.Combine(Root(), "src"), SourceInvariants.DriverCalls, allowed).ToList();
        foreach (var engine in SourceFolders().Skip(1))
            offenders.AddRange(SourceInvariants.FindOffenders(engine, SourceInvariants.DriverCalls,
                allowed.Where(a => a.StartsWith(Path.GetFileName(engine) + "/", StringComparison.Ordinal)).Select(a => a[(Path.GetFileName(engine).Length + 1)..])).Select(f => $"{Path.GetFileName(engine)}/{f}"));
        Assert.True(offenders.Count == 0, "Statements must go through the write gate (MutationGate, the front of DbDataKit.Transfer.WriteGate) or ReadSession. Found driver calls in: " + string.Join(", ", offenders));
    }

    [Fact]
    public void A_flight_sql_statement_is_sent_only_by_the_flight_sql_row_source_and_only_the_execution_project_knows_the_client()
    {
        // the Flight SQL client is a driver like the ADO.NET ones: its statements (ExecuteAsync, PrepareAsync, the metadata calls) are reached only through ReadSession
        var client = new Regex(@"\b(FlightSqlClient|PreparedStatement|FlightClient|GrpcChannel)\b|Apache\.Arrow\.Flight");
        var offenders = SourceFiles().Where(f => client.IsMatch(File.ReadAllText(f)))
            .Where(f => Rel(f) is not ("DbDataKit.Build.Execution/FlightSqlRowSource.cs")).Select(Rel).ToList();
        Assert.True(offenders.Count == 0, "The Flight SQL client may be used only by FlightSqlRowSource.cs, which only ReadSession reaches. Found it in: " + string.Join(", ", offenders));
        var projects = ProjectFiles()
            .Where(p => Regex.IsMatch(File.ReadAllText(p), @"PackageReference Include=""Apache\.Arrow")).Select(Rel).ToList();
        Assert.Equal(["DbDataKit.Build.Execution/DbDataKit.Build.Execution.csproj"], projects);
        var opener = File.ReadAllText(Path.Combine(Root(), "../Shared/src/DbDataKit.Build.Execution/FlightSqlRowSource.cs"));
        Assert.Contains("internal sealed class FlightSqlRowSource", opener);                         // not public: no way to a Flight SQL connection but ReadSession
    }

    [Fact]
    public void Only_the_execution_project_references_a_target_database_driver()
    {
        var driver = new Regex(@"^\s*using\s+(Microsoft\.Data\.SqlClient|System\.Data\.SqlClient|Npgsql|Microsoft\.Data\.SqlClient\.Server)\b|\b(Microsoft\.Data\.SqlClient|Npgsql)\.", RegexMultiline);
        var usingDriver = SourceFiles().Where(f => driver.IsMatch(File.ReadAllText(f))).Select(Rel).ToList();
        Assert.All(usingDriver, f => Assert.StartsWith("DbDataKit.Build.Execution/", f));

        var projects = ProjectFiles()
            .Where(p => Regex.IsMatch(File.ReadAllText(p), @"PackageReference Include=""(Microsoft\.Data\.SqlClient|System\.Data\.SqlClient|Npgsql)""")).Select(Rel).ToList();
        Assert.Equal(["DbDataKit.Build.Execution/DbDataKit.Build.Execution.csproj"], projects);
    }

    [Fact]
    public void The_driver_connection_openers_are_not_public()
    {
        // a write-capable connection must not be obtainable by calling a public method outside the gate
        var text = File.ReadAllText(Path.Combine(Root(), "../Shared/src/DbDataKit.Build.Execution/Logins.cs"));
        Assert.Contains("internal async Task<DbConnection> OpenAsync", text);
        Assert.DoesNotContain("public async Task<DbConnection>", text);
        Assert.DoesNotContain("public Task<DbConnection>", text);
    }

    private const RegexOptions RegexMultiline = RegexOptions.Multiline;
}
