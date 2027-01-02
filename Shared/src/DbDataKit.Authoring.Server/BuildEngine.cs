using System.Text.Json;

namespace DbDataKit.Authoring.Server;

/// <summary>What one of Build's commands came to: its exit code (0 done, 1 findings, 2 used wrongly, 70 the tool failed) and its JSON document (<c>data</c>, <c>diagnostics</c>, <c>messages</c>, <c>errors</c>).</summary>
public sealed record BuildAnswer(int Exit, string Document);

/// <summary>
/// Build's support matrix for one project: the engines of its connections that Build builds on (<see cref="Targets"/>, none when it has no such connection), each construct's support on them (a cell per target, in their
/// order), and the connections whose engine Build builds nothing for.
/// </summary>
public sealed record BuildSupportMatrix(string Version, IReadOnlyList<string> Targets, IReadOnlyList<BuildSupportRow> Constructs, IReadOnlyList<BuildSupportConnection> Others);

public sealed record BuildSupportRow(string Construct, IReadOnlyList<BuildSupportCell> Cells);

public sealed record BuildSupportCell(string Status, string? Note);

public sealed record BuildSupportConnection(string Name, string Engine);

/// <summary>A column as a query on a connection answers it: its name, the engine's type text and whether it can be null.</summary>
public sealed record BuildColumn(string Name, string Type, bool Nullable);

/// <summary>The column with the logical type a definition writes for it, or null when its type has none; <see cref="Reason"/> says why a type is not exact.</summary>
public sealed record BuildColumnType(string Name, string? Type, bool Nullable, string Reason);

/// <summary>
/// Build's engine as the <c>build</c> kind uses it: the offline commands on a project folder, run in the Workspace's own process. The host that has the engine gives an implementation (the Workspace server does); this library
/// does not reference it, because the engine opens databases and this library is reached by the serving modules. Each call reads no variable of the host's environment, so no login is at hand and nothing reaches a database.
/// A call that writes (create, compile, import, package) writes only into the folders it is given. Each call checks <c>cancellationToken</c> between its steps and ends with <see cref="OperationCanceledException"/> once it is cancelled:
/// the <c>build</c> kind cancels it when the call runs past the host's time limit (<see cref="BuildProjectKind.DefaultTimeLimit"/>).
/// </summary>
public interface IBuildEngine
{
    /// <summary>
    /// Runs <paramref name="call"/>, a call on a copy of a project made outside its workspace (compile and import run on one), with the replication mappings the project's models refer to resolved in the Sync projects of the
    /// workspace at <paramref name="workspaceRoot"/>, as a call on the project in place resolves them in its own workspace. An engine that resolves no references runs the call as it is.
    /// </summary>
    BuildAnswer InWorkspace(string workspaceRoot, Func<BuildAnswer> call) => call();

    /// <summary>Writes the files of the template <paramref name="template"/> (<c>starter</c>) into <paramref name="folder"/>.</summary>
    BuildAnswer Create(string template, string folder, CancellationToken cancellationToken);

    /// <summary>Loads and validates the whole project and writes nothing (<c>project show metadata</c>).</summary>
    BuildAnswer Check(string root, CancellationToken cancellationToken);

    /// <summary>Validates the project and writes what is compiled from it under <c>rendered/</c> of <paramref name="root"/>.</summary>
    BuildAnswer Compile(string root, CancellationToken cancellationToken);

    /// <summary>The text of each file compiled from one model (a path under <c>models/</c>), written nowhere.</summary>
    BuildAnswer Lower(string root, string model, CancellationToken cancellationToken);

    /// <summary>Runs <paramref name="models"/> (paths under <c>models/</c>; none for every model) on generated rows.</summary>
    BuildAnswer Sample(string root, IReadOnlyList<string> models, int rows, int seed, int limit, CancellationToken cancellationToken);

    /// <summary>The models, their edges and the lineage of each column; with <paramref name="column"/> (<c>model.column</c>) also that column's, step by step.</summary>
    BuildAnswer Lineage(string root, string? column, CancellationToken cancellationToken);

    /// <summary>Writes into <paramref name="root"/> the mapped models the catalog cache <paramref name="cache"/> describes for <paramref name="connection"/> (<paramref name="tables"/> are <c>schema.table</c> patterns; none refreshes the ones the project has).</summary>
    BuildAnswer Import(string root, string connection, IReadOnlyList<string> tables, string cache, CancellationToken cancellationToken);

    /// <summary>The committed files of the project as the definition package <paramref name="package"/> in <paramref name="folder"/> (<c>package.yaml</c> and <c>files/</c>).</summary>
    BuildAnswer PackageForRunner(string root, string folder, string package, CancellationToken cancellationToken);

    /// <summary>The package of the project's person-driven writes, named after the refresh package <paramref name="package"/> (its name with <c>-ops</c>), in <paramref name="folder"/> (<c>package.yaml</c> and <c>files/</c>).</summary>
    BuildAnswer OperationsPackageForRunner(string root, string folder, string package, CancellationToken cancellationToken);

    /// <summary>The compiled semantic models and the data sources they name, in <paramref name="folder"/> with its <c>gateway.json</c>.</summary>
    BuildAnswer ModelsForGateway(string root, string folder, CancellationToken cancellationToken);
    /// <summary>A new model <paramref name="name"/> (<c>schema.object</c>) of <paramref name="kind"/> (<c>view</c>, <c>full</c>, ...), its query and its definition, built on <paramref name="connections"/> (none: the project's default ones).</summary>
    BuildAnswer CreateModel(string root, string name, string kind, IReadOnlyList<string> connections, CancellationToken cancellationToken);

