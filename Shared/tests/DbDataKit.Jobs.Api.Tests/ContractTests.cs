using System.Reflection;
using System.Xml.Linq;
using DbDataKit.Jobs;

namespace DbDataKit.Jobs.Api.Tests;

/// <summary>
/// DbDataKit.Jobs.Api is a contract package: it holds interfaces, plain records, enums and plain exception classes, and references only the connection API packages, the logging abstractions (the run's log is an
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
    public void Every_public_type_is_an_interface_a_record_an_enum_or_a_plain_exception()
    {
        var others = Api.GetExportedTypes().Where(t => !(t.IsInterface || t.IsEnum || IsRecord(t) || IsPlainException(t))).Select(t => t.FullName).ToList();
        Assert.True(others.Count == 0, $"DbDataKit.Jobs.Api exports {string.Join(", ", others)}, which is neither an interface, a record, an enum nor a plain exception class");
    }

    [Fact]
    public void Every_public_type_is_in_the_contract_namespace()
    {
        var others = Api.GetExportedTypes().Where(t => t.Namespace != "DbDataKit.Jobs.Api").Select(t => t.FullName).ToList();
        Assert.True(others.Count == 0, $"DbDataKit.Jobs.Api exports {string.Join(", ", others)} outside the namespace DbDataKit.Jobs.Api");
    }

    [Fact]
    public void An_exception_with_logic_is_not_a_plain_exception()
    {
        Assert.True(IsPlainException(typeof(TaskFailureException)));
        Assert.True(IsPlainException(typeof(UnitFailedException)));
        Assert.False(IsPlainException(typeof(ExceptionWithLogic)));
        Assert.False(IsPlainException(typeof(string)));
    }

    [Theory]
    [InlineData("Run", typeof(IRun))]
    [InlineData("Files", typeof(IFileLedger))]
    [InlineData("Work", typeof(IWorkQueue))]
    [InlineData("Tracking", typeof(IRemoteTrackingCopy))]
    [InlineData("Quality", typeof(IQualityResults))]
    public void A_job_reaches_each_service_as_a_contract_interface(string member, Type contract)
    {
        var property = typeof(RunnerJob<NoInput, NoProgress, NoSlots>).GetProperty(member, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(property);
        Assert.Equal(contract, property.PropertyType);
    }

    [Fact]
    public void The_job_s_calls_on_its_run_return_contract_types()
    {
        var methods = typeof(RunnerJob<NoInput, NoProgress, NoSlots>).GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
            .Where(m => m.IsFamily && m.Name is "Step" or "Inbox").ToList();
        Assert.Equal(3, methods.Count);
        foreach (var method in methods)
            Assert.True(method.ReturnType.Assembly == Api, $"RunnerJob.{method.Name} returns {method.ReturnType.Name}, which is not a type of DbDataKit.Jobs.Api");
    }

    /// <summary>An exception class that declares nothing but constructors and read-only properties: what a job catches, with no behaviour of its own.</summary>
    private static bool IsPlainException(Type type)
    {
        if (!type.IsClass || !typeof(Exception).IsAssignableFrom(type)) return false;
        const BindingFlags declared = BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        if (type.GetMethods(declared).Any(m => !(m.IsSpecialName && m.Name.StartsWith("get_", StringComparison.Ordinal)))) return false;
        return type.GetProperties(declared).All(p => p.SetMethod is null);
    }

    private sealed class ExceptionWithLogic(string message) : Exception(message)
    {
        public string Shout() => Message.ToUpperInvariant();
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
