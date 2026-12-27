using System.Globalization;
using System.Text.Json;

namespace DbDataKit.Authoring.Server;

/// <summary>
/// The document of <c>project tests run</c> as the Workspace's <c>test run</c> answers it: each test with what it returned, so a failing test shows the rows that violate it. The rows are what the tests'
/// own files give DuckDB (no database is read), written as text.
/// </summary>
internal static class BuildTestReport
{
    /// <summary>How the tests ran: in the Workspace's own process, on a DuckDB with no access to files or the network.</summary>
    public const string Isolation = "workspace";

    public static WorkspaceTestRun Of(BuildAnswer answer)
    {
        var diagnostics = new List<WorkspaceDiagnostic>();
        var lines = new List<WorkspaceTestLine>();
        try
        {
            using var document = JsonDocument.Parse(answer.Document);
            var root = document.RootElement;
            diagnostics.AddRange(BuildProjectKind.ReadDiagnostics(root).Select(d => new WorkspaceDiagnostic(d.Severity, d.Code, d.Message, d.File, d.Line)));
            var data = root.TryGetProperty("data", out var found) && found.ValueKind == JsonValueKind.Object ? found : default;
            if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("tests", out var tests) && tests.ValueKind == JsonValueKind.Array)
                lines.AddRange(tests.EnumerateArray().Select(Line));
            if (lines.Count > 0)
            {
                var passed = lines.Count(l => l.Status is "pass");
                var failed = lines.Count(l => !l.Passed);
                var warned = lines.Count(l => l.Status is "warn");
                var message = $"{passed} of {lines.Count} test(s) passed{(failed > 0 ? $", {failed} failed" : "")}{(warned > 0 ? $", {warned} warned" : "")}.";
                return new(answer.Exit == 0, message, Isolation, lines, diagnostics);
            }
            // no test ran: the project has errors, it has no test, or the call failed
            if (answer.Exit == 0) return new(true, "This draft has no tests: tests/metadata/ and tests/models/ hold none.", Isolation, [], diagnostics);
            var errors = diagnostics.Count(d => d.Severity == "error");
            return new(false, errors > 0 ? $"No test ran: the project has {errors} error(s)." : BuildAnswers.Said(answer), "not-run", [], diagnostics);
        }
        catch (JsonException)
        {
            // recovery: the answer is not a document, which is what the run reports to the person, with the exit code
            return new(false, $"Build did not answer with a document (exit code {answer.Exit}).", "not-run", [], diagnostics);
        }
    }

    private static WorkspaceTestLine Line(JsonElement test)
    {
        var status = BuildProjectKind.Text(test, "status") ?? "error";
        var columns = test.TryGetProperty("columns", out var c) && c.ValueKind == JsonValueKind.Array ? c.EnumerateArray().Select(x => x.GetString() ?? "").ToList() : [];
        var rows = test.TryGetProperty("rows", out var r) && r.ValueKind == JsonValueKind.Array
            ? r.EnumerateArray().Select(row => (IReadOnlyList<string?>)[.. columns.Select(column => row.TryGetProperty(column, out var v) ? Show(v) : null)]).ToList()
            : [];
        var violations = test.TryGetProperty("violations", out var n) && n.TryGetInt32(out var count) ? count : 0;
        var message = BuildProjectKind.Text(test, "error") ?? (status is "fail" or "warn" ? $"{violations} violation(s)" : null);
        return new WorkspaceTestLine(BuildProjectKind.Text(test, "file") ?? "", status is "pass" or "warn", message, 0)
        {
            Name = BuildProjectKind.Text(test, "name"), Status = status, Violations = violations, Columns = columns, Rows = rows,
        };
    }

    private static string? Show(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null => null,
        JsonValueKind.String => value.GetString(),
        _ => value.GetRawText(),
    };
}
