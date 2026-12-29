namespace DbDataKit.Authoring;

/// <summary>A file a new project of a kind starts with: where (relative, <c>/</c> between the parts) and what.</summary>
public sealed record ProjectKindFile(string Path, byte[] Content);

/// <summary>One finding of a kind's check of a draft, in the shape every kind answers: <see cref="Severity"/> is <c>error</c>, <c>warning</c> or <c>info</c>; <see cref="File"/> and <see cref="Line"/> say where, when the check knows.</summary>
public sealed record ProjectDiagnostic(string Severity, string Code, string Message, string? File = null, int? Line = null)
{
    public bool IsError => Severity == "error";
}

/// <summary>What a kind made of a draft to publish (plan 33 SC20d, SC21b, SC22b): whether it worked, a sentence, the findings that stopped it, and what it wrote down about it (the tasks of a package, the models), kept with the build.</summary>
public sealed record ProjectArtifact(bool Succeeded, string Message, IReadOnlyList<ProjectDiagnostic> Diagnostics, IReadOnlyDictionary<string, string>? Info = null);

/// <summary>
/// What a project of a kind can be published as, and to which product (plan 33 SC20b): <see cref="Product"/> is the kind of server that takes it (<c>gateway</c>, <c>runner</c>), <see cref="What"/> the thing that arrives there
/// (<c>app</c>, <c>package</c>, <c>model</c>, <c>connection</c>), <see cref="Description"/> a sentence for the screen.
/// <para>
/// A route whose <see cref="What"/> is <see cref="DefinitionWhat"/> sends the Gateway definitions of the kind <see cref="Definition"/> that a build wrote with <see cref="ProjectDefinitionFolder"/>: the route of a kind whose
/// published thing is a definition of the Gateway's registry (an agent, an action, a knowledge project), with no deploy code of its own.
/// </para>
/// </summary>
public sealed record ProjectPublishRoute(string Product, string What, string Description, string? Definition = null)
{
    /// <summary>The <see cref="What"/> of a route that sends Gateway definitions of one kind (<see cref="Definition"/>).</summary>
    public const string DefinitionWhat = "definition";

    /// <summary>A route to a Gateway that sends the definitions of the kind <paramref name="definitionKind"/> a build wrote (<see cref="ProjectDefinitionFolder"/>).</summary>
    public static ProjectPublishRoute GatewayDefinition(string definitionKind, string description)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(definitionKind);
        return new("gateway", DefinitionWhat, description, definitionKind);
    }
}

/// <summary>
/// Where a kind's build writes the Gateway definitions a <see cref="ProjectPublishRoute.DefinitionWhat"/> route sends: under the build's output folder, <c>definitions/&lt;name&gt;/manifest</c> is the manifest's text as the
/// definition's kind reads it, and <c>definitions/&lt;name&gt;/files/</c> holds the files of the version, each sent under its path below <c>files/</c>. One folder per definition; the name is the definition's name.
/// Design: docs/publishing.md#a-kinds-gateway-definitions
/// </summary>
public static class ProjectDefinitionFolder
{
    public const string Folder = "definitions";
    public const string ManifestFile = "manifest";
    public const string FilesFolder = "files";

    /// <summary>Writes one definition <paramref name="name"/> into <paramref name="outputFolder"/>: its manifest and its files (path below <c>files/</c>, <c>/</c> between the parts, and the bytes).</summary>
    public static void Write(string outputFolder, string name, string manifest, IEnumerable<ProjectKindFile>? files = null)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name.IndexOfAny(['/', '\\']) >= 0) throw new ArgumentException($"'{name}' cannot name a definition's folder.", nameof(name));
        var folder = Path.Combine(outputFolder, Folder, name);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, ManifestFile), manifest);
        foreach (var file in files ?? [])
        {
            var parts = file.Path.Split('/');
            if (file.Path.Length == 0 || parts.Any(p => p is "" or "." or ".." || p.Contains('\\'))) throw new ArgumentException($"'{file.Path}' is not a path inside a definition.", nameof(files));
            var target = Path.Combine([folder, FilesFolder, .. parts]);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, file.Content);
        }
    }
}

/// <summary>
/// A file of a kind's project that the editor shows as a form: the files whose path matches <see cref="Pattern"/> (a glob: <c>*</c> within a folder, <c>**</c> across folders), the id of the schema in
/// <see cref="IProjectKind.Schemas"/> the form is made from, and what such a file is, in words (<c>agent</c>).
/// </summary>
public sealed record ProjectFileSchema(string Pattern, string Schema, string Kind);

/// <summary>
/// A kind of project the Workspace hosts (plan 33 SC20a): an app today, a Build project, a Store model and a Sync replication set beside it. A kind is a row of a registry, not a code path: it says what a new project starts as
/// (<see cref="Template(string, string?)"/>), how a draft of it is checked (<see cref="CheckAsync"/>, with the same validators the standalone product uses) and what it publishes as and where (<see cref="Publishes"/>). The server's calls (list the
/// kinds, make a project, check a draft, publish) read these and know no kind by name.
/// </summary>
public interface IProjectKind
{
    /// <summary>
    /// Which of the kind's files are knowledge items, as a regular expression over a file's path that .NET and JavaScript read the same: the screens
    /// offer the knowledge preview on them. Null when the kind has no knowledge files.
    /// </summary>
    string? KnowledgeFilePattern => null;

    /// <summary>The name stored with a project (<c>app</c>); it is also what <c>--kind</c> and the API's <c>kind</c> say.</summary>
    string Name { get; }

    /// <summary>The words a screen puts on it.</summary>
    string Title { get; }

    string Description { get; }

