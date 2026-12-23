using System.Xml;
using System.Xml.Linq;
using DbDataKit.Scripting;

namespace DbDataKit.Runner.Packaging;

/// <summary>
/// A compiled integration's <c>.csproj</c>, read as data so that <see cref="CsxPackageBuilder.BuildCompiledAsync"/> can build it with Roslyn and no MSBuild (Design: docs/integrations.md#a-compiled-project).
/// What it takes: <c>Sdk="Microsoft.NET.Sdk"</c>; the properties <c>TargetFramework</c> (this runtime's), <c>Nullable</c>, <c>ImplicitUsings</c>, <c>AllowUnsafeBlocks</c>, <c>DefineConstants</c> and
/// <c>TreatWarningsAsErrors</c>; <c>PackageReference</c> with an exact <c>Version</c>; <c>Using</c>. Any other property is left to MSBuild's default, which this build has too. What it refuses, naming the
/// element and its line: an <c>Import</c>, a <c>Target</c>, a <c>UsingTask</c>, a <c>Choose</c>, a <c>Condition</c>, a <c>ProjectReference</c> or <c>Reference</c>, an <c>Analyzer</c>, a <c>FrameworkReference</c>,
/// a <c>Compile</c> item and a version that is a range or a property, because each needs MSBuild, and MSBuild runs code of the project's own.
/// </summary>
public sealed record CompiledProjectFile(IReadOnlyList<PackageRequest> Packages, IReadOnlyList<string> Usings, bool ImplicitUsings, bool Nullable, bool AllowUnsafe, IReadOnlyList<string> Defines, bool WarningsAsErrors)
{
    /// <summary>The SDK a project file names.</summary>
    public const string Sdk = "Microsoft.NET.Sdk";

    /// <summary>The <c>global using</c>s that <c>ImplicitUsings</c> adds for <see cref="Sdk"/>, as MSBuild adds them.</summary>
    public static readonly IReadOnlyList<string> SdkImplicitUsings = ["System", "System.Collections.Generic", "System.IO", "System.Linq", "System.Net.Http", "System.Threading", "System.Threading.Tasks"];

    private static readonly HashSet<string> Refused = new(StringComparer.Ordinal)
    {
        "Import", "ImportGroup", "Target", "UsingTask", "Choose", "Sdk", "ProjectReference", "Reference", "Analyzer", "FrameworkReference", "Compile", "ProjectExtensions",
    };

