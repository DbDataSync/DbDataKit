using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using DbDataKit.Apps.Bundling;
using DbDataKit.Sandbox;
using DbDataKit.Testing.Host;

namespace DbDataKit.Apps.Bundling.Tests;

/// <summary>
/// An app build from a package store with a sandbox: with a container platform, Bun runs in a container of the sandbox launcher, which may read
/// the build's own folder, Bun and the store, and cannot read a server's state folder or connect anywhere; with no launcher, the setting
/// <c>sandbox.missing</c> decides: <c>refuse</c> fails the build naming it, and <c>allow</c> runs Bun as a build ran before the sandbox, in a
/// network namespace with no route. The tests that start containers skip where no Docker engine answers on <c>/var/run/docker.sock</c> (or on
/// <c>DBDATAKIT_TEST_CONTAINER_SOCKET</c>), and fail there with <c>DBDATAKIT_TEST_REQUIRE_DOCKER=true</c> (the Linux CI job sets it); the ones that
/// run Bun need it on the path, as the other build tests do. The same builds run through the host service, as in the Workspace's container: Bun
/// and the store are shares the host keeps, and the build's folder travels into and out of the run's volume.
/// </summary>
public sealed class SandboxedBuildTests : IClassFixture<SandboxedBuildTests.Engine>, IDisposable
{
    // the image the launcher's release runtime "dotnet" names; Bun's Linux build needs its C library
    private const string Image = "mcr.microsoft.com/dotnet/runtime:10.0";
    private static readonly string DockerSocket = Environment.GetEnvironmentVariable("DBDATAKIT_TEST_CONTAINER_SOCKET") is { Length: > 0 } socket ? socket : DockerApi.DockerSocket;

    private readonly Engine engine;
    private readonly FakeBundlerFixture fakes;
    private readonly string root = Directory.CreateTempSubdirectory("sandboxed-build-").FullName;
    private readonly Dictionary<string, string> packages = new();

    public SandboxedBuildTests(Engine engine, FakeBundlerFixture fakes)
    {
        this.engine = engine;
        this.fakes = fakes;
        Directory.CreateDirectory(Path.Combine(Launcher, "runs"));
        Directory.CreateDirectory(Path.Combine(Launcher, "shared"));
        Directory.CreateDirectory(Path.Combine(Source, "src"));
        Package("lib", "1.0.0", "export const greeting = (name) => `Hello, ${name}`;\n");
        WriteManifest(["lib"]);
    }

    private string Launcher => Path.Combine(root, "launcher");
    private string Source => Path.Combine(root, "src");
    private string Store => Path.Combine(root, "store");
    private string Output => Path.Combine(root, "out");

