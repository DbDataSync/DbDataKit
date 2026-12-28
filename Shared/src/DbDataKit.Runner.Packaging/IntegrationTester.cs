using System.Diagnostics;
using System.Reflection;
using DbDataKit.Jobs;
using DbDataKit.Jobs.Testing;
using DbDataKit.Scripting;

namespace DbDataKit.Runner.Packaging;

/// <summary>A test script failed: its message is what the author wrote or what the check found.</summary>
public sealed class IntegrationTestFailure(string message) : Exception(message);

/// <summary>
/// What a test script (<c>tests/*.csx</c>) can call by name: a handful of checks that throw, and the project's folder for fixtures. A script is a test; it passes when it finishes and fails when it throws. The job classes of
/// <c>src/</c> are in scope by their own names, so a test is <c>var sim = new RunSimulator&lt;Extract&gt;(...); await sim.RunAsync(); True(sim.Outcome == RunOutcome.Succeeded);</c>.
/// </summary>
public sealed class IntegrationTestGlobals(string projectFolder)
{
    /// <summary>The project's folder, for a fixture (<c>Path.Combine(Project, "tests", "data", "page1.json")</c>).</summary>
    public string Project { get; } = projectFolder;

    public void True(bool condition, string? message = null)
    {
        if (!condition) throw new IntegrationTestFailure(message ?? "A check was not true.");
    }

    public void Equal<T>(T expected, T actual, string? message = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new IntegrationTestFailure($"{message ?? "The values differ."} Expected {Show(expected)}, got {Show(actual)}.");
    }

    public void Fail(string message) => throw new IntegrationTestFailure(message);

    private static string Show<T>(T value) => value is null ? "null" : value is string s ? $"\"{s}\"" : value.ToString() ?? "";
}

/// <summary>One test script compiled: its image, or the reason it has none (it does not compile, or it asks for packages).</summary>
public sealed record CompiledTest(string File, byte[]? Image, string? Error);

/// <summary>One test script's result.</summary>
public sealed record TestOutcome(string File, bool Passed, string? Message, TimeSpan Elapsed);

/// <summary>What <see cref="IntegrationTester"/> did: the build it made first and one outcome per test script.</summary>
public sealed record PackageTestResult(bool Succeeded, string Message, IReadOnlyList<BuildDiagnostic> Diagnostics, IReadOnlyList<TestOutcome> Tests, PackageBuildResult Build);

/// <summary>
/// Runs the tests of a csx integration with no SDK (docs/integrations.md): builds the package into a scratch folder, then compiles each <c>tests/**/*.csx</c> as a script against the built assembly, DbDataKit.Jobs and <c>RunSimulator</c>, and runs it in a
/// load context of its own beside the integration's packages. The DbDataKit.Jobs library's types come from this process, so a job and the simulator agree on them. A test runs trusted code in the tool's process; it is not a sandbox (the Workspace's child process is).
/// </summary>
public static class IntegrationTester
{
    public static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(60);

    /// <summary>The assembly, and namespace, of the test connector runtime (<c>TestConnections</c>) a test binds its slots with.</summary>
    public const string TestConnectionsAssembly = "DbDataKit.Connectors.Hosted";

    /// <summary>The test libraries of a test host's folder (<see cref="PackageBuildOptions.TestLibraries"/>): its <c>DbDataKit.*</c> assemblies, which hold the test connector runtime and what it uses.</summary>
    public static IReadOnlyList<string> TestLibrariesIn(string folder) =>
        Directory.Exists(folder) ? [.. Directory.EnumerateFiles(folder, "DbDataKit.*.dll").Order(StringComparer.Ordinal)] : [];

    public static async Task<PackageTestResult> TestAsync(string root, PackageBuildOptions options, CancellationToken cancellationToken = default)
    {
        root = Path.GetFullPath(root);
        var scratch = Path.Combine(options.CacheDirectory, "test-build", Guid.NewGuid().ToString("N")[..12]);
        try
        {
            var build = await CsxPackageBuilder.BuildAsync(root, scratch, options, cancellationToken).ConfigureAwait(false);
            if (!build.Succeeded) return new(false, build.Message, build.Diagnostics, [], build);
            var tests = await CompileTestsAsync(root, build, options, cancellationToken).ConfigureAwait(false);
            if (tests.Count == 0) return NoTests(build);
            var outcomes = await RunTestsAsync(tests, RuntimeClosure(build), root, cancellationToken).ConfigureAwait(false);
            return Result(build, outcomes);
        }
        finally
        {
            RemoveScratch(scratch);
        }
    }

