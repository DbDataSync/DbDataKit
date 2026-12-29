using System.Net;
using System.Net.Sockets;
using DbDataKit.Cli;
using DbDataKit.Hosting.Startup;
using DbDataKit.Server;

namespace DbDataKit.Server.Tests;

/// <summary>
/// <c>server run</c> starts through the shared startup sequence: a start that fails leaves <c>startup-failure-dbdatakit-console.txt</c> in the logs folder
/// of the data folder (<see cref="SuiteServices.LogsRootFor"/>) and exits non-zero; a clean start leaves none.
/// </summary>
public sealed class ServerStartupTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("dbdk-start-").FullName;

    private string FailureFile => SuiteServices.Console.FailureFileIn(SuiteServices.LogsRootFor(SuiteServices.Console, _directory));

    public void Dispose()
    {
        TestFolders.Delete(_directory);
    }

    [Fact]
    public async Task A_port_another_listener_holds_fails_the_ports_step_and_the_failure_file_says_why()
    {
        using var held = Hold(out var port);
        var (output, error) = (new StringWriter(), new StringWriter());

        // no variable of the process reaches the command: only the state variables of the directory's test database
        var exit = await ConsoleCli.Router(TestConsole.Environment(_directory)).RunAsync(["server", "run", "--repo", _directory, "--listen", $"https://127.0.0.1:{port}"], new CliContext(output, error, TextReader.Null));

        Assert.NotEqual(0, exit);
        var text = File.ReadAllText(FailureFile);
        Assert.Contains("Startup of dbdatakit-console", text);
        Assert.Contains("failed at the ports step", text);
        Assert.Contains($"Port {port} cannot be bound", text);
        Assert.Contains($"Port: {port}", text);
        Assert.Contains("Excluded port ranges: ", text);
        Assert.Contains("Account: ", text);
        Assert.Contains($"Data folder: {_directory}", text);
        Assert.Contains("Exception chain:", text);
        // the message names the failure file by its path in the service's logs folder
        Assert.Contains(StartupFailureFile.Name(FailureFile, SuiteServices.LogsRootFor(SuiteServices.Console, _directory), SuiteServices.Console), error.ToString());
        Assert.DoesNotContain("The console is on", output.ToString());
        Assert.False(File.Exists(Path.Combine(_directory, "start-failure.txt")));
    }

    [Fact]
    public async Task A_folder_every_account_can_write_fails_the_folder_step_naming_the_switch_and_starts_with_a_warning_when_it_is_skipped()
    {
        LetEveryoneWrite(_directory);
        var error = new StringWriter();
        var exit = await ConsoleCli.Router(TestConsole.Environment(_directory)).RunAsync(["server", "run", "--repo", _directory, "--listen", "https://127.0.0.1:0"], new CliContext(TextWriter.Null, error, TextReader.Null));

        Assert.NotEqual(0, exit);
        var text = File.ReadAllText(FailureFile);
        Assert.Contains("failed at the folder step", text);
        Assert.Contains("--skip-folder-permissions-check or set startup.skip_folder_permissions_check: true in ", text);
        Assert.Contains("--skip-folder-permissions-check", error.ToString());

        // the same folder with the flag: the server starts, says so on standard error, and leaves no failure file
        var warning = await StartWarnedAndStop(["--skip-folder-permissions-check"]);
        Assert.Contains("Warning: dbdatakit-console skips the folder permissions check (--skip-folder-permissions-check)", warning);
        Assert.Contains("The check would refuse it: ", warning);

        // the setting in the settings file does the same, and the warning names the file
        var settingsFile = Path.Combine(_directory, "settings.yaml");
        File.WriteAllText(settingsFile, "startup:\n  skip_folder_permissions_check: true\n");
        Assert.Contains($"(startup.skip_folder_permissions_check: true in `settings.yaml` in the data folder of the console (`dbdatakit-console`) on `{DbDataKit.Hosting.Startup.ServicePaths.ThisMachine}`)", await StartWarnedAndStop([]));
    }

    /// <summary>Starts <c>server run</c> on the folder with <paramref name="extra"/>, waits until it serves, stops it and returns what it wrote on standard error.</summary>
    private async Task<string> StartWarnedAndStop(string[] extra)
    {
        var (written, warned) = (new StringWriter(), new StringWriter());
        var (output, errors) = (TextWriter.Synchronized(written), TextWriter.Synchronized(warned));
        using var stop = new CancellationTokenSource();
        var run = ConsoleCli.Router(TestConsole.Environment(_directory)).RunAsync(["server", "run", "--repo", _directory, "--listen", "https://127.0.0.1:0", .. extra], new CliContext(output, errors, TextReader.Null, stop.Token));
        await Until(() => Text(output, written).Contains("The console is on", StringComparison.Ordinal) || run.IsCompleted);
        Assert.False(run.IsCompleted, "the server stopped instead of serving " + (File.Exists(FailureFile) ? File.ReadAllText(FailureFile) : "") + Text(errors, warned));
        Assert.False(File.Exists(FailureFile));
        stop.Cancel();
        Assert.Equal(0, await run);
        return Text(errors, warned);
    }

    /// <summary>Lets every account of the machine write to <paramref name="folder"/>: mode 0777 on Linux and macOS, a write grant to Users on Windows.</summary>
    private static void LetEveryoneWrite(string folder)
    {
        if (OperatingSystem.IsWindows())
        {
            var info = new DirectoryInfo(folder);
            var security = info.GetAccessControl();
            security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinUsersSid, null),
                System.Security.AccessControl.FileSystemRights.Modify,
                System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit,
                System.Security.AccessControl.PropagationFlags.None, System.Security.AccessControl.AccessControlType.Allow));
            info.SetAccessControl(security);
        }
        else
        {
            File.SetUnixFileMode(folder, (UnixFileMode)0x1FF);
        }
    }

    [Fact]
    public async Task A_listen_setting_that_is_a_list_makes_the_server_listen_on_every_address_of_it()
    {
        // two ports named before the server starts, from TestPorts.Free; a start whose ports step found one taken in the meantime is tried again on new ones
        int first, second;
        StringWriter written;
        TextWriter output;
        CancellationTokenSource stop;
        Task<int> run;
        for (var attempt = 1; ; attempt++)
        {
            (first, second) = (TestPorts.Free(), TestPorts.Free());
            File.WriteAllText(Path.Combine(_directory, "settings.yaml"), $"listen: [https://127.0.0.1:{first}, https://127.0.0.1:{second}]\n");
            written = new StringWriter();
            var synchronized = output = TextWriter.Synchronized(written);
            var started = written;
            stop = new CancellationTokenSource();
            run = ConsoleCli.Router(TestConsole.Environment(_directory)).RunAsync(["server", "run", "--repo", _directory], new CliContext(output, TextWriter.Null, TextReader.Null, stop.Token));
            var running = run;
            await Until(() => Text(synchronized, started).Contains("The console is on", StringComparison.Ordinal) || running.IsCompleted);
            if (!run.IsCompleted || attempt == TestPorts.Attempts || !File.Exists(FailureFile) || !File.ReadAllText(FailureFile).Contains("ports step", StringComparison.Ordinal)) break;
            await run;
            stop.Dispose();
        }
        using var stopping = stop;
        Assert.False(run.IsCompleted, "the server stopped instead of serving " + (File.Exists(FailureFile) ? File.ReadAllText(FailureFile) : ""));
        foreach (var port in new[] { first, second })
        {
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port);
            Assert.True(client.Connected, $"nothing listens on {port}");
        }
        // a list is the same as one address: the first is the one the server reports
        Assert.Contains($"https://127.0.0.1:{first}", Text(output, written));
        stop.Cancel();
        Assert.Equal(0, await run);
    }

    [Fact]
    public async Task A_section_the_console_does_not_read_fails_the_folder_step_naming_the_file_the_line_and_the_section()
    {
        var settingsFile = Path.Combine(_directory, "settings.yaml");
        File.WriteAllText(settingsFile, "upgrade:\n  feed:\n    channel: stable\nsesion:\n  length_hours: 8\n");
        var error = new StringWriter();
        var exit = await ConsoleCli.Router(TestConsole.Environment(_directory)).RunAsync(["server", "run", "--repo", _directory, "--listen", "https://127.0.0.1:0"], new CliContext(TextWriter.Null, error, TextReader.Null));

        Assert.NotEqual(0, exit);
        var text = File.ReadAllText(FailureFile);
        Assert.Contains("failed at the folder step", text);
        Assert.Contains($"{settingsFile}, line 4: 'sesion' is not a section of the console's settings. Did you mean 'session'?", text);
        Assert.Contains("'sesion'", error.ToString());
    }

    [Fact]
    public void Every_section_a_reader_of_the_console_takes_is_accepted_and_one_from_an_earlier_release_is_refused()
    {
        var settingsFile = Path.Combine(_directory, "settings.yaml");
        File.WriteAllText(settingsFile, string.Concat(ConsoleSettingsFile.Sections.Select(section => $"{section}:\n")));
        ConsoleSettingsFile.RefuseUnknownSections(settingsFile);

        File.WriteAllText(settingsFile, "listen: https://localhost:7800\nrunner:\n  retention_days: 7\n");
        var refused = Assert.Throws<InvalidOperationException>(() => ConsoleSettingsFile.RefuseUnknownSections(settingsFile));
        Assert.Equal($"{settingsFile}, line 2: 'runner' is not a section of the console's settings. The sections are {string.Join(", ", ConsoleSettingsFile.Sections)}.", refused.Message);
    }

    [Fact]
    public async Task A_listen_flag_that_is_a_list_is_read_and_a_bad_address_in_it_is_refused()
    {
        var error = new StringWriter();
        var exit = await ConsoleCli.Router(TestConsole.Environment(_directory)).RunAsync(["server", "run", "--repo", _directory, "--listen", "https://127.0.0.1:0;7841"], new CliContext(TextWriter.Null, error, TextReader.Null));
        Assert.NotEqual(0, exit);
        Assert.Contains("--listen", error.ToString());
        Assert.Contains("'7841'", error.ToString());
    }

    [Fact]
    public async Task A_clean_start_leaves_no_failure_file()
    {
        var written = new StringWriter();
        var output = TextWriter.Synchronized(written);
        using var stop = new CancellationTokenSource();
        var run = ConsoleCli.Router(TestConsole.Environment(_directory)).RunAsync(["server", "run", "--repo", _directory, "--listen", "https://127.0.0.1:0"], new CliContext(output, TextWriter.Null, TextReader.Null, stop.Token));

        await Until(() => Text(output, written).Contains("The console is on", StringComparison.Ordinal) || run.IsCompleted);
        Assert.False(run.IsCompleted, "the server stopped instead of serving " + (File.Exists(FailureFile) ? File.ReadAllText(FailureFile) : ""));
        Assert.True(Directory.Exists(Path.Combine(SuiteServices.LogsRootFor(SuiteServices.Console, _directory), "dbdatakit-console")));
        Assert.False(File.Exists(FailureFile));
        Assert.False(File.Exists(Path.Combine(_directory, "start-failure.txt")));
        stop.Cancel();
        Assert.Equal(0, await run);
    }

    [Fact]
    public async Task With_no_port_configured_the_server_takes_a_free_port_of_its_sub_block_and_keeps_it_after_a_restart()
    {
        var block = SuiteServices.Console.Ports;
        Assert.SkipWhen(ListenPorts.Choose(block, IPAddress.Loopback, []) is null, "every port of the sub-block is taken on this machine");
        var pinned = await StartAndStop();
        Assert.True(block.Contains(pinned), $"the server listened on {pinned}");
        Assert.Contains($"listen: https://localhost:{pinned}", File.ReadAllText(Path.Combine(_directory, "settings.yaml")));
        Assert.Equal(pinned, await StartAndStop());
    }

    /// <summary>Starts <c>server run</c> with no <c>--listen</c>, waits until it serves, stops it and returns the port it said it serves on.</summary>
    private async Task<int> StartAndStop()
    {
        var written = new StringWriter();
        var output = TextWriter.Synchronized(written);
        using var stop = new CancellationTokenSource();
        var run = ConsoleCli.Router(TestConsole.Environment(_directory)).RunAsync(["server", "run", "--repo", _directory], new CliContext(output, TextWriter.Null, TextReader.Null, stop.Token));
        await Until(() => Text(output, written).Contains("The console is on", StringComparison.Ordinal) || run.IsCompleted);
        Assert.False(run.IsCompleted, "the server stopped instead of serving " + (File.Exists(FailureFile) ? File.ReadAllText(FailureFile) : ""));
        var match = System.Text.RegularExpressions.Regex.Match(Text(output, written), @"The console is on https://localhost:(\d+)/");
        Assert.True(match.Success, Text(output, written));
        stop.Cancel();
        Assert.Equal(0, await run);
        return int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static TcpListener Hold(out int port)
    {
        // the port is held until the test disposes the listener; ExclusiveAddressUse is set on Windows only: set to false on Linux it asks for SO_REUSEPORT, and the server could then share the port
        var listener = new TcpListener(IPAddress.Loopback, 0);
        if (OperatingSystem.IsWindows()) listener.ExclusiveAddressUse = true;
        listener.Start();
        port = ((IPEndPoint)listener.LocalEndpoint).Port;
        return listener;
    }

    /// <summary>What the server wrote so far: a synchronized writer locks on itself, so reading under that lock never meets a write.</summary>
    private static string Text(TextWriter synchronized, StringWriter written)
    {
        lock (synchronized) return written.ToString();
    }

    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(90);
        while (!condition() && DateTime.UtcNow < deadline) await Task.Delay(100);
    }
}
