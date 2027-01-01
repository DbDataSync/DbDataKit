using System.Security.Cryptography;
using System.Text.Json.Nodes;
using DbDataKit.Hosting.Startup;
using DbDataKit.Secrets.Store;

namespace DbDataKit.Host.Tests;

/// <summary>
/// The upgrades the console asks the host for through its endpoint: only the console's container may ask, the host fetches the release from its
/// releases address and checks it against its SHA256SUMS before it accepts, and it runs one piece of work at a time. The whole round on containers,
/// from the console's request to the rollback, is in <see cref="HostUpgradeDockerTests"/>.
/// </summary>
public sealed class HostUpgradesTests : IDisposable
{
    private const string Version = "2026.12.20.900";
    private const string Old = "ghcr.io/example/dbdatakit-runner@sha256:1111111111111111111111111111111111111111111111111111111111111111";
    private const string New = "ghcr.io/example/dbdatakit-runner@sha256:2222222222222222222222222222222222222222222222222222222222222222";
    private const string Runtime = "ghcr.io/example/dbdatakit-runtime@sha256:3333333333333333333333333333333333333333333333333333333333333333";

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    // a short folder of its own: a Unix socket's path is limited to about 100 bytes
    private readonly string root = Directory.CreateTempSubdirectory("hup-").FullName;

    private readonly TestSigstore sigstore = new();

    public void Dispose()
    {
        sigstore.Dispose();
        Directory.Delete(root, recursive: true);
    }

    private string Mirror => Path.Combine(root, "mirror");

