using DbDataKit.Web.Trust;
using DbDataKit.Runner;
using DbDataKit.Runner.Api;
using DbDataKit.Cli;
using DbDataKit.Monitoring;
using DbDataKit.State;
using DbDataKit.Testing.State;
using DbDataRunner.Server;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataRunner.Tests;

/// <summary>The command line of <c>dbdatakit-runner</c>: its help as a snapshot, the shared nouns, and the runner's own verbs (<c>package install</c>, <c>tasks</c>, <c>runs</c>) on the state a server shares.</summary>
public sealed class RunnerCliTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("dbdr-cli-").FullName;

    public void Dispose()
    {
        _state?.Dispose();
        try { Directory.Delete(_directory, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* temp */ }
    }

    private TestStateDatabase? _state;

    /// <summary>The state the commands of a test share, made the first time a test runs a command on the directory.</summary>
    private TestStateDatabase State => _state ??= TestStateDatabase.Create();

    private static async Task<(int Exit, string Out, string Error)> RunIn(string directory, Func<string, string?> environment, params string[] args)
    {
        var (output, error) = (new StringWriter(), new StringWriter());
        // only the state's variables reach the command, nothing of the process's environment
        var exit = await RunnerCli.Router(environment).RunAsync([.. args, "--repo", directory], new CliContext(output, error, TextReader.Null));
        return (exit, output.ToString(), error.ToString());
    }

    /// <summary>A command on the state of a running harness, as the variables of its service would name it.</summary>
    private static Task<(int Exit, string Out, string Error)> RunIn(RunnerHarness h, params string[] args) => RunIn(h.Directory, h.StateVariables, args);

    private Task<(int Exit, string Out, string Error)> Run(params string[] args) => RunIn(_directory, State.Environment, args);

    private static string Help()
    {
        var text = new StringWriter();
        var router = RunnerCli.Router(_ => null);
        foreach (var words in new[] { new[] { "help" }, ["server", "help"], ["runs", "help"], ["tasks", "help"], ["label", "help"], ["lineage", "help"], ["package", "help"], ["state", "help"], ["cert", "help"], ["health", "help"] })
        {
            var output = new StringWriter();
            router.RunAsync(words, new CliContext(output, TextWriter.Null, TextReader.Null)).GetAwaiter().GetResult();
            text.WriteLine($"$ {RunnerCli.Program} {string.Join(' ', words)}");
            text.WriteLine(output.ToString().ReplaceLineEndings("\n").TrimEnd());
            text.WriteLine();
        }

        return text.ToString().ReplaceLineEndings("\n");
    }

    [Theory]
    [InlineData("pair", "https://runner.example:7840", "--code", "AAAAA-AAAAA")]
    [InlineData("publish", "package.yaml", "files", "--server", "https://runner.example:7840", "--channel", "dev")]
    [InlineData("promote", "orders", "--from-server", "https://site-a.example:7840", "--server", "https://site-b.example:7840", "--channel", "prod")]
    public async Task A_package_verb_the_runner_does_not_have_is_not_a_verb(string verb, params string[] rest)
    {
        var (output, error) = (new StringWriter(), new StringWriter());
        var exit = await RunnerCli.RunAsync(["package", verb, .. rest], new CliContext(output, error, TextReader.Null));
        Assert.Equal(CliExit.Usage, exit);
        Assert.Equal($"dbdatakit-runner package: '{verb}' is not a verb. Run 'dbdatakit-runner package help' for the list.", error.ToString().Trim());
        Assert.Empty(output.ToString());
        Assert.DoesNotContain(RunnerCli.Router(_ => null).Nouns.Single(n => n.Name == "package").Verbs, v => v.Name == verb);
    }

    /// <summary>The Runner tells the Gateways of its linked group with no pairing of its own: the console's link names them, so there is no command to add one.</summary>
    [Theory]
    [InlineData("add", "https://gateway.example:7822", "--code", "AAAAA-AAAAA")]
    [InlineData("list")]
    public async Task Gateway_is_not_a_command_of_the_runner(string verb, params string[] rest)
    {
        var (output, error) = (new StringWriter(), new StringWriter());
        var exit = await RunnerCli.RunAsync(["gateway", verb, .. rest], new CliContext(output, error, TextReader.Null));
        Assert.Equal(CliExit.Usage, exit);
        Assert.Equal($"{RunnerCli.Program}: 'gateway' is not a command. Run '{RunnerCli.Program} help' for the list.", error.ToString().Trim());
        Assert.Empty(output.ToString());
        Assert.DoesNotContain(RunnerCli.Router(_ => null).Nouns, n => n.Name == "gateway");
    }

    [Fact]
    public async Task Production_s_connection_in_another_channel_is_a_recorded_choice_nothing_changes_without_confirm_and_prod_is_not_a_channel_for_it()
    {
        // prod and dev bind dst to the same connection in the runner's copy
        var copy = Path.Combine(RunnerSettings.VolumeOf(_directory, null), DefinitionBindingsFile.DefaultFileName);
        Dictionary<string, BindingGrant> none() => [];
        File.WriteAllText(copy, DefinitionBindingsFile.Write(new[] { "prod", "dev" }.Select(c =>
            new ChannelBindings(RunnerPublishing.Kind, "orders", c, new Dictionary<string, string> { ["dst"] = "dw" }, 1, "ana", DateTimeOffset.UnixEpoch, none(), none()))));
        List<string> confirmed() => [.. DefinitionBindingsFile.Parse(File.ReadAllText(copy), copy).Entries.SelectMany(e => e.ProductionConfirmed.Keys.Select(k => $"{e.Channel}/{k}"))];

        var (unbound, _, unboundError) = await Run("package", "allow-production-binding", "orders", "src", "dev", "--confirm");
        Assert.Equal(CliExit.Failure, unbound);
        Assert.Contains("is not bound in 'dev'", unboundError);

        var (noConfirm, _, noConfirmError) = await Run("package", "allow-production-binding", "orders", "dst", "dev");
        Assert.Equal(CliExit.Failure, noConfirm);
        Assert.Contains("Nothing was changed", noConfirmError);
        Assert.Contains("--confirm", noConfirmError);

        var (prod, _, _) = await Run("package", "allow-production-binding", "orders", "dst", "prod", "--confirm");
        Assert.Equal(CliExit.Usage, prod);

        var (chosen, said, _) = await Run("package", "allow-production-binding", "orders", "dst", "dev", "--confirm", "--note", "load test");
        Assert.Equal(CliExit.Ok, chosen);
        Assert.Contains("Recorded: dev may use production's connection for dst of orders", said);
        Assert.Equal(["dev/dst"], confirmed());
        Assert.Contains("load test", File.ReadAllText(copy));

        var (revoked, back, _) = await Run("package", "allow-production-binding", "orders", "dst", "dev", "--revoke");
        Assert.Equal(CliExit.Ok, revoked);
        Assert.Contains("Taken back", back);
        Assert.Empty(confirmed());
    }

    [Fact]
    public void The_help_of_every_noun_is_a_snapshot()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "help.snapshot.txt");
        var actual = Help();
        if (Environment.GetEnvironmentVariable("DBDATAKIT_TEST_UPDATE_SNAPSHOTS") == "1") File.WriteAllText(Environment.GetEnvironmentVariable("DBDATAKIT_TEST_SNAPSHOT_FILE") ?? file, actual);

        Assert.Equal(File.ReadAllText(file).ReplaceLineEndings("\n"), actual);
        // the shared nouns are there with their shared verbs, and the runner's own
        foreach (var noun in new[] { "server", "runs", "tasks", "label", "lineage", "package", "state", "cert", "health" }) Assert.Contains($"\n  {noun} ", actual);
        foreach (var command in new[] { "server id", "package install", "tasks run", "tasks pause", "tasks resume", "label add", "label remove", "label list", "runs list", "state show", "state test", "state grants", "cert ensure", "cert renew" })
            Assert.Contains($"  {command}", actual);
        Assert.DoesNotContain("server pair", actual);
    }

    [Fact]
    public async Task The_lineage_noun_says_where_an_installed_package_is_deployed_and_what_a_runner_has()
    {
        var manifest = SamplePackage.WriteManifest(SamplePackage.Manifest(SamplePackage.Task("ok", TimeSpan.FromHours(1))));
        Assert.Equal(0, (await Run("package", "install", manifest, SamplePackage.Directory, "--channel", "dev")).Exit);

        var where = await Run("lineage", "where", "sample");
        Assert.True(where.Exit == 0, where.Error);
        Assert.Contains("integration/sample on dev: active v1", where.Out);
        Assert.Contains("last publish by", where.Out);
        Assert.Contains("sample", (await Run("lineage", "graph", "--kind", "deployment")).Out);
        Assert.Equal(1, (await Run("lineage", "where", "nothing")).Exit);
        Assert.Equal(1, (await Run("lineage", "on", "nowhere")).Exit);
    }

    [Fact]
    public async Task A_package_is_installed_listed_run_paused_and_resumed_and_its_run_cancelled_from_the_command_line()
    {
        var manifest = SamplePackage.WriteManifest(SamplePackage.Manifest(SamplePackage.Task("ok", TimeSpan.FromHours(1)), SamplePackage.Task("fails")));

        var install = await Run("package", "install", manifest, SamplePackage.Directory, "--channel", "dev");
        Assert.True(install.Exit == 0, install.Error);
        Assert.Contains("Installed sample on dev: version 1", install.Out);
        Assert.Contains("tasks ok, fails", install.Out);
        // the same content again changes nothing
        Assert.Contains("is at version 1 already", (await Run("package", "install", manifest, SamplePackage.Directory, "--channel", "dev")).Out);

        var list = await Run("tasks", "list");
        Assert.Equal(0, list.Exit);
        Assert.Contains("sample/dev/ok  v1", list.Out);
        Assert.Contains("sample/dev/fails  v1", list.Out);

        Assert.Equal(0, (await Run("tasks", "pause", "sample/dev/ok")).Exit);
        Assert.Contains("PAUSED by " + Environment.UserName, (await Run("tasks", "list")).Out);
        Assert.Equal(0, (await Run("tasks", "resume", "sample/dev/ok")).Exit);
        Assert.DoesNotContain("PAUSED", (await Run("tasks", "list")).Out);

        var run = await Run("tasks", "run", "sample/dev/ok", "note=by hand");
        Assert.Equal(0, run.Exit);
        Assert.Contains("Queued sample/dev/ok", run.Out);
        Assert.Equal(1, (await Run("tasks", "run", "sample/dev/ok")).Exit);   // already queued: nothing was queued
        Assert.Equal(1, (await Run("tasks", "run", "sample/dev/nothing")).Exit);
        Assert.Equal(2, (await Run("tasks", "run", "sample-dev-ok")).Exit);
        Assert.Equal(2, (await Run("tasks", "run", "sample/dev/ok", "noequals")).Exit);

        // the queued run had not started, so its cancel ends it; a second cancel finds it ended, and an id no run has is refused
        var queued = System.Text.RegularExpressions.Regex.Match(run.Out, @"\(run ([0-9a-f-]{36})\)").Groups[1].Value;
        var cancel = await Run("runs", "cancel", queued);
        Assert.True(cancel.Exit == 0, cancel.Error);
        Assert.Contains($"Cancelled the run {queued} of sample/dev/ok: it had not started.", cancel.Out);
        var again = await Run("runs", "cancel", queued);
        Assert.Equal(1, again.Exit);
        Assert.Contains($"The run {queued} ended already.", again.Error);
        var unknown = Guid.NewGuid();
        Assert.Contains($"There is no run {unknown} on the queue", (await Run("runs", "cancel", unknown.ToString())).Error);
        Assert.Equal(2, (await Run("runs", "cancel", "sample/dev/ok")).Exit);
        Assert.Equal(2, (await Run("runs", "cancel")).Exit);

        var entries = new AuditLog(RunnerState.Open(_directory, State.ResolvedSettings), RunnerState.ServiceId).Read(new AuditQuery(VerbPrefix: "runner.")).Select(e => e.Entry.Verb).Reverse().ToList();
        Assert.Equal(["runner.package.install", "runner.task.pause", "runner.task.resume", "runner.task.run", "runner.run.cancel"], entries.Distinct());

        Assert.Contains("No run yet.", (await Run("runs", "list")).Out);
        Assert.Equal(2, (await Run("runs", "list", "--outcome", "sideways")).Exit);
        Assert.Equal(2, (await Run("runs", "list", "--task", "ok")).Exit);
    }

    [Fact]
    public async Task A_package_with_connection_slots_installs_once_its_slots_are_bound_from_the_command_line()
    {
        var task = SamplePackage.Task("refresh") with { Connections = [new ConnectionSlot("source", EngineNames.Postgres, SlotEnvironmentFormats.BuildLogin), new ConnectionSlot("target", EngineNames.Postgres, SlotEnvironmentFormats.BuildLogin)] };
        var manifest = SamplePackage.WriteManifest(SamplePackage.Manifest(task));

        var unbound = await Run("package", "install", manifest, SamplePackage.Directory, "--channel", "dev");
        Assert.Equal(1, unbound.Exit);
        Assert.Contains("source", unbound.Error);

        var bind = await Run("package", "bind", SamplePackage.Name, "source=cafe_source", "target=cafe_target", "--channel", "dev");
        Assert.True(bind.Exit == 0, bind.Error);
        Assert.Contains($"{SamplePackage.Name} in dev: source -> cafe_source, target -> cafe_target.", bind.Out);
        var install = await Run("package", "install", manifest, SamplePackage.Directory, "--channel", "dev");
        Assert.True(install.Exit == 0, install.Error);

        // a word that is not slot=connection, no slot, or a slot named twice is a usage error; a name the runner does not take is refused
        Assert.Equal(2, (await Run("package", "bind", SamplePackage.Name, "source")).Exit);
        Assert.Equal(2, (await Run("package", "bind", SamplePackage.Name)).Exit);
        Assert.Equal(2, (await Run("package", "bind", SamplePackage.Name, "source=a", "source=b")).Exit);
        var badSlot = await Run("package", "bind", SamplePackage.Name, "Not A Slot=cafe_source");
        Assert.Equal(1, badSlot.Exit);
        Assert.Contains("is not a slot name", badSlot.Error);

        // prod may not take the connection dev uses for the slot until an administrator confirms it
        var shared = await Run("package", "bind", SamplePackage.Name, "target=cafe_target", "--channel", "prod");
        Assert.Equal(1, shared.Exit);
        Assert.Contains("Production's connection would serve a non-production channel", shared.Error);

        var entries = new AuditLog(RunnerState.Open(_directory, State.ResolvedSettings), RunnerState.ServiceId).Read(new AuditQuery(VerbPrefix: RunnerPublishing.BindVerb)).Select(e => e.Entry.Outcome).ToList();
        Assert.Contains(AuditEvent.Ok, entries);
        Assert.Contains(AuditEvent.Refused, entries);
    }

    [Fact]
    public async Task A_task_queued_from_the_command_line_is_run_by_a_server_on_the_same_state_and_listed_with_its_runs()
    {
        await using var h = new RunnerHarness();
        h.Install(SamplePackage.Task("ok"));
        await h.StartAsync();

        var queued = await RunIn(h, "tasks", "run", "sample/dev/ok");
        Assert.True(queued.Exit == 0, queued.Error);
        await h.WaitAsync(async () => (await h.RunsAsync("?package=sample&outcome=succeeded")).Count == 1 ? "done" : null, "the server to run what the command queued");

        var runs = await RunIn(h, "runs", "list", "--package", "sample", "--channel", "dev", "--task", "ok", "--outcome", "succeeded");
        Assert.Equal(0, runs.Exit);
        Assert.Contains("succeeded  sample/dev/ok  v1  attempt 1", runs.Out);
        Assert.Contains("sample/dev/ok  v1", (await RunIn(h, "tasks", "list")).Out);
    }

    [Fact]
    public async Task A_package_that_is_not_valid_is_refused_naming_the_file_and_the_key()
    {
        var manifest = SamplePackage.WriteManifest(SamplePackage.Manifest(SamplePackage.Task("ok")));
        File.WriteAllText(manifest, File.ReadAllText(manifest) + "surprise: yes\n");

        var unknown = await Run("package", "install", manifest, SamplePackage.Directory);
        Assert.Equal(1, unknown.Exit);
        Assert.Contains(manifest, unknown.Error);
        Assert.Contains("surprise", unknown.Error);

        // a launch file that is not among the files
        var emptyPackage = Directory.CreateTempSubdirectory("dbdr-empty-package-").FullName;
        File.WriteAllText(Path.Combine(emptyPackage, "readme.txt"), "nothing to run");
        var missing = await Run("package", "install", SamplePackage.WriteManifest(SamplePackage.Manifest(SamplePackage.Task("ok"))), emptyPackage);
        Assert.Equal(1, missing.Exit);
        Assert.Contains("DbDataKit.Runner.TestPackage.dll", missing.Error);
        Assert.Contains("not among the package's files", missing.Error);

        Assert.Equal(1, (await Run("package", "install", Path.Combine(_directory, "nowhere.yaml"), SamplePackage.Directory)).Exit);
        Assert.Equal(1, (await Run("package", "install", SamplePackage.WriteManifest(SamplePackage.Manifest()), Path.Combine(_directory, "nowhere"))).Exit);
        Assert.Equal(1, (await Run("package", "install", SamplePackage.WriteManifest(SamplePackage.Manifest(SamplePackage.Task("ok"))), SamplePackage.Directory, "--channel", "Not A Channel")).Exit);
        Assert.Equal(2, (await Run("package", "install", manifest)).Exit);
        Directory.Delete(emptyPackage, recursive: true);

        // nothing of the refused installs reached the state
        Assert.Contains("No task", (await Run("tasks", "list")).Out);
    }

    [Fact]
    public async Task A_changed_package_becomes_the_next_version_and_replaces_the_schedule_of_the_channel()
    {
        var first = SamplePackage.WriteManifest(SamplePackage.Manifest(SamplePackage.Task("ok", TimeSpan.FromHours(1)), SamplePackage.Task("fails")));
        Assert.Equal(0, (await Run("package", "install", first, SamplePackage.Directory)).Exit);   // the dev channel is the default
        var second = SamplePackage.WriteManifest(SamplePackage.Manifest(SamplePackage.Task("ok", TimeSpan.FromHours(2))));

        var installed = await Run("package", "install", second, SamplePackage.Directory);

        Assert.Contains("version 2", installed.Out);
        var list = (await Run("tasks", "list")).Out;
        Assert.Contains("sample/dev/ok  v2", list);
        Assert.DoesNotContain("fails", list);
    }

    [Fact]
    public async Task Server_state_and_cert_are_the_shared_verbs_on_the_runners_directory()
    {
        // a runner that has not started has no instance id yet, and the pairing verbs are gone
        var id = await Run("server", "id");
        Assert.Equal(1, id.Exit);
        Assert.Contains("no instance id yet", id.Error);
        Assert.Equal(2, (await Run("server", "pair", "--max-role", "operator")).Exit);

        var state = await Run("state", "show");
        Assert.Equal(0, state.Exit);
        foreach (var module in new[] { "runner", "runs", "runner_progress", "scheduling", "definitions", "payloads", "audit", "notifications", "trust" }) Assert.Contains(module, state.Out);

        Assert.Equal(1, (await Run("cert", "check")).Exit);   // none yet
        Assert.Equal(0, (await Run("cert", "ensure")).Exit);
        Assert.Equal(0, (await Run("cert", "check")).Exit);
        Assert.Contains("Thumbprint", (await Run("cert", "show")).Out);
        Assert.True(File.Exists(Path.Combine(_directory, "tls.pfx")));
        // the certificate's password is in the runner's own secret store, and the certificate the server starts with is the one the command made
        Assert.True(new RunnerSecretStore(_directory).Exists);
        using (var made = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificateFromFile(Path.Combine(_directory, "tls.cer")))
        using (var served = RunnerServer.Certificate(_directory))
            Assert.Equal(made.Thumbprint, served.Thumbprint);

        var grants = await Run("state", "grants", "--login", "runner_svc", "--engine", EngineNames.Postgres);
        Assert.Equal(0, grants.Exit);
        Assert.Contains("GRANT", grants.Out);
    }

    [Fact]
    public async Task An_unknown_state_engine_stops_server_run_naming_the_problem()
    {
        var (output, error) = (new StringWriter(), new StringWriter());
        var router = RunnerCli.Router(name => name == RunnerSettings.StateEngineVariable ? EngineNames.Oracle : null);

        var exit = await router.RunAsync(["server", "run", "--repo", _directory, "--listen", "https://127.0.0.1:0"], new CliContext(output, error, TextReader.Null));

        Assert.NotEqual(0, exit);
        Assert.Contains(EngineNames.Oracle, error.ToString());
    }
}
