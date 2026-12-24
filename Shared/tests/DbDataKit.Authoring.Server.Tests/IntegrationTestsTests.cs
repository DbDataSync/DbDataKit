using System.Net.Sockets;
using DbDataKit.Authoring.Server;
using DbDataKit.Sandbox;

namespace DbDataKit.Authoring.Server.Tests;

/// <summary>
/// An integration draft's tests run by the Workspace: built and compiled in this process, then run by the test host in a container of the sandbox launcher, where a test that opens a socket or reads a file of the
/// server fails; with no sandbox, <c>sandbox.missing</c> decides. The tests that start containers skip where no Docker engine answers on <c>/var/run/docker.sock</c> (or on <c>DBDATAKIT_TEST_CONTAINER_SOCKET</c>), and
/// fail there with <c>DBDATAKIT_TEST_REQUIRE_DOCKER=true</c>.
/// </summary>
public sealed class IntegrationTestsTests : IClassFixture<IntegrationTestsTests.Engine>, IDisposable
{
    private const string Image = "mcr.microsoft.com/dotnet/runtime:10.0";
    private static readonly string DockerSocket = Environment.GetEnvironmentVariable("DBDATAKIT_TEST_CONTAINER_SOCKET") is { Length: > 0 } socket ? socket : DockerApi.DockerSocket;

    private readonly Engine engine;
    private readonly string root = Directory.CreateTempSubdirectory("integration-tests-").FullName;

    public IntegrationTestsTests(Engine engine)
    {
        this.engine = engine;
        foreach (var file in new IntegrationProjectKind(Build).Template("orders", null))
        {
            var path = Path.Combine(Project, file.Path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, file.Content);
        }
    }

    private string Project => Path.Combine(root, "project");
    private string LauncherFolder => Path.Combine(root, "launcher");
    private IntegrationBuildSettings Build => new([], Path.Combine(root, "cache"));
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        try { Directory.Delete(root, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // a file the container wrote as its own account; the temp folder keeps it
            TestContext.Current.TestOutputHelper?.WriteLine($"could not delete {root}: {e.Message}");
        }
    }

    private void Test(string name, string body) => File.WriteAllText(Path.Combine(Project, "tests", name), body);

    private Task<IntegrationTestReport> RunAsync(TestHostSettings settings, IntegrationBuildSettings? build = null) =>
        new IntegrationTests(build ?? Build, settings with { TestHost = Path.Combine(AppContext.BaseDirectory, "testhost", "dbdatakit-testhost.dll") }).RunAsync(Project, "orders", "w1", "ana", Cancel);

    [Fact]
    public async Task With_no_sandbox_at_refuse_nothing_runs_and_the_message_names_the_setting()
    {
        var report = await RunAsync(new TestHostSettings(null, SandboxMissing.Refuse));

        Assert.False(report.Ok);
        Assert.Equal("refused", report.Isolation);
        Assert.Empty(report.Tests);
        Assert.Contains("sandbox.missing: allow", report.Message);
    }

    [Fact]
    public async Task With_no_sandbox_at_allow_the_tests_run_labelled_and_the_run_is_recorded_for_the_audit()
    {
        var recorded = new List<TestRunUnsandboxed>();
        Test("fails.csx", "Fail(\"on purpose\");\n");

        var report = await RunAsync(new TestHostSettings(null, SandboxMissing.Allow) { Unsandboxed = recorded.Add });

        Assert.Equal("unsandboxed-allowed", report.Isolation);
        Assert.False(report.Ok);
        Assert.Contains(report.Tests, t => t.File == "tests/hello.csx" && t.Passed);
        Assert.Contains(report.Tests, t => t.File == "tests/fails.csx" && !t.Passed && t.Message == "on purpose");
        Assert.Contains(report.Diagnostics, d => d.Code == "DBD-INT-TEST" && d.File == "tests/fails.csx");
        var audit = Assert.Single(recorded);
        Assert.Equal(("orders", "w1", "ana"), (audit.Project, audit.Workspace, audit.Person));
    }