    // the release's images.json, SHA256SUMS and attestation in the mirror's folder of the version, the sums listing the file's own hash unless another
    // is named; its state image is the one the settings name, so the state container stays where it is
    private void Publish(string version, string runner, string? named = null, string? listedHash = null)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Mirror, "dbdatakit", "v" + version)).FullName;
        var path = Path.Combine(folder, "images.json");
        var images = string.Join(",\n", SuiteServices.All.Select(s => HostedService.NameOf(s)).Select(n =>
            $"    \"{n}\": \"{(n == "runner" ? runner : $"ghcr.io/example/dbdatakit-{n}@sha256:{new string('4', 64)}")}\""));
        File.WriteAllText(path, $"{{\n  \"schema\": \"dbdatakit-release-images/3\",\n  \"version\": \"{named ?? version}\",\n  \"commit\": \"{TestSigstore.Commit}\",\n  \"images\": {{\n{images},\n    \"runtime\": \"{Runtime}\",\n    \"egress\": \"ghcr.io/example/dbdatakit-egress@sha256:{new string('7', 64)}\",\n    \"state\": \"postgres@sha256:{new string('8', 64)}\",\n    \"host\": \"ghcr.io/example/dbdatakit-host@sha256:{new string('9', 64)}\"\n  }}\n}}\n");
        var hash = listedHash ?? Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
        File.WriteAllText(Path.Combine(folder, "SHA256SUMS"), $"{hash}  images.json\n");
        var release = HostInstall.ReadImages(path);
        sigstore.SignInto(folder, [.. TestSigstore.Files(path, Path.Combine(folder, "SHA256SUMS")),
            .. TestSigstore.Images([.. release.Images.Values, release.Runtime, release.State, release.Egress, release.Host!])]);
    }

    // the host's settings with the Runner on the old image, the mirror as its releases, and the state section given
    private (HostSettings Settings, string Path) Settings(string state = "state:\n  engine: postgres\n  image: postgres@sha256:8888888888888888888888888888888888888888888888888888888888888888\n")
    {
        var path = Path.Combine(root, "host.yaml");
        File.WriteAllText(path, $"schema: host/1\nfolders: {root}\nreleases: {new Uri(Mirror + "/").AbsoluteUri}\nruntime: {Runtime}\nservices:\n  runner:\n    image: {Old}\n{state}");
        return (HostSettingsFile.Load(path), path);
    }

    private (HostApi Api, HostUpgrades Upgrades, Images Platform) Host(string? state = null)
    {
        var (settings, path) = state is null ? Settings() : Settings(state);
        var platform = new Images();
        var upgrades = new HostUpgrades(settings, path, platform) { Stopping = Cancel, Trust = sigstore.Trust };
        return (new HostApi(_ => new byte[32]) { Upgrades = upgrades, Stopping = Cancel }, upgrades, platform);
    }

    private static string? Error(JsonObject answer) => answer["error"]?.GetValue<string>();

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task The_console_s_container_asks_for_a_release_by_its_version_and_the_gateway_s_is_refused()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var (api, upgrades, platform) = Host();
        Publish(Version, New);
        // the images the release names are held under other digests: the host accepts, then refuses at its check of the images
        platform.Held[New] = new ServiceImage("sha256:" + new string('a', 64), "10103:10103") { RepoDigests = [Old] };
        platform.Held[Runtime] = new ServiceImage("sha256:" + new string('b', 64), "10103:10103") { RepoDigests = [Runtime] };
        var console = HostApiSocket.Serve(api, "console", Path.Combine(root, "console.sock"), Cancel);
        var gateway = HostApiSocket.Serve(api, "gateway", Path.Combine(root, "gateway.sock"), Cancel);

        var refused = Assert.Throws<InvalidOperationException>(() => HostApiProtocol.AskUpgrade(gateway, "release", Version, Wait));
        Assert.Contains("the gateway's container may not ask the host for an upgrade; only the console's may", refused.Message);
        Assert.Contains("the gateway's container may not ask the host for an upgrade", Assert.Throws<InvalidOperationException>(() => HostApiProtocol.GetUpgrade(gateway, Wait)).Message);

        var accepted = HostApiProtocol.AskUpgrade(console, "release", Version, Wait);
        Assert.Equal(Version, accepted["version"]!.GetValue<string>());
        var change = Assert.Single(accepted["changes"]!.AsArray())!;
        Assert.Equal(["runner", Old, New], new[] { "service", "from", "to" }.Select(k => change[k]!.GetValue<string>()));
        // the host keeps the release it fetched where only root reaches it
        Assert.True(File.Exists(Path.Combine(root, "releases", Version, "images.json")));

        await upgrades.Settled;
        Assert.False(upgrades.Waiting, "a release whose images do not match stopped nothing");
        var status = HostApiProtocol.GetUpgrade(console, Wait)!;
        Assert.True(status["allowed"]!.GetValue<bool>());
        Assert.Null(status["running"]);
        Assert.Contains("do not match what it names", status["last"]!["problem"]!.GetValue<string>());
        Assert.Empty(platform.Stopped);
        Assert.Contains(Old, File.ReadAllText(Path.Combine(root, "host.yaml")));
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_release_whose_SHA256SUMS_does_not_match_or_that_names_another_version_is_refused_at_once()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var (_, upgrades, _) = Host();
        Publish(Version, New, listedHash: new string('6', 64));
        Publish("2026.12.21.900", New, named: Version);

        var forged = await upgrades.AnswerAsync(new JsonObject { ["action"] = "release", ["version"] = Version }, Cancel);
        Assert.Contains($"and the release's SHA256SUMS lists {new string('6', 64)}: the file is not the release's", Error(forged));
        Assert.Contains("is the image list of release 2026.12.20.900, not of 2026.12.21.900",
            Error(await upgrades.AnswerAsync(new JsonObject { ["action"] = "release", ["version"] = "2026.12.21.900" }, Cancel)));
        Assert.Contains("the release has no such file", Error(await upgrades.AnswerAsync(new JsonObject { ["action"] = "release", ["version"] = "2026.12.22.900" }, Cancel)));
        // nothing of a refused release is kept, and no work started
        Assert.False(Directory.Exists(Path.Combine(root, "releases", Version)));
        Assert.Null(upgrades.Status()["last"]);
        Assert.Equal("an upgrade names the release's version, like 2026.12.20.900, and the request names '../x'",
            Error(await upgrades.AnswerAsync(new JsonObject { ["action"] = "release", ["version"] = "../x" }, Cancel)));
        Assert.Equal("the upgrade's action is release, rollback or finish, and the request names 'restart'",
            Error(await upgrades.AnswerAsync(new JsonObject { ["action"] = "restart" }, Cancel)));
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task On_an_external_state_server_or_with_no_state_database_the_console_s_request_is_refused_with_the_command_to_run()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        Publish(Version, New);
        var (_, external, _) = Host("state:\n  engine: postgres\n  connection: \"Host=db.example.com;Database=suite\"\n");

        var refused = await external.AnswerAsync(new JsonObject { ["action"] = "release", ["version"] = Version }, Cancel);
        Assert.Contains("on an external server", Error(refused));
        Assert.Contains("run `dbdatakit upgrade` there with --admin", Error(refused));
        Assert.False(external.Status()["allowed"]!.GetValue<bool>());
        Assert.Contains("external server", external.Status()["why"]!.GetValue<string>());

        var (_, none, _) = Host("");
        Assert.Contains("names no state database", Error(await none.AnswerAsync(new JsonObject { ["action"] = "rollback" }, Cancel)));
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_rollback_or_a_finish_needs_a_way_back_and_one_piece_of_work_runs_at_a_time()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var (_, upgrades, platform) = Host();
        Assert.Equal("the host keeps no way back of an upgrade", Error(await upgrades.AnswerAsync(new JsonObject { ["action"] = "rollback" }, Cancel)));
        Assert.Equal("the host keeps no way back of an upgrade", Error(await upgrades.AnswerAsync(new JsonObject { ["action"] = "finish" }, Cancel)));
        Assert.Null(upgrades.Status()["wayBack"]);

        // the check of the images waits on the platform: a second request is refused while the first runs
        Publish(Version, New);
        platform.Gate = new TaskCompletionSource();
        Assert.NotNull((await upgrades.AnswerAsync(new JsonObject { ["action"] = "release", ["version"] = Version }, Cancel))["accepted"]);
        Assert.Equal("release", upgrades.Status()["running"]!["action"]!.GetValue<string>());
        Assert.StartsWith($"the host runs the upgrade to release {Version} since ",
            Error(await upgrades.AnswerAsync(new JsonObject { ["action"] = "release", ["version"] = Version }, Cancel)));
        platform.Gate.SetResult();
        await upgrades.Settled;
        Assert.Null(upgrades.Status()["running"]);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_release_the_services_run_already_is_refused()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var (_, upgrades, _) = Host();
        Publish(Version, Old);

        Assert.Equal($"the services run the images of release {Version} already",
            Error(await upgrades.AnswerAsync(new JsonObject { ["action"] = "release", ["version"] = Version }, Cancel)));
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_release_whose_host_image_the_host_does_not_run_is_an_upgrade_of_the_host_even_with_the_services_on_its_images()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var (settings, path) = Settings();
        var platform = new Images { Own = new ServiceContainer("c1", "dbdatakit", new Dictionary<string, string>(), ServiceContainerState.Running, "healthy", 0) { ImageId = "sha256:before" } };
        var upgrades = new HostUpgrades(settings, path, platform)
        {
            Stopping = Cancel,
            Trust = sigstore.Trust,
            Self = "dbdatakit",
            Handover = (request, _) => Task.FromResult(new HostHandoverResult(false, "dbdatakit-next", request.Image, TimeSpan.Zero, "not run in this test")),
        };
        Publish(Version, Old);

        // the services run the release's images, and the host runs another host image: the upgrade moves the host
        Assert.NotNull((await upgrades.AnswerAsync(new JsonObject { ["action"] = "release", ["version"] = Version }, Cancel))["accepted"]);
        await upgrades.Settled;

        // once the host runs the release's host image, the release is the one the host runs
        platform.Held["ghcr.io/example/dbdatakit-host@sha256:" + new string('9', 64)] = new ServiceImage("sha256:before", "root");
        Assert.Equal($"the services run the images of release {Version} already",
            Error(await upgrades.AnswerAsync(new JsonObject { ["action"] = "release", ["version"] = Version }, Cancel)));
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_release_older_than_the_one_the_services_run_is_refused_naming_both()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        const string newer = "2026.12.21.0900";
        var (settings, path) = Settings();
        Publish(Version, Old);
        Publish(newer, New);
        // the host was upgraded to the newer release on the machine, from files outside its own releases folder, which it keeps
        var files = Path.Combine(Mirror, "dbdatakit", "v" + newer, "images.json");
        HostAttestedImages.Keep(files, HostRelease.Read(files, sigstore.Trust.For(settings)), settings);
        File.WriteAllText(path, File.ReadAllText(path).Replace(Old, New));
        settings = HostSettingsFile.Load(path);
        var upgrades = new HostUpgrades(settings, path, new Images()) { Stopping = Cancel, Trust = sigstore.Trust, Releases = HostAttestedImages.For(settings, sigstore.Trust) };

        var refused = Error(await upgrades.AnswerAsync(new JsonObject { ["action"] = "release", ["version"] = Version }, Cancel));

        Assert.StartsWith($"release {Version} is older than release {newer}, which the services run", refused);
        Assert.Equal(newer, upgrades.Status()["release"]!["version"]!.GetValue<string>());
        Assert.Null(upgrades.Status()["last"]);
        Assert.Contains(New, File.ReadAllText(path));
    }

    [Fact]
    public void The_releases_address_is_an_https_address_or_a_file_folder()
    {
        var path = Path.Combine(root, "host.yaml");
        File.WriteAllText(path, $"schema: host/1\nfolders: {root}\nreleases: http://mirror.example.com/releases\nservices:\n  runner:\n    image: {Old}\n");
        Assert.Contains("releases", Assert.Throws<HostSettingsException>(() => HostSettingsFile.Load(path)).Message);

        File.WriteAllText(path, $"schema: host/1\nfolders: {root}\nservices:\n  runner:\n    image: {Old}\n");
        Assert.Equal(HostReleaseSource.DefaultBase, HostSettingsFile.Load(path).Releases);
        Assert.Equal($"{HostReleaseSource.DefaultBase}/dbdatakit/v{Version}/SHA256SUMS", new HostReleaseSource(HostReleaseSource.DefaultBase, root).AddressOf(Version, "SHA256SUMS"));
        Assert.True(HostReleaseSource.IsVersion("2026.12.20.900-beta"));
        Assert.False(HostReleaseSource.IsVersion("2026/12"));
    }

    private sealed class Images : IServiceContainers
    {
        public Dictionary<string, ServiceImage> Held { get; } = [];
        public List<string> Stopped { get; } = [];

        /// <summary>When set, a look at an image waits for it.</summary>
        public TaskCompletionSource? Gate { get; set; }

        /// <summary>The host's own container, which the platform finds by its name.</summary>
        public ServiceContainer? Own { get; init; }

        public string Name => "fake";

        public async Task<ServiceImage?> ImageAsync(string image, CancellationToken cancel)
        {
            if (Gate is { } gate) await gate.Task.WaitAsync(cancel);
            return Held.GetValueOrDefault(image);
        }

        public Task PullAsync(string image, CancellationToken cancel) => Task.CompletedTask;

        public Task<IReadOnlyList<ServiceContainer>> ListAsync(string host, CancellationToken cancel) => Task.FromResult<IReadOnlyList<ServiceContainer>>([]);

        public Task<ServiceContainer?> FindAsync(string name, CancellationToken cancel) => Task.FromResult(Own is { } own && own.Name == name ? own : null);

        public Task<string> CreateAsync(ServiceContainerSpec spec, CancellationToken cancel) => throw new InvalidOperationException("not expected");

        public Task StartAsync(string id, CancellationToken cancel) => throw new InvalidOperationException("not expected");

        public Task StopAsync(string id, int seconds, CancellationToken cancel)
        {
            Stopped.Add(id);
            return Task.CompletedTask;
        }

        public Task RemoveAsync(string id, CancellationToken cancel) => throw new InvalidOperationException("not expected");

        public Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, IReadOnlyList<string> command, CancellationToken cancel) =>
            throw new InvalidOperationException("not expected");

        public Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, IReadOnlyList<string> command, ReadOnlyMemory<byte> input, CancellationToken cancel) =>
            throw new InvalidOperationException("not expected");

        public Task<string> CreateAsync(StateContainerSpec spec, CancellationToken cancel) => throw new InvalidOperationException("not expected");
    }
}