    public void Dispose()
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // a file the container wrote as its own account can be left behind where the test is not root; the temp folder keeps it
            TestContext.Current.TestOutputHelper?.WriteLine($"could not delete {root}: {e.Message}");
        }
    }

    [Fact]
    public async Task In_the_launchers_container_a_build_from_the_store_succeeds_and_says_it_was_sandboxed()
    {
        engine.Need();
        var bun = NeedBun();
        Write("src/main.ts", "import { greeting } from 'lib';\ndocument.title = greeting('apps');\n");

        await using var served = await ServeAsync();
        var result = await new BunAppBundler(bun) { Sandbox = Sandboxed(served.Socket, SandboxMissing.Refuse) }
            .BundleAsync(new AppBundleRequest(Source, "src/main.ts", Output, PackageStore: VendoredPackageStore.Load(Store), Isolation: NetworkIsolation.Required), Cancel);

        Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        Assert.Contains("Hello, ", File.ReadAllText(Path.Combine(Output, "main.js")));
        Assert.Contains(BunAppBundler.SandboxedNote, result.Notes!);
        Assert.Contains($"Bun ran from the launcher's shared folder {AppBuildSandbox.BunShares}/{Sha(bun)}, read only; its SHA-256 was checked against {Sha(bun)} before the build.", result.Notes!);
        Assert.DoesNotContain(result.Notes!, n => n.StartsWith(BunAppBundler.UnsandboxedNote, StringComparison.Ordinal));
        // Bun and the store were shared once, under their hashes, and a second build reads the same folders
        var bunShare = Path.Combine(Launcher, "shared", AppBuildSandbox.BunShares, Sha(bun));
        Assert.True(File.Exists(Path.Combine(bunShare, "bun")));
        Assert.Empty(VendoredPackageStore.Load(Store).Verify(Path.Combine(Launcher, "shared", AppBuildSandbox.StoreShares, VendoredPackageStore.Load(Store).Digest)));
        var again = await new BunAppBundler(bun) { Sandbox = Sandboxed(served.Socket, SandboxMissing.Refuse) }
            .BundleAsync(new AppBundleRequest(Source, "src/main.ts", Output, PackageStore: VendoredPackageStore.Load(Store)), Cancel);
        Assert.True(again.Succeeded, string.Join("; ", again.Diagnostics.Select(d => d.Message)));
    }

    [Fact]
    public async Task A_time_limit_over_the_launchers_ceiling_runs_with_the_ceiling_and_the_notes_say_so_and_the_build_limits_reach_the_launcher()
    {
        engine.Need();
        var bun = NeedBun();
        Write("src/main.ts", "import { greeting } from 'lib';\ndocument.title = greeting('apps');\n");

        await using var served = await ServeAsync(timeoutCeiling: 120);
        var result = await new BunAppBundler(bun) { Sandbox = Sandboxed(served.Socket, SandboxMissing.Refuse) }
            .BundleAsync(new AppBundleRequest(Source, "src/main.ts", Output, PackageStore: VendoredPackageStore.Load(Store), Timeout: TimeSpan.FromSeconds(900)), Cancel);

        Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        Assert.Contains("The build's time limit of 900 seconds is over the sandbox launcher's ceiling of 120 seconds (limits.timeout_seconds in the launcher's settings file), so the build ran with a time limit of 120 seconds.", result.Notes!);

        // the memory limit is the caller's setting; one over the launcher's ceiling (2048 MB by default) is refused naming the field
        var tooBig = await new BunAppBundler(bun) { Sandbox = Sandboxed(served.Socket, SandboxMissing.Refuse, memoryMb: 4096) }
            .BundleAsync(new AppBundleRequest(Source, "src/main.ts", Output, PackageStore: VendoredPackageStore.Load(Store)), Cancel);
        Assert.False(tooBig.Succeeded);
        Assert.Contains(tooBig.Diagnostics, d => d.Message.Contains("The sandbox launcher did not run the build: The field 'memoryMb' must be between 16 and 2048.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task In_the_launchers_container_a_build_cannot_read_the_servers_state_folder_or_connect_anywhere_and_says_so()
    {
        engine.Need();
        Write("src/main.ts", "document.title = 'x';\n");

        await using var served = await ServeAsync();
        var result = await new BunAppBundler(fakes.TryToEscape!) { Sandbox = Sandboxed(served.Socket, SandboxMissing.Refuse) }
            .BundleAsync(new AppBundleRequest(Source, "src/main.ts", Output, PackageStore: VendoredPackageStore.Load(Store)), Cancel);

        Assert.False(result.Succeeded);
        var said = string.Join('\n', result.Diagnostics.Select(d => d.Message));
        Assert.Contains("The bundler refused the source.", said);
        Assert.Contains("No such file or directory", Line(said, "state:"));
        Assert.DoesNotContain(FakeBundlerFixture.StateText, said);
        var connects = said.Split('\n').Where(l => l.StartsWith("connect", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, connects.Count);
        Assert.All(connects, l => Assert.True(l.StartsWith("connect to ", StringComparison.Ordinal) && (l.Contains("Network is unreachable", StringComparison.Ordinal)
            || l.Contains("Connection refused", StringComparison.Ordinal)), said));
        Assert.False(fakes.Listener!.Pending(), "the listener saw a connection from the build");
    }

    [Fact]
    public async Task Through_the_host_service_a_build_from_the_store_succeeds_and_says_it_ran_in_a_container_the_host_started()
    {
        engine.Need();
        var bun = NeedBun();
        Write("src/main.ts", "import { greeting } from 'lib';\ndocument.title = greeting('apps');\n");
        var image = await InProcessHost.RuntimeImageAsync(engine.Docker, Image, Cancel);
        try
        {
            await using var host = new InProcessHost(engine.Docker, image, root, "workspace");
            var sandbox = new AppBuildSandbox(host.Client(Path.Combine(root, "runs")), SandboxMissing.Refuse, 512, 1, 256);

            var result = await new BunAppBundler(bun) { Sandbox = sandbox }
                .BundleAsync(new AppBundleRequest(Source, "src/main.ts", Output, PackageStore: VendoredPackageStore.Load(Store), Isolation: NetworkIsolation.Required), Cancel);

            Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
            Assert.Contains("Hello, ", File.ReadAllText(Path.Combine(Output, "main.js")));
            Assert.Contains(BunAppBundler.HostSandboxedNote, result.Notes!);
            Assert.DoesNotContain(result.Notes!, n => n.StartsWith(BunAppBundler.UnsandboxedNote, StringComparison.Ordinal));
            // Bun and the store are shares of the host's, made once: a second build uses them as they are
            var shares = await engine.Docker.ListVolumesAsync($"dbdatakit.host={host.Prefix}", Cancel);
            Assert.Equal(2, shares.Count(v => v.StartsWith(host.Prefix + "-share-workspace-", StringComparison.Ordinal)));
            var again = await new BunAppBundler(bun) { Sandbox = sandbox }
                .BundleAsync(new AppBundleRequest(Source, "src/main.ts", Output, PackageStore: VendoredPackageStore.Load(Store)), Cancel);
            Assert.True(again.Succeeded, string.Join("; ", again.Diagnostics.Select(d => d.Message)));
        }
        finally
        {
            await InProcessHost.RemoveImageAsync(engine.Docker, image);
        }
    }

    [Fact]
    public async Task Through_the_host_service_a_build_cannot_read_the_servers_state_folder_or_connect_anywhere_and_says_so()
    {
        engine.Need();
        Write("src/main.ts", "document.title = 'x';\n");
        var image = await InProcessHost.RuntimeImageAsync(engine.Docker, Image, Cancel);
        try
        {
            await using var host = new InProcessHost(engine.Docker, image, root, "workspace");
            var result = await new BunAppBundler(fakes.TryToEscape!) { Sandbox = new AppBuildSandbox(host.Client(Path.Combine(root, "runs")), SandboxMissing.Refuse, 512, 1, 256) }
                .BundleAsync(new AppBundleRequest(Source, "src/main.ts", Output, PackageStore: VendoredPackageStore.Load(Store)), Cancel);

            Assert.False(result.Succeeded);
            var said = string.Join('\n', result.Diagnostics.Select(d => d.Message));
            Assert.Contains("The bundler refused the source.", said);
            Assert.Contains("No such file or directory", Line(said, "state:"));
            Assert.DoesNotContain(FakeBundlerFixture.StateText, said);
            var connects = said.Split('\n').Where(l => l.StartsWith("connect", StringComparison.Ordinal)).ToList();
            Assert.Equal(2, connects.Count);
            Assert.All(connects, l => Assert.True(l.StartsWith("connect to ", StringComparison.Ordinal) && (l.Contains("Network is unreachable", StringComparison.Ordinal)
                || l.Contains("Connection refused", StringComparison.Ordinal)), said));
            Assert.False(fakes.Listener!.Pending(), "the listener saw a connection from the build");
        }
        finally
        {
            await InProcessHost.RemoveImageAsync(engine.Docker, image);
        }
    }

    [Fact]
    public async Task With_no_launcher_and_sandbox_missing_refuse_the_build_is_refused_naming_the_setting()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the sandbox launcher is for Linux");
        Write("src/main.ts", "document.title = 'x';\n");

        var result = await new BunAppBundler(fakes.TryToEscape!) { Sandbox = Sandboxed(Path.Combine(root, "no-launcher.sock"), SandboxMissing.Refuse) }
            .BundleAsync(new AppBundleRequest(Source, "src/main.ts", Output, PackageStore: VendoredPackageStore.Load(Store)), Cancel);

        Assert.False(result.Succeeded);
        var said = string.Join('\n', result.Diagnostics.Select(d => d.Message));
        Assert.Contains("This Workspace has no container platform for its sandbox", said);
        Assert.Contains("set `sandbox.missing: allow`", said);
        Assert.DoesNotContain("state:", said);    // the bundler never started
    }

    [Fact]
    public async Task With_no_launcher_and_sandbox_missing_allow_the_build_runs_in_a_network_namespace_and_cannot_connect_anywhere()
    {
        NeedNamespace();
        Write("src/main.ts", "document.title = 'x';\n");

        var result = await new BunAppBundler(fakes.TryToEscape!) { Sandbox = Sandboxed(Path.Combine(root, "no-launcher.sock"), SandboxMissing.Allow) }
            .BundleAsync(new AppBundleRequest(Source, "src/main.ts", Output, PackageStore: VendoredPackageStore.Load(Store), Isolation: NetworkIsolation.Required), Cancel);

        Assert.False(result.Succeeded);
        var said = string.Join('\n', result.Diagnostics.Select(d => d.Message));
        Assert.Contains("The bundler refused the source.", said);
        var connects = said.Split('\n').Where(l => l.StartsWith("connect", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, connects.Count);
        Assert.All(connects, l => Assert.Contains("Network is unreachable", l, StringComparison.Ordinal));
        Assert.False(fakes.Listener!.Pending(), "the listener saw a connection from the build");
    }

    [Fact]
    public async Task With_no_launcher_and_sandbox_missing_allow_a_build_from_the_store_succeeds_labelled_unsandboxed()
    {
        NeedNamespace();
        var bun = NeedBun();
        Write("src/main.ts", "import { greeting } from 'lib';\ndocument.title = greeting('apps');\n");

        var result = await new BunAppBundler(bun) { Sandbox = Sandboxed(Path.Combine(root, "no-launcher.sock"), SandboxMissing.Allow) }
            .BundleAsync(new AppBundleRequest(Source, "src/main.ts", Output, PackageStore: VendoredPackageStore.Load(Store), Isolation: NetworkIsolation.Required), Cancel);

        Assert.True(result.Succeeded, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        Assert.Contains(result.Notes!, n => n.StartsWith(BunAppBundler.UnsandboxedNote, StringComparison.Ordinal) && n.Contains("sandbox.missing is allow", StringComparison.Ordinal));
        Assert.Contains(result.Notes!, n => n.Contains("network namespace with no route", StringComparison.Ordinal));
        Assert.DoesNotContain(BunAppBundler.SandboxedNote, result.Notes!);
    }

    private AppBuildSandbox Sandboxed(string socket, SandboxMissing missing, int memoryMb = 512) => new(new SandboxClient(socket, Launcher), missing, memoryMb, 1, 256);

    private static string Line(string text, string start) => text.Split('\n').FirstOrDefault(l => l.StartsWith(start, StringComparison.Ordinal)) ?? $"(no line starts with '{start}' in: {text})";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private void Write(string relative, string text)
    {
        var path = Path.Combine(Source, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private void Package(string name, string version, string code)
    {
        var directory = Path.Combine(Store, "node_modules", name);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "package.json"), $"{{\"name\":\"{name}\",\"version\":\"{version}\",\"type\":\"module\",\"main\":\"index.js\"}}\n");
        File.WriteAllText(Path.Combine(directory, "index.js"), code);
        packages[name] = version;
    }

    private void WriteManifest(string[] library)
    {
        var files = Directory.EnumerateFiles(Path.Combine(Store, "node_modules"), "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(Store, f).Replace('\\', '/'), Sha);
        var manifest = new { schemaVersion = 1, library, packages = packages.ToDictionary(p => "node_modules/" + p.Key, p => new { name = p.Key, version = p.Value }), files };
        File.WriteAllText(Path.Combine(Store, "store.json"), JsonSerializer.Serialize(manifest));
    }

    private static string Sha(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    // the Bun on the path, which the bundler copies into the launcher's shared folder
    private static string NeedBun()
    {
        var found = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(folder => Path.Combine(folder, "bun")).FirstOrDefault(File.Exists);
        if (found is not null) return found;
        Assert.False(string.Equals(Environment.GetEnvironmentVariable("DBDATAKIT_TEST_REQUIRE_BUN"), "true", StringComparison.OrdinalIgnoreCase), "bun is required but not on the path");
        Assert.Skip("bun is not on the path");
        return "";
    }

    private static void NeedNamespace()
    {
        if (NetworkIsolator.IsAvailable) return;
        Assert.False(string.Equals(Environment.GetEnvironmentVariable("DBDATAKIT_TEST_REQUIRE_NETNS"), "true", StringComparison.OrdinalIgnoreCase), "a network namespace is required but " + NetworkIsolator.WhyNot);
        Assert.Skip(NetworkIsolator.WhyNot);
    }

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
    private Task<Served> ServeAsync(int timeoutCeiling = 600)
    {
        var path = Path.Combine(root, "launcher.sock");
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen();
        var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        var settings = new SandboxLauncherSettings(Launcher, new Dictionary<string, string> { ["dotnet"] = Image }) { ServedAccounts = new HashSet<long> { OwnUid() }, MaxTimeoutSeconds = timeoutCeiling };
        return Task.FromResult(new Served(path, stop, new SandboxLauncher(settings, engine.Docker).ServeAsync(listener, stop.Token), listener));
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
