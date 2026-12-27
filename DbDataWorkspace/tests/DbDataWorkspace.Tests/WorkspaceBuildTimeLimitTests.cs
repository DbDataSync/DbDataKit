using System.Diagnostics;
using DbDataKit.Authoring.Server;
using DbDataWorkspace.Server;

namespace DbDataWorkspace.Tests;

/// <summary>
/// One call of Build's engine has a time limit: the engine gets a token that is cancelled at the limit and checks it between its steps, and the request is answered "took too long" at the limit. The limit is
/// <c>build_time_limit_seconds</c> of <c>server.yaml</c>, 120 seconds when the line is absent.
/// </summary>
public sealed class WorkspaceBuildTimeLimitTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("build-limit-").FullName;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    [Fact]
    public async Task A_check_that_runs_past_the_limit_is_answered_took_too_long_and_the_engine_stops_at_its_next_step()
    {
        var engine = new SlowEngine(checksToken: true);
        var kind = new BuildProjectKind(engine, TimeSpan.FromMilliseconds(300));

        var found = await kind.CheckAsync(folder, CancellationToken.None);

        var error = Assert.Single(found, d => d.IsError);
        Assert.Contains("took too long", error.Message, StringComparison.Ordinal);
        Assert.Contains("124", error.Message, StringComparison.Ordinal);
        Assert.True(engine.Stopped.Wait(TimeSpan.FromSeconds(10)), "the engine did not stop at its next step after the limit");
    }

    [Fact]
    public async Task A_step_that_never_checks_the_token_does_not_hold_the_request_past_the_limit()
    {
        var engine = new SlowEngine(checksToken: false);
        var kind = new BuildProjectKind(engine, TimeSpan.FromMilliseconds(300));
        var clock = Stopwatch.StartNew();

        var compiled = await kind.CompileAsync(folder, CancellationToken.None);

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"the request waited {clock.Elapsed} for a call past its limit");
        Assert.False(compiled.Ok);
        Assert.Contains("took too long", compiled.Message + string.Join(" ", compiled.Diagnostics.Select(d => d.Message)), StringComparison.Ordinal);
        engine.Release.Set();
    }

    [Fact]
    public async Task A_call_within_the_limit_is_answered_as_the_engine_answered_it()
    {
        var kind = new BuildProjectKind(new SlowEngine(checksToken: true, steps: 1), TimeSpan.FromSeconds(30));
        Assert.Empty(await kind.CheckAsync(folder, CancellationToken.None));
    }

    [Fact]
    public void Build_s_own_commands_end_with_a_cancellation_once_the_token_is_cancelled()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => new InProcessBuildEngine().Create("starter", Path.Combine(folder, "shop"), cancelled.Token));
        Assert.False(Directory.Exists(Path.Combine(folder, "shop")));
    }

    [Fact]
    public void The_limit_is_read_from_server_yaml_and_is_120_seconds_without_the_line()
    {
        var file = Path.Combine(folder, "server.yaml");
        Assert.Equal(TimeSpan.FromSeconds(120), InProcessBuildEngine.ReadTimeLimit(file));
        File.WriteAllText(file, "outbound_refresh_seconds: 10\n");
        Assert.Equal(TimeSpan.FromSeconds(120), InProcessBuildEngine.ReadTimeLimit(file));
        File.WriteAllText(file, "build_time_limit_seconds: 600\n");
        Assert.Equal(TimeSpan.FromSeconds(600), InProcessBuildEngine.ReadTimeLimit(file));

        foreach (var wrong in new[] { "0", "4", "3601", "two minutes", "'120'" })
        {
            File.WriteAllText(file, $"build_time_limit_seconds: {wrong}\n");
            var refused = Assert.Throws<InvalidOperationException>(() => InProcessBuildEngine.ReadTimeLimit(file));
            Assert.Contains("build_time_limit_seconds", refused.Message, StringComparison.Ordinal);
            Assert.Contains("line 1", refused.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_runners_platform_is_read_from_server_yaml_and_is_absent_without_the_line()
    {
        var file = Path.Combine(folder, "server.yaml");
        Assert.Null(WorkspaceSettings.ReadRunnerPlatform(file));
        File.WriteAllText(file, "build_time_limit_seconds: 600\n");
        Assert.Null(WorkspaceSettings.ReadRunnerPlatform(file));
        File.WriteAllText(file, "runner_platform: win-x64\n");
        Assert.Equal("win-x64", WorkspaceSettings.ReadRunnerPlatform(file));

        foreach (var wrong in new[] { "osx-arm64", "linux", "x64" })
        {
            File.WriteAllText(file, $"runner_platform: {wrong}\n");
            var refused = Assert.Throws<InvalidOperationException>(() => WorkspaceSettings.ReadRunnerPlatform(file));
            Assert.Contains("`runner_platform` (line 1) is the platform the Runners run on: win-x64 or linux-x64", refused.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>An engine whose check and compile take many short steps (checking the token between them when <c>checksToken</c>), or one step that waits for <see cref="Release"/> and never looks at the token.</summary>
    private sealed class SlowEngine(bool checksToken, int steps = 1000) : IBuildEngine
    {
        public ManualResetEventSlim Stopped { get; } = new();
        public ManualResetEventSlim Release { get; } = new();

        private BuildAnswer Steps(CancellationToken cancellationToken)
        {
            if (!checksToken) { Release.Wait(TimeSpan.FromSeconds(30), CancellationToken.None); return new(0, "{}"); }   // this engine never looks at the token
            try
            {
                for (var i = 0; i < steps; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    Thread.Sleep(20);
                }
                return new(0, """{"diagnostics":[]}""");
            }
            finally { Stopped.Set(); }
        }

        public BuildAnswer Check(string root, CancellationToken cancellationToken) => Steps(cancellationToken);
        public BuildAnswer Compile(string root, CancellationToken cancellationToken) => Steps(cancellationToken);

        public BuildAnswer Create(string template, string folder, CancellationToken cancellationToken) => throw new NotSupportedException();
        public BuildAnswer Lower(string root, string model, CancellationToken cancellationToken) => throw new NotSupportedException();
        public BuildAnswer Sample(string root, IReadOnlyList<string> models, int rows, int seed, int limit, CancellationToken cancellationToken) => throw new NotSupportedException();
        public BuildAnswer Lineage(string root, string? column, CancellationToken cancellationToken) => throw new NotSupportedException();
        public BuildAnswer Import(string root, string connection, IReadOnlyList<string> tables, string cache, CancellationToken cancellationToken) => throw new NotSupportedException();
        public BuildAnswer PackageForRunner(string root, string folder, string package, CancellationToken cancellationToken) => throw new NotSupportedException();
        public BuildAnswer OperationsPackageForRunner(string root, string folder, string package, CancellationToken cancellationToken) => throw new NotSupportedException();
        public BuildAnswer ModelsForGateway(string root, string folder, CancellationToken cancellationToken) => throw new NotSupportedException();
        public BuildAnswer CreateModel(string root, string name, string kind, IReadOnlyList<string> connections, CancellationToken cancellationToken) => throw new NotSupportedException();
        public BuildAnswer UpdateModels(string root, IReadOnlyList<string> paths, string? answers, bool acceptInferred, bool check, string? cache, CancellationToken cancellationToken) => throw new NotSupportedException();
        public BuildAnswer UpdateProject(string root, IReadOnlyList<string> selectors, string? answers, bool acceptInferred, bool check, string? cache, CancellationToken cancellationToken) => throw new NotSupportedException();
        public BuildAnswer ListTests(string root, string? kind, IReadOnlyList<string> tags, CancellationToken cancellationToken) => throw new NotSupportedException();
        public BuildAnswer RunTests(string root, IReadOnlyList<string> names, IReadOnlyList<string> tags, string? kind, int? limit, bool strict, CancellationToken cancellationToken) => throw new NotSupportedException();
    public BuildSupportMatrix SupportMatrix(string root) => new("0", [], [], []);
    public IReadOnlyList<BuildColumnType> ColumnTypes(string root, string connection, IReadOnlyList<BuildColumn> columns) => [];
        public BuildAnswer ShowLoads(string root, CancellationToken cancellationToken) => throw new NotSupportedException();
        public BuildAnswer ShowSemantic(string root, IReadOnlyList<string> names, CancellationToken cancellationToken) => throw new NotSupportedException();
        public BuildAnswer ShowRefresh(string root, string? plan, string? connection, bool resolve, CancellationToken cancellationToken) => throw new NotSupportedException();
        public BuildAnswer ShowPlan(string root, string? plan, string? connection, CancellationToken cancellationToken) => throw new NotSupportedException();
        public BuildAnswer NewView(string view, string root, string name, string? title, CancellationToken cancellationToken) => throw new NotSupportedException();
        public BuildAnswer ValidateViews(string view, string root, IReadOnlyList<string> files, CancellationToken cancellationToken) => throw new NotSupportedException();
        public BuildAnswer Seed(string root, string scratch, int seed, int? scale, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
