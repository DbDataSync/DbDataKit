using System.IO.Pipelines;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using DbDataKit.Sandbox.Relay;
using DbDataKit.Secrets.Store;

namespace DbDataKit.Host.Tests;

/// <summary>
/// The endpoint of each container: the host starts a relay in the container and answers what it carries as that container's service. Here the
/// "containers" are relays run in the test's own process on sockets of their own, so the relay, its framing and the host API are tested end to end
/// without a container platform; the Docker test in DbDataHost.Tests runs the same path in real containers.
/// </summary>
public sealed class HostEndpointsTests : IDisposable
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    // a short folder of its own: a Unix socket's path is limited to about 100 bytes
    private readonly string root = Directory.CreateTempSubdirectory("he-").FullName;
    private readonly Dictionary<string, byte[]> keys = new() { ["runner"] = RandomNumberGenerator.GetBytes(32), ["gateway"] = RandomNumberGenerator.GetBytes(32) };

    public void Dispose() => Directory.Delete(root, recursive: true);

    private string Socket(string container) => Path.Combine(root, container + ".sock");

    private HostEndpoints Endpoints(InProcessRelays relays, TimeSpan? wait = null)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root, "relay")).FullName;
        File.WriteAllText(Path.Combine(folder, HostEndpoints.RelayProgram), "");
        return new HostEndpoints(folder, new HostApi(s => (byte[])keys[s].Clone()), relays, readyWait: wait);
    }

    [Fact]
    public async Task Each_container_is_given_its_own_key_through_its_endpoint_and_refused_another_s()
    {
        var relays = new InProcessRelays(Socket);
        await using var endpoints = Endpoints(relays);

        Assert.Null(await endpoints.EnsureAsync("runner", "c1", Cancel));
        Assert.Null(await endpoints.EnsureAsync("gateway", "c2", Cancel));

        Assert.Equal(["dotnet", "/host/relay/dbdatakit-relay.dll", "/tmp/dbdatakit-host/host.sock"], relays.Commands["c1"]);
        Assert.Equal(keys["runner"], HostApiProtocol.GetKey("unix:" + Socket("c1"), null, TimeSpan.FromSeconds(10)));
        Assert.Equal(keys["gateway"], HostApiProtocol.GetKey("unix:" + Socket("c2"), null, TimeSpan.FromSeconds(10)));
        var e = Assert.Throws<InvalidOperationException>(() => HostApiProtocol.GetKey("unix:" + Socket("c2"), "runner", TimeSpan.FromSeconds(10)));
        Assert.Contains("gives the gateway's key only, never the runner's", e.Message);

        // a second look finds the relay running and starts none
        Assert.True(endpoints.IsOpen("runner", "c1"));
        Assert.Null(await endpoints.EnsureAsync("runner", "c1", Cancel));
        Assert.Equal(2, relays.Started);
    }

    [Fact]
    public async Task A_relay_that_ends_is_started_again_and_a_new_container_gets_a_relay_of_its_own()
    {
        var relays = new InProcessRelays(Socket);
        await using var endpoints = Endpoints(relays);
        Assert.Null(await endpoints.EnsureAsync("runner", "c1", Cancel));

        // the container restarted: its relay process ended with it
        await relays.EndAsync("c1");
        await Until(() => !endpoints.IsOpen("runner", "c1"));
        Assert.Null(await endpoints.EnsureAsync("runner", "c1", Cancel));
        Assert.Equal(keys["runner"], HostApiProtocol.GetKey("unix:" + Socket("c1"), null, TimeSpan.FromSeconds(10)));

        // the container was replaced: the old relay is ended and the new container gets one
        Assert.Null(await endpoints.EnsureAsync("runner", "c3", Cancel));
        Assert.False(endpoints.IsOpen("runner", "c1"));
        Assert.True(endpoints.IsOpen("runner", "c3"));
        Assert.Equal(keys["runner"], HostApiProtocol.GetKey("unix:" + Socket("c3"), null, TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task A_relay_that_does_not_listen_is_reported_with_what_it_wrote()
    {
        var relays = new InProcessRelays(Socket) { Silent = "dotnet: not found" };
        await using var endpoints = Endpoints(relays, TimeSpan.FromMilliseconds(500));

        var problem = await endpoints.EnsureAsync("runner", "c1", Cancel);

        Assert.StartsWith("the relay in the runner's container did not listen within", problem);
        Assert.EndsWith("; the image needs dotnet to run it. The relay wrote: dotnet: not found", problem);
        Assert.False(endpoints.IsOpen("runner", "c1"));
    }

    [Fact]
    public void A_relay_folder_without_the_relay_program_is_named()
    {
        var endpoints = new HostEndpoints(root, new HostApi(_ => new byte[32]), new InProcessRelays(Socket));
        Assert.Contains($"The host's relay folder {root} has no dbdatakit-relay.dll", endpoints.Check());
    }

    [Fact]
    public void A_container_with_an_endpoint_gets_the_relay_folder_read_only_and_the_variable_that_names_it_and_nothing_else()
    {
        var spec = new ServiceContainerSpec("runner", "dbdatakit-runner", "sha256:1", "10103:10103", "/etc/dbdatakit/runner", "dbdatakit-runner", ["dbdatakit-runner"], [], "dbdatakit");

        var without = DockerServiceContainers.Body(spec);
        Assert.Equal(2, without["HostConfig"]!["Binds"]!.AsArray().Count);
        Assert.Empty(without["Env"]!.AsArray());

        var with = DockerServiceContainers.Body(spec with { RelayFolder = "/usr/lib/dbdatakit/relay" });
        Assert.Equal(["/etc/dbdatakit/runner:/data:rw", "dbdatakit-runner:/volume:rw", "/usr/lib/dbdatakit/relay:/host/relay:ro"],
            with["HostConfig"]!["Binds"]!.AsArray().Select(b => b!.GetValue<string>()));
        Assert.Equal(["DBDATAKIT_HOST_ENDPOINT=unix:/tmp/dbdatakit-host/host.sock"], with["Env"]!.AsArray().Select(b => b!.GetValue<string>()));
        Assert.NotEqual(spec.Fingerprint, (spec with { RelayFolder = "/usr/lib/dbdatakit/relay" }).Fingerprint);
    }

    private static async Task Until(Func<bool> condition)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, "waited 10 seconds");
            await Task.Delay(50, Cancel);
        }
    }

    /// <summary>
    /// Relays run in the test's process, one per "container", each listening on a socket of the test's in place of the container's
    /// <c>/tmp/dbdatakit-host/host.sock</c>; their standard streams are pipes. With <see cref="Silent"/> a relay never listens and writes that.
    /// </summary>
    private sealed class InProcessRelays(Func<string, string> socketOf) : IContainerProcesses
    {
        private readonly Dictionary<string, Process> running = [];

        public Dictionary<string, IReadOnlyList<string>> Commands { get; } = [];

        public int Started { get; private set; }

        public string? Silent { get; init; }

        public Task<IContainerProcess> StartAsync(string container, IReadOnlyList<string> command, CancellationToken cancel)
        {
            Commands[container] = command;
            Started++;
            var process = new Process(Silent);
            if (Silent is null)
                process.Running = Task.Run(async () =>
                {
                    await ContainerRelay.RunAsync(socketOf(container), null, process.RelayInput, process.RelayOutput, TextWriter.Null, CancellationToken.None);
                    await process.RelayOutput.DisposeAsync();
                });
            running[container] = process;
            return Task.FromResult<IContainerProcess>(process);
        }

        public async Task EndAsync(string container)
        {
            var process = running[container];
            await process.Input.DisposeAsync();
            await process.Running;
        }

        private sealed class Process : IContainerProcess
        {
            private readonly Pipe toRelay = new();
            private readonly Pipe fromRelay = new();

            public Process(string? errors)
            {
                Errors = errors ?? "";
                Input = toRelay.Writer.AsStream();
                Output = fromRelay.Reader.AsStream();
                RelayInput = toRelay.Reader.AsStream();
                RelayOutput = fromRelay.Writer.AsStream();
            }

            public Stream Input { get; }

            public Stream Output { get; }

            public Stream RelayInput { get; }

            public Stream RelayOutput { get; }

            public Task Running { get; set; } = Task.CompletedTask;

            public string Errors { get; }

            public async ValueTask DisposeAsync()
            {
                await Input.DisposeAsync();
                await RelayOutput.DisposeAsync();
                await Running;
            }
        }
    }
}
