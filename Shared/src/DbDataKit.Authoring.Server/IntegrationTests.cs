using System.Globalization;
using DbDataKit.Runner.Packaging;
using DbDataKit.Sandbox;

namespace DbDataKit.Authoring.Server;

/// <summary>
/// One test run of an integration draft: how it ran (<see cref="Isolation"/>: <c>sandboxed</c>, <c>unsandboxed-allowed</c>, or <c>refused</c> when no sandbox answered at <c>sandbox.missing: refuse</c>, or
/// <c>not-run</c> when the package did not build), each test's outcome, and the findings with their files.
/// </summary>
public sealed record IntegrationTestReport(bool Ok, string Message, string Isolation, IReadOnlyList<TestOutcome> Tests, IReadOnlyList<BuildDiagnostic> Diagnostics);

/// <summary>
/// Runs the tests of an integration draft. The server builds the package and compiles the tests in its own process, which runs none of the project's code; the test host then runs them in a container of the
/// sandbox launcher that may read only the test host and write only its run's folder (the package, a copy of the draft for fixtures and the compiled tests), with no network, no secret and a time limit. A test
/// reaches its slots only through connection fakes (<c>TestConnections</c>). When no sandbox answers, <c>sandbox.missing</c> decides: <c>refuse</c> runs nothing and says so, naming the setting; <c>allow</c>
/// runs the test host as a child process with a cleared environment, labelled Unsandboxed (allowed), and the run is recorded in the audit.
/// Design: docs/integrations.md#running-the-tests-in-the-sandbox
/// </summary>
public sealed class IntegrationTests(IntegrationBuildSettings build, TestHostSettings settings)
{
    /// <summary>The audit's command for a test run without the sandbox (<c>sandbox.missing: allow</c>).</summary>
    public const string UnsandboxedAuditCommand = "integration.test.unsandboxed";

    /// <summary>How long one test may run (<see cref="IntegrationTester.TestTimeout"/>); a run may take this for each test and a minute more.</summary>
    public static TimeSpan RunTimeout(int tests) => IntegrationTester.TestTimeout * Math.Max(1, tests) + TimeSpan.FromMinutes(1);

    public async Task<IntegrationTestReport> RunAsync(string root, string project, string workspace, string person, CancellationToken cancellationToken)
    {
        root = Path.GetFullPath(root);
        var scratch = Directory.CreateTempSubdirectory("dbdatakit-integration-test-").FullName;
        try
        {
            var packaged = Path.Combine(scratch, "build");
            // built for where the test host runs, so the packages' native libraries are the ones that load there; a publish builds for the Runners' platform
            var runner = new TestHostRunner(settings);
            var options = build.Options(writeLock: false, IntegrationTester.TestLibrariesIn(Path.GetDirectoryName(settings.TestHostPath)!),
                await runner.PlatformAsync(cancellationToken).ConfigureAwait(false));
            var built = IntegrationProject.ProjectFile(root) is { } file
                ? await CsxPackageBuilder.BuildCompiledAsync(root, file, packaged, options, cancellationToken).ConfigureAwait(false)
                : await CsxPackageBuilder.BuildAsync(root, packaged, options, cancellationToken).ConfigureAwait(false);
            if (!built.Succeeded) return new(false, built.Message, "not-run", [], built.Diagnostics);

            var tests = await IntegrationTester.CompileTestsAsync(root, built, options, cancellationToken).ConfigureAwait(false);
            if (tests.Count == 0)
            {
                var none = IntegrationTester.NoTests(built);
                return new(true, none.Message, "not-run", [], none.Diagnostics);
            }

            var stage = Path.Combine(scratch, "run");
            Stage(root, built, tests, stage);
            var target = $"{project}/{workspace}";
            var (isolation, answer, problem) = await runner.RunAsync(stage, RunTimeout(tests.Count), IntegrationTestRun.ResultFile, IntegrationTestRun.Read<TestRunResult>,
                new TestRunUnsandboxed(UnsandboxedAuditCommand, target, project, workspace, person, ""), cancellationToken, natives: "package").ConfigureAwait(false);
            if (answer is null) return new(false, problem!, isolation, [], [.. built.Diagnostics, BuildDiagnostic.Error("DBD-INT-TEST-RUN", problem!)]);
            IReadOnlyList<TestOutcome> outcomes = [.. answer.Tests.Select(t => new TestOutcome(t.File, t.Passed, t.Message, TimeSpan.FromMilliseconds(t.Milliseconds)))];
            var result = IntegrationTester.Result(built, outcomes);
            return new(result.Succeeded, result.Message, isolation, outcomes, result.Diagnostics);
        }
        finally
        {
            try { Directory.Delete(scratch, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a file the test host's account wrote; the temp folder's to clean */ }
        }
    }

    /// <summary>The run's folder: the package's assemblies in <c>package/</c>, a copy of the draft without its git folder in <c>project/</c>, each compiled test in <c>tests/</c>, and the request.</summary>
    private static void Stage(string root, PackageBuildResult built, IReadOnlyList<CompiledTest> tests, string stage)
    {
        var bin = Path.GetDirectoryName(built.AssemblyPath!)!;
        // moved, not copied: the build's folder is not read again, and a package's native libraries can be large
        TestHostRunner.Move(bin, Path.Combine(stage, "package"));
        TestHostRunner.Copy(root, Path.Combine(stage, "project"), relative => relative.Split('/')[0] is not (".git" or "bin" or "obj" or ".build"));
        Directory.CreateDirectory(Path.Combine(stage, "tests"));
        var scripts = new List<TestRunScript>();
        for (var i = 0; i < tests.Count; i++)
        {
            string? image = null;
            if (tests[i].Image is { } bytes)
            {
                image = $"tests/{i.ToString(CultureInfo.InvariantCulture)}.dll";
                File.WriteAllBytes(Path.Combine(stage, image), bytes);
            }

            scripts.Add(new TestRunScript(tests[i].File, image, tests[i].Error));
        }

        IntegrationTestRun.Write(Path.Combine(stage, IntegrationTestRun.RequestFile), new TestRunRequest(IntegrationTestRun.Version, "package", "project", scripts));
    }
}
