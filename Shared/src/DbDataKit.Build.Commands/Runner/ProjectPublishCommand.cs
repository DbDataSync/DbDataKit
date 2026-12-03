using DbDataBuild.Core;

namespace DbDataBuild.Cli.Runner;

/// <summary>What `project publish` was asked.</summary>
internal sealed record PublishOptions(string To, string? Package, string? RuntimeRange, string? Out, bool RunnerSchedules = false, bool Operations = false);

/// <summary>
/// `dbdatabuild project publish --to gateway --out` writes the models and data sources a Gateway publish would send, with no login (<see cref="ProjectPublishGateway"/>).
/// `dbdatabuild project publish --to runner --out` writes the committed files of the project as a definition package (`package.yaml` and `files/`). Nothing is compiled here (see <see cref="RunnerProject"/>) and nothing is sent:
/// the package reaches a runner through the console's deploy (a Workspace build project's publish, or "Publish a package from files" on the Runner's Packages screen).
/// </summary>
internal static class ProjectPublishCommand
{
    public static int Run(CommandSpec spec, string root, PublishOptions o, TextWriter output, TextWriter error, Func<string, string?> environment)
    {
        output.WriteLine($"{ProductInfo.Cli} {spec.Name}  |  effect: {spec.Effect.Describe()}  |  {spec.Marks}  |  connection: none");
        if (o.To == "gateway") return ProjectPublishGateway.Run(spec, root, o.Out, output, error);
        if (o.To != "runner") { error.WriteLine($"--to is `runner` or `gateway`, not `{o.To}`."); return CommandExit.Usage; }
        if (o.Operations && o.RunnerSchedules) { error.WriteLine("--operations writes the manual-only operations package; --runner-schedules belongs to the refresh package."); return CommandExit.Usage; }
        if (o.Out is null) { error.WriteLine("Give --out <directory> to write the package; it reaches a runner through the console's deploy."); return CommandExit.Usage; }
        var package = o.Package ?? (o.Operations ? BuildOperations.PackageOf(Path.GetFileName(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))) : RunnerProject.DefaultPackageName(root));

        var diagnostics = new List<Diagnostic>();
        var range = o.RuntimeRange ?? RunnerProject.RuntimeRange(ProductInfo.Version);
        var built = o.Operations ? OperationsPackage.Build(root, package, range, diagnostics) : RunnerProject.Build(root, package, range, diagnostics);
        if (built is null)
        {
            foreach (var d in diagnostics) error.Diag(d);
            output.WriteLine("Nothing was written.");
            output.Next("project compile");
            return CommandExit.Findings;
        }

        // the operations package has no plan: its tasks are the manual-only writes, each with every connection of the project as a slot
        var tasks = o.Operations
            ? built.Manifest.Tasks.Select(t => new { name = t.Name, connection = (string?)null, plan = (string?)null, schedule = (string?)null, time_zone = (string?)null, slots = t.Connections.Select(c => c.Name).ToList(), timeout_seconds = t.Limits.Timeout is { } limit ? (long?)limit.TotalSeconds : null }).ToList()
            : built.Plans.Select(p => new { name = p.Task, connection = (string?)p.Connection, plan = (string?)p.Plan, schedule = p.Cron, time_zone = p.TimeZone, slots = p.Slots.ToList(), timeout_seconds = p.Timeout is { } t ? (long?)t.TotalSeconds : null }).ToList();
        if (built.LineageProblem is { } lineageProblem) error.WriteLine(lineageProblem);
        output.Payload("package", package);
        output.Payload("files", built.Files.Count);
        output.Payload("tasks", tasks);
        RunnerProject.Write(built, Path.GetFullPath(o.Out));
        output.Payload("written_to", Path.GetFullPath(o.Out));
        output.WriteLine($"Wrote the package {package} ({(o.Operations ? built.Manifest.Tasks.Count : built.Plans.Count)} task(s), {built.Files.Count} file(s)) to {Path.GetFullPath(o.Out)}; nothing was sent.");
        return CommandExit.Ok;
    }
}
