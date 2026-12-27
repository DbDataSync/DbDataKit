using DbDataKit.Hosting.Startup;

namespace DbDataKit.Host.Tests;

/// <summary>
/// A command the host does not know is asked of the service its first word names, or else of the console: the host runs that service's program with
/// the words in the service's container, and what it answers is text the host cleans and prints, never something it runs.
/// </summary>
public sealed class ConsoleCommandsTests
{
    private const string Digest = "sha256:0a0e20d12b84b081fb737fddb92d8d205edce9ac2dc62796d2aab30f03804498";
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static HostSettings Settings(params SuiteService[] services) =>
        new("/var/run/docker.sock", "/etc/dbdatakit", [.. services.Select(s => new HostedService(s, Digest, []))]);

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_command_the_host_does_not_know_is_answered_by_the_console_s_program_in_its_container()
    {
        var platform = new Platform { Console = new ServiceContainer("c1", "dbdatakit-console", Labels("console"), ServiceContainerState.Running, "healthy", 0) };
        platform.Answer = (_, _) => (3, "user  ana  administrator\n\u001b]0;owned\u0007\u001b[2Jdone\r\n", "a ‮warning\n");

        var answer = await ConsoleCommands.AskAsync(Settings(SuiteServices.Console, SuiteServices.Runner), platform, ["user", "list", "--format", "json"], Cancel);

        Assert.Equal("c1", platform.Ran!.Value.Id);
        Assert.Equal(["dbdatakit-console", "user", "list", "--format", "json"], platform.Ran.Value.Command);
        // the exit code is the console's; the escape sequences lose their control characters, so the terminal's title and screen stay as they were
        Assert.Equal(3, answer.ExitCode);
        Assert.Equal("user  ana  administrator\n]0;owned[2Jdone\n", answer.Output);
        Assert.Equal("a warning\n", answer.Errors);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task What_was_piped_into_the_command_reaches_the_console_s_standard_input()
    {
        var platform = new Platform { Console = new ServiceContainer("c1", "dbdatakit-console", Labels("console"), ServiceContainerState.Running, null, 0) };

        await ConsoleCommands.AskAsync(Settings(SuiteServices.Console), platform, ["secret", "set", "dbdatakit:server:state:host"], Cancel, "s3cret\n"u8.ToArray());

        Assert.Equal("s3cret\n", platform.Input);
        Assert.Equal(["dbdatakit-console", "secret", "set", "dbdatakit:server:state:host"], platform.Ran!.Value.Command);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_command_that_names_a_service_is_answered_by_that_service_s_program_in_its_container()
    {
        var platform = new Platform { Console = new ServiceContainer("r1", "dbdatakit-runner", Labels("runner"), ServiceContainerState.Running, null, 0) };

        await ConsoleCommands.AskAsync(Settings(SuiteServices.Console, SuiteServices.Runner), platform, ["runner", "secret", "set", "dbdatakit:runner:x"], Cancel, "v\n"u8.ToArray());

        Assert.Equal("r1", platform.Ran!.Value.Id);
        Assert.Equal(["dbdatakit-runner", "secret", "set", "dbdatakit:runner:x"], platform.Ran.Value.Command);
        Assert.Equal("v\n", platform.Input);

        // a service of the suite this machine does not run is named, and nothing runs
        var absent = await Assert.ThrowsAsync<ConsoleCommandException>(() => ConsoleCommands.AskAsync(Settings(SuiteServices.Console, SuiteServices.Runner), platform, ["workspace", "secret", "list"], Cancel));
        Assert.Equal("This machine runs no workspace: its settings name console, runner.", absent.Message);
        platform.Console = platform.Console with { State = ServiceContainerState.Exited };
        var stopped = await Assert.ThrowsAsync<ConsoleCommandException>(() => ConsoleCommands.AskAsync(Settings(SuiteServices.Runner), platform, ["runner", "secret", "list"], Cancel));
        Assert.Equal("The runner's container dbdatakit-runner is not running to answer it; start the host service, or see `dbdatakit status`.", stopped.Message);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_machine_without_a_running_console_says_so_and_runs_nothing()
    {
        var platform = new Platform();
        var none = await Assert.ThrowsAsync<ConsoleCommandException>(() => ConsoleCommands.AskAsync(Settings(SuiteServices.Runner), platform, ["user", "list"], Cancel));
        Assert.Equal("'user' is not a command of the host service, and this machine runs no console to ask: its settings name runner.", none.Message);

        platform.Console = new ServiceContainer("c1", "dbdatakit-console", Labels("console"), ServiceContainerState.Exited, null, 1);
        var stopped = await Assert.ThrowsAsync<ConsoleCommandException>(() => ConsoleCommands.AskAsync(Settings(SuiteServices.Console), platform, ["user", "list"], Cancel));
        Assert.Contains("the console's container dbdatakit-console is not running to answer it", stopped.Message);

        // a container of that name the host did not make is not asked
        platform.Console = new ServiceContainer("c2", "dbdatakit-console", new Dictionary<string, string>(), ServiceContainerState.Running, null, 0);
        await Assert.ThrowsAsync<ConsoleCommandException>(() => ConsoleCommands.AskAsync(Settings(SuiteServices.Console), platform, ["user", "list"], Cancel));
        Assert.Null(platform.Ran);
    }

    [Fact]
    public void The_answer_is_cut_at_its_limit_and_an_exit_code_out_of_range_is_a_failure()
    {
        var answer = ConsoleCommands.Check(-1, new string('a', ConsoleCommands.MaxCharacters + 10), "");
        Assert.Equal(1, answer.ExitCode);
        Assert.EndsWith($"\n[the host printed the first {ConsoleCommands.MaxCharacters} characters of the console's answer]\n", answer.Output);
        Assert.Equal(1, ConsoleCommands.Check(256, "", "").ExitCode);
        Assert.Equal(255, ConsoleCommands.Check(255, "", "").ExitCode);
    }

    private static Dictionary<string, string> Labels(string service) => new()
    {
        [ServiceContainerSpec.HostLabel] = "dbdatakit",
        [ServiceContainerSpec.ServiceLabel] = service,
    };

    /// <summary>A platform with at most a console's container, which records the one command run in it.</summary>
    private sealed class Platform : IServiceContainers
    {
        public ServiceContainer? Console { get; set; }

        public Func<string, IReadOnlyList<string>, (int, string, string)> Answer { get; set; } = (_, _) => (0, "", "");

        public (string Id, IReadOnlyList<string> Command)? Ran { get; private set; }

        public string Name => "fake";

        public Task<ServiceContainer?> FindAsync(string name, CancellationToken cancel) =>
            Task.FromResult(Console is { } c && (c.Name == name || c.Id == name) ? c : null);

        public Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, IReadOnlyList<string> command, CancellationToken cancel)
        {
            Ran = (id, command);
            return Task.FromResult(Answer(id, command));
        }

        public Task<ServiceImage?> ImageAsync(string image, CancellationToken cancel) => throw new NotSupportedException();

        public Task PullAsync(string image, CancellationToken cancel) => throw new NotSupportedException();

        public Task<IReadOnlyList<ServiceContainer>> ListAsync(string host, CancellationToken cancel) => throw new NotSupportedException();

        public Task<string> CreateAsync(ServiceContainerSpec spec, CancellationToken cancel) => throw new NotSupportedException();

        public Task StartAsync(string id, CancellationToken cancel) => throw new NotSupportedException();

        public Task StopAsync(string id, int seconds, CancellationToken cancel) => throw new NotSupportedException();

        public Task RemoveAsync(string id, CancellationToken cancel) => throw new NotSupportedException();

        public string? Input { get; private set; }

        public Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, IReadOnlyList<string> command, ReadOnlyMemory<byte> input, CancellationToken cancel)
        {
            Input = System.Text.Encoding.UTF8.GetString(input.Span);
            return ExecAsync(id, command, cancel);
        }

        public Task<string> CreateAsync(StateContainerSpec spec, CancellationToken cancel) => throw new NotSupportedException();
    }
}
