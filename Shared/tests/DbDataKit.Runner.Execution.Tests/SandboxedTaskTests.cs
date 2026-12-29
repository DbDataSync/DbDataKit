using System.Net;
using System.Net.Sockets;
using DbDataKit.Connections;
using DbDataKit.Connections.Files;
using DbDataKit.Connectors;
using DbDataKit.Host;
using DbDataKit.Runner.Connections;
using DbDataKit.Runner.Connectors;
using DbDataKit.Sandbox;
using DbDataKit.Secrets;
using DbDataKit.State;
using DbDataKit.Testing.Host;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Runner.Execution.Tests;

/// <summary>
/// How the executor runs author code: a task written for hosted connections runs in a container of the sandbox launcher, with the real task host inside it, no network, no login and only its own folders, and reaches its
/// hosted slot through the relay socket in its run folder; with no launcher it is refused naming <c>sandbox.missing</c>, or at <c>allow</c> runs labelled and audited; a version that is neither hosted nor allowed is refused
/// naming the version and the screen; an allowed version runs in a process of its own, labelled and audited. The tests that start containers skip where no Docker engine answers on <c>/var/run/docker.sock</c> (or on
/// <c>DBDATAKIT_TEST_CONTAINER_SOCKET</c>), and fail there with <c>DBDATAKIT_TEST_REQUIRE_DOCKER=true</c>. On Windows they run in the wslc container of the launcher whose pipe <c>DBDATAKIT_TEST_SANDBOX_PIPE</c> names
/// (its folder in <c>DBDATAKIT_TEST_SANDBOX_ROOT</c>), serving this account with the runtime <c>dotnet</c>, and skip where the variable is not set. With <c>DBDATAKIT_TEST_CONTAINER_RUNTIME=runsc</c> the
/// launcher on Linux runs the task under gVisor, where it reaches the Runner's socket in its run folder through the registration's <c>--host-uds=open</c> (the gVisor job of the Shared tests sets it).
/// </summary>
public sealed class SandboxedTaskTests : IClassFixture<SandboxedTaskTests.Engine>, IDisposable
{
    private const string Image = "mcr.microsoft.com/dotnet/runtime:10.0";
    private const string InboxPassword = "inbox-pw-5ab3c1";
    private const string DirectPassword = "direct-pw-77e0d9";
    private static readonly string DockerSocket = Environment.GetEnvironmentVariable("DBDATAKIT_TEST_CONTAINER_SOCKET") is { Length: > 0 } socket ? socket : DockerApi.DockerSocket;
    private static readonly string ContainerRuntime = Environment.GetEnvironmentVariable("DBDATAKIT_TEST_CONTAINER_RUNTIME") is { Length: > 0 } runtime ? runtime : SandboxLauncherSettings.RuncRuntime;

    private readonly Engine _engine;
    private readonly string _root = Directory.CreateTempSubdirectory("dbdatakit-sbx-").FullName;

    public SandboxedTaskTests(Engine engine)
    {
        _engine = engine;
        Directory.CreateDirectory(Path.Combine(Launcher, "runs"));
        Directory.CreateDirectory(Path.Combine(Launcher, "shared"));
    }

    public static TheoryData<string> Engines => ExecutionEngines.Engines;

