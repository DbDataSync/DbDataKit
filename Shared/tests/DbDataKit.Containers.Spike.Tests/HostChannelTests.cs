using System.Net.Http;
using System.Text.Json.Nodes;
using DbDataKit.Containers.Spike;
using DbDataKit.Sandbox.Relay;

namespace DbDataKit.Containers.Spike.Tests;

/// <summary>The host channel check's host side, with the container's relay standing in memory: no container, the same frames.</summary>
public class HostChannelTests
{
    // a relay channel the way a container's relay holds it (it accepts connections and opens them to the host), and the host's side of it
    private static (RelayChannel Container, RelayChannel Host) Relay(Func<CancellationToken, Task<Stream>>? hostConnect, Func<CancellationToken, Task<Stream>>? containerConnect = null)
    {
        var (containerEnd, hostEnd) = PipeEnd.Pair();
        var container = new RelayChannel(containerEnd, containerEnd, RelayEnd.Relay, containerConnect);
        var host = new RelayChannel(hostEnd, hostEnd, RelayEnd.Starter, hostConnect);
        _ = container.Start();
        _ = host.Start();
        return (container, host);
    }

    private static HttpClient Client(RelayChannel side) => new(new SocketsHttpHandler
    {
        ConnectCallback = async (_, cancel) =>
        {
            var (mine, theirs) = PipeEnd.Pair();
            await side.AddAsync(theirs, cancel);
            return mine;
        },
    }) { BaseAddress = new Uri("http://localhost"), Timeout = TimeSpan.FromSeconds(20) };

    [Fact]
    public async Task The_host_names_the_container_whose_relay_carried_the_call_whatever_it_claims()
    {
        var api = new HostApi();
        var (a, hostA) = Relay(_ => Task.FromResult(api.Accept("svc-a")));
        var (b, hostB) = Relay(_ => Task.FromResult(api.Accept("svc-b")));
        await using (a) await using (hostA) await using (b) await using (hostB)
        {
            await a.SendReadyAsync(CancellationToken.None);
            await hostA.Ready.WaitAsync(TimeSpan.FromSeconds(10));
            using var fromA = Client(a);
            using var request = new HttpRequestMessage(HttpMethod.Get, "/whoami");
            request.Headers.Add("X-Caller", "svc-b");
            using var response = await fromA.SendAsync(request);
            var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
            Assert.Equal("svc-a", body["caller"]!.GetValue<string>());
            Assert.Equal("svc-b", body["claimed"]!.GetValue<string>());
            using var fromB = Client(b);
            Assert.Contains("\"caller\":\"svc-b\"", await fromB.GetStringAsync("/whoami"), StringComparison.Ordinal);
            Assert.Equal(2, api.Calls);
        }
    }

    [Fact]
    public async Task Bytes_pass_from_the_host_through_a_relay()
    {
        var api = new HostApi();
        var (container, host) = Relay(_ => Task.FromResult(api.Accept("svc-a")));
        await using (container) await using (host)
        {
            using var client = Client(container);
            var bytes = await client.GetByteArrayAsync("/bytes?mb=8");
            Assert.Equal(8 << 20, bytes.Length);
        }
    }

    [Fact]
    public async Task A_connection_that_closes_leaves_the_relay_carrying_the_next()
    {
        var api = new HostApi();
        var (container, host) = Relay(_ => Task.FromResult(api.Accept("svc-a")));
        await using (container) await using (host)
        {
            for (var i = 0; i < 3; i++)
            {
                // a client per call, so each call's connection closes before the next opens
                using var client = Client(container);
                Assert.Equal(1 << 20, (await client.GetByteArrayAsync("/bytes?mb=1")).Length);
            }
            Assert.Null(host.Broken);
            Assert.Null(container.Broken);
            Assert.Equal(3, api.Calls);
        }
    }

    [Fact]
    public async Task A_run_s_connection_is_carried_by_the_host_into_the_runner_s_container()
    {
        // the Runner's server, inside its container, answers on what its inbound relay connects to
        var runnerCalls = 0;
        var runner = new HostApi();
        var (runnerRelay, inbound) = Relay(null, _ =>
        {
            Interlocked.Increment(ref runnerCalls);
            return Task.FromResult(runner.Accept("runner"));
        });
        // the run's relay, whose connections the host joins to a connection it opens through the Runner's inbound relay
        var (run, hostOfRun) = Relay(async cancel =>
        {
            var (here, there) = PipeEnd.Pair();
            await inbound.AddAsync(there, cancel);
            return here;
        });
        await using (runnerRelay) await using (inbound) await using (run) await using (hostOfRun)
        {
            using var client = Client(run);
            Assert.Contains("\"caller\":\"runner\"", await client.GetStringAsync("/whoami"), StringComparison.Ordinal);
            Assert.Equal(4 << 20, (await client.GetByteArrayAsync("/bytes?mb=4")).Length);
            Assert.Equal(1, runnerCalls);
        }
    }
}