    /// <summary>The definitions of the models (<paramref name="paths"/> under <c>models/</c>; none for every model) brought in line with their queries, reading no connection and asking nothing: an open question needs
    /// <paramref name="answers"/> (an answers file) or <paramref name="acceptInferred"/>. With <paramref name="cache"/> (the draft's <c>catalog-cache.yaml</c>) the mapped models in scope are compared with the tables it
    /// describes too, the way <see cref="Import"/> reads it; no connection is opened either way. With <paramref name="check"/> nothing is written and a difference is a finding.</summary>
    BuildAnswer UpdateModels(string root, IReadOnlyList<string> paths, string? answers, bool acceptInferred, bool check, string? cache, CancellationToken cancellationToken);

    /// <summary>What <see cref="UpdateModels"/> does, for the models <paramref name="selectors"/> select (names, patterns, <c>tag:</c>, ...; none for all), with no connection opened and so no dialect asked.</summary>
    BuildAnswer UpdateProject(string root, IReadOnlyList<string> selectors, string? answers, bool acceptInferred, bool check, string? cache, CancellationToken cancellationToken);

    /// <summary>The project's tests, of <paramref name="kind"/> (<c>metadata</c>, <c>model</c>, <c>semantic</c>; null for all) and with any of <paramref name="tags"/>.</summary>
    BuildAnswer ListTests(string root, string? kind, IReadOnlyList<string> tags, CancellationToken cancellationToken);

    /// <summary>Runs the metadata and model tests offline (<paramref name="names"/>; none for all); a failing test is a finding with up to <paramref name="limit"/> violating rows (null: Build's own number), a warning one too with <paramref name="strict"/>.</summary>
    BuildAnswer RunTests(string root, IReadOnlyList<string> names, IReadOnlyList<string> tags, string? kind, int? limit, bool strict, CancellationToken cancellationToken);

    /// <summary>Build's support matrix for the engines of the project's connections.</summary>
    BuildSupportMatrix SupportMatrix(string root);

    /// <summary>The logical type each column of a query on <paramref name="connection"/> is declared with; throws <see cref="ArgumentException"/> for a connection the project does not have.</summary>
    IReadOnlyList<BuildColumnType> ColumnTypes(string root, string connection, IReadOnlyList<BuildColumn> columns);

    /// <summary>How each model is loaded into each connection it is built on.</summary>
    BuildAnswer ShowLoads(string root, CancellationToken cancellationToken);

    /// <summary>The semantic models (<paramref name="names"/>; none for every file in <c>semantic/</c>) as they compile.</summary>
    BuildAnswer ShowSemantic(string root, IReadOnlyList<string> names, CancellationToken cancellationToken);

    /// <summary>The refresh plans, or the plan <paramref name="plan"/>; <paramref name="resolve"/> evaluates its <c>expression</c> resolvers now (one that reads a database is not run).</summary>
    BuildAnswer ShowRefresh(string root, string? plan, string? connection, bool resolve, CancellationToken cancellationToken);

    /// <summary>The plan files of the project, or the steps of <paramref name="plan"/> (<c>plans/&lt;connection&gt;/&lt;id&gt;.plan.yml</c>).</summary>
    BuildAnswer ShowPlan(string root, string? plan, string? connection, CancellationToken cancellationToken);

    /// <summary>A starting document <paramref name="name"/> in <c>dashboards/</c> (<paramref name="view"/> <c>dashboard</c>) or <c>reports/</c> (<c>report</c>).</summary>
    BuildAnswer NewView(string view, string root, string name, string? title, CancellationToken cancellationToken);

    /// <summary>The documents of <c>dashboards/</c> or <c>reports/</c> (<paramref name="files"/>; none for all) checked against the project's catalog.</summary>
    BuildAnswer ValidateViews(string view, string root, IReadOnlyList<string> files, CancellationToken cancellationToken);

    /// <summary>
    /// The project's sample queries run into the DuckDB file <see cref="SampleDataFile"/> in <paramref name="scratch"/>, the draft's scratch folder (<see cref="DbDataKit.Authoring.Workspaces.ScratchOf"/>), made when
    /// it is missing: never among the draft's files, so no commit takes the database, and gone when the draft is. No connection is opened.
    /// </summary>
    BuildAnswer Seed(string root, string scratch, int seed, int? scale, CancellationToken cancellationToken);

    /// <summary>The name of the file <see cref="Seed"/> writes in the draft's scratch folder.</summary>
    const string SampleDataFile = "sample-data.duckdb";
}

/// <summary>Reading a <see cref="BuildAnswer"/>.</summary>
public static class BuildAnswers
{
    /// <summary>What the command said went wrong, in a sentence: its <c>errors</c> lines, else its error diagnostics (<c>code: title (found)</c>), else its exit code.</summary>
    public static string Said(BuildAnswer answer)
    {
        try
        {
            using var document = JsonDocument.Parse(answer.Document);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array
                    && errors.EnumerateArray().Select(e => e.GetString()).Where(e => !string.IsNullOrWhiteSpace(e)).ToList() is { Count: > 0 } lines)
                    return string.Join(" ", lines);
                var found = BuildProjectKind.ReadDiagnostics(root).Where(d => d.IsError).Select(d => $"{d.Code}: {d.Message}").ToList();
                if (found.Count > 0) return string.Join(" ", found);
            }
        }
        catch (JsonException) { /* not a document: the exit code says it */ }
        return $"Build stopped with exit code {answer.Exit}.";
    }
}