    [Fact]
    public async Task A_test_that_does_not_compile_fails_with_the_compilers_words_and_the_others_still_run()
    {
        Test("broken.csx", "var x = ;\n");

        var report = await RunAsync(new TestHostSettings(null, SandboxMissing.Allow));

        Assert.Contains(report.Tests, t => t.File == "tests/hello.csx" && t.Passed);
        Assert.Contains(report.Tests, t => t.File == "tests/broken.csx" && !t.Passed && t.Message!.Contains("does not compile", StringComparison.Ordinal));
    }

    [Fact]
    public async Task In_the_sandbox_the_tests_pass_and_a_test_that_opens_a_socket_or_reads_a_file_of_the_server_fails()
    {
        engine.Need();
        var secret = Path.Combine(root, "server-secret.txt");
        File.WriteAllText(secret, "not for tests");
        Test("socket.csx", "using var client = new System.Net.Sockets.TcpClient();\nawait client.ConnectAsync(\"1.1.1.1\", 443);\n");
        Test("reads.csx", $"var text = System.IO.File.ReadAllText(\"{secret}\");\n");
        Test("fixture.csx", "True(System.IO.File.Exists(System.IO.Path.Combine(Project, \"package.yaml\")), \"the project's copy is missing\");\n");
        File.WriteAllText(Path.Combine(Project, "src", "count.csx"), Count);
        File.AppendAllText(Path.Combine(Project, "package.yaml"), "  - name: count\n    entry: { type: Integration.Count }\n    capabilities: [hosted-connections]\n    triggers:\n      - manual: true\n");
        Test("count.csx", CountTest);

        await using var served = Serve();
        var report = await RunAsync(new TestHostSettings(new SandboxClient(served.Socket, LauncherFolder), SandboxMissing.Refuse));

        Assert.Equal("sandboxed", report.Isolation);
        Assert.True(report.Tests.Count == 5, report.Message);
        Assert.Contains(report.Tests, t => t.File == "tests/hello.csx" && t.Passed);
        Assert.Contains(report.Tests, t => t.File == "tests/fixture.csx" && t.Passed);
        Assert.Contains(report.Tests, t => t.File == "tests/count.csx" && t.Passed);
        Assert.Contains(report.Tests, t => t.File == "tests/socket.csx" && !t.Passed);
        Assert.Contains(report.Tests, t => t.File == "tests/reads.csx" && !t.Passed);
        Assert.True(Directory.Exists(Path.Combine(LauncherFolder, "shared", TestHostRunner.TestHostShares)));
    }

    [Fact]
    public async Task With_no_sandbox_at_allow_a_test_loads_the_native_library_of_a_package_from_beside_its_assemblies()
    {
        Assert.SkipUnless(DbDataKit.Runner.RuntimePlatforms.IsSupported(DbDataKit.Runner.RuntimePlatforms.Current), $"a package's native libraries are taken for a platform a Runner runs on; this machine is {DbDataKit.Runner.RuntimePlatforms.Current}");
        // the Runners run the other platform: the tests run here, so the test run's package is built for this machine
        var build = NativeProbe(Other(DbDataKit.Runner.RuntimePlatforms.Current));

        var report = await RunAsync(new TestHostSettings(null, SandboxMissing.Allow), build);

        Assert.Equal("unsandboxed-allowed", report.Isolation);
        Assert.True(report.Ok, report.Message + "\n" + string.Join("\n", report.Tests.Select(t => $"{t.File}: {t.Message}")));
        Assert.Contains(report.Tests, t => t.File == "tests/native.csx" && t.Passed);
    }

    [Fact]
    public async Task In_the_sandbox_a_test_loads_the_native_library_of_a_package_built_for_the_sandboxs_platform()
    {
        engine.Need();
        // the Runners run Windows: the tests run in the sandbox's Linux containers, so the test run's package is built for those
        var build = NativeProbe(DbDataKit.Runner.RuntimePlatforms.WindowsX64);

        await using var served = Serve();
        var report = await RunAsync(new TestHostSettings(new SandboxClient(served.Socket, LauncherFolder), SandboxMissing.Refuse), build);

        Assert.Equal("sandboxed", report.Isolation);
        Assert.True(report.Ok, report.Message + "\n" + string.Join("\n", report.Tests.Select(t => $"{t.File}: {t.Message}")));
        Assert.Contains(report.Tests, t => t.File == "tests/native.csx" && t.Passed);
    }