    /// <summary>True when a draft of this kind can be built into something previewable (an app is bundled; the others are checked, not built).</summary>
    bool Buildable { get; }

    /// <summary>What <c>.gitignore</c> a new project gets, or null for none.</summary>
    string? GitIgnore { get; }

    IReadOnlyList<ProjectPublishRoute> Publishes { get; }

    /// <summary>The files of a new project <paramref name="id"/> (titled <paramref name="title"/> when given).</summary>
    IReadOnlyList<ProjectKindFile> Template(string id, string? title);

    /// <summary>The starting points a new project of this kind can be made from besides its plain one (plan 27a IX21: templates generate ordinary code the author then owns). None by default.</summary>
    IReadOnlyList<ProjectTemplate> Templates => [];

    /// <summary>The files of a new project made from the starting point <paramref name="template"/> (one of <see cref="Templates"/>); null is the plain one, <see cref="Template(string, string?)"/>.</summary>
    IReadOnlyList<ProjectKindFile> Template(string id, string? title, string? template) =>
        template is null ? Template(id, title) : throw new ArgumentException($"The {Name} kind has no template called '{template}'.", nameof(template));

    /// <summary>True when the kind makes something to publish from a draft (<see cref="ProduceAsync"/>): a package of tasks for a Runner, the models of a Store. An app is bundled instead (<see cref="Buildable"/>).</summary>
    bool Produces => false;

    /// <summary>
    /// Makes what <see cref="Publishes"/> says from the draft in <paramref name="root"/> into <paramref name="outputFolder"/> (a build's folder, empty): for a <c>package</c> route <c>package.yaml</c> and <c>files/</c>, for a <c>model</c> route <c>models/&lt;name&gt;.yaml</c> in the current format.
    /// The draft is checked first by the caller; a kind that cannot produce says why in <see cref="ProjectArtifact.Diagnostics"/>. <paramref name="projectId"/> names the package.
    /// </summary>
    Task<ProjectArtifact> ProduceAsync(string root, string projectId, string outputFolder, CancellationToken cancellationToken) => throw new NotSupportedException($"The {Name} kind makes nothing to publish.");

    /// <summary>
    /// The files of this kind that the Workspace's editor shows as a form, in order (the first pattern a path matches decides), with the schemas in <see cref="Schemas"/>. A kind whose files have their forms in the web
    /// package of its own (Build, the Store, Sync, an integration) has none here; a kind added by the recipe declares them here, and the editor needs no code for it.
    /// Design: DbDataWorkspace/README.md#adding-a-kind-of-project
    /// </summary>
    IReadOnlyList<ProjectFileSchema> FileSchemas => [];

    /// <summary>The JSON schemas <see cref="FileSchemas"/> name, by id, each as its JSON text. A schema may refer to another of them by its id (<c>"$ref": "step.schema.json"</c>).</summary>
    IReadOnlyDictionary<string, string> Schemas => new Dictionary<string, string>();

    /// <summary>Checks the draft in <paramref name="root"/> and returns what is wrong with it; empty means it is sound. Never throws for a damaged file: that is a diagnostic.</summary>
    Task<IReadOnlyList<ProjectDiagnostic>> CheckAsync(string root, CancellationToken cancellationToken);
}

/// <summary>A starting point a screen offers for a new project of a kind: its name (what the API says), a title and what it generates.</summary>
public sealed record ProjectTemplate(string Name, string Title, string Description);

/// <summary>The kinds a server hosts, by name, in the order they were added.</summary>
public sealed class ProjectKinds
{
    private readonly List<IProjectKind> kinds = [];

    public ProjectKinds(IEnumerable<IProjectKind> all)
    {
        foreach (var kind in all)
        {
            if (kinds.Any(k => k.Name == kind.Name)) throw new ArgumentException($"There are two project kinds called '{kind.Name}'.", nameof(all));
            CheckSchemas(kind);
            kinds.Add(kind);
        }
    }

    // a kind's forms are checked when it is registered, so a schema that does not parse stops the server's start naming the kind, never the listing of the kinds
    private static void CheckSchemas(IProjectKind kind)
    {
        foreach (var (id, text) in kind.Schemas)
        {
            try
            {
                if (System.Text.Json.Nodes.JsonNode.Parse(text) is not System.Text.Json.Nodes.JsonObject) throw new ArgumentException($"The schema '{id}' of the {kind.Name} kind is not a JSON object.");
            }
            catch (System.Text.Json.JsonException ex) { throw new ArgumentException($"The schema '{id}' of the {kind.Name} kind is not JSON: {ex.Message}", ex); }
        }
        foreach (var file in kind.FileSchemas)
            if (!kind.Schemas.ContainsKey(file.Schema)) throw new ArgumentException($"The {kind.Name} kind shows '{file.Pattern}' with the schema '{file.Schema}', which it does not have (it has {(kind.Schemas.Count == 0 ? "none" : string.Join(", ", kind.Schemas.Keys))}).");
    }

    public IReadOnlyList<IProjectKind> All => kinds;

    public IReadOnlyList<string> Names => [.. kinds.Select(k => k.Name)];

    public IProjectKind? Find(string name) => kinds.FirstOrDefault(k => k.Name == name);

    /// <summary>The kind, or a sentence naming the kinds that exist.</summary>
    public IProjectKind Require(string name) => Find(name) ?? throw new ArgumentException($"'{name}' is not a kind of project this server knows ({string.Join(", ", Names)}).", nameof(name));
}

/// <summary>A kind cannot do what was asked on this server (a program it runs is not installed, say): a sentence a person can act on, never a stack trace. The server answers 409 with it.</summary>
public sealed class ProjectKindUnavailableException(string message, Exception? inner = null) : Exception(message, inner);
