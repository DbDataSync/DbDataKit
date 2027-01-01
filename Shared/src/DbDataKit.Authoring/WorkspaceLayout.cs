using System.Text;
using System.Text.RegularExpressions;
using DbDataKit.Config.Yaml;

namespace DbDataKit.Authoring;

/// <summary>One project of a workspace: its name, its kind, and the folder in the repository that holds its files (<c>/</c> between the parts; <c>.</c> is the repository's root).</summary>
public sealed record WorkspaceProject(string Name, string Kind, string Path)
{
    /// <summary>Whether the project's folder is the repository's root.</summary>
    public bool AtRoot => Path == WorkspaceLayout.RootFolder;
}

/// <summary>A workspace file that is missing or does not read: the message names the file, and the line when there is one.</summary>
public sealed class WorkspaceLayoutException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The workspace file (the layout of a workspace), <c>workspace.yaml</c> at the root of a workspace's git repository (format <c>workspace/1</c>): the projects the repository holds, each by name, with its
/// kind and its folder.
/// <code>
/// schema: workspace/1
/// projects:
///   models: {kind: build, path: models}
///   portal: {kind: app, path: apps/portal}
/// </code>
/// A repository without the file is not a workspace and is refused, naming the file. The reader is strict: an unknown key, a name or folder that is not valid, a folder inside
/// another project's folder, and a second <c>schema:</c> number fail, naming the file and the line. Whether the server knows a kind is the server's check, not the file's.
/// Design: DbDataWorkspace/README.md#workspaces-and-projects
/// </summary>
public sealed partial record WorkspaceLayout(IReadOnlyList<WorkspaceProject> Projects)
{
    /// <summary>The file's name, at the root of the repository.</summary>
    public const string FileName = "workspace.yaml";

    /// <summary>The format the file names on its <c>schema:</c> line.</summary>
    public const string Format = "workspace/1";

    /// <summary>The folder that names the repository's root.</summary>
    public const string RootFolder = ".";

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{0,31}$")]
    private static partial Regex NamePattern();

    [GeneratedRegex("^[A-Za-z0-9_][A-Za-z0-9._-]*$")]
    private static partial Regex FolderPartPattern();

    /// <summary>Whether <paramref name="name"/> can name a project: lower-case letters, digits, <c>-</c> and <c>_</c>, starting with a letter or a digit, at most 32.</summary>
    public static bool IsValidName(string name) => NamePattern().IsMatch(name);

    /// <summary>The project called <paramref name="name"/>, or null.</summary>
    public WorkspaceProject? Find(string name) => Projects.FirstOrDefault(p => p.Name == name);