    [Fact]
    public async Task In_the_sandbox_a_test_loads_a_native_whose_own_dependency_an_archive_brings()
    {
        engine.Need();
        var build = ArchiveProbe();

        await using var served = Serve();
        var report = await RunAsync(new TestHostSettings(new SandboxClient(served.Socket, LauncherFolder), SandboxMissing.Refuse), build);

        Assert.Equal("sandboxed", report.Isolation);
        Assert.True(report.Ok, report.Message + "\n" + string.Join("\n", report.Tests.Select(t => $"{t.File}: {t.Message}")));
        Assert.Contains(report.Tests, t => t.File == "tests/needs.csx" && t.Passed);
    }

    [Fact]
    public async Task With_no_sandbox_at_allow_a_test_loads_a_native_whose_own_dependency_an_archive_brings()
    {
        Assert.SkipUnless(DbDataKit.Runner.RuntimePlatforms.Current == DbDataKit.Runner.RuntimePlatforms.LinuxX64, $"the libraries of this test are Linux x64 libraries; this machine is {DbDataKit.Runner.RuntimePlatforms.Current}");
        var build = ArchiveProbe();

        var report = await RunAsync(new TestHostSettings(null, SandboxMissing.Allow), build);

        Assert.Equal("unsandboxed-allowed", report.Isolation);
        Assert.True(report.Ok, report.Message + "\n" + string.Join("\n", report.Tests.Select(t => $"{t.File}: {t.Message}")));
    }

    // the project's package brings libprobe_needs.so, which needs libprobe_dep.so.1; the project's downloaded-dependencies.yaml names a file of the project, a tar.gz with that library, so the test host's loader finds it in the
    // test run's package folder
    private IntegrationBuildSettings ArchiveProbe()
    {
        File.WriteAllText(Path.Combine(Project, "src", "needs.csx"), """
            #r "nuget: Probe.Needs, 1.0.0"
            using System.Runtime.InteropServices;

            namespace Integration;

            public static class NeedsProbe
            {
                [DllImport("probe_needs")] public static extern int probe_needs_value();
            }

            """);
        Test("needs.csx", "Equal(42, Integration.NeedsProbe.probe_needs_value());\n");
        var vendor = Directory.CreateDirectory(Path.Combine(Project, "vendor")).FullName;
        using (var file = File.Create(Path.Combine(vendor, "probe-dep.tar.gz")))
        using (var gzip = new System.IO.Compression.GZipStream(file, System.IO.Compression.CompressionLevel.Fastest))
        using (var tar = new System.Formats.Tar.TarWriter(gzip, System.Formats.Tar.TarEntryFormat.Pax))
            tar.WriteEntry(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, "libprobe_dep.so.1")
                { DataStream = new MemoryStream(DbDataKit.Runner.Execution.Tests.TinyElf.Library("libprobe_dep.so.1", "probe_dep_value", 7)) });
        File.WriteAllText(Path.Combine(Project, "downloaded-dependencies.yaml"), "schema: downloaded-dependencies/1\ndependencies:\n  - name: probe-dep\n    file: vendor/probe-dep.tar.gz\n    platform: linux-x64\n");

        var feed = Path.Combine(root, "feed-needs");
        var folder = Directory.CreateDirectory(Path.Combine(feed, "probe.needs", "1.0.0")).FullName;
        var nuspec = "<?xml version=\"1.0\"?><package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\"><metadata><id>Probe.Needs</id><version>1.0.0</version><authors>t</authors><description>t</description></metadata></package>";
        var nupkg = Path.Combine(folder, "probe.needs.1.0.0.nupkg");
        using (var zip = System.IO.Compression.ZipFile.Open(nupkg, System.IO.Compression.ZipArchiveMode.Create))
        {
            using (var entry = new StreamWriter(zip.CreateEntry("Probe.Needs.nuspec").Open())) entry.Write(nuspec);
            using (var entry = zip.CreateEntry("runtimes/linux-x64/native/libprobe_needs.so").Open())
                entry.Write(DbDataKit.Runner.Execution.Tests.TinyElf.Library("libprobe_needs.so", "probe_needs_value", 42, needed: "libprobe_dep.so.1"));
        }

