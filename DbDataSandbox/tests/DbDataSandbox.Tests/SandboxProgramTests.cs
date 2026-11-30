using DbDataKit.Sandbox;

namespace DbDataSandbox.Tests;

/// <summary>
/// <c>dbdatakit-sandbox</c> on Linux with the Docker engine: <c>serve</c> answers a caller on its socket, <c>check</c> fails naming a runtime
/// that cannot run containers. The tests skip where no Docker engine answers, and fail there with <c>DBDATAKIT_TEST_REQUIRE_DOCKER=true</c>.
/// </summary>
public sealed class SandboxProgramTests : IDisposable
{
    private const string ShellImage = "mcr.microsoft.com/dotnet/runtime-deps:10.0-alpine";
    private readonly string root = Directory.CreateTempSubdirectory("sandbox-program-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            TestContext.Current.TestOutputHelper?.WriteLine($"could not delete {root}: {e.Message}");
        }
    }

    [Fact]
    public async Task Serve_answers_a_caller_on_its_socket_and_removes_the_socket_when_it_stops()
    {
        await NeedDockerAsync();
        var settings = WriteSettings("runc");
        var socket = Path.Combine(root, "run", "sandbox.sock");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var output = new StringWriter();
        var error = new StringWriter();
        var serving = SandboxProgram.RunAsync(["serve", "--settings", settings], output, error, stop.Token);
        var until = DateTime.UtcNow.AddSeconds(60);
        while (!File.Exists(socket))
        {
            Assert.False(serving.IsCompleted, $"serve ended: {error}");
            Assert.True(DateTime.UtcNow < until, "the socket did not appear");
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        var result = await new SandboxClient(socket, Path.Combine(root, "data")).RunAsync(
            new SandboxRequest("program", "shell", ["echo", "hello"], null, null, 64, 1, 16, 30), TestContext.Current.CancellationToken);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("hello\n", result.Stdout);
        await stop.CancelAsync();
        Assert.Equal(0, await serving);
        Assert.False(File.Exists(socket));
        Assert.Contains($"The sandbox launcher answers on {socket}.", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Check_fails_naming_a_runtime_that_cannot_run_containers()
    {
        await NeedDockerAsync();
        var output = new StringWriter();
        var error = new StringWriter();

        var code = await SandboxProgram.RunAsync(["check", "--settings", WriteSettings("no-such-runtime")], output, error, TestContext.Current.CancellationToken);

        Assert.Equal(1, code);
        Assert.Contains("probe run on the container runtime 'no-such-runtime'", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_settings_file_with_a_setting_the_launcher_does_not_take_stops_it_naming_the_file()
    {
        var file = Path.Combine(root, "bad.yaml");
        File.WriteAllText(file, "runtimes:\n  shell: x\nnetwork: bridge\n");
        var error = new StringWriter();

        var code = await SandboxProgram.RunAsync(["serve", "--settings", file], new StringWriter(), error, TestContext.Current.CancellationToken);

        Assert.Equal(1, code);
        Assert.StartsWith($"{file}: `network` (line 3) is not a setting of the launcher", error.ToString(), StringComparison.Ordinal);
    }

    private string WriteSettings(string runtime)
    {
        var file = Path.Combine(root, "sandbox.yaml");
        File.WriteAllText(file, $"""
            root: {Path.Combine(root, "data")}
            socket: {Path.Combine(root, "run", "sandbox.sock")}
            runtime: {runtime}
            runtimes:
              shell: {ShellImage}
            serve: [{OwnUid()}]
            """);
        return file;
    }

    private static string OwnUid() =>
        File.ReadLines("/proc/self/status").First(l => l.StartsWith("Uid:", StringComparison.Ordinal)).Split('\t', StringSplitOptions.RemoveEmptyEntries)[1];

    private static async Task NeedDockerAsync()
    {
        string? missing = null;
        if (!OperatingSystem.IsLinux()) missing = "the launcher is for Linux";
        else
        {
            using var docker = new DockerApi(Environment.GetEnvironmentVariable("DBDATAKIT_TEST_CONTAINER_SOCKET") is { Length: > 0 } s ? s : DockerApi.DockerSocket);
            if (!await docker.PingAsync(TestContext.Current.CancellationToken)) missing = $"no Docker engine answers on {docker.SocketPath}";
        }
        if (missing is null) return;
        Assert.False(string.Equals(Environment.GetEnvironmentVariable("DBDATAKIT_TEST_REQUIRE_DOCKER"), "true", StringComparison.OrdinalIgnoreCase),
            "Docker is required but " + missing);
        Assert.Skip(missing);
    }
}