    /// <summary>What a build whose project has no test script answers: the package builds, with a warning that says where a test goes.</summary>
    public static PackageTestResult NoTests(PackageBuildResult build) =>
        new(true, "The package builds; there are no tests.",
            [.. build.Diagnostics, new BuildDiagnostic("warning", "DBD-INT-NOTESTS", "The project has no tests: add a script to tests/ (tests/<name>.csx); it passes when it finishes and fails when it throws.")], [], build);

    /// <summary>The result of a build and the outcomes of its tests: each failed test is an error naming its file.</summary>
    public static PackageTestResult Result(PackageBuildResult build, IReadOnlyList<TestOutcome> outcomes)
    {
        var diagnostics = new List<BuildDiagnostic>(build.Diagnostics);
        var failed = outcomes.Count(o => !o.Passed);
        foreach (var outcome in outcomes.Where(o => !o.Passed)) diagnostics.Add(BuildDiagnostic.Error("DBD-INT-TEST", outcome.Message ?? "The test failed.", outcome.File));
        return new(failed == 0, failed == 0 ? $"{outcomes.Count} test(s) passed." : $"{failed} of {outcomes.Count} test(s) failed.", diagnostics, outcomes, build);
    }

    /// <summary>
    /// Compiles each test script of <paramref name="root"/> against the built package (<paramref name="build"/>), DbDataKit.Jobs, the simulator and the test connector runtime. Compiling runs none of the project's code, so a
    /// server can compile here and run the images elsewhere (<see cref="RunTestsAsync"/>). A script that does not compile, or asks for packages of its own, is a <see cref="CompiledTest"/> with its error and no image.
    /// </summary>
    public static async Task<IReadOnlyList<CompiledTest>> CompileTestsAsync(string root, PackageBuildResult build, PackageBuildOptions options, CancellationToken cancellationToken = default)
    {
        root = Path.GetFullPath(root);
        var closure = new Closure();
        foreach (var (key, value) in build.Closure!.Compile) closure.Compile[key] = value;
        var hostReferences = CsxPackageBuilder.JobsReferences(typeof(RunSimulator<>).Assembly, typeof(IntegrationTester).Assembly)
            .Concat(CsxPackageBuilder.LibraryReferences()).Append(build.AssemblyPath!).Concat(build.Closure.Compile.Values).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        // the test libraries the references do not hold already, by simple name: one copy of each assembly
        var names = hostReferences.Select(Path.GetFileNameWithoutExtension).ToHashSet(StringComparer.OrdinalIgnoreCase);
        hostReferences.AddRange(options.TestLibraries.Where(l => names.Add(Path.GetFileNameWithoutExtension(l))));
        var hosted = hostReferences.Any(r => Path.GetFileNameWithoutExtension(r).Equals(TestConnectionsAssembly, StringComparison.OrdinalIgnoreCase));
        var compiler = new CsxCompiler(new CsxCompilerOptions
        {
            CacheDirectory = Path.Combine(options.CacheDirectory, "csx"),
            HostReferences = hostReferences,
            BannedNamespaces = [],
            GlobalsType = typeof(IntegrationTestGlobals),
            Imports = ["System", "System.IO", "System.Linq", "System.Collections.Generic", "System.Threading.Tasks", "DbDataKit.Runner", "DbDataKit.Jobs", "DbDataKit.Jobs.Api", "DbDataKit.Jobs.Testing", "DbDataKit.State",
                .. (hosted ? new[] { TestConnectionsAssembly } : [])],
        });

        var compiled = new List<CompiledTest>();
        foreach (var file in IntegrationProject.TestFiles(root))
        {
            var relative = IntegrationProject.Relative(root, file);
            string text;
            try { text = await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false); }
            catch (IOException ex) { compiled.Add(new(relative, null, $"{relative} cannot be read: {ex.Message}")); continue; }

            IReadOnlyList<PackageRequest> asked;
            string source;
            try { (asked, source) = ScriptDirectives.Extract(text, exactOnly: true); }
            catch (ScriptDirectiveException ex) { compiled.Add(new(relative, null, $"{relative}:{ex.Line}: {ex.Message}")); continue; }
            if (asked.Count > 0)
            {
                compiled.Add(new(relative, null, $"{relative}:{asked[0].Line}: a test uses the packages of the integration; ask for '{asked[0].Id}' with #r \"nuget:\" in a file of src/."));
                continue;
            }

            var result = compiler.Compile(source, relative, closure);
            compiled.Add(result.Success ? new(relative, result.Image!, null)
                : new(relative, null, "It does not compile: " + string.Join(" | ", result.Diagnostics.Where(d => d.IsError).Select(d => $"{relative}:{d.Line}: {d.Message}"))));
        }

