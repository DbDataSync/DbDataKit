using System.Security.Cryptography;
using DbDataKit.Build.Models;
using DbDataKit.Jobs.Api;
using DbDataKit.Monitoring;
using DbDataKit.Runner.Protocol.Server;
using DbDataKit.Runner.Scheduler;
using DbDataKit.Runner.Triggers;
using DbDataKit.Sandbox;
using DbDataKit.Scheduling;
using DbDataKit.State;

namespace DbDataKit.Runner.Execution.Tests;

/// <summary>
/// A run starts a task of another package in its channel and waits for it (<c>StartTask</c>), with the real scheduler and executor: the calling package's published files say what it may start (<c>rendered/replications.json</c>),
/// the started run names the run that started it, cancelling the caller cancels it, a group of one run slot runs both, and the chain guard of triggers bounds a chain of starts. A run in the sandbox cannot make the call.
/// </summary>
public sealed class TaskStartTests : IDisposable
{
    private const string Sync = "erp-sync";
    private static readonly TaskRef Caller = new(ExecutorHarness.Package, ExecutorHarness.Channel, "starts");

    private readonly string _root = Directory.CreateTempSubdirectory("dbdatakit-starts-").FullName;

    public static TheoryData<string> Engines => ExecutionEngines.Engines;

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* temp */ }
    }

    private static PackageTask Def(string name) => new(name, new TaskEntry("T"), new Schedule(), [], [], [], ProgressDeclaration.Empty, TaskLimits.None, [], []);

    private static PackageManifest Manifest(string package, params PackageTask[] tasks) =>
        new(package, null, new PackageLaunch(LaunchKind.Assembly, Assembly: "DbDataKit.Runner.TestPackage.dll"), new BuiltAgainst(null, null, null), tasks);

    private static ReplicationMapping Mapping(string package, string replication, string mapping) =>
        new($"{package}/{replication}/{mapping}", package, package, replication, mapping, ["warehouse"], "staging", mapping, [], []);

    /// <summary>The inputs of the calling task: which package and task it starts, and the mappings, as the text of a JSON array.</summary>
    private static Dictionary<string, string> Asks(string package, string task, string mappings) =>
        new() { ["package"] = package, ["task"] = task, ["mappings"] = mappings };

    /// <summary>
    /// The sample package's files with a record of the mappings its models read: <c>orders</c>, <c>slow</c> and <c>chain</c> of the replication <c>erp</c> of <c>erp-sync</c>, and <c>people</c> of a package no channel serves.
    /// Both packages are published with these files.
    /// </summary>
    private async Task<(IArtifactSource Source, IReadOnlyList<ArtifactFile> Files)> Files()
    {
        var (sample, sampleFiles) = await PackageFixture.SampleFiles();
        var extra = Path.Combine(_root, "extra");
        Directory.CreateDirectory(Path.Combine(extra, "rendered"));
        var text = RecordedReplications.Write([Mapping(Sync, "erp", "orders"), Mapping(Sync, "erp", "slow"), Mapping(Sync, "erp", "chain"), Mapping("hr-sync", "hr", "people")]);
        var path = Path.Combine(extra, RecordedReplications.Path.Replace('/', Path.DirectorySeparatorChar));
        await File.WriteAllBytesAsync(path, RecordedReplications.Bytes(text), Cancel);
        var record = new ArtifactFile(RecordedReplications.Path, Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(path, Cancel))), new FileInfo(path).Length);
        return (new WithFile(sample, record, path), [.. sampleFiles, record]);
    }

    /// <summary>A source with one more file.</summary>
    private sealed class WithFile(IArtifactSource inner, ArtifactFile file, string path) : IArtifactSource
    {
        public async Task<IReadOnlyList<ArtifactFile>> ListAsync(string versionKey, CancellationToken cancellationToken = default) => [.. await inner.ListAsync(versionKey, cancellationToken), file];

        public Task<Stream> OpenAsync(ArtifactFile wanted, CancellationToken cancellationToken = default) =>
            wanted.Path == file.Path ? Task.FromResult<Stream>(File.OpenRead(path)) : inner.OpenAsync(wanted, cancellationToken);
    }

    private async Task<RunnerScheduler> SchedulerFor(ExecutorHarness h, int slots = 4, int maxDepth = TriggerOptions.DefaultMaxChainDepth)
    {
        var (source, files) = await Files();
        var caller = Manifest(ExecutorHarness.Package, Def("starts"));
        var sync = Manifest(Sync, Def("erp"), Def("ok"));
        var versions = new InMemoryVersionSource().Add(ExecutorHarness.Package, "1.0.0", caller, files).Add(Sync, "1.0.0", sync, files);
        new TaskProjections(h.Database).Replace(ExecutorHarness.Package, TaskDeployments.KeyOfChannel(h.Database, ExecutorHarness.Channel), ProjectionDocuments.RowsOf(caller, "1.0.0"));
        new TaskProjections(h.Database).Replace(Sync, TaskDeployments.KeyOfChannel(h.Database, ExecutorHarness.Channel), ProjectionDocuments.RowsOf(sync, "1.0.0"));
        return new RunnerScheduler(h.Database, h.Executor, new ArtifactCache(Path.Combine(_root, "cache"), source), versions, new RunnerSchedulerOptions
        {
            Channels = [ExecutorHarness.Channel],
            Tick = TimeSpan.FromMilliseconds(50),
            Heartbeat = TimeSpan.FromMilliseconds(200),
            CancellationGrace = TimeSpan.FromSeconds(10),
            MaxConcurrentRuns = slots,
            Triggers = new TriggerOptions { MaxChainDepth = maxDepth },
        });
    }

    private static async Task Settle(RunnerScheduler scheduler)
    {
        await scheduler.TickAsync(Cancel);
        await scheduler.WhenIdleAsync();
    }

    private static string Text(ExecutorHarness h, Guid run) => string.Join("\n", h.Log(run).Select(l => l.Message));

    private static StoredRun OnlyRunOf(ExecutorHarness h, string task) => Assert.Single(h.Runs.Read(new RunQuery("runner", Package: $"{Sync}", Channel: $"{ExecutorHarness.Channel}", Task: $"{task}")));

    [Theory, MemberData(nameof(Engines))]
    public async Task A_run_starts_the_replication_task_its_package_reads_a_mapping_of_and_gets_its_outcome_and_the_started_run_names_it(string engine)
    {
        using var h = new ExecutorHarness(engine);
        using var scheduler = await SchedulerFor(h);

        var callerId = scheduler.RunNow(Caller, Asks(Sync, "erp", "[\"orders\"]"))!.Value;
        await Settle(scheduler);

        var caller = h.Runs.Get(callerId)!;
        Assert.True(caller.Run.Outcome == RunOutcome.Succeeded, Text(h, callerId));
        var started = OnlyRunOf(h, "erp");
        Assert.Equal(RunOutcome.Succeeded, started.Run.Outcome);
        Assert.Equal(callerId, started.ParentRunId);
        Assert.Null(caller.ParentRunId);
        Assert.Equal(ExecutorHarness.Channel, started.Channel);
        Assert.Contains(h.Log(started.Id), l => l.Message == "pass of orders");
        Assert.Contains(h.Log(callerId), l => l.Message == $"started {started.Id:D} ended succeeded");
        Assert.Contains(h.Log(callerId), l => l.Message == $"Started run {started.Id:D} of {Sync}/prod/erp; waiting for its end.");
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task A_start_of_another_task_of_a_package_not_served_in_the_channel_or_of_a_mapping_no_model_reads_is_refused_naming_them(string engine)
    {
        using var h = new ExecutorHarness(engine);
        using var scheduler = await SchedulerFor(h);
        (Dictionary<string, string> Asks, string Words)[] cases =
        [
            (Asks(Sync, "ok", "[\"orders\"]"), $"{Caller} may not start {Sync}/prod/ok: none of its models reads a mapping of the replication 'ok' of the package '{Sync}'"),
            (Asks("hr-sync", "hr", "[\"people\"]"), $"{Caller} may not start hr-sync/prod/hr: the package 'hr-sync' is not served in the channel 'prod'."),
            (Asks(Sync, "erp", "[\"invoices\"]"), $"{Caller} may not start {Sync}/prod/erp: none of its models reads the mapping 'invoices' of the replication 'erp'; they read 'chain', 'orders', 'slow'."),
        ];

        foreach (var (asks, words) in cases)
        {
            var callerId = scheduler.RunNow(Caller, asks)!.Value;
            await Settle(scheduler);

            var caller = h.Runs.Get(callerId)!;
            Assert.Equal(RunOutcome.Failed, caller.Run.Outcome);
            Assert.Contains(words, Text(h, callerId), StringComparison.Ordinal);
        }

        Assert.DoesNotContain(h.Runs.Read(new RunQuery("runner")), r => r.Package != ExecutorHarness.Package);
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task A_run_in_the_sandbox_is_refused_the_call_and_nothing_is_started(string engine)
    {
        var launcher = Path.Combine(_root, "launcher");
        Directory.CreateDirectory(Path.Combine(launcher, "runs"));
        // no launcher answers, and the group runs a hosted task in a process of its own at `sandbox.missing: allow`: it still gets nothing but its hosted connections
        using var h = new ExecutorHarness(engine, s => s.AuthorCode = _ => new AuthorCodePolicy
        {
            Launcher = new SandboxClient(Path.Combine(_root, "no-launcher.sock"), launcher),
            Missing = SandboxMissing.Allow,
            Allowance = (_, _, _) => null,
            AuditService = "dbdatakit-runner",
        });
        var starter = new CountingStarter();
        var request = await h.SampleRequest("starts", s => s.Inputs = Asks(Sync, "erp", "[\"orders\"]")) with { Code = RunCode.Author, Hosted = true, Starter = starter };

        var result = await h.Executor.RunAsync(request, Cancel);

        Assert.Equal(TaskEndState.Failed, result.End.State);
        Assert.Contains($"{Caller} runs in the sandbox, where a run cannot start another task, so {Sync}/prod/erp was not started.", Text(h, result.RunId), StringComparison.Ordinal);
        Assert.Equal(0, starter.Calls);

        // the same task in a process of its own is given the call
        var own = await h.SampleRequest("starts", s => s.Inputs = Asks(Sync, "erp", "[\"orders\"]")) with { Code = RunCode.Suite, Starter = starter };
        Assert.Equal(TaskEndState.Succeeded, (await h.Executor.RunAsync(own, Cancel)).End.State);
        Assert.Equal(1, starter.Calls);
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task A_run_asks_whether_a_start_would_be_allowed_and_gets_the_refusal_a_start_would_fail_with_and_nothing_is_started(string engine)
    {
        using var h = new ExecutorHarness(engine);
        using var scheduler = await SchedulerFor(h);
        (Dictionary<string, string> Asks, string Words)[] cases =
        [
            (Asks(Sync, "erp", "[\"orders\"]"), "would start"),
            (Asks("hr-sync", "hr", "[\"people\"]"), $"would refuse: {Caller} may not start hr-sync/prod/hr: the package 'hr-sync' is not served in the channel 'prod'."),
            (Asks(Sync, "erp", "[\"invoices\"]"), $"would refuse: {Caller} may not start {Sync}/prod/erp: none of its models reads the mapping 'invoices' of the replication 'erp'"),
        ];

        foreach (var (asks, words) in cases)
        {
            asks["check"] = "true";
            var callerId = scheduler.RunNow(Caller, asks)!.Value;
            await Settle(scheduler);
            Assert.True(h.Runs.Get(callerId)!.Run.Outcome == RunOutcome.Succeeded, Text(h, callerId));
            Assert.Contains(words, Text(h, callerId), StringComparison.Ordinal);
        }

        Assert.DoesNotContain(h.Runs.Read(new RunQuery("runner")), r => r.Package != ExecutorHarness.Package);
    }

    private sealed class CountingStarter : ITaskStarter
    {
        private int _calls;

        public int Calls => _calls;

        public Task<StartedRun> StartAsync(string package, string task, IReadOnlyDictionary<string, string> inputs, Action<string> note, CancellationToken ct)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(new StartedRun(Guid.CreateVersion7(), RunOutcomeNames.Succeeded, true, null));
        }

        public string? Refusal(string package, string task, IReadOnlyDictionary<string, string> inputs) => null;
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task Cancelling_the_run_that_waits_cancels_the_run_it_started(string engine)
    {
        using var h = new ExecutorHarness(engine);
        using var scheduler = await SchedulerFor(h);
        var callerId = scheduler.RunNow(Caller, Asks(Sync, "erp", "[\"slow\"]"))!.Value;
        using var stop = new CancellationTokenSource();
        var loop = scheduler.RunAsync(stop.Token);
        try
        {
            var startedId = await WaitForRun(h, $"{Sync}/prod/erp");
            await h.WaitForLog(startedId, "ready");

            Assert.Equal(RunCancelOutcome.Requested, scheduler.CancelRun(callerId).Outcome);

            var until = DateTimeOffset.UtcNow.AddSeconds(60);
            while (h.Runs.Get(startedId)!.Run.Finished is null || h.Runs.Get(callerId)!.Run.Finished is null)
            {
                Assert.True(DateTimeOffset.UtcNow < until, "the runs did not end within 60 s of the cancel");
                await Task.Delay(50, Cancel);
            }

            Assert.Equal(RunOutcome.Stopped, h.Runs.Get(callerId)!.Run.Outcome);
            Assert.Equal(RunOutcome.Stopped, h.Runs.Get(startedId)!.Run.Outcome);
        }
        finally
        {
            await stop.CancelAsync();
            await loop.WaitAsync(TimeSpan.FromSeconds(60), CancellationToken.None);
        }
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task A_group_of_one_run_slot_runs_the_waiting_run_and_the_run_it_started(string engine)
    {
        using var h = new ExecutorHarness(engine);
        using var scheduler = await SchedulerFor(h, slots: 1);

        var callerId = scheduler.RunNow(Caller, Asks(Sync, "erp", "[\"orders\"]"))!.Value;
        await Settle(scheduler);

        Assert.True(h.Runs.Get(callerId)!.Run.Outcome == RunOutcome.Succeeded, Text(h, callerId));
        Assert.Equal(RunOutcome.Succeeded, OnlyRunOf(h, "erp").Run.Outcome);
        Assert.Equal(0, scheduler.RunningCount);
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task A_chain_of_starts_past_the_chain_depth_is_refused(string engine)
    {
        using var h = new ExecutorHarness(engine);
        using var scheduler = await SchedulerFor(h, maxDepth: 1);

        var callerId = scheduler.RunNow(Caller, Asks(Sync, "erp", "[\"chain\"]"))!.Value;
        await Settle(scheduler);

        // the started run (depth 1) may run; the one it asks for would be at depth 2
        var started = OnlyRunOf(h, "erp");
        Assert.Equal(RunOutcome.Failed, started.Run.Outcome);
        Assert.Contains($"{Sync}/prod/erp may not start {Sync}/prod/erp: it would run at depth 2 of a chain of triggered and started runs, deeper than the limit of 1.", Text(h, started.Id), StringComparison.Ordinal);
        Assert.Contains(h.Log(callerId), l => l.Message == $"started {started.Id:D} ended failed");
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task A_run_cannot_start_its_own_task_while_it_runs(string engine)
    {
        using var h = new ExecutorHarness(engine);
        using var scheduler = await SchedulerFor(h);

        var callerId = scheduler.RunNow(Caller, Asks(Sync, "erp", "[\"chain\"]"))!.Value;
        await Settle(scheduler);

        var started = OnlyRunOf(h, "erp");
        Assert.Equal(RunOutcome.Failed, started.Run.Outcome);
        Assert.Contains($"{Sync}/prod/erp may not start {Sync}/prod/erp: it is this run's own task, and the run would wait for itself.", Text(h, started.Id), StringComparison.Ordinal);
        Assert.Equal(RunOutcome.Succeeded, h.Runs.Get(callerId)!.Run.Outcome);
    }

    private static async Task<Guid> WaitForRun(ExecutorHarness h, string job)
    {
        var until = DateTime.UtcNow.AddSeconds(60);
        while (DateTime.UtcNow < until)
        {
            if (h.Runs.Read(TaskRef.Parse(job) is var task ? new RunQuery("runner", Package: task.Package, Channel: task.Channel, Task: task.Task) : null).FirstOrDefault() is { } run) return run.Id;
            await Task.Delay(50, Cancel);
        }

        throw new TimeoutException($"No run of {job} began.");
    }
}
