using DbDataKit.Config.Yaml;
using DbDataKit.State;

namespace DbDataKit.Actions;

/// <summary>
/// The kind <c>action</c> in the registry of published definitions. A version's manifest is the action's file (<c>action/1</c>) and its files are the body of a code action (<c>&lt;name&gt;.csx</c> or
/// <c>&lt;name&gt;.sql</c>, and the <c>&lt;name&gt;.lock</c> of a <c>.csx</c> script that names packages). An action is trusted code: a version is published staged, an administrator approves that exact version, and only an approved
/// version can be made active in a channel (<see cref="DefinitionKind.RequiresApproval"/>); a publish that asks to serve at once is refused. The validator reads the file, checks that the name is the one
/// published, that a code action's body is among the version's files and that a declarative action has none, and checks a declarative action against the Store model it changes (<see cref="DeclarativeCheck"/>),
/// which the host gives by name.
/// Design: Shared/src/DbDataKit.Actions/README.md
/// </summary>
public static class ActionDefinitions
{
    public const string Kind = ActionDefinition.Kind;

    /// <summary>
    /// Registers the kind for <c>serving</c> targets (a Gateway), staged by default. <paramref name="entityModel"/> gives the text of the Store model (<c>model/2</c>) of a name that the host holds, or null when it
    /// holds none; a declarative action that names a model the host does not hold is refused.
    /// </summary>
    public static DefinitionKinds Register(DefinitionKinds kinds, Func<string, string?> entityModel)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(entityModel);
        return kinds.Register(new DefinitionKind(Kind, ["serving"], PublishMode.Stage, RequiresApproval: true)
        {
            Formats = DefinitionFormats.Of(ActionDefinition.Version),
            FormatOf = ActionDefinitionLoader.FormatOf,
            Validator = candidate => Validate(candidate, entityModel),
        });
    }

    /// <summary>What is wrong with a version of an action, in words, or null.</summary>
    public static string? Validate(DefinitionCandidate candidate, Func<string, string?> entityModel)
    {
        var file = $"{ActionProject.Folder}/{candidate.Name}.yaml";
        var loaded = ActionDefinitionLoader.Load(candidate.Manifest, file);
        if (loaded.Definition is not { } action) return Say(loaded.Diagnostics);
        if (!string.Equals(action.Name, candidate.Name, StringComparison.Ordinal)) return $"The action says its name is `{action.Name}` and it is published as `{candidate.Name}`.";

        // whether the body names packages cannot be read here (only its hash is known), so a script's lock file is allowed and not asked for
        var expected = ActionProject.FilesOf(action, namesPackages: true).ToHashSet(StringComparer.Ordinal);
        if (action.Code is { } code && candidate.Artifacts.All(a => a.Path != action.Name + code.Extension))
            return $"The body `{action.Name}{code.Extension}` is not among the files of this version. Publish it with the action.";
        if (candidate.Artifacts.FirstOrDefault(a => !expected.Contains(a.Path)) is { } stray)
            return action.Code is null
                ? $"A declarative action has no files, and this version holds `{stray.Path}`."
                : $"The file `{stray.Path}` is not part of the action: a version holds `{string.Join("`, `", expected.Order(StringComparer.Ordinal))}`.";

        if (action.Declarative is not { } declarative) return null;
        if (entityModel(declarative.Model.Value) is not { } text)
            return $"{file}:{declarative.Model.Line}:{declarative.Model.Column}: the action changes the Store model `{declarative.Model.Value}`, which this server does not hold. Publish the model first.";
        var model = DbDataKit.DataModel.DataModelLoader.Load(text, declarative.Model.Value + ".yaml");
        if (model.Model is null) return $"The Store model `{declarative.Model.Value}` this server holds does not load, so the action cannot be checked against it.";
        return Say(DeclarativeCheck.Check(action, model.Model, file));
    }

    private static string? Say(IEnumerable<ConfigDiagnostic> diagnostics)
    {
        var errors = diagnostics.Where(d => d.Severity == ConfigSeverity.Error).ToList();
        return errors.Count == 0 ? null : string.Join(" | ", errors.Select(d => d.ToString()));
    }
}
