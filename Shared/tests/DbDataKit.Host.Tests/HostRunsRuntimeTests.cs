using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Sandbox;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Host.Tests;

/// <summary>
/// The runtime of the host's sandboxed runs: gVisor's <c>runsc</c> where the container platform has it registered, otherwise <c>runc</c> with one
/// warning; and what a run's and a share's container gets under each. The platform is a socket that answers <c>GET /info</c> as Docker does.
/// </summary>
public sealed class HostRunsRuntimeTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("dbdatakit-host-runtime-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task Where_the_platform_has_runsc_the_runs_use_it_and_nothing_is_warned()
    {
        var log = new ListLogger();
        var runtime = await RuntimeOnAsync("""{"Runtimes":{"io.containerd.runc.v2":{"path":"runc"},"runc":{"path":"runc"},"runsc":{"path":"/opt/dbdatakit-sandbox/gvisor-20261116/runsc","runtimeArgs":["--platform=ptrace","--network=none","--host-uds=open"]}}}""", log);

        Assert.Equal(SandboxLauncherSettings.GvisorRuntime, runtime);
        Assert.DoesNotContain(log.Entries, e => e.Level >= LogLevel.Warning);
        Assert.Contains(log.Entries, e => e.Message.Contains("on gVisor", StringComparison.Ordinal));
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task Where_the_platform_has_no_runsc_the_runs_use_runc_and_the_host_warns_once_naming_how_to_install_gvisor()
    {
        var log = new ListLogger();
        var runtime = await RuntimeOnAsync("""{"Runtimes":{"io.containerd.runc.v2":{"path":"runc"},"runc":{"path":"runc"}}}""", log);

        Assert.Equal(SandboxLauncherSettings.RuncRuntime, runtime);
        var warning = Assert.Single(log.Entries, e => e.Level >= LogLevel.Warning);
        Assert.Contains("has no runtime runsc, so the host runs sandboxed runs on runc, without gVisor", warning.Message);
        Assert.Contains("install-gvisor.sh", warning.Message);
        Assert.Contains("docs/host-service.md, \"gVisor\"", warning.Message);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task In_the_keeper_s_vm_the_warning_says_to_give_the_keeper_gvisor_s_archive()
    {
        var log = new ListLogger();
        await RuntimeOnAsync("""{"Runtimes":{"runc":{"path":"runc"}}}""", log, keeperVm: true);

        var warning = Assert.Single(log.Entries, e => e.Level >= LogLevel.Warning);
        Assert.Contains("--gvisor on the next dbdatakit upgrade --release", warning.Message);
        Assert.DoesNotContain("install-gvisor.sh", warning.Message);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_platform_that_lists_no_runtimes_is_taken_as_runc()
    {
        var log = new ListLogger();
        Assert.Equal(SandboxLauncherSettings.RuncRuntime, await RuntimeOnAsync("""{"ServerVersion":"4.9.3"}""", log));
        Assert.Single(log.Entries, e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public void Under_runsc_a_run_s_container_runs_on_gvisor_and_its_process_limit_takes_gvisor_s_allowance_beside_the_run_s()
    {
        using var docker = new DockerApi(Path.Combine(root, "docker.sock"));
        using var runc = Runs(docker, SandboxLauncherSettings.RuncRuntime);
        using var runsc = Runs(docker, SandboxLauncherSettings.GvisorRuntime);
        var labels = new Dictionary<string, string>();

        var onRunc = runc.Body(["true"], labels, [], 256, 1, 64, firstProcessInput: false)["HostConfig"]!;
        var onRunsc = runsc.Body(["true"], labels, [], 256, 1, 64, firstProcessInput: false)["HostConfig"]!;

        Assert.Equal(("runc", 64), ((string)onRunc["Runtime"]!, (int)onRunc["PidsLimit"]!));
        var allowance = runsc.Limits.GvisorProcessAllowance;
        Assert.Equal(("runsc", 64 + allowance), ((string)onRunsc["Runtime"]!, (int)onRunsc["PidsLimit"]!));
        // runsc refuses a container with an SELinux label, which the platform gives every container where SELinux is enforced
        Assert.Equal(["no-new-privileges"], onRunc["SecurityOpt"]!.AsArray().Select(n => (string?)n));
        Assert.Equal(["no-new-privileges", "label=disable"], onRunsc["SecurityOpt"]!.AsArray().Select(n => (string?)n));
        // what a request may ask for: the ceiling less the allowance, as the launcher answers under runsc
        Assert.Equal(runc.Limits.MaxProcesses, (int)runc.LimitsAnswer()["limits"]!["processes"]!);
        Assert.Equal(runsc.Limits.MaxProcesses - allowance, (int)runsc.LimitsAnswer()["limits"]!["processes"]!);
        Assert.Null(SandboxRequestCheck.Check(Request(runsc.Limits.MaxProcesses - allowance), runsc.Limits, _ => null).Refusal);
        Assert.Contains("'processes'", SandboxRequestCheck.Check(Request(runsc.Limits.MaxProcesses - allowance + 1), runsc.Limits, _ => null).Refusal);
    }

    private static string Request(int processes) =>
        new JsonObject { ["run"] = "r", ["runtime"] = "dotnet", ["command"] = new JsonArray("true"), ["memoryMb"] = 64, ["cpus"] = 1, ["processes"] = processes, ["timeoutSeconds"] = 10 }.ToJsonString();

    private HostRuns Runs(DockerApi docker, string runtime) =>
        new("dbdatakit-test", "runtime:test", root, docker, new DockerContainerProcesses(docker.SocketPath), (_, _) => Task.FromException<Stream>(new InvalidOperationException("no caller")))
        {
            ContainerRuntime = runtime,
        };

    // asks a platform that answers GET /info with the body, as the host does at its start
    private async Task<string> RuntimeOnAsync(string info, ILogger log, bool keeperVm = false)
    {
        var path = Path.Combine(root, "docker.sock");
        using var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen();
        var answering = AnswerAsync(listener, info);
        using var docker = new DockerApi(path);
        var runtime = await HostRuns.ContainerRuntimeAsync(docker, log, keeperVm, Cancel);
        Assert.StartsWith("GET /v1.44/info ", await answering);
        File.Delete(path);
        return runtime;
    }

    private static async Task<string> AnswerAsync(Socket listener, string body)
    {
        using var connection = await listener.AcceptAsync(Cancel);
        await using var stream = new NetworkStream(connection, ownsSocket: false);
        var request = new StringBuilder();
        var buffer = new byte[4096];
        while (!request.ToString().Contains("\r\n\r\n", StringComparison.Ordinal))
        {
            var n = await stream.ReadAsync(buffer, Cancel);
            if (n == 0) break;
            request.Append(Encoding.ASCII.GetString(buffer, 0, n));
        }
        var bytes = Encoding.UTF8.GetBytes(body);
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n"), Cancel);
        await stream.WriteAsync(bytes, Cancel);
        return request.ToString();
    }

    private sealed class ListLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }
}
