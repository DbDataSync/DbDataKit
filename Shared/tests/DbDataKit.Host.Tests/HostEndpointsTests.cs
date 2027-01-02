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

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task Each_container_is_given_its_own_key_through_its_endpoint_and_refused_another_s()
    {
        var relays = new InProcessRelays(Socket);
        await using var endpoints = Endpoints(relays);

        Assert.Null(await endpoints.EnsureAsync("runner", "c1", Cancel));
        Assert.Null(await endpoints.EnsureAsync("gateway", "c2", Cancel));

        // the Runner's relay also takes the connections of its runs to the socket where they arrive; the Gateway's takes none
        Assert.Equal(["dotnet", "/host/relay/dbdatakit-relay.dll", "/tmp/dbdatakit-host/host.sock", "/tmp/dbdatakit-host/runs.sock"], relays.Commands["c1"]);
        Assert.Equal(["dotnet", "/host/relay/dbdatakit-relay.dll", "/tmp/dbdatakit-host/host.sock"], relays.Commands["c2"]);
        Assert.Equal(keys["runner"], HostApiProtocol.GetKey("unix:" + Socket("c1"), null, TimeSpan.FromSeconds(10)));
        Assert.Equal(keys["gateway"], HostApiProtocol.GetKey("unix:" + Socket("c2"), null, TimeSpan.FromSeconds(10)));
        var e = Assert.Throws<InvalidOperationException>(() => HostApiProtocol.GetKey("unix:" + Socket("c2"), "runner", TimeSpan.FromSeconds(10)));
        Assert.Contains("gives the gateway's key only, never the runner's", e.Message);

        // a second look finds the relay running and starts none
        Assert.True(endpoints.IsOpen("runner", "c1"));
        Assert.Null(await endpoints.EnsureAsync("runner", "c1", Cancel));
        Assert.Equal(2, relays.Started);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task The_host_opens_a_connection_into_the_runner_s_container_to_the_socket_of_its_runs_and_into_no_container_without_an_endpoint()
    {
        var relays = new InProcessRelays(Socket);
        await using var endpoints = Endpoints(relays);
        Assert.Null(await endpoints.EnsureAsync("runner", "c1", Cancel));
        using var runs = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
        runs.Bind(new System.Net.Sockets.UnixDomainSocketEndPoint(Socket("c1-runs")));
        runs.Listen();

        await using var opened = await endpoints.OpenAsync("runner", Cancel);
        await opened.WriteAsync("hello\n"u8.ToArray(), Cancel);
        using var accepted = await runs.AcceptAsync(Cancel);
        var buffer = new byte[6];
        var read = 0;
        while (read < 6) read += await accepted.ReceiveAsync(buffer.AsMemory(read), Cancel);
        Assert.Equal("hello\n", System.Text.Encoding.ASCII.GetString(buffer));

        await Assert.ThrowsAsync<IOException>(() => endpoints.OpenAsync("gateway", Cancel));
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_host_that_stops_while_a_connection_into_a_container_ends_stops_cleanly()
    {
        // the connection's end and the host's stop race: the channel must not write the connection's Close after the relay's input is closed
        for (var i = 0; i < 100; i++)
        {
            var relays = new InProcessRelays(Socket);
            var endpoints = Endpoints(relays);
            Assert.Null(await endpoints.EnsureAsync("runner", $"r{i}", Cancel));
            using var runs = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
            runs.Bind(new System.Net.Sockets.UnixDomainSocketEndPoint(Socket($"r{i}-runs")));
            runs.Listen();
            var opened = await endpoints.OpenAsync("runner", Cancel);
            await opened.WriteAsync("hello\n"u8.ToArray(), Cancel);
            using var accepted = await runs.AcceptAsync(Cancel);

            await Task.WhenAll(opened.DisposeAsync().AsTask(), endpoints.DisposeAsync().AsTask());
        }
    }

    [Fact]
    public void Only_the_runner_and_the_workspace_may_ask_for_runs_and_a_host_with_no_runs_answers_that_none_is_available()
    {
        var api = new HostApi(_ => new byte[32]);

        Assert.Equal("the gateway's container may not ask for sandboxed runs; only the Runner's and the Workspace's may",
            api.Answer("gateway", """{"api":1,"call":"run","request":{}}""")["error"]!.GetValue<string>());
        Assert.Equal("the console's container may not ask for sandboxed runs; only the Runner's and the Workspace's may",
            api.Answer("console", """{"api":1,"call":"limits"}""")["error"]!.GetValue<string>());
        foreach (var service in new[] { "runner", "workspace" })
            Assert.NotNull(api.Answer(service, """{"api":1,"call":"run","request":{}}""")["unavailable"]);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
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

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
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
    public void A_container_with_an_endpoint_gets_the_relay_folder_read_only_and_the_variables_that_name_it_and_the_machine_and_nothing_else()
    {
        var spec = new ServiceContainerSpec("runner", "dbdatakit-runner", "sha256:1", "10103:10103", "/etc/dbdatakit/runner", "dbdatakit-runner", ["dbdatakit-runner"], [], "dbdatakit") { Machine = "db-01" };

        var without = DockerServiceContainers.Body(spec);
        Assert.Equal(2, without["HostConfig"]!["Binds"]!.AsArray().Count);
        Assert.Equal(["DBDATAKIT_HOST_MACHINE=db-01"], without["Env"]!.AsArray().Select(b => b!.GetValue<string>()));

        var with = DockerServiceContainers.Body(spec with { RelayFolder = "/usr/lib/dbdatakit/relay" });
        Assert.Equal(["/etc/dbdatakit/runner:/data:rw,Z", "dbdatakit-runner:/volume:rw", "/usr/lib/dbdatakit/relay:/host/relay:ro,z"],
            with["HostConfig"]!["Binds"]!.AsArray().Select(b => b!.GetValue<string>()));
        Assert.Equal(["DBDATAKIT_HOST_MACHINE=db-01", "DBDATAKIT_HOST_ENDPOINT=unix:/tmp/dbdatakit-host/host.sock"], with["Env"]!.AsArray().Select(b => b!.GetValue<string>()));
        Assert.NotEqual(spec.Fingerprint, (spec with { RelayFolder = "/usr/lib/dbdatakit/relay" }).Fingerprint);
        // a container made on a machine of another name is replaced, so it is told the name the machine has now
        Assert.NotEqual(spec.Fingerprint, (spec with { Machine = "db-02" }).Fingerprint);
    }

    [Fact]
    public void A_container_with_a_backup_folder_gets_it_read_write_at_backup_and_the_variable_that_names_it()
    {
        var spec = new ServiceContainerSpec("runner", "dbdatakit-runner", "sha256:1", "10103:10103", "/etc/dbdatakit/runner", "dbdatakit-runner", ["dbdatakit-runner"], [], "dbdatakit") { Machine = "db-01" };

        var with = DockerServiceContainers.Body(spec with { BackupFolder = "/etc/dbdatakit/backups/runner" });

        Assert.Equal(["/etc/dbdatakit/runner:/data:rw,Z", "dbdatakit-runner:/volume:rw", "/etc/dbdatakit/backups/runner:/backup:rw,Z"],
            with["HostConfig"]!["Binds"]!.AsArray().Select(b => b!.GetValue<string>()));
        Assert.Equal(["DBDATAKIT_HOST_MACHINE=db-01", "DBDATAKIT_BACKUP=/backup"], with["Env"]!.AsArray().Select(b => b!.GetValue<string>()));
        // a container made before the backup folder existed is replaced, so it gets the mount
        Assert.NotEqual(spec.Fingerprint, (spec with { BackupFolder = "/etc/dbdatakit/backups/runner" }).Fingerprint);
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
                    await ContainerRelay.RunAsync(socketOf(container), command.Count == 4 ? socketOf(container + "-runs") : null, process.RelayInput, process.RelayOutput, TextWriter.Null, CancellationToken.None);
                    await process.RelayOutput.DisposeAsync();
                }, CancellationToken.None);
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

            // as a relay process ends: its input closes, the relay stops writing and closes its own output. Completing the output from here while
            // the relay still writes a connection's Close into it would fail that write with an error no real pipe gives (a closed pipe is an
            // IOException, which the relay takes as the end), so the output is completed here only for a relay that never ran.
            public async ValueTask DisposeAsync()
            {
                await Input.DisposeAsync();
                if (Running.IsCompleted) await RelayOutput.DisposeAsync();
                await Running;
            }
        }
    }
}
