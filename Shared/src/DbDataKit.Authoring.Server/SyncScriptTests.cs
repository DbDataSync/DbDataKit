using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Secrets;
using DbDataKit.Sync.Scripting;

namespace DbDataKit.Authoring.Server;

/// <summary>
/// One test of a Sync draft's script: how it ran (<see cref="Isolation"/>: <c>sandboxed</c>, <c>unsandboxed-allowed</c>, <c>refused</c> when no sandbox answered at <c>sandbox.missing: refuse</c>, or <c>not-run</c>
/// when the script or its packages could not be found), and what the script did (<see cref="Outcome"/>: the cases, the log lines it wrote, the compiler's or the script's words), or why there is nothing.
/// </summary>
public sealed record SyncScriptTestReport(bool Ok, string Message, string Isolation, ScriptSampleOutcome? Outcome);

/// <summary>
/// Tests a Sync draft's script against generated input. The server fetches the script's packages through its outbound list and compiles and runs nothing; the test host then compiles the script and runs it in a
/// container of the sandbox launcher on a copy of the draft's configuration folder, with no network, no secret and a time limit. It opens no connection. When no sandbox answers, <c>sandbox.missing</c> decides,
/// as for an integration's tests (<see cref="TestHostRunner"/>).
/// Design: docs/authoring-metadata.md#a-scripts-test-runs-in-the-workspaces-sandbox
/// </summary>
/// <param name="settings">Where the test host runs: the server's sandbox and <c>sandbox.missing</c>.</param>
/// <param name="nuGetSource">Where a script's packages come from; null: nuget.org.</param>
/// <param name="nuGetHandler">Makes the handler a package download goes through: the server's outbound gate's; null: NuGet's own.</param>
public sealed class SyncScriptTests(TestHostSettings settings, string? nuGetSource = null, Func<HttpMessageHandler>? nuGetHandler = null)
{
    /// <summary>The audit's command for a script's test without the sandbox (<c>sandbox.missing: allow</c>).</summary>
    public const string UnsandboxedAuditCommand = "sync.script.test.unsandboxed";

    /// <summary>How long a script's test may run: compiling it, and running it against at most <see cref="ScriptSampleTest.MaxRows"/> rows.</summary>
    public static readonly TimeSpan RunTimeout = TimeSpan.FromMinutes(2);

    /// <summary>Tests the script <paramref name="name"/> of the draft at <paramref name="root"/> (its configuration is <c>config/</c>) against <paramref name="rows"/> rows of generated input.</summary>
    public async Task<SyncScriptTestReport> RunAsync(string root, string name, int rows, string project, string workspace, string person, CancellationToken cancellationToken)
    {
        if (!ScriptSampleTest.IsScriptName(name))
            return new(false, $"'{name}' is not the name of a script of config/scripts/ (letters, digits, `.`, `_` and `-`).", "not-run", null);
        if (rows is < 1 or > ScriptSampleTest.MaxRows)
            return new(false, $"A test takes 1 to {ScriptSampleTest.MaxRows} rows of generated input, not {rows}.", "not-run", null);

        var config = Path.Combine(Path.GetFullPath(root), "config");
        var repository = ConfigRepository.ReadOnly(config, SecretStore.ForProviders());
        ScriptDefinition script;
        try { script = repository.LoadScript(name); }
        catch (FileNotFoundException) { return new(false, $"Script '{name}' does not exist in config/scripts/.", "not-run", null); }

        var stage = Directory.CreateTempSubdirectory("dbdatakit-script-test-").FullName;
        try
        {
            // the packages first, through this server's outbound list: the test host has no network and takes them from the run's package store
            var cache = new ScriptCacheDirectory(Path.Combine(stage, "script-cache"));
            if (new ScriptCompiler(cache, repository.ScriptsDirectory, nuGetSource, nuGetHandler).FetchPackages(script) is { } unresolved)
                return new(false, unresolved, "not-run", new ScriptSampleOutcome(name, script.Manifest.Kind, false, "", [], [], unresolved));

            TestHostRunner.Copy(config, Path.Combine(stage, "config"));
            ScriptTestRun.Write(Path.Combine(stage, ScriptTestRun.RequestFile), new ScriptTestRunRequest(ScriptTestRun.Version, "config", name, rows, "script-cache"));
            var (isolation, answer, problem) = await new TestHostRunner(settings).RunAsync(stage, RunTimeout, ScriptTestRun.ResultFile, ScriptTestRun.Read<ScriptTestRunResult>,
                new TestRunUnsandboxed(UnsandboxedAuditCommand, $"{project}/{workspace}/{name}", project, workspace, person, ""), cancellationToken).ConfigureAwait(false);
            if (answer is null) return new(false, problem!, isolation, null);
            var outcome = answer.Outcome;
            var message = outcome.Ok ? $"The script {name} ran on {outcome.Cases.Count} case(s)." : outcome.Error ?? $"The script {name} did not run.";
            return new(outcome.Ok, message, isolation, outcome);
        }
        finally
        {
            try { Directory.Delete(stage, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a file the test host's account wrote; the temp folder's to clean */ }
        }
    }
}