        return compiled;
    }

    /// <summary>The assemblies a test loads: the package's own and its packages', and the packages' native libraries, as the build found them.</summary>
    public static Closure RuntimeClosure(PackageBuildResult build)
    {
        var closure = new Closure();
        foreach (var (key, value) in build.Closure!.Managed) closure.Managed[key] = value;
        foreach (var (key, value) in build.Closure.Native) closure.Native[key] = value;
        closure.Managed[Path.GetFileNameWithoutExtension(build.AssemblyPath!)] = build.AssemblyPath!;
        return closure;
    }

    /// <summary>
    /// What a test loads from a built package's folder of assemblies (<c>files/bin/</c>), where the build put the packages' native libraries flat beside the assemblies: each <c>.dll</c> with .NET metadata is an
    /// assembly, by its simple name; every other library (a <c>.dll</c> with no metadata, a <c>.so</c>, a <c>.dylib</c>) is a native library, by its file name, which the test's load context finds when a
    /// <c>DllImport</c> asks for it. Design: docs/integrations.md#native-libraries
    /// </summary>
    public static Closure RuntimeClosure(string binFolder)
    {
        var closure = new Closure();
        foreach (var file in Directory.EnumerateFiles(binFolder))
        {
            var name = Path.GetFileName(file);
            if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && IsAssembly(file)) closure.Managed[Path.GetFileNameWithoutExtension(file)] = file;
            else if (IsNativeLibrary(name)) closure.Native[name] = file;
        }

        return closure;
    }

    /// <summary>Whether <paramref name="file"/> is a .NET assembly: a PE file with metadata. A native Windows library is a PE file without it.</summary>
    internal static bool IsAssembly(string file)
    {
        try
        {
            using var stream = File.OpenRead(file);
            using var reader = new System.Reflection.PortableExecutable.PEReader(stream);
            return reader.HasMetadata;
        }
        // recovery: a file that is not a .NET assembly holds no metadata
        catch (BadImageFormatException)
        {
            return false;
        }
    }

    private static bool IsNativeLibrary(string name) =>
        name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".dylib", StringComparison.Ordinal) || name.EndsWith(".so", StringComparison.Ordinal) || name.Contains(".so.", StringComparison.Ordinal);

    /// <summary>
    /// Runs compiled tests one by one, each in a load context of its own over <paramref name="closure"/>, with <paramref name="project"/> as the folder of its fixtures. A test with no image fails with its compile error. This runs the
    /// project's code: on a server it runs only in the sandbox (the test host).
    /// </summary>
    public static async Task<IReadOnlyList<TestOutcome>> RunTestsAsync(IReadOnlyList<CompiledTest> tests, Closure closure, string project, CancellationToken cancellationToken = default)
    {
        var outcomes = new List<TestOutcome>();
        foreach (var test in tests)
        {
            var clock = Stopwatch.StartNew();
            outcomes.Add(test.Image is null ? new(test.File, false, test.Error, clock.Elapsed) : await RunOneAsync(test, closure, project, clock, cancellationToken).ConfigureAwait(false));
        }

        return outcomes;
    }

    /// <summary>
    /// Removes the folder the package was built in. The tests loaded its assembly in collectible contexts that are unloaded by now, but Windows keeps the file open (<see cref="UnauthorizedAccessException"/>, not an
    /// <see cref="IOException"/>) until they are collected: a collection and another try. A folder that stays is the operating system's temp folder to clean, not a failure of the tests.
    /// </summary>
    private static void RemoveScratch(string scratch)
    {
        for (var attempt = 0; attempt < 5 && Directory.Exists(scratch); attempt++)
        {
            try { Directory.Delete(scratch, recursive: true); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                Thread.Sleep(100);
            }
        }
    }

    private static async Task<TestOutcome> RunOneAsync(CompiledTest test, Closure closure, string root, Stopwatch clock, CancellationToken cancellationToken)
    {
        var relative = test.File;
        var context = new ClosureLoadContext("integration-test:" + relative, closure, CsxPackageBuilder.Shared);
        try
        {
            await CsxCompiler.RunAsync(test.Image!, context, new IntegrationTestGlobals(root)).WaitAsync(TestTimeout, cancellationToken).ConfigureAwait(false);
            return new(relative, true, null, clock.Elapsed);
        }
        catch (TimeoutException) { return new(relative, false, $"It ran longer than {TestTimeout.TotalSeconds:0} s.", clock.Elapsed); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var inner = ex is TargetInvocationException { InnerException: { } i } ? i : ex;
            return new(relative, false, inner is IntegrationTestFailure ? inner.Message : $"{inner.GetType().Name}: {inner.Message}", clock.Elapsed);
        }
        finally { context.Unload(); }
    }
}
