using System.Text;
using DbDataKit.Build.Core;
using DbDataKit.Build.Models;
using DbDataKit.Build.Sql.Matrix;

namespace DbDataKit.Build.Commands;

/// <summary>The support of each construct on <see cref="Targets"/>: one cell per target, in their order.</summary>
public sealed record SupportRows(string Version, IReadOnlyList<string> Targets, IReadOnlyList<SupportRow> Constructs);

public sealed record SupportRow(string Construct, IReadOnlyList<SupportCell> Cells);

/// <summary>One target's support of a construct: the status (with the least version, when there is one) and the matrix's note.</summary>
public sealed record SupportCell(string Status, string? Note);

/// <summary>
/// Build's reference pages: every diagnostic code, the support matrix with its rewrites, and the dialects. They are generated from the same catalogs the tool checks against (<see cref="DiagnosticCatalog"/>,
/// the embedded matrix, <see cref="RewriteCatalog"/>, <see cref="DialectProfiles"/>), so a page cannot disagree with the tool. A test writes them into Build's docs folder and fails when a committed page differs.
/// </summary>
public static class ReferencePages
{
    /// <summary>The folder of the pages, under Build's docs.</summary>
    public const string Folder = "reference";

    /// <summary>The page of the diagnostic codes.</summary>
    public const string DiagnosticsPage = "diagnostics.md";

    /// <summary>The page of the support matrix and the rewrites.</summary>
    public const string MatrixPage = "matrix.md";

    /// <summary>The page of the dialects.</summary>
    public const string DialectsPage = "dialects.md";

    private const string Generated = "<!-- Generated from Build's catalogs by ReferencePagesTests; change the catalog and run the test with UPDATE_GOLDEN=1. -->";

    /// <summary>Each page by its file name, in the order an index lists them.</summary>
    public static IReadOnlyList<(string File, string Text)> All() => [(DiagnosticsPage, Diagnostics()), (MatrixPage, Matrix()), (DialectsPage, Dialects())];

    /// <summary>The anchor of a code's section on <see cref="DiagnosticsPage"/>: <c>DDB-214</c> is <c>ddb-214</c>, the anchor a Markdown viewer gives the heading <c>## DDB-214</c>.</summary>
    public static string Anchor(string code) => code.Trim().ToLowerInvariant();

    /// <summary>Where a code is described, relative to Build's docs folder: <c>reference/diagnostics.md#ddb-214</c>.</summary>
    public static string PageOf(string code) => $"{Folder}/{DiagnosticsPage}#{Anchor(code)}";

    /// <summary>Every diagnostic code: its title, its default severity, what it means, what is supported and how to fix it.</summary>
    public static string Diagnostics()
    {
        var page = new StringBuilder();
        page.Append("# Diagnostic codes\n\n").Append(Generated).Append("\n\n");
        page.Append("Build reports each problem it finds in a project with a code, such as `DDB-104`. Each code has its section below.\n\n");
        page.Append("Each severity means:\n\n");
        page.Append("- **error**: the project is not valid, and nothing is compiled, published or applied until it is fixed.\n");
        page.Append("- **warning**: the project is valid. A command run with `--strict` fails on a warning too.\n");
        page.Append("- **note**: information about the project. A note never fails a command.\n\n");
        foreach (var d in DiagnosticCatalog.All.OrderBy(d => d.Code, StringComparer.Ordinal))
        {
            page.Append("## ").Append(d.Code).Append("\n\n");
            page.Append("**").Append(d.Title).Append("** (").Append(d.DefaultSeverity.ToString().ToLowerInvariant()).Append(")\n\n");
            page.Append(d.Explanation).Append("\n\n");
            page.Append("- Supported: ").Append(d.Supported).Append('\n');
            page.Append("- Fix: ").Append(d.Fix).Append("\n\n");
        }
        return page.ToString().TrimEnd('\n') + "\n";
    }

    /// <summary>The support matrix: each construct's status on each engine, and the rewrites that make the engines give DuckDB's answers.</summary>
    public static string Matrix()
    {
        var matrix = Catalog();
        var page = new StringBuilder();
        page.Append("# Support matrix\n\n").Append(Generated).Append("\n\n");
        page.Append($"Build compiles a model written in DuckDB's SQL for each engine it is built on. This table says, for each construct of that SQL, whether each engine supports it (matrix version {MatrixLoader.EmbeddedVersion()}). ");
        page.Append($"A construct that is not in the table and is not one of the {matrix.Covered.Count} verified node, function and type entries is reported as DDB-305.\n\n");
        page.Append("| Construct | ").Append(string.Join(" | ", SupportMatrix.Targets)).Append(" |\n");
        page.Append("| --- |").Append(string.Concat(SupportMatrix.Targets.Select(_ => " --- |"))).Append('\n');
        foreach (var row in matrix.Rows)
            page.Append("| `").Append(row.Id).Append("` | ").Append(string.Join(" | ", SupportMatrix.Targets.Select(t => Status(row.Targets[t])))).Append(" |\n");

        var notes = matrix.Rows.SelectMany(r => SupportMatrix.Targets.Where(t => r.Targets[t].Note is { Length: > 0 }).Select(t => (r.Id, Target: t, Note: r.Targets[t].Note!))).ToList();
        if (notes.Count > 0)
        {
            page.Append("\n## Notes\n\n");
            foreach (var (id, target, note) in notes) page.Append("- `").Append(id).Append("` on ").Append(target).Append(": ").Append(note).Append('\n');
        }

        page.Append("\n## Rewrites\n\n");
        page.Append("A rewrite changes the SQL written for an engine so that the engine gives DuckDB's answer. ");
        page.Append("An optional rewrite is turned off with `rewrites: { fidelity: native }` or `rewrites: { disable: [name] }` in `dbdatabuild.yml` or in a model. A required one cannot be turned off on the engines it names.\n\n");
        page.Append("| Rewrite | Layer | Required on | What it does | Without it |\n| --- | --- | --- | --- | --- |\n");
        foreach (var r in RewriteCatalog.All)
            page.Append("| `").Append(r.Name).Append("` | ").Append(r.Layer.ToString().ToLowerInvariant()).Append(" | ").Append(r.RequiredOn.Count == 0 ? "optional" : string.Join(", ", r.RequiredOn))
                .Append(" | ").Append(Cell(r.Exact)).Append(" | ").Append(Cell(r.Native)).Append(" |\n");
        return page.ToString();
    }

