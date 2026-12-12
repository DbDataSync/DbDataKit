using DbDataKit.Hosting.Startup;
using Microsoft.Extensions.Time.Testing;

namespace DbDataKit.Host.Tests;

/// <summary>
/// What the host does with its containers on any platform: what it adopts, replaces, removes and refuses at its start, and how it starts again a
/// container that stops. A fake platform stands in for Docker; <see cref="ServiceHostDockerTests"/> runs the same on Docker.
/// </summary>
public sealed class ServiceHostTests : IDisposable
{
    private const string Image = "sha256:1111111111111111111111111111111111111111111111111111111111111111";
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private readonly string root = Directory.CreateTempSubdirectory("service-host-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private HostSettings Settings(params SuiteService[] services) =>
        new("/var/run/docker.sock", root, [.. services.Select(s => new HostedService(s, Image, []))]) { Prefix = "test", WatchSeconds = 5, MaxRestartDelaySeconds = 40 };

    private FakeContainers Platform() => new() { User = TestAccount.User(root) };

    [Fact]
    public async Task At_its_start_the_host_adopts_a_running_container_of_the_same_settings_and_replaces_one_of_other_settings()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = Platform();
        var settings = Settings(SuiteServices.Console, SuiteServices.Runner);
        var first = await new ServiceHost(settings, platform).StartAsync(Cancel);
        Assert.All(first, s => Assert.Equal(ServiceContainerState.Running, s.State));
        Assert.Equal(2, platform.Created.Count);

        // a host that starts again with the same settings adopts both
        var again = await new ServiceHost(settings, platform).StartAsync(Cancel);
        Assert.Equal(first.Select(s => s.Container), again.Select(s => s.Container));
        Assert.Equal(2, platform.Created.Count);

        // a new image for the runner replaces its container only
        var newer = settings with { Services = [settings.Services[0], settings.Services[1] with { Image = Image.Replace('1', '2') }] };
        var replaced = await new ServiceHost(newer, platform).StartAsync(Cancel);
        Assert.Equal(first[0].Container, replaced[0].Container);
        Assert.NotEqual(first[1].Container, replaced[1].Container);
        Assert.Contains(first[1].Container!, platform.Removed);
    }

    [Fact]
    public async Task The_host_removes_the_containers_of_services_the_machine_no_longer_runs_and_leaves_others_alone()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = Platform();
        var started = await new ServiceHost(Settings(SuiteServices.Console, SuiteServices.Workspace), platform).StartAsync(Cancel);
        platform.Add(new ServiceContainer("someone-else", "test-gateway", new Dictionary<string, string>(), ServiceContainerState.Running, null, 0));

        var statuses = await new ServiceHost(Settings(SuiteServices.Console, SuiteServices.Gateway), platform).StartAsync(Cancel);

