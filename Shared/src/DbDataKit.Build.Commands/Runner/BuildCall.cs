using DbDataKit.Build.Execution;

namespace DbDataKit.Build.Commands.Runner;

/// <summary>
/// One Build command as a Runner task runs it: the command's name, the command line it is the same as (what a dry run shows and a person would type), and the call itself, made in the task's process with the
/// command's own class. The command line is never parsed: both are written from the task's inputs in one place (<see cref="BuildOperations.Call"/>, <see cref="BuildViews.Call"/>,
/// <see cref="Refresh"/>), so what is shown and what runs cannot drift apart.
/// </summary>
public sealed record BuildCall(string Command, IReadOnlyList<string> Arguments, Func<CommandSpec, TextWriter, TextWriter, Func<string, string?>, int> Body)
{
    /// <summary>Runs the command with its JSON document as the output, under the guard the command line uses: what it printed, what it wrote to standard error, and its exit code.</summary>
    public (int Exit, string Output, string Error) Run(Func<string, string?> env)
    {
        var output = new StringWriter { NewLine = "\n" };
        var error = new StringWriter { NewLine = "\n" };
        var spec = CommandSpecs.All.Single(s => s.Name == Command);
        var exit = CommandGuard.Run(Arguments, error, () =>
        {
            DriverSettings.Apply();
            var report = CommandReport.Create(true, spec.Name, output, error);
            return report.Finish(Body(spec, report.Output, report.Error, env));
        }, output);
        return (exit, output.ToString(), error.ToString());
    }

    /// <summary>`connection refresh &lt;connection&gt; &lt;plan&gt;`: the refresh plan's loads, as a scheduled refresh task runs them.</summary>
    public static BuildCall Refresh(string connection, string plan, string project) =>
        new("connection refresh", ["connection", "refresh", connection, plan, "--project", project, "--format", "json"],
            (spec, o, e, env) => RefreshCommand.Run(spec, project, connection, [plan], null, null, false, false, [], false, null, o, e, env));

    internal static bool Flag(string text) => bool.TryParse(text, out var on) && on;

    internal static int? Number(string text) => int.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : null;

    internal static string? Text(string text) => text.Length > 0 ? text : null;
}