    private static SupportMatrix Catalog()
    {
        var problems = new List<Diagnostic>();
        var matrix = MatrixLoader.LoadEmbedded(problems);
        if (problems.Count > 0) throw new InvalidOperationException("The embedded support matrix does not load: " + string.Join(" ", problems.Select(p => $"{p.Code}: {p.Descriptor.Title} ({p.Found})")));
        return matrix;
    }

    /// <summary>The rows of the support matrix for <paramref name="targets"/> (engines of <see cref="SupportMatrix.Targets"/>, any other is ignored), each cell as <see cref="MatrixPage"/> words it.</summary>
    public static SupportRows MatrixFor(IReadOnlyCollection<string> targets)
    {
        var shown = SupportMatrix.Targets.Where(targets.Contains).ToList();
        return new SupportRows(MatrixLoader.EmbeddedVersion(), shown,
            shown.Count == 0 ? [] : [.. Catalog().Rows.Select(r => new SupportRow(r.Id, [.. shown.Select(t => new SupportCell(Status(r.Targets[t]), r.Targets[t].Note))]))]);
    }

    /// <summary>The dialects: what a profile is, its fields with their choices, the built-in dialects, and an example.</summary>
    public static string Dialects()
    {
        var page = new StringBuilder();
        page.Append("# Dialects\n\n").Append(Generated).Append("\n\n");
        page.Append("A dialect tells Build what SQL a system takes when Build only reads from it: an ODBC source, a Flight SQL server, or a proxy in front of several systems. ");
        page.Append("The dialect belongs to the system a connection reaches, and the driver or server in front of it does not change it. Build renders nothing for a dialect.\n\n");
        page.Append("Which dialect a connection has:\n\n");
        page.Append("- Its `engine` names a dialect keyword (`readonly flightsql postgres`): that dialect.\n");
        page.Append("- An `odbc` or `flightsql` connection names none: `ansi`. `project update` asks a Flight SQL server what it is and commits the answer in `dialects.lock.yml`; a keyword written in `engine` always wins.\n");
        page.Append("- A `sqlserver`, `postgres`, `fabric` or `duckdb` connection: the engine's own.\n\n");

        page.Append("## Fields\n\nA profile is written under `dialects:` in `dbdatabuild.yml`.\n\n");
        page.Append("| Field | Choices | Default | What it means | Used by |\n| --- | --- | --- | --- | --- |\n");
        foreach (var f in HelpDialects.Fields)
            page.Append("| `").Append(f.Name).Append("` | ").Append(Cell(string.Join(", ", f.Choices.Select(Code)))).Append(" | ").Append(Code(f.Default)).Append(" | ").Append(Cell(f.Meaning)).Append(" | ").Append(Cell(f.Used)).Append(" |\n");

        page.Append("\n## Built-in dialects\n\n");
        page.Append("| Dialect | quote | parameters | catalog | identifier_case | limit | types |\n| --- | --- | --- | --- | --- | --- | --- |\n");
        foreach (var p in DialectProfiles.BuiltIn.Values.OrderBy(p => p.Name, StringComparer.Ordinal))
            page.Append("| `").Append(p.Name).Append("` | ").Append(Code(HelpDialects.Quote(p))).Append(" | ").Append(HelpDialects.Choice(DialectProfiles.ParameterStyles, (int)p.Parameters))
                .Append(" | ").Append(HelpDialects.Choice(DialectProfiles.CatalogStyles, (int)p.Catalog)).Append(" | ").Append(HelpDialects.Choice(DialectProfiles.IdentifierCases, (int)p.Case))
                .Append(" | ").Append(HelpDialects.Choice(DialectProfiles.LimitStyles, (int)p.Limit)).Append(" | ").Append(p.Types.Count).Append(" |\n");
        page.Append("\nThe rows of the engines are the SQL Build writes for them. A `postgres` connection is not read through this table. On `odbc` and `flightsql` a dialect is read with positional parameters.\n\n");

        page.Append("## Adding a dialect\n\n");
        page.Append("Name a system that has no built-in dialect after the system, with a lower-case name that is not a keyword of `engine`. Write `extends:` with the nearest dialect and change only what differs. ");
        page.Append("A profile that is not valid is reported as DDB-456 when the project loads. A system behind a proxy is described by its own dialect, because the proxy reaches many.\n\n");
        page.Append("```yaml\n");
        foreach (var line in HelpDialects.Example.Split('\n')) page.Append(line.TrimEnd()).Append('\n');
        page.Append("```\n");
        return page.ToString();
    }

    private static string Status(MatrixEntry e) => e.Status.ToString().ToLowerInvariant() + (e.MinVersion is { } v ? $" (>= {v})" : "");

    /// <summary>A value as inline code; one that holds a backtick is fenced with two, so it shows as written.</summary>
    private static string Code(string text) => text.Contains('`', StringComparison.Ordinal) ? $"`` {text} ``" : $"`{text}`";

    private static string Cell(string text) => text.Replace("|", "\\|", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);
}
