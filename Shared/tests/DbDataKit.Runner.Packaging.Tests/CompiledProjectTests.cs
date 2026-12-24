namespace DbDataKit.Runner.Packaging.Tests;

/// <summary>
/// A compiled project built with no .NET SDK and no MSBuild: the project file is read for its packages and compiler settings, the <c>.cs</c> files are compiled with the csx build's compiler, and a project file
/// that needs MSBuild is refused naming the element and its line. Nothing built is loaded: a job whose constructors write a file builds and writes nothing.
/// </summary>
public sealed class CompiledProjectTests
{
    private const string ProjectFile = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
            <Nullable>enable</Nullable>
            <ImplicitUsings>enable</ImplicitUsings>
          </PropertyGroup>
          <ItemGroup>
            <PackageReference Include="Greeter" Version="1.0.0" />
            <PackageReference Include="DbDataKit.Jobs" Version="1.0.0" />
            <Using Include="DbDataKit.Jobs" />
            <Using Include="DbDataKit.Jobs.Api" />
          </ItemGroup>
        </Project>
        """;

    private static string Job(string marker) => $$"""
        namespace Greeting;

        public static class GreetCounters { public static readonly Counter Letters = new("letters"); }

        [RunnerTask("greet")]
        public sealed class Greet : RunnerJob<NoInput, NoProgress, NoSlots>
        {
            static Greet() => File.WriteAllText(@"{{marker}}", "ran");
            protected override Task RunAsync(CancellationToken ct)
            {
                Count(GreetCounters.Letters, global::Greeter.Greeting.Say("world").Length);
                return Task.CompletedTask;
            }
        }
        """;

    [Fact]
    public async Task A_compiled_project_builds_from_its_project_file_and_cs_files_and_runs_none_of_its_code()
    {
        using var s = new Scratch();
        s.AddGreeter();
        s.Write("package.yaml", Scratch.Manifest);
        s.Write("src/Greeting.csproj", ProjectFile);
        var marker = Path.Combine(s.Root, "ran.txt");
        s.Write("src/Greet.cs", Job(marker));
        s.Write("src/obj/Stale.cs", "this is not C#");   // obj/ and bin/ are left out
        var output = Path.Combine(s.Root, "out");

        var result = await CsxPackageBuilder.BuildCompiledAsync(s.Project, Path.Combine(s.Project, "src", "Greeting.csproj"), output, s.Options());

        Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics));
        Assert.Equal(["greet"], result.Tasks);
        Assert.True(File.Exists(Path.Combine(output, "files", "bin", "greeting.dll")));
        Assert.True(File.Exists(Path.Combine(output, "files", "bin", "Greeter.dll")));
        Assert.Contains(result.Diagnostics, d => d.Severity == "info" && d.Message.Contains("DbDataKit.Jobs"));
        Assert.False(File.Exists(marker), "the build ran the job's code");
    }

    [Fact]
    public async Task A_compiled_project_written_in_csharp_14_builds()
    {
        using var s = new Scratch();
        s.AddGreeter();
        s.Write("package.yaml", Scratch.Manifest);
        s.Write("src/Greeting.csproj", ProjectFile);
        s.Write("src/Greet.cs", """
            namespace Greeting;

            public static class Words
            {
                extension(string text) { public int Twice => text.Length * 2; }
            }

            [RunnerTask("greet")]
            public sealed class Greet : RunnerJob<NoInput, NoProgress, NoSlots>
            {
                public string Name { get; set => field = value.Trim(); } = "world";
                protected override Task RunAsync(CancellationToken ct) => Task.FromResult(Name.Twice);
            }
            """);
        var output = Path.Combine(s.Root, "out");

        var result = await CsxPackageBuilder.BuildCompiledAsync(s.Project, Path.Combine(s.Project, "src", "Greeting.csproj"), output, s.Options());

        Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics));
        Assert.Equal(["greet"], result.Tasks);
    }

    [Theory]
    [InlineData("<Target Name=\"Stamp\" BeforeTargets=\"Build\" />", "DBD-INT-PROJECT", "<Target>")]
    [InlineData("<Import Project=\"extra.props\" />", "DBD-INT-PROJECT", "<Import>")]
    [InlineData("<ItemGroup><ProjectReference Include=\"../Other/Other.csproj\" /></ItemGroup>", "DBD-INT-PROJECT", "<ProjectReference>")]
    [InlineData("<PropertyGroup Condition=\"'$(Configuration)' == 'Debug'\"><Nullable>disable</Nullable></PropertyGroup>", "DBD-INT-PROJECT", "Condition")]
    [InlineData("<ItemGroup><PackageReference Include=\"Greeter\" Version=\"1.*\" /></ItemGroup>", "DBD-INT-PACKAGE", "exact version")]
    public void A_project_file_that_needs_msbuild_is_refused_naming_what_and_its_line(string element, string code, string words)
    {
        using var s = new Scratch();
        s.Write("src/Greeting.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\">\n  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>\n  " + element + "\n</Project>\n");
        var diagnostics = new List<BuildDiagnostic>();
        Assert.Null(CompiledProjectFile.Read(Path.Combine(s.Project, "src", "Greeting.csproj"), "src/Greeting.csproj", diagnostics));
        var finding = Assert.Single(diagnostics, d => d.Severity == "error");
        Assert.Equal(code, finding.Code);
        Assert.Equal("src/Greeting.csproj", finding.File);
        Assert.Equal(3, finding.Line);
        Assert.Contains(words, finding.Message);
    }

    [Theory]
    [InlineData("<Project>", "Microsoft.NET.Sdk")]
    [InlineData("<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup>", "net10.0")]
    public void A_project_file_for_another_sdk_or_runtime_is_refused(string open, string words)
    {
        using var s = new Scratch();
        s.Write("Greeting.csproj", open + "\n</Project>\n");
        var diagnostics = new List<BuildDiagnostic>();
        Assert.Null(CompiledProjectFile.Read(Path.Combine(s.Project, "Greeting.csproj"), "Greeting.csproj", diagnostics));
        Assert.Contains(diagnostics, d => d.Code == "DBD-INT-PROJECT" && d.Message.Contains(words));
    }

    [Fact]
    public async Task A_directory_build_file_is_refused_and_a_nuget_config_is_named_as_not_read()
    {
        using var s = new Scratch();
        s.AddGreeter();
        s.Write("package.yaml", Scratch.Manifest);
        s.Write("src/Greeting.csproj", ProjectFile);
        s.Write("src/Greet.cs", Job(Path.Combine(s.Root, "ran.txt")));
        s.Write("Directory.Build.props", "<Project />");
        s.Write("nuget.config", "<configuration />");

        var result = await CsxPackageBuilder.BuildCompiledAsync(s.Project, Path.Combine(s.Project, "src", "Greeting.csproj"), Path.Combine(s.Root, "out"), s.Options());

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, d => d.IsError && d.Code == "DBD-INT-PROJECT" && d.File == "Directory.Build.props");
        Assert.Contains(result.Diagnostics, d => d.Severity == "warning" && d.File == "nuget.config");
    }
}