        Assert.Contains(started[1].Container!, platform.Removed);
        Assert.DoesNotContain("someone-else", platform.Removed);
        Assert.Equal($"a container named test-gateway is on fake and the host did not make it; remove it or rename it.", statuses[1].Problem);
        Assert.Null(statuses[1].Container);
    }

    [Fact]
    public async Task An_image_that_runs_as_root_is_not_started_and_the_others_are()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = Platform();
        platform.Users[Image.Replace('1', '3')] = "0:0";
        var settings = Settings(SuiteServices.Console, SuiteServices.Runner);
        settings = settings with { Services = [settings.Services[0], settings.Services[1] with { Image = Image.Replace('1', '3') }] };

        var statuses = await new ServiceHost(settings, platform).StartAsync(Cancel);

        Assert.Equal(ServiceContainerState.Running, statuses[0].State);
        Assert.Contains("runs as '0:0'; the host runs a service only as the numbered account other than root", statuses[1].Problem);
    }

    [Fact]
    public async Task A_container_that_stops_is_started_again_at_once_then_after_a_wait_that_doubles()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = Platform();
        var clock = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-12T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        var host = new ServiceHost(Settings(SuiteServices.Runner), platform, clock: clock);
        var id = (await host.StartAsync(Cancel))[0].Container!;
        Assert.Equal(1, platform.Starts[id]);

        platform.Stop(id);
        await host.CheckAsync(Cancel);
        Assert.Equal(2, platform.Starts[id]);

        // it stops again at once: the next start waits 5 seconds, then 10, then 20, then 40, the most
        var waits = new List<int>();
        for (var i = 0; i < 5; i++)
        {
            platform.Stop(id);
            var before = platform.Starts[id];
            var waited = 0;
            while (platform.Starts[id] == before)
            {
                clock.Advance(TimeSpan.FromSeconds(1));
                waited++;
                await host.CheckAsync(Cancel);
            }
            waits.Add(waited);
        }
        Assert.Equal([5, 10, 20, 40, 40], waits);

        // a container that has run for the longest wait counts as well again: its next stop is started at once
        clock.Advance(TimeSpan.FromSeconds(41));
        await host.CheckAsync(Cancel);
        platform.Stop(id);
        var count = platform.Starts[id];
        await host.CheckAsync(Cancel);
        Assert.Equal(count + 1, platform.Starts[id]);
    }

    [Fact]
    public async Task A_container_that_is_gone_is_made_again()
    {
        if (!OperatingSystem.IsLinux()) Assert.Skip("the host service runs on Linux");
        var platform = Platform();
        var host = new ServiceHost(Settings(SuiteServices.Runner), platform);
        var id = (await host.StartAsync(Cancel))[0].Container!;
        await platform.RemoveAsync(id, Cancel);

        await host.CheckAsync(Cancel);

        var status = Assert.Single(await host.StatusAsync(Cancel));
        Assert.NotEqual(id, status.Container);
        Assert.Equal(ServiceContainerState.Running, status.State);
    }

    /// <summary>A container platform in memory: it keeps what it was asked to make and lets a test stop a container.</summary>
    private sealed class FakeContainers : IServiceContainers
    {
        private readonly Dictionary<string, ServiceContainer> containers = [];
        private int next;

        public string User { get; init; } = "10103:10103";
        public Dictionary<string, string> Users { get; } = [];
        public List<ServiceContainerSpec> Created { get; } = [];
        public List<string> Removed { get; } = [];
        public Dictionary<string, int> Starts { get; } = [];

        public string Name => "fake";

        public void Add(ServiceContainer container) => containers[container.Id] = container;

        public void Stop(string id) => containers[id] = containers[id] with { State = ServiceContainerState.Exited, ExitCode = 1 };

        public Task<ServiceImage?> ImageAsync(string image, CancellationToken cancel) => Task.FromResult<ServiceImage?>(new ServiceImage(image, Users.GetValueOrDefault(image, User)));

        public Task PullAsync(string image, CancellationToken cancel) => Task.CompletedTask;

        public Task<IReadOnlyList<ServiceContainer>> ListAsync(string host, CancellationToken cancel) =>
            Task.FromResult<IReadOnlyList<ServiceContainer>>([.. containers.Values.Where(c => c.Host == host)]);

        public Task<ServiceContainer?> FindAsync(string name, CancellationToken cancel) =>
            Task.FromResult(containers.Values.FirstOrDefault(c => c.Name == name || c.Id == name));

        public Task<string> CreateAsync(ServiceContainerSpec spec, CancellationToken cancel)
        {
            var id = $"c{++next}";
            Created.Add(spec);
            containers[id] = new ServiceContainer(id, spec.Name, spec.Labels, ServiceContainerState.Created, null, 0);
            return Task.FromResult(id);
        }

        public Task StartAsync(string id, CancellationToken cancel)
        {
            containers[id] = containers[id] with { State = ServiceContainerState.Running };
            Starts[id] = Starts.GetValueOrDefault(id) + 1;
            return Task.CompletedTask;
        }

        public Task StopAsync(string id, int seconds, CancellationToken cancel)
        {
            Stop(id);
            return Task.CompletedTask;
        }

        public Task RemoveAsync(string id, CancellationToken cancel)
        {
            containers.Remove(id);
            Removed.Add(id);
            return Task.CompletedTask;
        }
    }
}
