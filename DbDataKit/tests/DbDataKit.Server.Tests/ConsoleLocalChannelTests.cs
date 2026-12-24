using DbDataKit.Cli;
using DbDataKit.Hosting.Startup;
using DbDataKit.State;

namespace DbDataKit.Server.Tests;

/// <summary>
/// The console's own commands on its local channel: with the console running, <c>user invite</c> and <c>secret set</c> are calls to it, and a
/// command with <c>--recovery</c> is refused; with the console stopped, the command says so and names <c>--recovery</c>.
/// Design: docs/host-service.md#a-services-own-commands
/// </summary>
public sealed class ConsoleLocalChannelTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("dbdk-channel-").FullName;

    private string FailureFile => SuiteServices.Console.FailureFileIn(SuiteServices.LogsRootFor(SuiteServices.Console, _directory));

    public void Dispose() => TestFolders.Delete(_directory);

    private async Task<(int Exit, string Out, string Err)> Run(string input, params string[] words)
    {
        var (output, error) = (new StringWriter(), new StringWriter());
        // the secret verbs find the console's folder as a host's container gives it, by its variable; the others take --repo
        Func<string, string?> environment = name => name == ConsoleSettings.DirectoryVariable ? _directory : TestConsole.Environment(_directory)(name);
        string[] all = words[0] == "secret" ? words : [.. words, "--repo", _directory];
        var exit = await ConsoleCli.Router(environment).RunAsync(all, new CliContext(output, error, new StringReader(input)));
        return (exit, output.ToString(), error.ToString());
    }

    [Fact]
    public async Task With_the_console_running_user_invite_and_secret_set_go_through_its_channel_and_recovery_is_refused()
    {
        var stopped = await Run("", "user", "invite", "--email", "early@example.com");
        Assert.Equal(1, stopped.Exit);
        Assert.Contains("The console is not running: nothing answered on its local channel", stopped.Err);
        Assert.Contains("--recovery", stopped.Err);

        for (var attempt = 1; ; attempt++)
        {
            var written = new StringWriter();
            var output = TextWriter.Synchronized(written);
            using var stop = new CancellationTokenSource();
            var run = ConsoleCli.Router(TestConsole.Environment(_directory)).RunAsync(["server", "run", "--repo", _directory, "--listen", $"https://127.0.0.1:{TestPorts.Free()}",
                "--peers-listen", $"https://127.0.0.1:{TestPorts.Free()}"], new CliContext(output, TextWriter.Null, TextReader.Null, stop.Token));
            var until = DateTime.UtcNow + TimeSpan.FromSeconds(90);
            while (!run.IsCompleted && DateTime.UtcNow < until && !Text().Contains("The console is on", StringComparison.Ordinal)) await Task.Delay(100);
            var failure = File.Exists(FailureFile) ? File.ReadAllText(FailureFile) : "";
            if (run.IsCompleted && attempt < TestPorts.Attempts && failure.Contains("failed at the ports step", StringComparison.Ordinal))
            {
                File.Delete(FailureFile);
                continue;
            }
            Assert.False(run.IsCompleted, "the console stopped instead of serving: " + Text() + failure);

            var invited = await Run("", "user", "invite", "--email", "Grace@Example.com", "--url", "https://console.example:8480/");
            Assert.True(invited.Exit == 0, invited.Err);
            var link = invited.Out.Split('\n').Select(l => l.Trim()).Single(l => l.StartsWith("https://console.example:8480/invite#", StringComparison.Ordinal));
            var found = new IdentityInviteStore(TestConsole.StateOf(_directory)).Find(link.Split('#')[1]);
            Assert.Equal("Grace@Example.com", found!.Email);

            var set = await Run("tls-password\n", "secret", "set", "dbdatakit:server:tls:password");
            Assert.True(set.Exit == 0, set.Err);
            Assert.Contains("stored dbdatakit:server:tls:password", set.Out);
            var listed = await Run("", "secret", "list");
            Assert.Contains("dbdatakit:server:tls:password", listed.Out + listed.Err);

            var recovery = await Run("", "user", "invite", "--email", "other@example.com", "--recovery");
            Assert.Equal(1, recovery.Exit);
            Assert.Contains("--recovery", recovery.Err);
            Assert.Null(new IdentityInviteStore(TestConsole.StateOf(_directory)).ListOutstanding().FirstOrDefault(i => i.Email == "other@example.com"));

            stop.Cancel();
            Assert.Equal(0, await run);
            return;

            string Text()
            {
                lock (output) return written.ToString();
            }
        }
    }
}
