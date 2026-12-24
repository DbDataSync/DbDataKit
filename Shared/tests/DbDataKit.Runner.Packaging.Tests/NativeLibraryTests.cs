namespace DbDataKit.Runner.Packaging.Tests;

/// <summary>
/// A package with native libraries, built for one platform (docs/integrations.md, "Native libraries"): the natives of each package's best <c>runtimes/&lt;rid&gt;/native/</c> folder for the build's platform go flat into
/// <c>files/bin/</c> beside the assemblies, the built <c>package.yaml</c> says <c>platform:</c>, and what cannot be carried is refused naming it.
/// </summary>
public sealed class NativeLibraryTests
{
    private static string Job(params string[] packages) => string.Join("\n", packages.Select(p => $"#r \"nuget: {p}, 1.0.0\"")) + "\n" + Scratch.Job;

    private static Scratch Project(params string[] packages)
    {
        var s = new Scratch();
        s.AddGreeter();
        s.Write("package.yaml", Scratch.Manifest);
        s.Write("src/greet.csx", Job(packages));
        return s;
    }

    private static void AddSqlite(Scratch s) => s.AddPackage("Fake.Sqlite.Native", "1.0.0",
        ("runtimes/linux-x64/native/libe_sqlite3.so", "linux x64 build"),
        ("runtimes/linux-arm64/native/libe_sqlite3.so", "linux arm64 build"),
        ("runtimes/unix/native/libe_sqlite3.so", "generic unix build"),
        ("runtimes/unix/native/libextra.so", "a file only the unix folder has"),
        ("runtimes/win-x64/native/e_sqlite3.dll", "windows build"));

    private static async Task<PackageBuildResult> Build(Scratch s, string platform)
    {
        var result = await CsxPackageBuilder.BuildAsync(s.Project, Path.Combine(s.Root, "out"), new PackageBuildOptions { CacheDirectory = s.Cache, Sources = [new DbDataKit.Scripting.PackageSource(s.Feed)], Platform = platform });
        return result;
    }

    private static string Out(Scratch s, string relative) => Path.Combine(s.Root, "out", relative.Replace('/', Path.DirectorySeparatorChar));

    [Fact]
    public async Task The_natives_of_the_best_folder_for_the_platform_go_flat_beside_the_assemblies_and_the_manifest_says_the_platform()
    {
        using var s = Project("Fake.Sqlite.Native");
        AddSqlite(s);

        var result = await Build(s, "linux-x64");

        Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics));
        Assert.Equal("linux x64 build", File.ReadAllText(Out(s, "files/bin/libe_sqlite3.so")));
        // one folder per package, as NuGet takes it: the unix folder's other file is not mixed in, and no runtimes/ folder is written
        Assert.False(File.Exists(Out(s, "files/bin/libextra.so")));
        Assert.False(File.Exists(Out(s, "files/bin/e_sqlite3.dll")));
        Assert.False(Directory.Exists(Out(s, "files/runtimes")));
        Assert.Contains("bin/libe_sqlite3.so", result.Files!);
        var manifest = PackageManifestReader.LoadFile(Out(s, "package.yaml")).ThrowIfInvalid();
        Assert.Equal("linux-x64", manifest.Platform);
        Assert.Contains(result.Diagnostics, d => d.Severity == "info" && d.Code == "DBD-INT-NATIVE" && d.Message.Contains("runs only on a Runner of linux-x64"));
    }

    [Fact]
    public async Task A_build_for_another_platform_takes_that_platforms_natives()
    {
        using var s = Project("Fake.Sqlite.Native");
        AddSqlite(s);

        var result = await Build(s, "win-x64");

        Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics));
        Assert.Equal("windows build", File.ReadAllText(Out(s, "files/bin/e_sqlite3.dll")));
        Assert.False(File.Exists(Out(s, "files/bin/libe_sqlite3.so")));
        Assert.Equal("win-x64", PackageManifestReader.LoadFile(Out(s, "package.yaml")).ThrowIfInvalid().Platform);
    }

    [Fact]
    public async Task A_package_without_natives_says_no_platform_and_builds_for_any()
    {
        using var s = Project();

        var result = await Build(s, "osx-arm64");

        Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics));
        Assert.Null(PackageManifestReader.LoadFile(Out(s, "package.yaml")).ThrowIfInvalid().Platform);
    }

    [Fact]
    public async Task Two_packages_with_a_native_of_one_name_are_refused_naming_both()
    {
        using var s = Project("Fake.Sqlite.Native", "Other.Sqlite.Native");
        AddSqlite(s);
        s.AddPackage("Other.Sqlite.Native", "1.0.0", ("runtimes/linux-x64/native/libe_sqlite3.so", "another build"));

        var result = await Build(s, "linux-x64");

        Assert.False(result.Succeeded);
        var error = Assert.Single(result.Diagnostics, d => d.IsError);
        Assert.Equal("DBD-INT-NATIVE", error.Code);
        Assert.Contains("Fake.Sqlite.Native and Other.Sqlite.Native both bring a native library named libe_sqlite3.so", error.Message);
    }

    [Fact]
    public async Task Natives_for_a_platform_no_runner_runs_on_are_refused_naming_the_platforms()
    {
        using var s = Project("Fake.Sqlite.Native");
        AddSqlite(s);

        var result = await Build(s, "linux-arm64");

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, d => d.IsError && d.Message.Contains("this build is for linux-arm64, which is not a platform a Runner runs on (win-x64, linux-x64)"));
    }

    [Fact]
    public async Task A_manifest_that_names_another_platform_than_the_builds_is_refused()
    {
        using var s = Project("Fake.Sqlite.Native");
        AddSqlite(s);
        s.Write("package.yaml", Scratch.Manifest + "\nplatform: win-x64\n");

        var result = await Build(s, "linux-x64");

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, d => d.IsError && d.Message.Contains("says `platform: win-x64`, and this build is for linux-x64"));
    }

    [Fact]
    public async Task A_native_with_the_file_name_of_an_assembly_is_refused()
    {
        using var s = Project("Clash.Native");
        s.AddPackage("Clash.Native", "1.0.0", ("runtimes/win-x64/native/Greeter.dll", "a native with a managed name"));

        var result = await Build(s, "win-x64");

        Assert.False(result.Succeeded);
        Assert.Contains(result.Diagnostics, d => d.IsError && d.Message.Contains("The native library Greeter.dll of Clash.Native has the file name of an assembly"));
    }
}