        File.WriteAllText(Path.Combine(folder, "probe.needs.nuspec"), nuspec);
        File.WriteAllText(nupkg + ".sha512", DbDataKit.Scripting.PackageStore.HashOf(nupkg));
        return new IntegrationBuildSettings([feed], Path.Combine(root, "cache"), Platform: DbDataKit.Runner.RuntimePlatforms.LinuxX64);
    }

    private static string Other(string platform) => platform == DbDataKit.Runner.RuntimePlatforms.WindowsX64 ? DbDataKit.Runner.RuntimePlatforms.LinuxX64 : DbDataKit.Runner.RuntimePlatforms.WindowsX64;

    // the project calls a native library its package Probe.Native brings (SQLite's engine under a name of its own, libprobe_native, which no host carries), and a test calls it; the Workspace's builds are
    // for runnerPlatform, and the package has the library for Windows and Linux
    private IntegrationBuildSettings NativeProbe(string runnerPlatform)
    {
        File.WriteAllText(Path.Combine(Project, "src", "native.csx"), """
            #r "nuget: Probe.Native, 1.0.0"
            using System.Runtime.InteropServices;

            namespace Integration;

            public static class NativeProbe
            {
                [DllImport("probe_native")] private static extern IntPtr sqlite3_libversion();

                public static string Version() => Marshal.PtrToStringAnsi(sqlite3_libversion()) ?? "";
            }

            """);
        Test("native.csx", "var version = Integration.NativeProbe.Version();\nTrue(version.StartsWith(\"3.\", StringComparison.Ordinal), \"the native library answered \" + version);\n");
        return new IntegrationBuildSettings([NativeFeed()], Path.Combine(root, "cache"), Platform: runnerPlatform);
    }

    // a folder feed with the package Probe.Native 1.0.0: only native files, SQLite's engine for Windows and Linux from SQLitePCLRaw.lib.e_sqlite3 in the machine's package folder (this project restores it),
    // renamed to probe_native
    private string NativeFeed()
    {
        var packages = NuGet.Configuration.SettingsUtility.GetGlobalPackagesFolder(NuGet.Configuration.Settings.LoadDefaultSettings(null));
        var sqlite = Directory.EnumerateDirectories(Path.Combine(packages, "sqlitepclraw.lib.e_sqlite3")).Order(StringComparer.Ordinal).Last();
        var feed = Path.Combine(root, "feed");
        var folder = Directory.CreateDirectory(Path.Combine(feed, "probe.native", "1.0.0")).FullName;
        var nuspec = "<?xml version=\"1.0\"?><package xmlns=\"http://schemas.microsoft.com/packaging/2013/05/nuspec.xsd\"><metadata><id>Probe.Native</id><version>1.0.0</version><authors>t</authors><description>t</description></metadata></package>";
        var nupkg = Path.Combine(folder, "probe.native.1.0.0.nupkg");
        using (var zip = System.IO.Compression.ZipFile.Open(nupkg, System.IO.Compression.ZipArchiveMode.Create))
        {
            using (var entry = new StreamWriter(zip.CreateEntry("Probe.Native.nuspec").Open())) entry.Write(nuspec);
            foreach (var (platform, source, target) in new[] { ("win-x64", "e_sqlite3.dll", "probe_native.dll"), ("linux-x64", "libe_sqlite3.so", "libprobe_native.so") })
                System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(zip, Path.Combine(sqlite, "runtimes", platform, "native", source), $"runtimes/{platform}/native/{target}");
        }
        File.WriteAllText(Path.Combine(folder, "probe.native.nuspec"), nuspec);
        File.WriteAllText(nupkg + ".sha512", DbDataKit.Scripting.PackageStore.HashOf(nupkg));
        return feed;
    }

    // a job written for hosted connections, and its test with the test connector runtime: a file share and a DuckDB table, no network
    private const string Count = """
        namespace Integration;

        public sealed class CountSlots : Slots
        {
            public Slot<DbDataKit.Connections.Api.Files.IFilesConnection> Inbox { get; } = new("inbox", "sftp");
            public Slot<DbDataKit.Connections.Api.Database.IDatabaseConnection> Warehouse { get; } = new("warehouse", "duckdb");
        }

        [RunnerTask("count"), HostedConnections]
        public sealed class Count : RunnerJob<NoInput, NoProgress, CountSlots>
        {
            protected override async Task RunAsync(CancellationToken ct)
            {
                await using var inbox = await Slots.Inbox.OpenAsync(ct);
                var files = await inbox.ListAsync("/", cancellationToken: ct);
                await using var warehouse = await Slots.Warehouse.OpenAsync(ct);
                await warehouse.ExecuteAsync(new DbDataKit.Connections.Api.Database.DatabaseCommand($"insert into counts values ({files.Count})"), ct);
            }
        }

        """;

    private const string CountTest = """
        var connections = new TestConnections("count").Files("inbox", new FakeFileShare().Put("a.csv", "1").Put("b.csv", "2")).Database("warehouse");
        await connections.ExecuteAsync("warehouse", "create table counts (n integer)");
        var sim = new RunSimulator<Integration.Count>(slots: connections.Opener);
        await sim.RunAsync();
        True(sim.Outcome == DbDataKit.Monitoring.RunOutcome.Succeeded, "the run did not succeed: " + sim.Failure?.Message);
        True(connections.Calls.Any(c => c.Operation == "database.execute"), "the job wrote nothing");
        sim.Dispose();
        await connections.DisposeAsync();

        """;

    private sealed record Served(string Socket, CancellationTokenSource Stop, Task Serving, Socket Listener) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Stop.CancelAsync();
            await Serving;
            Listener.Dispose();
            Stop.Dispose();
        }
    }

    // the launcher on a socket in the test's folder, serving this process's account, until the returned value is disposed
    private Served Serve()
    {
        Directory.CreateDirectory(Path.Combine(LauncherFolder, "runs"));
        Directory.CreateDirectory(Path.Combine(LauncherFolder, "shared"));
        var path = Path.Combine(root, "launcher.sock");
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen();
        var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        var settings = new SandboxLauncherSettings(LauncherFolder, new Dictionary<string, string> { ["dotnet"] = Image }) { ServedAccounts = new HashSet<long> { OwnUid() } };
        return new Served(path, stop, new SandboxLauncher(settings, engine.Docker).ServeAsync(listener, stop.Token), listener);
    }

    private static long OwnUid()
    {
        var line = File.ReadLines("/proc/self/status").First(l => l.StartsWith("Uid:", StringComparison.Ordinal));
        return long.Parse(line.Split('\t', StringSplitOptions.RemoveEmptyEntries)[1], System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>The Docker engine on this machine, with the image pulled once for the class; or why there is none.</summary>
    public sealed class Engine : IAsyncLifetime
    {
        private string? missing;

        internal DockerApi Docker { get; } = new(DockerSocket);

        public void Need()
        {
            if (missing is null) return;
            Assert.False(string.Equals(Environment.GetEnvironmentVariable("DBDATAKIT_TEST_REQUIRE_DOCKER"), "true", StringComparison.OrdinalIgnoreCase), "Docker is required but " + missing);
            Assert.Skip(missing);
        }

        public async ValueTask InitializeAsync()
        {
            if (!OperatingSystem.IsLinux()) { missing = "the launcher is for Linux"; return; }
            if (!File.Exists(DockerSocket)) { missing = $"no Docker engine socket at {DockerSocket}"; return; }
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                if (!await Docker.ImageExistsAsync(Image, timeout.Token)) await Docker.PullAsync(Image, timeout.Token);
            }
            catch (Exception e) when (e is HttpRequestException or SocketException or InvalidOperationException or OperationCanceledException or ContainerPlatformUnavailableException)
            {
                missing = $"the Docker engine at {DockerSocket} did not answer or could not pull {Image}: {e}";
            }
        }

        public ValueTask DisposeAsync()
        {
            Docker.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
