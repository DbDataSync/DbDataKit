using DbDataKit.Config.Yaml;
using DbDataKit.Scripting;

namespace DbDataKit.Runner.Packaging;

/// <summary>What a project folder is, as far as building it goes: C# source files built here with Roslyn, or a .NET project that needs the SDK.</summary>
public enum IntegrationLanguage
{
    /// <summary><c>src/**/*.csx</c>: C# files with <c>#r "nuget: Id, 1.2.3"</c> lines, built by <see cref="CsxPackageBuilder"/> with no SDK.</summary>
    Csx,

    /// <summary>A <c>.csproj</c> at the root or in <c>src/</c>: built by <see cref="CsxPackageBuilder.BuildCompiledAsync"/> from the project file's plain settings, with no SDK.</summary>
    CompiledProject,
}

/// <summary>One finding of a build or a test, in the shape the Workspace's kinds answer: <see cref="Severity"/> is <c>error</c>, <c>warning</c> or <c>info</c>, <see cref="File"/> is relative to the project with <c>/</c> between the parts.</summary>
public sealed record BuildDiagnostic(string Severity, string Code, string Message, string? File = null, int? Line = null)
{
    public bool IsError => Severity == "error";

    public static BuildDiagnostic Error(string code, string message, string? file = null, int? line = null) => new("error", code, message, file, line);

    public static BuildDiagnostic From(ConfigDiagnostic d, string file) =>
        new(d.Severity == ConfigSeverity.Error ? "error" : d.Severity == ConfigSeverity.Warning ? "warning" : "info", "DBD-INT-MANIFEST", d.Message, file, d.Line > 0 ? d.Line : null);

    public override string ToString() => File is null ? Message : Line is { } line ? $"{File}:{line}: {Message}" : $"{File}: {Message}";
}

/// <summary>The layout of an integration project (docs/integrations.md): <c>package.yaml</c> (the <c>package/1</c> manifest, hand-written), <c>src/</c> the code, <c>tests/*.csx</c> the tests, <c>files/</c> anything else the package carries, <c>package.lock</c> the pins of the packages.</summary>
public static class IntegrationProject
{
    public const string ManifestFile = "package.yaml";
    public const string LockFile = "package.lock";
    public const string SourceFolder = "src";
    public const string TestFolder = "tests";
    public const string ExtraFilesFolder = "files";

    /// <summary>Which way the project builds, or null when it holds neither C# files nor a project file.</summary>
    public static IntegrationLanguage? Detect(string root)
    {
        if (ProjectFile(root) is not null) return IntegrationLanguage.CompiledProject;
        return CsxFiles(root).Any() ? IntegrationLanguage.Csx : null;
    }

    /// <summary>The <c>.csproj</c> of a compiled project: in the root, else in <c>src/</c>; null when there is none.</summary>
    public static string? ProjectFile(string root)
    {
        foreach (var folder in new[] { root, Path.Combine(root, SourceFolder) })
            if (Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*.csproj", SearchOption.TopDirectoryOnly).Order(StringComparer.Ordinal).FirstOrDefault() is { } found) return found;
        return null;
    }

    /// <summary>The code files, in a fixed order (the order is part of what makes a build reproducible).</summary>
    public static IEnumerable<string> CsxFiles(string root)
    {
        var folder = Path.Combine(root, SourceFolder);
        return Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*.csx", SearchOption.AllDirectories).Order(StringComparer.Ordinal) : [];
    }

    public static IEnumerable<string> TestFiles(string root)
    {
        var folder = Path.Combine(root, TestFolder);
        return Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*.csx", SearchOption.AllDirectories).Order(StringComparer.Ordinal) : [];
    }

    public static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');
}
