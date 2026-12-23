using System.Reflection;

namespace DbDataBuild.Tests.Unit;

/// <summary>Build's engine is the shared libraries <c>DbDataKit.Build.*</c>, and their types are in namespaces of that name, never in the program's <c>DbDataBuild.*</c>.</summary>
public sealed class EngineNamespaceTests
{
    [Fact]
    public void No_type_of_the_engine_libraries_is_in_a_DbDataBuild_namespace()
    {
        var libraries = Directory.EnumerateFiles(AppContext.BaseDirectory, "DbDataKit.Build.*.dll")
            .Select(path => Assembly.Load(AssemblyName.GetAssemblyName(path)))
            .ToList();
        Assert.True(libraries.Count >= 14, $"found {libraries.Count} engine libraries beside the tests");

        var outside = libraries
            .SelectMany(library => library.GetTypes())
            .Where(type => type.Namespace is { } name && (name == "DbDataBuild" || name.StartsWith("DbDataBuild.", StringComparison.Ordinal)))
            .Select(type => $"{type.Assembly.GetName().Name}: {type.FullName}")
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.Empty(outside);
    }
}