    /// <summary>Reads the file at the root of <paramref name="repositoryRoot"/>. Throws <see cref="WorkspaceLayoutException"/> when it is missing or does not read.</summary>
    public static WorkspaceLayout Read(string repositoryRoot)
    {
        var path = System.IO.Path.Combine(repositoryRoot, FileName);
        if (!File.Exists(path))
            throw new WorkspaceLayoutException($"This repository has no {FileName} at its root, so it is not a workspace. Add {FileName} that starts with 'schema: {Format}' and lists the projects under 'projects:', each with its kind and its folder (path).");
        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new WorkspaceLayoutException($"{FileName} could not be read: {ex.Message}", ex); }
        return Parse(text);
    }

    /// <summary>Reads the text of a workspace file; the problems name <see cref="FileName"/> and the line.</summary>
    public static WorkspaceLayout Parse(string text)
    {
        var diagnostics = new List<ConfigDiagnostic>();
        var root = StrictYamlReader.Read(text, FileName, diagnostics);
        if (diagnostics.Count > 0) throw new WorkspaceLayoutException(string.Join(" ", diagnostics.Select(d => $"{FileName}:{d.Line}: {d.Message}")));
        if (root is not YamlMapping top) throw new WorkspaceLayoutException($"{FileName} is not a mapping with 'schema: {Format}' and 'projects:'.");
        foreach (var entry in top.Entries)
            if (entry.Key.Value is not ("schema" or "projects")) throw Problem(entry.Key, $"'{entry.Key.Value}' is not a key of {Format} (it has schema and projects).");
        var schema = top.Get("schema") as YamlScalar;
        if (schema is null) throw new WorkspaceLayoutException($"{FileName} has no 'schema: {Format}' line.");
        if (schema.Value != Format) throw Problem(schema, $"the file says 'schema: {schema.Value}'; this server reads '{Format}'.");
        var projects = new List<WorkspaceProject>();
        switch (top.Get("projects"))
        {
            case null:
                break;
            case YamlScalar { Value: "" or "null" or "~", Quoted: false }:
                break;
            case YamlMapping listed:
                foreach (var entry in listed.Entries) projects.Add(ProjectOf(entry));
                break;
            case var other:
                throw Problem(other, "'projects' is a mapping of each project's name to its kind and path.");
        }
        var file = new WorkspaceLayout(projects);
        file.CheckFolders();
        return file;
    }

    private static WorkspaceProject ProjectOf(YamlEntry entry)
    {
        var name = entry.Key.Value;
        if (!IsValidName(name)) throw Problem(entry.Key, $"'{name}' is not a project name: lower-case letters, digits, '-' and '_', starting with a letter or digit, at most 32.");
        if (entry.Value is not YamlMapping fields) throw Problem(entry.Value, $"the project '{name}' is a mapping with its kind and path.");
        foreach (var field in fields.Entries)
            if (field.Key.Value is not ("kind" or "path")) throw Problem(field.Key, $"'{field.Key.Value}' is not a key of a project (it has kind and path).");
        if (fields.Get("kind") is not YamlScalar { Value.Length: > 0 } kind) throw Problem(fields, $"the project '{name}' has no kind.");
        if (fields.Get("path") is not YamlScalar { Value.Length: > 0 } path) throw Problem(fields, $"the project '{name}' has no path (its folder in the repository; '{RootFolder}' for the root).");
        var folder = NormalFolder(path.Value) ?? throw Problem(path, $"'{path.Value}' is not a folder of the repository: a relative path with '/' between the parts, no '..', no '.git', or '{RootFolder}' for the root.");
        return new WorkspaceProject(name, kind.Value, folder);
    }

    /// <summary>The folder as the file keeps it (no trailing <c>/</c>, no <c>./</c> at the start), or null for one that is not a folder inside the repository.</summary>
    public static string? NormalFolder(string path)
    {
        var text = path.Trim();
        if (text is RootFolder or "./") return RootFolder;
        if (text.StartsWith("./", StringComparison.Ordinal)) text = text[2..];
        text = text.TrimEnd('/');
        if (text.Length == 0 || text.StartsWith('/') || text.Contains('\\')) return null;
        var parts = text.Split('/');
        return parts.All(p => FolderPartPattern().IsMatch(p) && p is not (".." or ".") && !p.Equals(".git", StringComparison.OrdinalIgnoreCase)) ? text : null;
    }

    /// <summary>Refuses a folder used twice or inside another project's folder: a file belongs to one project. A project at the root is then the only one.</summary>
    private void CheckFolders()
    {
        foreach (var a in Projects)
            foreach (var b in Projects)
            {
                if (ReferenceEquals(a, b)) continue;
                if (a.AtRoot || a.Path == b.Path || b.Path.StartsWith(a.Path + "/", StringComparison.Ordinal))
                    throw new WorkspaceLayoutException($"{FileName}: the folder of the project '{b.Name}' ({b.Path}) is inside the folder of '{a.Name}' ({a.Path}); each project has a folder of its own.");
            }
    }

    /// <summary>This file with <paramref name="project"/> added. Throws <see cref="WorkspaceLayoutException"/> for a name that is taken or a folder another project holds.</summary>
    public WorkspaceLayout With(WorkspaceProject project)
    {
        if (!IsValidName(project.Name)) throw new WorkspaceLayoutException($"'{project.Name}' is not a project name: lower-case letters, digits, '-' and '_', starting with a letter or digit, at most 32.");
        if (Find(project.Name) is not null) throw new WorkspaceLayoutException($"The workspace already has a project called '{project.Name}'.");
        var folder = NormalFolder(project.Path) ?? throw new WorkspaceLayoutException($"'{project.Path}' is not a folder of the repository: a relative path with '/' between the parts, no '..', no '.git', or '{RootFolder}' for the root.");
        var added = new WorkspaceLayout([.. Projects, project with { Path = folder }]);
        added.CheckFolders();
        return added;
    }

    /// <summary>This file without the project called <paramref name="name"/>. Throws <see cref="WorkspaceLayoutException"/> when the file lists no such project.</summary>
    public WorkspaceLayout Without(string name) =>
        Find(name) is null
            ? throw new WorkspaceLayoutException($"The workspace has no project called '{name}'.")
            : new WorkspaceLayout([.. Projects.Where(p => p.Name != name)]);

    /// <summary>The file's text: the <c>schema:</c> line, then each project on a line of its own.</summary>
    public string Text()
    {
        var text = new StringBuilder($"schema: {Format}\n");
        if (Projects.Count == 0) return text.Append("projects: {}\n").ToString();
        text.Append("projects:\n");
        foreach (var p in Projects) text.Append($"  {p.Name}: {{kind: {p.Kind}, path: {p.Path}}}\n");
        return text.ToString();
    }

    /// <summary>Writes the file at the root of <paramref name="repositoryRoot"/>.</summary>
    public void Write(string repositoryRoot) => File.WriteAllText(System.IO.Path.Combine(repositoryRoot, FileName), Text());

    private static WorkspaceLayoutException Problem(YamlNode at, string message) => new($"{FileName}:{at.Line}: {message}");
}
