using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Sandbox;

namespace DbDataKit.Host.Tests;

/// <summary>
/// The host's AppArmor profile on rootful Podman: every container the host starts gets <c>apparmor=dbdatakit-container</c> where Podman reports AppArmor
/// enabled, and no AppArmor option on Docker or on Podman without AppArmor. The platform is a socket that answers as Docker or Podman does.
/// </summary>
public sealed class HostAppArmorTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("dbdatakit-host-apparmor-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string Docker = """{"Version":"29.1.3","ApiVersion":"1.52","Components":[{"Name":"Engine","Version":"29.1.3"}]}""";
    private const string Podman = """{"Version":"5.7.0","ApiVersion":"1.41","Components":[{"Name":"Podman Engine","Version":"5.7.0"}]}""";

    private static string Info(bool appArmor) =>
        new JsonObject { ["host"] = new JsonObject { ["security"] = new JsonObject { ["apparmorEnabled"] = appArmor, ["selinuxEnabled"] = false } } }.ToJsonString();

    [Fact]
    public void The_profile_is_in_the_program_and_allows_a_signal_between_two_processes_of_a_container_under_either_label()
    {
        var profile = HostAppArmor.Profile;
        Assert.Contains("profile dbdatakit-container flags=(attach_disconnected,mediate_deleted) {", profile);
        Assert.Contains("signal (send,receive) peer=dbdatakit-container,", profile);
        Assert.Contains("signal (send,receive) peer=crun//&dbdatakit-container,", profile);
        // the rules of Podman's own profile stay
        Assert.Contains("deny mount,", profile);
        Assert.Contains("deny /sys/kernel/security/** rwklx,", profile);
        Assert.Equal("apparmor=" + HostAppArmor.ProfileName, HostAppArmor.SecurityOption);
        Assert.Equal("/etc/apparmor.d/dbdatakit-container", HostAppArmor.ProfilePath);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task On_podman_with_apparmor_a_service_container_runs_under_the_host_s_profile()
    {
        var (created, asked) = await CreateServiceOnAsync(Podman, Info(appArmor: true));

        Assert.Equal(["no-new-privileges", HostAppArmor.SecurityOption], Security(created));
        Assert.Contains(asked, request => request.StartsWith("GET /v5.0.0/libpod/info ", StringComparison.Ordinal));
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task On_podman_without_apparmor_and_on_docker_a_service_container_has_no_apparmor_option()
    {
        var (onPodman, _) = await CreateServiceOnAsync(Podman, Info(appArmor: false));
        Assert.Equal(["no-new-privileges"], Security(onPodman));

        var (onDocker, asked) = await CreateServiceOnAsync(Docker, null);
        Assert.Equal(["no-new-privileges"], Security(onDocker));
        // Docker is never asked Podman's own question
        Assert.DoesNotContain(asked, request => request.Contains("/libpod/", StringComparison.Ordinal));
    }

    [Fact]
    public void A_sandboxed_run_s_container_carries_the_option_the_host_found()
    {
        using var docker = new DockerApi(Path.Combine(root, "docker.sock"));
        using var plain = Runs(docker, null);
        using var confined = Runs(docker, HostAppArmor.SecurityOption);
        var labels = new Dictionary<string, string>();

        Assert.Equal(["no-new-privileges"], Security(plain.Body(["true"], labels, [], 256, 1, 64, firstProcessInput: false)));
        Assert.Equal(["no-new-privileges", HostAppArmor.SecurityOption], Security(confined.Body(["true"], labels, [], 256, 1, 64, firstProcessInput: false)));
    }

    private HostRuns Runs(DockerApi docker, string? appArmor) =>
        new("dbdatakit-test", "runtime:test", root, docker, new DockerContainerProcesses(docker.SocketPath), (_, _) => Task.FromException<Stream>(new InvalidOperationException("no caller")))
        {
            AppArmor = appArmor,
        };

    private static string[] Security(JsonObject body) => [.. ((JsonArray)body["HostConfig"]!["SecurityOpt"]!).Select(o => (string)o!)];

    // creates a service container on a platform that answers its version with the first body and Podman's info with the second, and returns the
    // body of the create and every request the platform was sent
    private async Task<(JsonObject Created, List<string> Asked)> CreateServiceOnAsync(string version, string? info)
    {
        var path = Path.Combine(root, "platform.sock");
        File.Delete(path);
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen();
        var asked = new List<string>();
        JsonObject? created = null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        var answering = Task.Run(async () =>
        {
            // the loop ends only at the accept the stop cancels, so it always ends with the cancellation the test waits for
            while (true)
            {
                using var connection = await listener.AcceptAsync(stop.Token);
                var (request, body) = await ReadAsync(connection);
                asked.Add(request);
                string answer;
                if (request.StartsWith("GET /v1.44/version ", StringComparison.Ordinal)) answer = version;
                else if (request.StartsWith("GET /v5.0.0/libpod/info ", StringComparison.Ordinal) && info is not null) answer = info;
                else if (request.StartsWith("POST /v1.44/containers/create", StringComparison.Ordinal))
                {
                    created = JsonNode.Parse(body)!.AsObject();
                    answer = """{"Id":"c1","Warnings":[]}""";
                }
                else answer = "";
                await AnswerAsync(connection, answer.Length > 0 ? 200 : 404, answer.Length > 0 ? answer : """{"message":"no such call"}""");
            }
        }, stop.Token);
        using (var docker = new DockerApi(path))
        {
            var spec = new ServiceContainerSpec("runner", "dbdatakit-runner", "sha256:1", "10103:10103", Path.Combine(root, "runner"), null, [], [], "dbdatakit");
            Assert.Equal("c1", await new DockerServiceContainers(docker).CreateAsync(spec, Cancel));
        }
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => answering);
        return (created!, asked);
    }

    private static async Task<(string Request, string Body)> ReadAsync(Socket connection)
    {
        var bytes = new List<byte>();
        var buffer = new byte[8192];
        int headerEnd;
        while ((headerEnd = IndexOfHeaderEnd(bytes)) < 0)
        {
            var n = await connection.ReceiveAsync(buffer, Cancel);
            if (n == 0) return (Encoding.ASCII.GetString([.. bytes]), "");
            bytes.AddRange(buffer.AsSpan(0, n).ToArray());
        }
        var head = Encoding.ASCII.GetString([.. bytes], 0, headerEnd);
        var length = head.Split("\r\n").Select(line => line.Split(':', 2)).Where(p => p.Length == 2 && p[0].Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
            .Select(p => int.Parse(p[1].Trim(), System.Globalization.CultureInfo.InvariantCulture)).FirstOrDefault();
        var chunked = head.Contains("Transfer-Encoding: chunked", StringComparison.OrdinalIgnoreCase);
        while (chunked ? !EndsChunked(bytes, headerEnd + 4) : bytes.Count < headerEnd + 4 + length)
        {
            var n = await connection.ReceiveAsync(buffer, Cancel);
            if (n == 0) break;
            bytes.AddRange(buffer.AsSpan(0, n).ToArray());
        }
        var rest = Encoding.UTF8.GetString([.. bytes], headerEnd + 4, bytes.Count - headerEnd - 4);
        return (head, chunked ? Unchunk(rest) : rest);
    }

    private static int IndexOfHeaderEnd(List<byte> bytes)
    {
        for (var i = 0; i + 3 < bytes.Count; i++)
            if (bytes[i] == '\r' && bytes[i + 1] == '\n' && bytes[i + 2] == '\r' && bytes[i + 3] == '\n') return i;
        return -1;
    }

    private static bool EndsChunked(List<byte> bytes, int start) =>
        bytes.Count - start >= 5 && Encoding.ASCII.GetString([.. bytes], bytes.Count - 5, 5) == "0\r\n\r\n";

    private static string Unchunk(string text)
    {
        var body = new StringBuilder();
        var at = 0;
        while (true)
        {
            var end = text.IndexOf("\r\n", at, StringComparison.Ordinal);
            var size = Convert.ToInt32(text[at..end], 16);
            if (size == 0) return body.ToString();
            body.Append(text, end + 2, size);
            at = end + 2 + size + 2;
        }
    }

    private static async Task AnswerAsync(Socket connection, int status, string body)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        await connection.SendAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status} {(status == 200 ? "OK" : "Not Found")}\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n"), Cancel);
        await connection.SendAsync(bytes, Cancel);
    }
}
