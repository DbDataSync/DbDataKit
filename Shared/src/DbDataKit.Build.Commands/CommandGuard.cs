using DbDataKit.Build.Core;

namespace DbDataKit.Build.Commands;

/// <summary>
/// The guard around one command, wherever it runs (the command line, or a task on a Runner): an exception becomes a diagnostic, never a stack trace as primary output. A database that refused or lost a command is
/// reported by the exception's type and error number, never the driver's message, which can quote a server name or a value.
/// </summary>
public static class CommandGuard
{
    public static int Run(IReadOnlyList<string> args, TextWriter error, Func<int> body, TextWriter? output = null)
    {
        try
        {
            return body();
        }
        catch (System.Data.Common.DbException ex)
        {
            var text = $"The database reported {ex.GetType().Name}{DbDataKit.Build.Execution.Failures.Number(ex)} while running `{string.Join(' ', args)}`. Statements already sent to a target are recorded in the statement log under {InitCommand.StatementLogDir}/.";
            var diagnostic = new Diagnostic(DiagnosticCatalog.DatabaseErrorUnhandled, new("<database>", 0, 0), text);
            if (output != null && IsJson(args)) output.WriteLine(CommandReport.Failure(args.FirstOrDefault(a => !a.StartsWith('-')) ?? "", diagnostic, CommandExit.Findings));
            else error.Diag(diagnostic);
            return CommandExit.Findings;
        }
        catch (Exception ex)
        {
            // Full detail would go to a scrubbed log file (DbDataBuild/DESIGN.md 14.2).
            var text = $"The tool failed with {ex.GetType().Name}{DbDataKit.Build.Execution.Failures.Number(ex)} while running `{string.Join(' ', args)}`. Statements already sent to a target are recorded in the statement log under {InitCommand.StatementLogDir}/.";
            if (output != null && IsJson(args)) output.WriteLine(CommandReport.InternalError(args.FirstOrDefault(a => !a.StartsWith('-')) ?? "", text));
            else error.Diag(new Diagnostic(DiagnosticCatalog.InternalError, new("<internal>", 0, 0), text));
            return CommandExit.Internal;
        }
    }

    private static bool IsJson(IReadOnlyList<string> args) => args.Zip(args.Skip(1)).Any(p => p is ("--format", "json")) || args.Contains("--format=json");
}