    private string Launcher => Path.Combine(_root, "launcher");

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a file a container wrote as its own account can stay in temp */ }
    }

    private Func<StateDatabase, AuthorCodePolicy> Policy(string socket, SandboxMissing missing) =>
        Policy(new SandboxClient(socket, _engine.WindowsLauncher is { } windows && socket == windows.Pipe ? windows.Root : Launcher), missing);

    private static Func<StateDatabase, AuthorCodePolicy> Policy(ISandboxClient launcher, SandboxMissing missing) => database =>
    {
        var publisher = new DefinitionPublisher(database, null);
        return new AuthorCodePolicy
        {
            Launcher = launcher,
            Missing = missing,
            Allowance = (package, channel, version) => publisher.ChannelBindingsOf(channel, DbDataKit.Runner.Staging.PackageActivator.Kind, package).RunWithoutSandbox.GetValueOrDefault(version),
            AuditService = "dbdatakit-runner",
        };
    };

    private string NoLauncher => Path.Combine(_root, "no-launcher.sock");

    private static IReadOnlyList<AuditRecord> Unsandboxed(ExecutorHarness h) =>
        new AuditLog(h.Database, "dbdatakit-runner").Read(new AuditQuery(Verb: AuthorCodePolicy.UnsandboxedRunVerb, Limit: 20));

    private static string Text(ExecutorHarness h, Guid run) => string.Join("\n", h.Log(run).Select(l => l.Message));

    [Theory, MemberData(nameof(Engines))]
    public async Task A_version_that_is_neither_hosted_nor_allowed_is_refused_naming_the_version_and_the_screen_and_no_process_starts(string engine)
    {
        using var h = new ExecutorHarness(engine, s => s.AuthorCode = Policy(NoLauncher, SandboxMissing.Allow));
        // a version published before the Runner applied the rule is such a version: its manifest declares nothing, and nobody allowed it
        var request = await h.SampleRequest("ok") with { Code = RunCode.Author };

        var result = await h.Executor.RunAsync(request, Cancel);

        Assert.Equal(TaskEndState.Failed, result.End.State);
        Assert.Null(result.ExitCode);
        Assert.Equal(AuthorCodePolicy.NotAllowedMessage(ExecutorHarness.Package, ExecutorHarness.Channel, "1.0.0", "ok"), result.End.Failure!.Message);
        Assert.Contains("Version 1.0.0 of 'sample' is not written for hosted connections", result.End.Failure.Message);
        Assert.Contains("the Runner's Packages screen", result.End.Failure.Message);
        Assert.DoesNotContain("(pid ", Text(h, result.RunId));
        Assert.Equal(Monitoring.RunOutcome.Failed, h.Runs.Get(result.RunId)!.Run.Outcome);
        Assert.Empty(Unsandboxed(h));
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task An_allowed_version_runs_in_a_process_of_its_own_with_its_label_and_an_audit_row(string engine)
    {
        using var h = new ExecutorHarness(engine, s => s.AuthorCode = Policy(NoLauncher, SandboxMissing.Refuse));
        new DefinitionPublisher(h.Database, null).BindingStore.Change(DbDataKit.Runner.Staging.PackageActivator.Kind, ExecutorHarness.Package, ExecutorHarness.Channel,
            e => e with { RunWithoutSandbox = new Dictionary<string, BindingGrant> { ["1.0.0"] = new("ana", DateTimeOffset.UtcNow, "opens its own SFTP connection") } }, new BindingChange("ana", "allow"));
        var request = await h.SampleRequest("ok") with { Code = RunCode.Author };

        var result = await h.Executor.RunAsync(request, Cancel);

        Assert.True(result.End.State == TaskEndState.Succeeded, $"{result.End.State}: {result.End.Failure}\n{Text(h, result.RunId)}");
        var run = h.Runs.Get(result.RunId)!;
        Assert.Equal(RunIsolation.Unsandboxed, run.Isolation);
        Assert.StartsWith("allowed by ana on ", run.IsolationNote);
        Assert.Equal("Unsandboxed (allowed)", RunIsolation.Label(run.Isolation));
        Assert.Contains("(pid ", Text(h, result.RunId));
        var row = Assert.Single(Unsandboxed(h));
        Assert.Equal(result.RunId.ToString("D"), row.Entry.TargetId);
        // the detail is JSON, which PostgreSQL keeps in its own layout
        var detail = System.Text.Json.Nodes.JsonNode.Parse(row.Entry.Detail!)!;
        Assert.Equal(("allowed", "ana", "1.0.0"), ((string)detail["reason"]!, (string)detail["allowed_by"]!, (string)detail["version"]!));
        // another channel is not allowed by it
        var elsewhere = await h.SampleRequest("ok") with { Code = RunCode.Author };
        elsewhere = elsewhere with { Task = new TaskRef(elsewhere.Task.Package, "test", elsewhere.Task.Task) };
        Assert.Equal(TaskEndState.Failed, (await h.Executor.RunAsync(elsewhere, Cancel)).End.State);

        // another version of the same package is not allowed by it
        var next = await h.SampleRequest("ok") with { Code = RunCode.Author, PackageVersion = "1.0.1" };
        var refused = await h.Executor.RunAsync(next, Cancel);
        Assert.Equal(TaskEndState.Failed, refused.End.State);
        Assert.Contains("Version 1.0.1 of 'sample'", refused.End.Failure!.Message);
    }

    /// <summary>Connections kept as text, as a Runner's folder and the console's copies keep them.</summary>
    private sealed class TextCatalog(IReadOnlyDictionary<string, string> files) : IConnectionCatalog
    {
        public ConnectionDefinition? Find(string name) => files.TryGetValue(name, out var text) ? ConnectionDefinitionLoader.LoadConnectionOfAnyKind(text, $"connections/{name}.yml").Require() : null;

        public string? Text(string name) => files.GetValueOrDefault(name);
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task An_allowed_version_given_an_open_http_connection_leaves_one_line_on_its_run_and_one_audit_row_and_a_listed_one_leaves_neither(string engine)
    {
        // the files a Runner keeps its connections in: the grant carries the text, which the task opens in its own process
        var catalog = new TextCatalog(new Dictionary<string, string>
        {
            ["anywhere"] = "schema: connection/2\nkind: http\nname: anywhere\nendpoint: https://api.example/v1\nhosts:\n  extra: [\"*\"]\n",
            ["vendor"] = "schema: connection/2\nkind: http\nname: vendor\nendpoint: https://api.vendor.example/v1\nhosts:\n  extra: [\"https://files.vendor-cdn.example/exports/*\"]\n",
        });
        foreach (var allowAnyHost in new[] { false, true })
        {
            DefinitionPublisher? publisher = null;
            RunnerSlotResolver? resolver = null;
            using var h = new ExecutorHarness(engine, s =>
            {
                s.AuthorCode = database => new AuthorCodePolicy
                {
                    Launcher = new SandboxClient(NoLauncher, Launcher),
                    Allowance = (package, channel, version) => new DefinitionPublisher(database, null).ChannelBindingsOf(channel, DbDataKit.Runner.Staging.PackageActivator.Kind, package).RunWithoutSandbox.GetValueOrDefault(version),
                    AuditService = "dbdatakit-runner",
                    AllowAnyHost = allowAnyHost,
                };
                s.Slots = (db, redactor) =>
                {
                    publisher = new DefinitionPublisher(db, RunnerPackages.Kinds(), new PayloadStore(db), "runner");
                    return resolver = new RunnerSlotResolver(publisher, catalog, new SecretResolverChain([new EnvSecretProvider(_ => null)]), redactor);
                };
            });
            new DefinitionPublisher(h.Database, null).BindingStore.Change(DbDataKit.Runner.Staging.PackageActivator.Kind, ExecutorHarness.Package, ExecutorHarness.Channel,
                e => e with { RunWithoutSandbox = new Dictionary<string, BindingGrant> { ["1.0.0"] = new("ben", DateTimeOffset.UtcNow, "scrapes the web") } }, new BindingChange("ben", "allow"));
            publisher!.Bind(ExecutorHarness.Channel, "integration", ExecutorHarness.Package, "web", "anywhere", "test");
            publisher.Bind(ExecutorHarness.Channel, "integration", ExecutorHarness.Package, "listed", "vendor", "test");
            ConnectionSlot[] slots = [new("web", "http"), new("listed", "http")];
            var request = await h.SampleRequest("grants-http") with { Code = RunCode.Author };
            request = request with { Slots = slots, ConnectionHandles = resolver!.Handles(request.Task, slots) };

            var result = await h.Executor.RunAsync(request, Cancel);

            var log = Text(h, result.RunId);
            Assert.True(result.End.State == TaskEndState.Succeeded, $"{result.End.State}: {result.End.Failure}\n{log}");
            Assert.Contains("web again: anywhere", log);
            Assert.Contains("listed: vendor", log);
            var line = Assert.Single(h.Log(result.RunId), l => l.Message.Contains("open connection", StringComparison.Ordinal));
            Assert.Equal(AuthorCodePolicy.OpenConnectionNote("web", "anywhere", allowAnyHost), line.Message);
            Assert.Contains(allowAnyHost ? "`connections.allow_any_host` is on" : "`connections.allow_any_host` is off", line.Message, StringComparison.Ordinal);
            var row = Assert.Single(new AuditLog(h.Database, "dbdatakit-runner").Read(new AuditQuery(Verb: AuthorCodePolicy.OpenConnectionVerb, Limit: 20)));
            Assert.Equal(result.RunId.ToString("D"), row.Entry.TargetId);
            var detail = System.Text.Json.Nodes.JsonNode.Parse(row.Entry.Detail!)!;
            Assert.Equal(("grants-http", "1.0.0", "web", "anywhere", allowAnyHost), ((string)detail["task"]!, (string)detail["version"]!, (string)detail["slot"]!, (string)detail["connection"]!, (bool)detail["allow_any_host"]!));
        }
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task Suite_code_runs_as_before_with_its_label(string engine)
    {
        using var h = new ExecutorHarness(engine, s => s.AuthorCode = Policy(NoLauncher, SandboxMissing.Refuse));
        var request = await h.SampleRequest("ok");

        var result = await h.Executor.RunAsync(request, Cancel);

        Assert.Equal(TaskEndState.Succeeded, result.End.State);
        Assert.Equal(RunIsolation.Suite, h.Runs.Get(result.RunId)!.Isolation);
        Assert.Empty(Unsandboxed(h));
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task With_no_launcher_a_hosted_task_is_refused_naming_the_setting(string engine)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the sandbox runs on Linux; elsewhere the message names the platform");
        using var h = new ExecutorHarness(engine, s => s.AuthorCode = Policy(NoLauncher, SandboxMissing.Refuse));
        var request = await h.SampleRequest("ok") with { Code = RunCode.Author, Hosted = true };

        var result = await h.Executor.RunAsync(request, Cancel);

        Assert.Equal(TaskEndState.Failed, result.End.State);
        Assert.StartsWith("This Runner has no container platform for its sandbox (neither Docker nor Podman answers). To run author code without a sandbox, set `sandbox.missing: allow`.", result.End.Failure!.Message);
        Assert.DoesNotContain("(pid ", Text(h, result.RunId));
        Assert.Empty(Unsandboxed(h));
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task With_no_launcher_and_sandbox_missing_allow_a_hosted_task_runs_with_its_label_and_an_audit_row_and_no_login(string engine)
    {
        using var h = new ExecutorHarness(engine, s => s.AuthorCode = Policy(NoLauncher, SandboxMissing.Allow));
        var request = await h.SampleRequest("ok") with { Code = RunCode.Author, Hosted = true };

        var result = await h.Executor.RunAsync(request, Cancel);

        Assert.True(result.End.State == TaskEndState.Succeeded, $"{result.End.State}: {result.End.Failure}\n{Text(h, result.RunId)}");
        var run = h.Runs.Get(result.RunId)!;
        Assert.Equal(RunIsolation.Unsandboxed, run.Isolation);
        Assert.StartsWith("no sandbox answered and sandbox.missing is allow", run.IsolationNote);
        Assert.Contains("This run is unsandboxed (allowed)", Text(h, result.RunId));
        var row = Assert.Single(Unsandboxed(h));
        Assert.Equal("no-sandbox", (string)System.Text.Json.Nodes.JsonNode.Parse(row.Entry.Detail!)!["reason"]!);
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task A_task_whose_time_limit_is_over_the_launchers_default_ceiling_is_refused_naming_the_task_the_launcher_and_its_setting_and_never_starts(string engine)
    {
        var launcher = new CeilingOnly(new SandboxClient(NoLauncher, Launcher), "runner-01");
        using var h = new ExecutorHarness(engine, s => s.AuthorCode = Policy(launcher, SandboxMissing.Refuse));
        var request = await h.SampleRequest("ok") with { Code = RunCode.Author, Hosted = true, Limits = new TaskLimits(Timeout: TimeSpan.FromHours(2)) };

        var result = await h.Executor.RunAsync(request, Cancel);

        Assert.Equal(TaskEndState.Failed, result.End.State);
        Assert.Equal("Task `sample/prod/ok` was not started: it allows itself 2 hours (`timeout: 2h`), but the sandbox launcher (`dbdatakit-sandbox`) on `runner-01` stops " +
            $"any run after 1 hour. Lower the task's `timeout`, or raise `limits.timeout_seconds` to at least 7200 in `sandbox.yaml` in the settings folder of the sandbox launcher (`dbdatakit-sandbox`) on `{DbDataKit.Hosting.Startup.ServicePaths.ThisMachine}`.", result.End.Failure!.Message);
        Assert.Null(result.ExitCode);
        Assert.Equal(0, launcher.Asked);
        Assert.Contains(result.End.Failure.Message, Text(h, result.RunId));
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task Through_the_host_service_a_task_over_the_ceiling_is_refused_naming_the_service_and_its_timeout_and_no_settings_file(string engine)
    {
        var host = new CeilingOnly(new HostSandboxClient("unix:" + Path.Combine(_root, "host.sock"), Path.Combine(_root, "runs")), "runner-01");
        using var h = new ExecutorHarness(engine, s => s.AuthorCode = Policy(host, SandboxMissing.Refuse));
        var request = await h.SampleRequest("ok") with { Code = RunCode.Author, Hosted = true, Limits = new TaskLimits(Timeout: TimeSpan.FromHours(2)) };

        var result = await h.Executor.RunAsync(request, Cancel);

        Assert.Equal(TaskEndState.Failed, result.End.State);
        Assert.Equal("Task `sample/prod/ok` was not started: it allows itself 2 hours (`timeout: 2h`), but the host service (`dbdatakit`) on `runner-01` stops " +
            "any run after 1 hour. Lower the task's `timeout`.", result.End.Failure!.Message);
        Assert.DoesNotContain("yaml", result.End.Failure.Message);
        Assert.Equal(0, host.Asked);
    }

    [Fact]
    public async Task With_the_launchers_defaults_a_task_of_two_hours_is_refused_and_one_of_45_minutes_runs()
    {
        _engine.Need();
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the launcher in the test's own process serves on Linux");
        await using var served = Serve();
        using var h = new ExecutorHarness(configure: s => s.AuthorCode = Policy(served.Socket, SandboxMissing.Refuse));

        var refused = await h.Executor.RunAsync(await h.SampleRequest("ok") with { Code = RunCode.Author, Hosted = true, Limits = new TaskLimits(Timeout: TimeSpan.FromHours(2)) }, Cancel);
        Assert.Equal(TaskEndState.Failed, refused.End.State);
        Assert.StartsWith("Task `sample/prod/ok` was not started: it allows itself 2 hours (`timeout: 2h`), but the sandbox launcher (`dbdatakit-sandbox`) on ", refused.End.Failure!.Message);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(Launcher, "runs")));

        var ran = await h.Executor.RunAsync(await h.SampleRequest("ok") with { Code = RunCode.Author, Hosted = true, Limits = new TaskLimits(Timeout: TimeSpan.FromMinutes(45)) }, Cancel);
        Assert.True(ran.End.State == TaskEndState.Succeeded, $"{ran.End.State}: {ran.End.Failure}\n{Text(h, ran.RunId)}");
        Assert.Contains("time limit 2700 s", Text(h, ran.RunId));
    }

    // a sandbox that answers only its ceilings, the defaults of the launcher's settings, with the words of the client it stands for; a run or a share
    // asked of it is counted, so a test sees that a refused task never reached the sandbox
    private sealed class CeilingOnly(ISandboxClient words, string machine) : ISandboxClient
    {
        public int Asked { get; private set; }

        public string Name => words.Name;

        public string Program => words.Program;

        public string? CeilingSettings => words.CeilingSettings;

        public string Address => words.Address;

        public bool Relayed => false;

        public Task<SandboxLimits> LimitsAsync(CancellationToken cancel)
        {
            var defaults = new SandboxLauncherSettings("/unused", new Dictionary<string, string>());
            return Task.FromResult(new SandboxLimits(defaults.MaxMemoryMb, defaults.MaxCpus, defaults.MaxProcesses, defaults.MaxTimeoutSeconds, machine));
        }

        public Task<ISandboxRun> CreateRunAsync(SandboxRequest request, CancellationToken cancel)
        {
            Asked++;
            throw new SandboxRefusedException("this sandbox only answers its ceilings");
        }

        public Task<string?> ShareOnceAsync(string path, Action<string> fill, CancellationToken cancel)
        {
            Asked++;
            throw new SandboxRefusedException("this sandbox only answers its ceilings");
        }

        public Task<SandboxUnshareAnswer> UnshareAsync(string path, CancellationToken cancel)
        {
            Asked++;
            throw new SandboxRefusedException("this sandbox only answers its ceilings");
        }
    }

    [Fact]
    public async Task In_the_launchers_container_a_hosted_task_has_no_network_no_login_and_only_its_folders_and_reaches_its_slot_through_the_runner()
    {
        _engine.Need();
        await using var served = _engine.WindowsLauncher is not null ? null : Serve();
        var log = await RunProbeAsync(Policy(_engine.WindowsLauncher?.Pipe ?? served!.Socket, SandboxMissing.Refuse));
        Assert.Contains("cwd: /work", log);
    }

    [Fact]
    public async Task Through_the_host_service_a_hosted_task_runs_with_no_network_no_login_no_kerberos_and_only_its_files_and_reaches_its_slot_through_the_runner()
    {
        _engine.Need();
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the host service runs on Linux");
        var image = await InProcessHost.RuntimeImageAsync(_engine.Docker, Image, Cancel);
        try
        {
            // the runtime the host chooses: runsc where gVisor is registered, which the gVisor job of the Shared tests requires
            var runtime = await HostRuns.ContainerRuntimeAsync(_engine.Docker, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, keeperVm: false, Cancel);
            if (ContainerRuntime == SandboxLauncherSettings.GvisorRuntime) Assert.Equal(SandboxLauncherSettings.GvisorRuntime, runtime);
            await using var host = new InProcessHost(_engine.Docker, image, _root, "runner", runtime);
            var log = await RunProbeAsync(Policy(host.Client(Path.Combine(_root, "runs")), SandboxMissing.Refuse));
            Assert.Contains("in the sandbox (run ", log);
            Assert.Contains("cwd: /work", log);
            Assert.Contains("kerberos files: none", log);
            var variables = log.Split('\n').Single(l => l.StartsWith("variables: ", StringComparison.Ordinal));
            Assert.DoesNotContain("KRB5", variables);
            Assert.DoesNotContain("DBDATAKIT_HOST_ENDPOINT", variables);
            // the run's container and volume are gone once the run ended
            await Until(async () => (await _engine.Docker.ListAsync(HostRuns.RunLabel, Cancel)).Count == 0, "the host removed the run's container");
        }
        finally
        {
            await InProcessHost.RemoveImageAsync(_engine.Docker, image);
        }
    }

    [Fact]
    public async Task Through_the_host_service_a_share_is_removed_only_by_its_own_service_and_not_while_a_run_mounts_it()
    {
        _engine.Need();
        Assert.SkipUnless(OperatingSystem.IsLinux(), "the host service runs on Linux");
        var image = await InProcessHost.RuntimeImageAsync(_engine.Docker, Image, Cancel);
        try
        {
            await using var host = new InProcessHost(_engine.Docker, image, _root, "runner");
            var client = host.Client(Path.Combine(_root, "runs"));
            const string path = "runner/packages/0a1b2c";
            await client.ShareOnceAsync(path, folder => File.WriteAllText(Path.Combine(folder, "job.txt"), "version 1"), Cancel);
            var unshare = () => new System.Text.Json.Nodes.JsonObject { ["api"] = DbDataKit.Secrets.Store.HostApiProtocol.Version, ["call"] = "unshare", ["path"] = path };

            // the Workspace names the Runner's path: that is not a share of its own, and nothing is removed
            Assert.Equal(SandboxUnshare.NotShared, SandboxUnshareAnswer.From(await host.AskAsAsync("workspace", unshare(), Cancel))!.Outcome);

            // the Runner itself, while one of its runs mounts the share
            await using (var run = await client.CreateRunAsync(new SandboxRequest("reads-share", "dotnet", ["true"], [path], null, 256, 1, 64, 60), Cancel))
            {
                var busy = await client.UnshareAsync(path, Cancel);
                Assert.Equal(new SandboxUnshareAnswer(SandboxUnshare.InUse, "A run of the runner reads the folder 'runner/packages/0a1b2c'; it is removed once no run reads it, so ask again after the run ends."), busy);
            }

            // once the run is closed the share and its volume go, and a run that names it is refused
            SandboxUnshareAnswer? answer = null;
            await Until(async () => (answer = await client.UnshareAsync(path, Cancel)).Outcome != SandboxUnshare.InUse, "the host saw the run close");
            Assert.Equal(SandboxUnshare.Removed, answer!.Outcome);
            Assert.DoesNotContain(await _engine.Docker.ListVolumesAsync($"{ServiceContainerSpec.HostLabel}={host.Prefix}", Cancel), v => v.Contains("-share-", StringComparison.Ordinal));
            var refused = await Assert.ThrowsAsync<SandboxRefusedException>(() => client.CreateRunAsync(new SandboxRequest("late", "dotnet", ["true"], [path], null, 256, 1, 64, 60), Cancel));
            Assert.Contains("is not shared for the runner's runs", refused.Message);
        }
        finally
        {
            await InProcessHost.RemoveImageAsync(_engine.Docker, image);
        }
    }

    [Fact]
    public async Task In_the_launchers_container_an_integration_loads_the_native_library_of_its_package_from_beside_its_assemblies()
    {
        _engine.Need();
        await using var served = _engine.WindowsLauncher is not null ? null : Serve();
        // the sandbox is a Linux container wherever the launcher runs
        var log = await RunNativeAsync(Policy(_engine.WindowsLauncher?.Pipe ?? served!.Socket, SandboxMissing.Refuse), RuntimePlatforms.LinuxX64, RunIsolation.Sandboxed);
        Assert.Contains("in the sandbox (run ", log);
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task With_no_launcher_and_sandbox_missing_allow_an_integration_loads_the_native_library_of_its_package_from_beside_its_assemblies(string engine)
    {
        Assert.SkipUnless(RuntimePlatforms.IsSupported(RuntimePlatforms.Current), $"a package with native libraries is built for a platform a Runner runs on; this machine is {RuntimePlatforms.Current}");
        await RunNativeAsync(Policy(NoLauncher, SandboxMissing.Allow), RuntimePlatforms.Current, RunIsolation.Unsandboxed, engine);
    }

    // builds an integration whose package brings a native library the task host does not carry (SQLite's engine under a name of its own, libprobe_native), for the platform, from a folder feed, runs its task as hosted
    // author code under the policy, and gives the run's log: the job's DllImport found the native flat in bin/, with no deps.json
    private async Task<string> RunNativeAsync(Func<StateDatabase, AuthorCodePolicy> policy, string platform, string isolation, string? engine = null)
    {
        var project = Directory.CreateDirectory(Path.Combine(_root, "native-probe")).FullName;
        File.WriteAllText(Path.Combine(project, "package.yaml"), $$"""
            schema: package/1
            name: {{ExecutorHarness.Package}}
            launch: { kind: assembly, assembly: bin/native-probe.dll }
            built_against: { dotnet: "10.0", protocol: dbdatakit.runner.v1 }
            tasks:
              - name: native
                entry: { type: Probe.Native }
            """);
        Directory.CreateDirectory(Path.Combine(project, "src"));
        File.WriteAllText(Path.Combine(project, "src", "native.csx"), """
            #r "nuget: Probe.Native, 1.0.0"
            using System.Runtime.InteropServices;

            namespace Probe;

            [RunnerTask("native")]
            public sealed class Native : RunnerJob<NoInput, NoProgress, NoSlots>
            {
                [DllImport("probe_native")] private static extern IntPtr sqlite3_libversion();

                protected override Task RunAsync(CancellationToken ct)
                {
                    Console.WriteLine($"native version: {Marshal.PtrToStringAnsi(sqlite3_libversion())}");
                    return Task.CompletedTask;
                }
            }
            """);
        var feed = NativeFeed(platform);
        var output = Path.Combine(_root, "native-probe-out");
        var built = await DbDataKit.Runner.Packaging.CsxPackageBuilder.BuildAsync(project, output,
            new DbDataKit.Runner.Packaging.PackageBuildOptions { CacheDirectory = Path.Combine(_root, "packages"), Sources = [new DbDataKit.Scripting.PackageSource(feed)], Platform = platform }, Cancel);
        Assert.True(built.Succeeded, string.Join("\n", built.Diagnostics));
        Assert.Contains(platform.StartsWith("win", StringComparison.Ordinal) ? "bin/probe_native.dll" : "bin/libprobe_native.so", built.Files!);
        Assert.DoesNotContain(built.Files!, f => f.EndsWith(".deps.json", StringComparison.Ordinal));
        Assert.Equal(platform, PackageManifestReader.LoadFile(Path.Combine(output, "package.yaml")).ThrowIfInvalid().Platform);

        var view = await PackageFixture.MaterializeFolderAsync(Path.Combine(output, "files"));
        using var h = engine is null ? new ExecutorHarness(configure: s => s.AuthorCode = policy) : new ExecutorHarness(engine, s => s.AuthorCode = policy);
        var request = await h.SampleRequest("native") with
        {
            Code = RunCode.Author, Hosted = true, PackageDirectory = view.Directory, Launch = new PackageLaunch(LaunchKind.Assembly, Assembly: "bin/native-probe.dll"),
            Limits = new TaskLimits(Timeout: TimeSpan.FromSeconds(120), MemoryMb: 512),
        };

        var result = await h.Executor.RunAsync(request, Cancel);

        var log = Text(h, result.RunId);
        Assert.True(result.End.State == TaskEndState.Succeeded, $"{result.End.State}: {result.End.Failure}\n{log}");
        Assert.Equal(isolation, h.Runs.Get(result.RunId)!.Isolation);
        Assert.Matches(@"native version: 3\.\d+", log);
        return log;
    }

    // a folder feed with the package Probe.Native 1.0.0: only native files, SQLite's engine (from SQLitePCLRaw.lib.e_sqlite3 in the machine's package folder, which this project restores) renamed to libprobe_native, for
    // the platform, plus a unix build of another name that a build for one platform must not mix in
    private string NativeFeed(string platform)
    {
        var packages = NuGet.Configuration.SettingsUtility.GetGlobalPackagesFolder(NuGet.Configuration.Settings.LoadDefaultSettings(null));
        var sqlite = Directory.EnumerateDirectories(Path.Combine(packages, "sqlitepclraw.lib.e_sqlite3")).Order(StringComparer.Ordinal).Last();
        var (source, target) = platform.StartsWith("win", StringComparison.Ordinal) ? ("e_sqlite3.dll", "probe_native.dll") : ("libe_sqlite3.so", "libprobe_native.so");
        var feed = Path.Combine(_root, "feed");
        var folder = Directory.CreateDirectory(Path.Combine(feed, "probe.native", "1.0.0")).FullName;
        var nuspec = "<?xml version=\"1.0\"?><package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\"><metadata><id>Probe.Native</id><version>1.0.0</version><authors>t</authors><description>t</description></metadata></package>";
        var nupkg = Path.Combine(folder, "probe.native.1.0.0.nupkg");
        using (var zip = System.IO.Compression.ZipFile.Open(nupkg, System.IO.Compression.ZipArchiveMode.Create))
        {
            using (var entry = new StreamWriter(zip.CreateEntry("Probe.Native.nuspec").Open())) entry.Write(nuspec);
            System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(zip, Path.Combine(sqlite, "runtimes", platform, "native", source), $"runtimes/{platform}/native/{target}");
            using (var entry = new StreamWriter(zip.CreateEntry("runtimes/unix/native/libprobe_other.so").Open())) entry.Write("not for one platform's build");
        }
        File.WriteAllText(Path.Combine(folder, "probe.native.nuspec"), nuspec);
        File.WriteAllText(nupkg + ".sha512", DbDataKit.Scripting.PackageStore.HashOf(nupkg));
        return feed;
    }

    [Fact]
    public async Task In_the_launchers_container_a_native_finds_the_system_library_it_needs_in_the_package_once_an_archive_brings_it()
    {
        _engine.Need();
        await using var served = _engine.WindowsLauncher is not null ? null : Serve();
        var log = await RunArchiveAsync(Policy(_engine.WindowsLauncher?.Pipe ?? served!.Socket, SandboxMissing.Refuse), RunIsolation.Sandboxed, withArchive: true);
        Assert.Contains("in the sandbox (run ", log);
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task With_no_launcher_a_native_finds_the_system_library_it_needs_in_the_package_once_an_archive_brings_it(string engine)
    {
        Assert.SkipUnless(RuntimePlatforms.Current == RuntimePlatforms.LinuxX64, $"the libraries of this test are Linux x64 libraries; this machine is {RuntimePlatforms.Current}");
        await RunArchiveAsync(Policy(NoLauncher, SandboxMissing.Allow), RunIsolation.Unsandboxed, withArchive: true, engine);
    }

    [Fact]
    public async Task Without_the_archive_the_native_does_not_load_and_the_run_names_the_library_it_lacks()
    {
        Assert.SkipUnless(RuntimePlatforms.Current == RuntimePlatforms.LinuxX64, $"the libraries of this test are Linux x64 libraries; this machine is {RuntimePlatforms.Current}");
        var log = await RunArchiveAsync(Policy(NoLauncher, SandboxMissing.Allow), RunIsolation.Unsandboxed, withArchive: false);
        Assert.Contains("libprobe_dep.so.1", log);
    }

    // builds an integration whose NuGet package brings libprobe_needs.so, a native that needs libprobe_dep.so.1, a library the Runner's image lacks; with the archive, downloaded-dependencies.yaml names a tar.gz by address
    // and hash that brings libprobe_dep.so.1 (as a link to libprobe_dep.so.1.0, as system libraries come); the task host's loader finds it in the package's bin/ and the job's DllImport answers
    private async Task<string> RunArchiveAsync(Func<StateDatabase, AuthorCodePolicy> policy, string isolation, bool withArchive, string? engine = null)
    {
        var project = Directory.CreateDirectory(Path.Combine(_root, "archive-probe")).FullName;
        File.WriteAllText(Path.Combine(project, "package.yaml"), $$"""
            schema: package/1
            name: {{ExecutorHarness.Package}}
            launch: { kind: assembly, assembly: bin/archive-probe.dll }
            built_against: { dotnet: "10.0", protocol: dbdatakit.runner.v1 }
            tasks:
              - name: native
                entry: { type: Probe.Needs }
            """);
        Directory.CreateDirectory(Path.Combine(project, "src"));
        File.WriteAllText(Path.Combine(project, "src", "needs.csx"), """
            #r "nuget: Probe.Needs, 1.0.0"
            using System.Runtime.InteropServices;

            namespace Probe;

            [RunnerTask("native")]
            public sealed class Needs : RunnerJob<NoInput, NoProgress, NoSlots>
            {
                [DllImport("probe_needs")] private static extern int probe_needs_value();

                protected override Task RunAsync(CancellationToken ct)
                {
                    try { Console.WriteLine($"native value: {probe_needs_value()}"); }
                    catch (DllNotFoundException ex) { Console.WriteLine($"not loaded: {ex.Message}"); throw; }
                    return Task.CompletedTask;
                }
            }
            """);
        var feed = Feed("Probe.Needs", ("runtimes/linux-x64/native/libprobe_needs.so", TinyElf.Library("libprobe_needs.so", "probe_needs_value", 42, needed: "libprobe_dep.so.1")));
        byte[] archive;
        using (var buffer = new MemoryStream())
        {
            using (var gzip = new System.IO.Compression.GZipStream(buffer, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
            using (var tar = new System.Formats.Tar.TarWriter(gzip, System.Formats.Tar.TarEntryFormat.Pax))
            {
                tar.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, "lib/libprobe_dep.so.1.0") { DataStream = new MemoryStream(TinyElf.Library("libprobe_dep.so.1", "probe_dep_value", 7)) });
                tar.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.SymbolicLink, "lib/libprobe_dep.so.1") { LinkName = "libprobe_dep.so.1.0" });
            }

            archive = buffer.ToArray();
        }

        const string address = "https://downloads.example/probe-dep-linux-x64.tar.gz";
        if (withArchive)
            File.WriteAllText(Path.Combine(project, "downloaded-dependencies.yaml"), $"""
                schema: downloaded-dependencies/1
                dependencies:
                  - name: probe-dep
                    url: {address}
                    sha256: {Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(archive))}
                    platform: linux-x64
                    source_path: lib
                """);
        var output = Path.Combine(_root, "archive-probe-out");
        var built = await DbDataKit.Runner.Packaging.CsxPackageBuilder.BuildAsync(project, output, new DbDataKit.Runner.Packaging.PackageBuildOptions
        {
            CacheDirectory = Path.Combine(_root, "packages"), Sources = [new DbDataKit.Scripting.PackageSource(feed)], Platform = RuntimePlatforms.LinuxX64,
            DownloadHandler = () => new ArchiveServer(address, archive),
        }, Cancel);
        Assert.True(built.Succeeded, string.Join("\n", built.Diagnostics));
        Assert.Contains("bin/libprobe_needs.so", built.Files!);
        Assert.Equal(withArchive, built.Files!.Contains("bin/libprobe_dep.so.1"));

        var view = await PackageFixture.MaterializeFolderAsync(Path.Combine(output, "files"));
        using var h = engine is null ? new ExecutorHarness(configure: s => s.AuthorCode = policy) : new ExecutorHarness(engine, s => s.AuthorCode = policy);
        var request = await h.SampleRequest("native") with
        {
            Code = RunCode.Author, Hosted = true, PackageDirectory = view.Directory, Launch = new PackageLaunch(LaunchKind.Assembly, Assembly: "bin/archive-probe.dll"),
            Limits = new TaskLimits(Timeout: TimeSpan.FromSeconds(120), MemoryMb: 512),
        };

        var result = await h.Executor.RunAsync(request, Cancel);

        var log = Text(h, result.RunId);
        Assert.Equal(isolation, h.Runs.Get(result.RunId)!.Isolation);
        if (withArchive)
        {
            Assert.True(result.End.State == TaskEndState.Succeeded, $"{result.End.State}: {result.End.Failure}\n{log}");
            Assert.Contains("native value: 42", log);
        }
        else
        {
            Assert.Equal(TaskEndState.Failed, result.End.State);
            Assert.Contains("not loaded: ", log);
        }

        return log;
    }

    /// <summary>Answers the one address of an archive with its bytes, as its publisher would; nothing reaches a network.</summary>
    private sealed class ArchiveServer(string address, byte[] archive) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(request.RequestUri == new Uri(address)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(archive) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    // a folder feed with one package of the given files at version 1.0.0
    private string Feed(string id, params (string Path, byte[] Content)[] files)
    {
        var feed = Path.Combine(_root, "feed-" + id.ToLowerInvariant());
        var folder = Directory.CreateDirectory(Path.Combine(feed, id.ToLowerInvariant(), "1.0.0")).FullName;
        var nuspec = $"<?xml version=\"1.0\"?><package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\"><metadata><id>{id}</id><version>1.0.0</version><authors>t</authors><description>t</description></metadata></package>";
        var nupkg = Path.Combine(folder, $"{id.ToLowerInvariant()}.1.0.0.nupkg");
        using (var zip = System.IO.Compression.ZipFile.Open(nupkg, System.IO.Compression.ZipArchiveMode.Create))
        {
            using (var entry = new StreamWriter(zip.CreateEntry($"{id}.nuspec").Open())) entry.Write(nuspec);
            foreach (var (path, content) in files)
                using (var entry = zip.CreateEntry(path).Open()) entry.Write(content);
        }

        File.WriteAllText(Path.Combine(folder, $"{id.ToLowerInvariant()}.nuspec"), nuspec);
        File.WriteAllText(nupkg + ".sha512", DbDataKit.Scripting.PackageStore.HashOf(nupkg));
        return feed;
    }

    private static async Task Until(Func<Task<bool>> condition, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(60);
        while (!await condition())
        {
            if (DateTime.UtcNow > until) Assert.Fail($"Waited 60 seconds for {what}.");
            await Task.Delay(250, Cancel);
        }
    }

    // runs the sandbox probe as a hosted task with the launcher the policy names, checks what every sandbox guarantees, and gives the run's log
    private async Task<string> RunProbeAsync(Func<StateDatabase, AuthorCodePolicy> policy)
    {
        var hostFile = Path.Combine(_root, "state-secret.txt");
        await File.WriteAllTextAsync(hostFile, "the runner's state password", Cancel);
        // on Windows the file is read where a WSL distribution sees the Windows drives; a wslc container sees none of them
        var hostFileInside = OperatingSystem.IsWindows() ? "/mnt/" + char.ToLowerInvariant(hostFile[0]) + hostFile[2..].Replace('\\', '/') : hostFile;
        var inbox = Directory.CreateDirectory(Path.Combine(_root, "inbox")).FullName;
        await File.WriteAllTextAsync(Path.Combine(inbox, "orders.csv"), "id\n1\n", Cancel);
        // kept listening for the whole test: the service the task must not reach
        using var listener = new TcpListener(IPAddress.Any, 0);
        listener.Start();
        var address = $"{HostAddress()}:{((IPEndPoint)listener.LocalEndpoint).Port}";

        var secrets = new SecretResolverChain([new EnvSecretProvider(n => n switch { "INBOX_PW" => InboxPassword, "DIRECT_CS" => $"Host=db.example;Port=5432;Database=d;Username=svc;Password={DirectPassword}", _ => null })]);
        var catalog = new InMemoryConnectionCatalog(
        [
            new ConnectionDefinition
            {
                Name = "inbox_files", Kind = ConnectionKinds.Sftp, FileServer = new FileServerSpec { Host = "files.example", HostKeys = ["SHA256:AAAA"] },
                SignIn = new SignInSpec { Method = "basic", User = "files", PasswordSecret = "env:INBOX_PW" },
            },
            new ConnectionDefinition
            {
                Name = "direct_db", Engine = EngineNames.Postgres, Address = new AddressSpec { Host = "db.example", Port = 5432, Database = "d" },
                Auth = new LoginSpec { Mode = AuthMode.Sql, ConnectionStringSecret = "env:DIRECT_CS" },
            },
        ]);
        DefinitionPublisher? publisher = null;
        RunnerSlotResolver? resolver = null;
        using var h = new ExecutorHarness(configure: s =>
        {
            s.AuthorCode = policy;
            s.Slots = (db, redactor) =>
            {
                publisher = new DefinitionPublisher(db, RunnerPackages.Kinds(), new PayloadStore(db), "runner");
                return resolver = new RunnerSlotResolver(publisher, catalog, secrets, redactor);
            };
            s.Connectors = slots => new RunnerConnectorRuntime(catalog, secrets, slots, new ConnectorRuntimeOptions
            {
                OpenFiles = (definition, _, _) => Task.FromResult(FileConnector.Over(new PathFileStore(inbox), definition.Name)),
            });
        });
        foreach (var (slot, connection) in new[] { ("inbox", "inbox_files"), ("direct", "direct_db") })
            publisher!.Bind(ExecutorHarness.Channel, "integration", ExecutorHarness.Package, slot, connection, "test");
        ConnectionSlot[] slots = [new("inbox", "sftp"), new("direct", EngineNames.Postgres, Env: SlotEnvironmentFormats.BuildLogin)];
        var request = await h.SampleRequest("sandbox-probe", r => r.Inputs = new Dictionary<string, string> { ["host_file"] = hostFileInside, ["address"] = address });
        request = request with { Code = RunCode.Author, Hosted = true, Slots = slots, ConnectionHandles = resolver!.Handles(request.Task, slots), Limits = new TaskLimits(Timeout: TimeSpan.FromSeconds(120), MemoryMb: 512) };

        var result = await h.Executor.RunAsync(request, Cancel);

        var log = Text(h, result.RunId);
        Assert.True(result.End.State == TaskEndState.Succeeded, $"{result.End.State}: {result.End.Failure}\n{log}");
        Assert.Equal(RunIsolation.Sandboxed, h.Runs.Get(result.RunId)!.Isolation);
        Assert.Contains("in the sandbox (run ", log);
        // the sandbox account, its run folder as the working folder, and nothing of the Runner's environment but the endpoint and the token
        Assert.Contains("uid: 65534", log);
        var variables = log.Split('\n').Single(l => l.StartsWith("variables: ", StringComparison.Ordinal));
        Assert.DoesNotContain("DBDATAKIT_SECRET", variables);
        Assert.DoesNotContain("DBDATAKIT_BUILD", variables);
        Assert.Contains("DBDATAKIT_RUNNER_TOKEN", variables);
        foreach (var login in new[] { InboxPassword, DirectPassword }) Assert.DoesNotContain(login, log);
        // no file of the host, and no network: the listener on the machine sees nothing
        Assert.Contains("host file: ", log);
        Assert.DoesNotContain("host file: read", log);
        Assert.Contains($"connect {address}: failed", log);
        Assert.Contains("connect 1.1.1.1:80: failed", log);
        Assert.False(listener.Pending(), "the listener saw a connection from the sandbox");
        // the hosted slot is served by the runner through the socket in the run folder; the slot of the older kind is refused its login
        Assert.Contains("files: orders.csv", log);
        Assert.Contains("direct: refused", log);
        Assert.Contains("reaches its slots only through hosted connections", log);
        return log;
    }

    private static string HostAddress() =>
        System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up && n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)?.ToString() ?? "127.0.0.1";

    private sealed class Served(string socket, CancellationTokenSource stop, Task serving, Socket listener) : IAsyncDisposable
    {
        public string Socket { get; } = socket;

        public async ValueTask DisposeAsync()
        {
            await stop.CancelAsync();
            listener.Dispose();
            try { await serving; }
            catch (OperationCanceledException) { /* stopped */ }
            stop.Dispose();
        }
    }

    // the launcher on a socket in the test's folder, serving this process's account
    private Served Serve()
    {
        var path = Path.Combine(_root, "launcher.sock");
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen();
        var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        var settings = new SandboxLauncherSettings(Launcher, new Dictionary<string, string> { ["dotnet"] = Image })
        {
            ServedAccounts = new HashSet<long> { OwnUid() },
            ContainerRuntime = ContainerRuntime,
        };
        return new Served(path, stop, new SandboxLauncher(settings, _engine.Docker).ServeAsync(listener, stop.Token), listener);
    }

    private static long OwnUid()
    {
        var line = File.ReadLines("/proc/self/status").First(l => l.StartsWith("Uid:", StringComparison.Ordinal));
        return long.Parse(line.Split('\t', StringSplitOptions.RemoveEmptyEntries)[1], System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The Docker engine on this machine, with the image pulled once for the class; on Windows the launcher on wslc that <c>DBDATAKIT_TEST_SANDBOX_PIPE</c> names, which the test reaches as a Runner does; or why
    /// there is none.
    /// </summary>
    public sealed class Engine : IAsyncLifetime
    {
        private string? _missing;

        internal DockerApi Docker { get; } = new(DockerSocket);

        /// <summary>On Windows, the launcher's pipe (<c>\\.\pipe\&lt;name&gt;</c>) and its folder, from <c>DBDATAKIT_TEST_SANDBOX_PIPE</c> and <c>DBDATAKIT_TEST_SANDBOX_ROOT</c>.</summary>
        internal (string Pipe, string Root)? WindowsLauncher { get; private set; }

        public void Need()
        {
            if (_missing is null) return;
            Assert.False(string.Equals(Environment.GetEnvironmentVariable("DBDATAKIT_TEST_REQUIRE_DOCKER"), "true", StringComparison.OrdinalIgnoreCase), "Docker is required but " + _missing);
            Assert.Skip(_missing);
        }

        public async ValueTask InitializeAsync()
        {
            if (OperatingSystem.IsWindows())
            {
                var pipe = Environment.GetEnvironmentVariable("DBDATAKIT_TEST_SANDBOX_PIPE");
                if (string.IsNullOrEmpty(pipe)) { _missing = "on Windows the test needs a launcher on wslc: set DBDATAKIT_TEST_SANDBOX_PIPE and DBDATAKIT_TEST_SANDBOX_ROOT"; return; }
                WindowsLauncher = (SandboxClient.PipePrefix + pipe, Environment.GetEnvironmentVariable("DBDATAKIT_TEST_SANDBOX_ROOT") is { Length: > 0 } root ? root : SandboxSettingsFile.DefaultWindowsRoot);
                return;
            }
            if (!OperatingSystem.IsLinux()) { _missing = "the sandbox runs on Linux and Windows"; return; }
            if (!File.Exists(DockerSocket)) { _missing = $"no Docker engine socket at {DockerSocket}"; return; }
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                if (!await Docker.ImageExistsAsync(Image, timeout.Token)) await Docker.PullAsync(Image, timeout.Token);
            }
            catch (Exception e) when (e is HttpRequestException or SocketException or InvalidOperationException or OperationCanceledException or ContainerPlatformUnavailableException)
            {
                _missing = $"the Docker engine at {DockerSocket} did not answer or could not pull {Image}: {e}";
            }
        }

        public ValueTask DisposeAsync()
        {
            Docker.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
