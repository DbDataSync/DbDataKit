using DbDataKit.Build.Core;

namespace DbDataKit.Build.Commands;

/// <summary>
/// The guard around one command, wherever it runs (the command line, or a task on a Runner): an exception becomes a diagnostic, never a stack trace as primary output. A database that refused or lost a command is
/// reported by the exception's type and error number, never the driver's message, which can quote a server name or a value.
/// </summary>
public static class CommandGuard
{
    /// <summary>
    /// Where a command run by a Runner's task keeps the detail of a failure the guard catches (with the run, for an administrator of the Runner), giving its id; null outside a run, where
    /// nothing keeps it. Set by the Build runtime's jobs for the command they run.
    /// Design: docs/error-handling.md#who-reads-a-failures-detail
    /// </summary>
    public static readonly AsyncLocal<Func<Exception, string, string?>?> FailureKeeper = new();

    /// <summary>The words that end a guarded failure's text: the id of its detail when a run kept it, nothing otherwise.</summary>
    private static string Kept(Exception ex, IReadOnlyList<string> args) =>
        FailureKeeper.Value?.Invoke(ex, $"`{string.Join(' ', args.Take(3))}`") is { } id ? $" The detail is kept as failure {id}." : "";

    public static int Run(IReadOnlyList<string> args, TextWriter error, Func<int> body, TextWriter? output = null)
    {
        try
        {
            return body();
        }
        catch (System.Data.Common.DbException ex)
        {
            var text = $"The database reported {ex.GetType().Name}{DbDataKit.Build.Execution.Failures.Number(ex)} while running `{string.Join(' ', args)}`. Statements already sent to a target are recorded in the statement log under {InitCommand.StatementLogDir}/." + Kept(ex, args);
            var diagnostic = new Diagnostic(DiagnosticCatalog.DatabaseErrorUnhandled, new("<database>", 0, 0), text);
            if (output != null && IsJson(args)) output.WriteLine(CommandReport.Failure(args.FirstOrDefault(a => !a.StartsWith('-')) ?? "", diagnostic, CommandExit.Findings));
            else error.Diag(diagnostic);
            return CommandExit.Findings;
        }
        catch (Exception ex)
        {
            // Full detail would go to a scrubbed log file (DbDataBuild/DESIGN.md 14.2).
            var text = $"The tool failed with {ex.GetType().Name}{DbDataKit.Build.Execution.Failures.Number(ex)} while running `{string.Join(' ', args)}`. Statements already sent to a target are recorded in the statement log under {InitCommand.StatementLogDir}/." + Kept(ex, args);
            if (output != null && IsJson(args)) output.WriteLine(CommandReport.InternalError(args.FirstOrDefault(a => !a.StartsWith('-')) ?? "", text));
            else error.Diag(new Diagnostic(DiagnosticCatalog.InternalError, new("<internal>", 0, 0), text));
            return CommandExit.Internal;
        }
    }

    private static bool IsJson(IReadOnlyList<string> args) => args.Zip(args.Skip(1)).Any(p => p is ("--format", "json")) || args.Contains("--format=json");
}