    /// <summary>The <c>.cs</c> files the project compiles, as MSBuild's default globbing finds them: every one under the project file's folder, less <c>bin/</c> and <c>obj/</c>, in a fixed order.</summary>
    public static IEnumerable<string> SourceFiles(string projectFile)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(projectFile))!;
        return Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories)
            .Where(f => Path.GetRelativePath(folder, f).Replace('\\', '/').Split('/') is var parts && parts[0] is not ("bin" or "obj"))
            .Order(StringComparer.Ordinal);
    }

    /// <summary>The files MSBuild would read beside a project file without its naming them, from the project file's folder up to the project's root.</summary>
    private static readonly string[] ImplicitMsBuildFiles = ["Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props"];

    /// <summary>
    /// The files of the project that this build does not read and that would change what it builds: an MSBuild file found implicitly (<see cref="ImplicitMsBuildFiles"/>) is an error, because it carries
    /// settings, imports or targets only MSBuild reads; a <c>nuget.config</c> is a warning, because the package sources are the server's own.
    /// </summary>
    public static IEnumerable<BuildDiagnostic> UnreadFiles(string root, string projectFile)
    {
        root = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        for (var folder = Path.GetDirectoryName(Path.GetFullPath(projectFile)); folder is not null && folder.Length >= root.Length; folder = Path.GetDirectoryName(folder))
        {
            foreach (var file in Directory.EnumerateFiles(folder))
            {
                var name = Path.GetFileName(file);
                var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (ImplicitMsBuildFiles.Contains(name, StringComparer.OrdinalIgnoreCase))
                    yield return BuildDiagnostic.Error("DBD-INT-PROJECT", $"{relative} is read only by MSBuild, which does not run here: move its settings into the project file.", relative);
                else if (name.Equals("nuget.config", StringComparison.OrdinalIgnoreCase))
                    yield return new BuildDiagnostic("warning", "DBD-INT-PROJECT", $"{relative} is not read: the packages come from the sources the server is set up with.", relative);
            }
        }
    }

    /// <summary>Reads the project file; a problem is a finding on <paramref name="relative"/> with its line, and the answer is null when the file cannot be read at all.</summary>
    public static CompiledProjectFile? Read(string path, string relative, List<BuildDiagnostic> diagnostics)
    {
        XDocument document;
        try { document = XDocument.Load(path, LoadOptions.SetLineInfo); }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            diagnostics.Add(BuildDiagnostic.Error("DBD-INT-PROJECT", $"{relative} cannot be read as a project file: {ex.Message}", relative));
            return null;
        }
        var root = document.Root!;
        if (root.Name.LocalName != "Project" || (string?)root.Attribute("Sdk") != Sdk)
        {
            diagnostics.Add(Problem(relative, root, $"A project file here is <Project Sdk=\"{Sdk}\">; this one is <{root.Name.LocalName}{((string?)root.Attribute("Sdk") is { } sdk ? $" Sdk=\"{sdk}\"" : "")}>."));
            return null;
        }

        var errorsBefore = diagnostics.Count(d => d.IsError);
        var packages = new List<PackageRequest>();
        var usings = new List<string>();
        bool implicitUsings = false, nullable = false, allowUnsafe = false, warningsAsErrors = false;
        var defines = new List<string>();
        foreach (var element in root.Descendants())
        {
            var name = element.Name.LocalName;
            if (element.Attribute("Condition") is not null) { diagnostics.Add(Problem(relative, element, $"<{name}> has a Condition, which only MSBuild can decide; state the value it should have.")); continue; }
            if (Refused.Contains(name)) { diagnostics.Add(Problem(relative, element, $"<{name}> needs MSBuild, which runs code of the project's own and does not run here; a project built here is its .cs files and its PackageReferences.")); continue; }
            if (element.Parent == root || element.Parent?.Name.LocalName is not ("PropertyGroup" or "ItemGroup")) continue;
            var value = element.Value.Trim();
            switch (name)
            {
                case "TargetFramework":
                    var expected = $"net{Environment.Version.Major}.0";
                    if (!string.Equals(value, expected, StringComparison.OrdinalIgnoreCase)) diagnostics.Add(Problem(relative, element, $"The target framework is {value}; a package runs on {expected}, the .NET of the Runner's task host."));
                    break;
                case "TargetFrameworks":
                    diagnostics.Add(Problem(relative, element, "<TargetFrameworks> builds more than one framework; a package is one: write <TargetFramework>."));
                    break;
                case "Nullable": nullable = value.Equals("enable", StringComparison.OrdinalIgnoreCase); break;
                case "ImplicitUsings": implicitUsings = value.Equals("enable", StringComparison.OrdinalIgnoreCase) || value.Equals("true", StringComparison.OrdinalIgnoreCase); break;
                case "AllowUnsafeBlocks": allowUnsafe = value.Equals("true", StringComparison.OrdinalIgnoreCase); break;
                case "TreatWarningsAsErrors": warningsAsErrors = value.Equals("true", StringComparison.OrdinalIgnoreCase); break;
                case "DefineConstants": defines.AddRange(value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(d => !d.StartsWith("$(", StringComparison.Ordinal))); break;
                case "Using" when element.Parent!.Name.LocalName == "ItemGroup":
                    if ((string?)element.Attribute("Include") is { Length: > 0 } space) usings.Add((string?)element.Attribute("Static") == "true" ? "static " + space : (string?)element.Attribute("Alias") is { Length: > 0 } alias ? $"{alias} = {space}" : space);
                    break;
                case "PackageReference" when element.Parent!.Name.LocalName == "ItemGroup":
                    if (Package(element, relative, diagnostics) is { } request) packages.Add(request);
                    break;
            }
        }
        return diagnostics.Count(d => d.IsError) > errorsBefore ? null : new(packages, usings, implicitUsings, nullable, allowUnsafe, defines, warningsAsErrors);
    }

    /// <summary>
    /// One <c>PackageReference</c> as an exact request. A reference to a DbDataKit library is no request: the build compiles against the suite's own copy, which the task host carries, so it is skipped with a note.
    /// </summary>
    private static PackageRequest? Package(XElement element, string relative, List<BuildDiagnostic> diagnostics)
    {
        var id = (string?)element.Attribute("Include") ?? "";
        var version = ((string?)element.Attribute("Version") ?? element.Element(element.Name.Namespace + "Version")?.Value ?? "").Trim();
        var line = ((IXmlLineInfo)element).HasLineInfo() ? ((IXmlLineInfo)element).LineNumber : 0;
        if (id.StartsWith("DbDataKit.", StringComparison.OrdinalIgnoreCase))
        {
            diagnostics.Add(new BuildDiagnostic("info", "DBD-INT-PACKAGE", $"{id} is the suite's own library: the build compiles against the copy the Runner's task host carries, not a package.", relative, line > 0 ? line : null));
            return null;
        }
        if (version.StartsWith('[') && version.EndsWith(']') && !version.Contains(',', StringComparison.Ordinal)) version = version[1..^1];
        try { return PackageRequest.Exact(id, version) with { Line = line }; }
        catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidOperationException or LibraryValidationException)
        {
            diagnostics.Add(BuildDiagnostic.Error("DBD-INT-PACKAGE", $"<PackageReference Include=\"{id}\" Version=\"{version}\"> is not one exact version ({ex.Message}); a package of a build here is pinned, as 1.2.3.", relative, line > 0 ? line : null));
            return null;
        }
    }

    private static BuildDiagnostic Problem(string relative, XElement element, string message) =>
        BuildDiagnostic.Error("DBD-INT-PROJECT", message, relative, ((IXmlLineInfo)element).HasLineInfo() ? ((IXmlLineInfo)element).LineNumber : null);
}
