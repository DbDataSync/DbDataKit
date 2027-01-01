using DbDataKit.Build.Core;
using DbDataKit.Build.Models;
using DbDataKit.Build.Targets.Rendering;

namespace DbDataKit.Build.Commands;

/// <summary><c>project compile</c>: validate the project, then write, compare or show the compiled files. The command line and a host that compiles a draft in process run it the same way.</summary>
public static class CompileCommand
{
    private static void WriteHeader(CommandSpec spec, TextWriter output) =>
        output.WriteLine($"{ProductInfo.Cli} {spec.Name}  |  effect: {spec.Effect.Describe()}  |  {spec.Marks}  |  connection: none");

    /// <summary>`project compile`: validate the project and write the compiled files; with --check compare them instead; with --content only show them (that is what a read-only client asks for, and it wins over --check).</summary>
    public static int Run(CommandSpec spec, string projectRoot, string[] models, string[] connections, bool check, bool content, TextWriter output, TextWriter error)
    {
        if (content) return RenderCommand.Render(spec, projectRoot, models, connections, write: false, check: false, content: true, output, error);
        // a project that does not validate is not compiled: scripts for a construct the engine cannot run, or a collation that cannot hold the string profile, would only look finished
        var validated = Validate(spec, projectRoot, output, error);
        if (validated != CommandExit.Ok)
        {
            output.WriteLine(check ? "Rendered files were not compared: the project has errors." : "Nothing was written: the project has errors.");
            return validated;
        }
        var rendered = RenderCommand.Render(spec, projectRoot, models, connections, write: !check, check: check, content: false, output, error, header: false);
        if (rendered == CommandExit.Ok && !check) output.Next("project tests run", "connection status");
        return rendered;
    }

    internal static int Validate(CommandSpec spec, string projectRoot, TextWriter output, TextWriter error)
    {
        WriteHeader(spec, output);
        var result = ProjectValidator.Validate(projectRoot);
        var diagnostics = new List<Diagnostic>(result.Diagnostics);
        var config = ProjectConfigLoader.LoadFromProject(projectRoot, diagnostics);

        // The effective settings are never hidden (DESIGN.md 7.4): printed even when they are the built-in defaults.
        var configured = File.Exists(Path.Combine(projectRoot, ProductInfo.ConfigFile)) && !diagnostics.Any(d => d.Severity == Severity.Error && d.Location.File == ProductInfo.ConfigFile);
        output.WriteLine($"Config: {(configured ? ProductInfo.ConfigFile : "built-in defaults")}");
        output.WriteLine($"Effective: {config.Describe()}");
        // inheritance is never hidden either: what each model took from a project file above it, and from where
        foreach (var s in result.BuiltModels.Where(s => s.Inherited.Count > 0).OrderBy(s => s.Definition.Name, StringComparer.Ordinal))
            output.WriteLine($"Inherited by {s.Definition.Name}: {string.Join(", ", s.Inherited.Select(o => $"{o.Path} = {o.Value} ({o.File}:{o.Line})"))}");
        diagnostics.AddRange(ProjectChecks.Run(result.BuiltModels, config, null, projectRoot, new ModelLowering(result.Models, result.DeclaredModelsAndStaging, config, result.Macros)));
        var semanticProject = DbDataKit.Build.Semantic.SemanticProject.Load(projectRoot, ProjectModels.Of(result, config.DefaultConnections), KeyRelationships.Of(result, config, projectRoot), config, diagnostics);       // the semantic files, against the models as loaded: a renamed column breaks them here
        diagnostics.AddRange(ProjectViews.Check(projectRoot, semanticProject));       // dashboards/ and reports/: the views loader, then the project's own semantic models as the catalog
        if (!diagnostics.Any(d => d.Severity == Severity.Error)) diagnostics.AddRange(ProjectChecks.Reachability(ProjectContext.Load(projectRoot), null));

        diagnostics = diagnostics.DistinctBy(d => (d.Code, d.Location, d.Found)).ToList();      // one line per finding, however many checks reached it
        foreach (var d in diagnostics) error.Diag(d);
        var errors = diagnostics.Count(d => d.Severity == Severity.Error);
        var warnings = diagnostics.Count(d => d.Severity == Severity.Warning);
        var notes = diagnostics.Count(d => d.Severity == Severity.Note);
        var tail = $"{warnings} warning(s), {notes} note(s).";
        var allModels = ProjectModels.Of(result, config.DefaultConnections);
        output.Payload("counts", new { models = allModels.Count, by_kind = ModelKinds.Every.ToDictionary(k => k, k => allModels.Count(m => m.Kind == k)), errors, warnings, notes });
        output.Payload("config", new { file = configured ? ProductInfo.ConfigFile : null, effective = config.Describe() });
        if (output.IsJson() && errors == 0)
        {
            var ctx = ProjectContext.Load(projectRoot);
            output.Payload("project", MetadataBuilder.Project(ctx));
            output.Payload("models", MetadataBuilder.Models(ctx).Select(m => m.Document).ToList());
        }
        output.WriteLine(errors == 0
            ? $"OK: {allModels.Count} model(s) valid ({MetadataCommand.KindCounts(allModels)}). {tail}"
            : $"FAILED: {errors} error(s), {tail}");
        return errors == 0 ? CommandExit.Ok : CommandExit.Findings;
    }
}
