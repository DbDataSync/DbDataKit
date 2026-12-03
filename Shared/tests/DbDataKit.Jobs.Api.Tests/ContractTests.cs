using System.Reflection;
using System.Xml.Linq;

namespace DbDataKit.Jobs.Api.Tests;

/// <summary>
/// DbDataKit.Jobs.Api is a contract package: it holds interfaces, plain records and enums, and references only the connection API packages, the logging abstractions (the run's log is an
/// <c>ILogger</c>) and the framework, so a job can compile against it with no implementation of the suite. DbDataKit.Jobs implements it.
/// </summary>
public sealed class ContractTests
{
    private static readonly Assembly Api = typeof(IRun).Assembly;

    /// <summary>The one package the contract may reference besides the framework and the connection APIs.</summary>
    private const string Logging = "Microsoft.Extensions.Logging.Abstractions";

    private static bool Allowed(string name) =>
        name.StartsWith("System", StringComparison.Ordinal) || name is "netstandard" or "mscorlib" or Logging || name.StartsWith("DbDataKit.Connections.Api", StringComparison.Ordinal);

    [Fact]
    public void The_compiled_contract_references_nothing_beyond_the_connection_apis_and_the_framework()
    {
        Assert.Equal("DbDataKit.Jobs.Api", Api.GetName().Name);
        var outside = Api.GetReferencedAssemblies().Select(a => a.Name!).Where(n => !Allowed(n)).ToList();
        Assert.True(outside.Count == 0, $"DbDataKit.Jobs.Api references {string.Join(", ", outside)}");
    }

    [Fact]
    public void The_project_file_names_no_project_or_package_beyond_the_connection_apis()
    {
        var project = XDocument.Load(ProjectFile());
        var problems = new List<string>();
        foreach (var reference in project.Descendants().Where(e => e.Name.LocalName is "ProjectReference" or "PackageReference" or "Reference" or "FrameworkReference"))
        {
            var include = reference.Attribute("Include")?.Value ?? "";
            var name = reference.Name.LocalName == "ProjectReference" ? Path.GetFileNameWithoutExtension(include.Replace('\\', '/')) : include;
            var ok = reference.Name.LocalName switch
            {
                "ProjectReference" => name.StartsWith("DbDataKit.Connections.Api", StringComparison.Ordinal),
                "PackageReference" => name == Logging,
                _ => false,
            };
            if (!ok) problems.Add($"{reference.Name.LocalName} {include}");
        }

        Assert.True(problems.Count == 0, $"DbDataKit.Jobs.Api.csproj references {string.Join(", ", problems)}");
    }

    [Fact]
    public void Every_public_type_is_an_interface_a_record_or_an_enum()
    {
        var others = Api.GetExportedTypes().Where(t => !(t.IsInterface || t.IsEnum || IsRecord(t))).Select(t => t.FullName).ToList();
        Assert.True(others.Count == 0, $"DbDataKit.Jobs.Api exports {string.Join(", ", others)}, which is neither an interface, a record nor an enum");
    }

    [Theory]
    [InlineData(typeof(Files), typeof(IFileLedger))]
    [InlineData(typeof(FileClaim), typeof(IFileClaim))]
    [InlineData(typeof(Inbox<object>), typeof(IInbox<object>))]
    [InlineData(typeof(InboxItem<object>), typeof(IInboxItem<object>))]
    [InlineData(typeof(EngineWork), typeof(IWorkQueue))]
    public void The_job_library_implements_each_service(Type implementation, Type contract) =>
        Assert.True(contract.IsAssignableFrom(implementation), $"{implementation.Name} does not implement {contract.Name}");

    [Fact]
    public void The_job_library_forwards_each_type_it_moved_to_the_contract()
    {
        var forwarded = typeof(Files).Assembly.GetForwardedTypes().ToHashSet();
        foreach (var type in new[] { typeof(IRun), typeof(RunnerWorkItem), typeof(WorkFinish), typeof(WorkSubject), typeof(WorkSnapshot) })
        {
            Assert.Same(Api, type.Assembly);
            Assert.Contains(type, forwarded);
        }
    }

    /// <summary>The compiler gives a record class a <c>&lt;Clone&gt;$</c> method, which no other class can declare.</summary>
    private static bool IsRecord(Type type) => type.GetMethod("<Clone>$") is not null;

    private static string ProjectFile()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "Shared", "src", "DbDataKit.Jobs.Api", "DbDataKit.Jobs.Api.csproj");
            if (File.Exists(candidate)) return candidate;
        }

        throw new FileNotFoundException("Shared/src/DbDataKit.Jobs.Api/DbDataKit.Jobs.Api.csproj was not found above " + AppContext.BaseDirectory);
    }
}
