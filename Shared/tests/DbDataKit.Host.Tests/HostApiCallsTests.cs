using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Sandbox;
using DbDataKit.Secrets.Store;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Host.Tests;

/// <summary>
/// What each container may ask the host (the call matrix), and the versions of the host API: the host answers its own version and the one before it,
/// and a client of this release asks a host of the release before in that host's version.
/// </summary>
public sealed class HostApiCallsTests : IDisposable
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;
    private static readonly string[] Services = ["console", "gateway", "runner", "workspace"];

    // a short folder of its own: a Unix socket's path is limited to about 100 bytes
    private readonly string root = Directory.CreateTempSubdirectory("hac-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private static HostApi Api(IReadOnlyList<int>? versions = null) => new(_ => new byte[32])
    {
        Versions = versions ?? [HostApiProtocol.PreviousVersion, HostApiProtocol.Version],
        Statuses = _ => Task.FromResult<IReadOnlyList<ServiceStatus>>(
        [
            new ServiceStatus("console", "c1", ServiceContainerState.Running, "healthy", null) { Image = "console@sha256:1" },
            new ServiceStatus("gateway", null, null, null, "its host folder /etc/dbdatakit/gateway is open to other accounts") { Image = "gateway@sha256:2" },
            new ServiceStatus("runner", "c3", ServiceContainerState.Running, "unhealthy", null) { Image = "runner@sha256:3" },
            new ServiceStatus("workspace", "c4", ServiceContainerState.Exited, null, null) { Image = "workspace@sha256:4" },
        ]),
        Logs = (service, lines, _) => Task.FromResult<string?>($"{service}: {lines} lines\n"),
    };

    private static string? Error(JsonObject answer) => answer["error"]?.GetValue<string>();

    [Fact]
    public void Each_container_may_make_the_calls_of_the_matrix_and_no_other()
    {
        var api = Api();
        foreach (var service in Services)
        {
            Assert.NotNull(api.Answer(service, """{"api":2,"call":"key"}""")["key"]);
            Assert.True(api.Answer(service, """{"api":2,"call":"state"}""").ContainsKey("state"));
            Assert.NotNull(api.Answer(service, """{"api":2,"call":"health"}""")["services"]);
            Assert.Equal($"{service}: 100 lines\n", api.Answer(service, """{"api":2,"call":"logs"}""")["logs"]!.GetValue<string>());
            foreach (var call in new[] { "limits", "share", "run", "unshare" })
            {
                var answer = api.Answer(service, $"{{\"api\":2,\"call\":\"{call}\",\"request\":{{}}}}");
                if (service is "runner" or "workspace") Assert.NotNull(answer["unavailable"]);
                else Assert.Equal($"the {service}'s container may not ask for sandboxed runs; only the Runner's and the Workspace's may", Error(answer));
            }
            // only the console's container asks for an upgrade; this host runs none
            var upgrade = api.Answer(service, """{"api":2,"call":"upgrade"}""");
            if (service == "console") Assert.NotNull(upgrade["unavailable"]);
            else Assert.Equal($"the {service}'s container may not ask the host for an upgrade; only the console's may", Error(upgrade));
            // only the console's container gives the host a service's outbound list; this host keeps none
            var outbound = api.Answer(service, """{"api":2,"call":"outbound","service":"runner","entries":[]}""");
            if (service == "console") Assert.NotNull(outbound["unavailable"]);
            else Assert.Equal($"the {service}'s container may not give the host an outbound list; only the console's may, so no service widens what it reaches", Error(outbound));
            // only the console's container reads the vault's audit log; this host runs no vault node
            var audit = api.Answer(service, """{"api":2,"call":"vault-audit"}""");
            if (service == "console") Assert.NotNull(audit["unavailable"]);
            else Assert.Equal($"the {service}'s container may not read the vault's audit log; only the console's may", Error(audit));
            // only the console's container reaches the signer; this host runs none
            var signer = api.Answer(service, """{"api":2,"call":"signer"}""");
            if (service == "console") Assert.NotNull(signer["unavailable"]);
            else Assert.Equal($"the {service}'s container may not reach the signer; only the console's may", Error(signer));
            // a service asks for the part of the policy imported on the machine for a group of its own kind only; this host keeps none
            var other = service == "gateway" ? "runner" : "gateway";
            if (DbDataKit.Trust.SuiteKinds.ForProduct(service) is { } kind)
            {
                // a Workspace has no group, so its part is its kind alone
                var own = DbDataKit.Trust.SuiteKinds.Grouped(kind) ? $"{kind}/eu" : kind;
                Assert.NotNull(api.Answer(service, $$"""{"api":2,"call":"policy","part":"{{own}}"}""")["unavailable"]);
                Assert.Equal($"the {service}'s container asks for the part of {kind}, never {other}/eu", Error(api.Answer(service, $$"""{"api":2,"call":"policy","part":"{{other}}/eu"}""")));
            }
            else Assert.Equal("the console's container is sent no part of the policy; the console holds the whole of it", Error(api.Answer(service, """{"api":2,"call":"policy","part":"gateway/eu"}""")));
            // no call starts, stops or removes a container, its own or another's
            foreach (var call in new[] { "start", "stop", "restart", "exec", "remove" })
                Assert.Equal($"the host API has no call '{call}'", Error(api.Answer(service, $$"""{"api":2,"call":"{{call}}","service":"{{service}}"}""")));
        }
        Assert.Equal(["key", "state", "limits", "share", "run", "health", "logs", "config", "upgrade", "outbound", "signer", "vault-audit", "unshare", "policy"], HostApiCalls.All.Select(c => c.Name));
    }

    [Fact]
    public void A_service_is_given_the_part_of_the_policy_imported_for_its_group_and_nothing_when_none_was()
    {
        var api = Api();
        api.ImportedPolicy = part => part == "runner/eu" ? "{\"signed\":true}" : null;
        Assert.Equal("{\"signed\":true}", api.Answer("runner", """{"api":2,"call":"policy","part":"runner/eu"}""")["policy"]!.GetValue<string>());
        Assert.Null(api.Answer("runner", """{"api":2,"call":"policy","part":"runner/us"}""")["policy"]);
        Assert.Equal("the call policy names its part: its kind and group, such as runner/eu", Error(api.Answer("runner", """{"api":2,"call":"policy"}""")));
        Assert.Equal("the call policy names its part: its kind and group, such as runner/eu", Error(api.Answer("runner", """{"api":2,"call":"policy","part":"runner/eu/x"}""")));
        // the host's own part is never a service's
        Assert.Equal("the runner's container asks for the part of runner, never host", Error(api.Answer("runner", """{"api":2,"call":"policy","part":"host"}""")));
    }

    [Fact]
    public void The_signer_s_container_may_ask_for_its_own_key_and_nothing_else()
    {
        var api = Api();

        Assert.NotNull(api.Answer(HostSigner.Service, """{"api":2,"call":"key"}""")["key"]);
        Assert.Equal("the endpoint of the signer's container gives the signer's key only, never the console's",
            Error(api.Answer(HostSigner.Service, """{"api":2,"call":"key","service":"console"}""")));
        foreach (var call in HostApiCalls.All.Select(c => c.Name).Where(c => c != "key"))
            Assert.Equal($"the signer's container may ask the host for its key only, not for '{call}'",
                Error(api.Answer(HostSigner.Service, $$$"""{"api":2,"call":"{{{call}}}","request":{}}""")));
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task The_console_s_signer_call_carries_the_signer_s_protocol_both_ways_and_a_host_without_a_signer_says_so()
    {
        if (OperatingSystem.IsWindows()) return;
        // the signer's container, as a socket of the test's: it answers each line with the line reversed
        var signerPath = Path.Combine(root, "signer.sock");
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(signerPath));
        listener.Listen();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                Socket accepted;
                try { accepted = await listener.AcceptAsync(Cancel); }
                catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException) { return; }
                _ = Task.Run(async () =>
                {
                    await using var stream = new NetworkStream(accepted, ownsSocket: true);
                    using var reader = new StreamReader(stream);
                    await using var writer = new StreamWriter(stream) { AutoFlush = true, NewLine = "\n" };
                    try
                    {
                        while (await reader.ReadLineAsync(Cancel) is { } line) await writer.WriteLineAsync(new string([.. line.Reverse()]));
                    }
                    catch (Exception e) when (e is IOException or OperationCanceledException)
                    {
                        // the host closed the pipe
                    }
                }, CancellationToken.None);
            }
        }, CancellationToken.None);
        var api = Api();
        api.Signer = async ct =>
        {
            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(signerPath), ct);
            return new NetworkStream(socket, ownsSocket: true);
        };

        await using (var opened = await HostApiProtocol.OpenSignerAsync(Serve(api, "console", "console.sock"), Cancel))
        {
            Assert.NotNull(opened);
            using var reader = new StreamReader(opened, leaveOpen: true);
            await using var writer = new StreamWriter(opened, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
            await writer.WriteLineAsync("""{"call":"status"}""");
            Assert.Equal("""}"sutats":"llac"{""", await reader.ReadLineAsync(Cancel));
            await writer.WriteLineAsync("second");
            Assert.Equal("dnoces", await reader.ReadLineAsync(Cancel));
        }
        // the runner's container is refused, and a host that runs no signer (started by hand) leaves the console its own
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => HostApiProtocol.OpenSignerAsync(Serve(api, "runner", "runner.sock"), Cancel));
        Assert.Equal("The host service refused this container the signer: the runner's container may not reach the signer; only the console's may", refused.Message);
        Assert.Null(await HostApiProtocol.OpenSignerAsync(Serve(Api(), "console", "none.sock"), Cancel));
        // a host of a release before the signer's is not taken for one that runs none: it is upgraded first
        var older = await Assert.ThrowsAsync<InvalidOperationException>(() => HostApiProtocol.OpenSignerAsync(Serve(Api([HostApiProtocol.PreviousVersion]), "console", "older.sock"), Cancel));
        Assert.Contains("of a release before the signer's", older.Message);
        // a signer that does not answer is not a reason to make other keys: the console is told why
        api.Signer = _ => throw new IOException("the signer's relay is not served");
        var down = await Assert.ThrowsAsync<IOException>(() => HostApiProtocol.OpenSignerAsync(Serve(api, "console", "down.sock"), Cancel));
        Assert.Equal("The signer does not answer now: the signer's relay is not served", down.Message);
    }

    [Fact]
    public void The_gateway_s_container_is_refused_a_run_and_the_runner_s_output_and_key()
    {
        var api = Api();

        Assert.Equal("the gateway's container may not ask for sandboxed runs; only the Runner's and the Workspace's may",
            Error(api.Answer("gateway", """{"api":2,"call":"run","request":{}}""")));
        Assert.Equal("the endpoint of the gateway's container gives the gateway's own output only, never the runner's",
            Error(api.Answer("gateway", """{"api":2,"call":"logs","service":"runner"}""")));
        Assert.Equal("the endpoint of the gateway's container gives the gateway's key only, never the runner's",
            Error(api.Answer("gateway", """{"api":2,"call":"key","service":"runner"}""")));
        // the console manages the servers, and still reads no other container's output
        Assert.Equal("the endpoint of the console's container gives the console's own output only, never the runner's",
            Error(api.Answer("console", """{"api":2,"call":"logs","service":"runner"}""")));
        Assert.Equal("'lines' is from 1 to 1000, and the request names 5000", Error(api.Answer("gateway", """{"api":2,"call":"logs","lines":5000}""")));
    }

    [Fact]
    public void Health_tells_a_container_of_its_own_service_and_the_console_of_every_service()
    {
        var api = Api();

        var own = Assert.Single(api.Answer("runner", """{"api":2,"call":"health"}""")["services"]!.AsArray())!;
        Assert.Equal("runner", own["service"]!.GetValue<string>());
        Assert.Equal("runner@sha256:3", own["image"]!.GetValue<string>());
        Assert.Equal("running", own["state"]!.GetValue<string>());
        Assert.Equal("unhealthy", own["health"]!.GetValue<string>());

        var all = api.Answer("console", """{"api":2,"call":"health"}""")["services"]!.AsArray();
        Assert.Equal(Services, all.Select(s => s!["service"]!.GetValue<string>()));
        var refused = all.Single(s => s!["service"]!.GetValue<string>() == "gateway")!;
        Assert.Null(refused["state"]);
        Assert.Equal("its host folder /etc/dbdatakit/gateway is open to other accounts", refused["problem"]!.GetValue<string>());
    }

    [Fact]
    public void The_host_answers_its_own_version_and_the_one_before_and_names_both_when_it_refuses_another()
    {
        var api = Api();

        Assert.NotNull(api.Answer("gateway", """{"api":1,"call":"key"}""")["key"]);
        Assert.NotNull(api.Answer("gateway", """{"api":2,"call":"key"}""")["key"]);
        var newer = api.Answer("gateway", """{"api":3,"call":"key"}""");
        Assert.Equal("this host speaks versions 1 and 2 of the host API, and the request names 3", Error(newer));
        Assert.Equal([1, 2], newer["versions"]!.AsArray().Select(v => v!.GetValue<int>()));
        Assert.Equal("this host speaks versions 1 and 2 of the host API, and the request names none", Error(api.Answer("gateway", """{"call":"key"}""")));
        // a call of version 2 asked in version 1 names the version that has it
        Assert.Equal("the call 'logs' is of version 2 of the host API, and the request names 1", Error(api.Answer("gateway", """{"api":1,"call":"logs"}""")));
    }

    [Fact]
    public void A_host_of_the_previous_version_answers_as_that_host_did()
    {
        var previous = Api([HostApiProtocol.PreviousVersion]);

        var refused = previous.Answer("gateway", """{"api":2,"call":"key"}""");
        Assert.Equal("this host speaks version 1 of the host API, and the request names 2", Error(refused));
        Assert.Null(refused["versions"]);
        Assert.Equal("the host API has no call 'health'", Error(previous.Answer("gateway", """{"api":1,"call":"health"}""")));
        Assert.Equal(HostApiProtocol.PreviousVersion, HostApiProtocol.OlderVersion(refused, HostApiProtocol.Version));
        Assert.Equal(HostApiProtocol.PreviousVersion, HostApiProtocol.OlderVersion(new JsonObject { ["error"] = "x", ["versions"] = new JsonArray(1) }, HostApiProtocol.Version));
        // a refusal for any other reason is not a reason to ask again
        Assert.Null(HostApiProtocol.OlderVersion(previous.Answer("gateway", """{"api":1,"call":"key","service":"runner"}"""), HostApiProtocol.Version));
        Assert.Null(HostApiProtocol.OlderVersion(new JsonObject { ["error"] = "x", ["versions"] = new JsonArray(2, 3) }, HostApiProtocol.Version));
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_client_of_this_release_gets_its_key_state_and_runs_from_a_host_of_the_previous_version()
    {
        if (OperatingSystem.IsWindows()) return;
        var previous = new HostApi(_ => Enumerable.Repeat((byte)7, 32).ToArray())
        {
            Versions = [HostApiProtocol.PreviousVersion],
            State = new HostStateDatabase(EngineNames.Postgres, "Host=state;Database=dbdatakit"),
        };
        var endpoint = Serve(previous, "runner", "previous.sock");

        Assert.Equal(Enumerable.Repeat((byte)7, 32), HostApiProtocol.GetKey(endpoint, null, TimeSpan.FromSeconds(10)));
        Assert.Equal(new HostGivenState(EngineNames.Postgres, "Host=state;Database=dbdatakit"), HostApiProtocol.GetState(endpoint, TimeSpan.FromSeconds(10)));
        Assert.Equal(HostApiProtocol.PreviousVersion, HostApiProtocol.VersionFor(Path.Combine(root, "previous.sock")));
        // the sandboxed runs' calls, on an endpoint of their own: the client asks again in the previous version on the same connection, and the host
        // answers in its version (it serves no runs here, and says so)
        var sandbox = new HostSandboxClient(Serve(previous, "runner", "previous-runs.sock"), Path.Combine(root, "runs"));
        var unavailable = await Assert.ThrowsAsync<SandboxUnavailableException>(() => sandbox.LimitsAsync(Cancel));
        Assert.Equal("The host service serves no sandboxed runs here.", unavailable.Message);
        // a call that host does not have is refused in its words
        var e = Assert.Throws<InvalidOperationException>(() => HostApiProtocol.GetHealth(endpoint, TimeSpan.FromSeconds(10)));
        Assert.Equal("The host service refused this container the health of its services: the host API has no call 'health'", e.Message);
    }

    [Fact]
    public void A_client_asks_a_host_of_this_release_in_its_own_version()
    {
        if (OperatingSystem.IsWindows()) return;
        var endpoint = Serve(Api(), "runner", "current.sock");

        Assert.Equal("runner", Assert.Single(HostApiProtocol.GetHealth(endpoint, TimeSpan.FromSeconds(10))).Service);
        Assert.Equal("runner: 20 lines\n", HostApiProtocol.GetLogs(endpoint, 20, null, TimeSpan.FromSeconds(10)));
        Assert.Equal(HostApiProtocol.Version, HostApiProtocol.VersionFor(Path.Combine(root, "current.sock")));
        var e = Assert.Throws<InvalidOperationException>(() => HostApiProtocol.GetLogs(endpoint, 20, "gateway", TimeSpan.FromSeconds(10)));
        Assert.Contains("gives the runner's own output only, never the gateway's", e.Message);
    }

    [Fact]
    public void Output_longer_than_an_answer_line_keeps_its_end()
    {
        var api = new HostApi(_ => new byte[32]) { Logs = (_, _, _) => Task.FromResult<string?>(string.Concat(Enumerable.Range(0, 20000).Select(i => $"line {i} é\n"))) };

        var answer = api.Answer("runner", """{"api":2,"call":"logs","lines":1000}""");

        Assert.True(Encoding.UTF8.GetByteCount(answer.ToJsonString()) < HostApiProtocol.MaxLine);
        Assert.True(answer["truncated"]!.GetValue<bool>());
        Assert.EndsWith("line 19999 é\n", answer["logs"]!.GetValue<string>());
    }

    private string Serve(HostApi api, string service, string name) => HostApiSocket.Serve(api, service, Path.Combine(root, name), Cancel);
}
