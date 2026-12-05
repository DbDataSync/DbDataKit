[assembly: AssemblyFixture(typeof(DbDataKit.Apps.Bundling.Tests.FakeBundlerFixture))]

namespace DbDataKit.Apps.Bundling.Tests;

/// <summary>
/// A fake bundler, a shell script that prints its environment and then fails, written once for the whole assembly before any test runs.
/// <para>
/// It cannot be written by the test that runs it: tests of this assembly run in parallel and several start processes, and a process started
/// on another thread holds a copy of every open descriptor of the test process from its fork until its exec. If that copy is the write
/// descriptor of the script, executing the script in that window fails with ETXTBSY ("Text file busy"), which the bundler reports as
/// "could not be started". Writing to a temporary name and renaming does not help, because the copied descriptor refers to the same file.
/// An assembly fixture is made before the first test starts, when no other thread forks, so the script is closed before anything can copy
/// its descriptor.
/// </para>
/// </summary>
public sealed class FakeBundlerFixture : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "fake-bundler-" + Guid.NewGuid().ToString("N")[..8]);

    public FakeBundlerFixture()
    {
        if (OperatingSystem.IsWindows()) return;
        Directory.CreateDirectory(folder);
        PrintEnvironmentAndFail = Path.Combine(folder, "fake-bun");
        File.WriteAllText(PrintEnvironmentAndFail, "#!/bin/sh\nenv\nexit 1\n");
        File.SetUnixFileMode(PrintEnvironmentAndFail, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        // a server's state folder, which a build must not read, and a service on this machine, which a build must not reach
        StateFile = Path.Combine(folder, "state", "state.db");
        Directory.CreateDirectory(Path.GetDirectoryName(StateFile)!);
        File.WriteAllText(StateFile, StateText);
        // the service the bundler tries to reach, kept listening until the fixture is disposed
        Listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Any, 0);
        Listener.Start();
        var port = ((System.Net.IPEndPoint)Listener.LocalEndpoint).Port;
        // a bundler that reads the state file and connects to the service on the loopback and on the machine's own address, prints what
        // happened, and fails, so its lines come back as the diagnostics
        TryToEscape = Path.Combine(folder, "escaping-bun");
        File.WriteAllText(TryToEscape, $"""
            #!/bin/bash
            echo "state: $(cat {StateFile} 2>&1)"
            for host in 127.0.0.1 {HostAddress()}; do
              if (exec 3<>/dev/tcp/$host/{port}) 2>/tmp/connect; then echo "connected to $host"; else echo "connect to $host: $(cat /tmp/connect)"; fi
            done
            exit 1

            """.ReplaceLineEndings("\n"));
        File.SetUnixFileMode(TryToEscape, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
    }

    /// <summary>What the state file holds, which no build may print.</summary>
    public const string StateText = "the-server-state-sandbox9";

    /// <summary>A file in a folder that stands for a server's state folder; null on Windows.</summary>
    public string? StateFile { get; }

    /// <summary>A listener on every address of this machine that a build must not reach; null on Windows.</summary>
    public System.Net.Sockets.TcpListener? Listener { get; }

    /// <summary>A bundler that tries to read <see cref="StateFile"/> and connect to <see cref="Listener"/>, then fails; null on Windows.</summary>
    public string? TryToEscape { get; }

    // an address of this machine that is not the loopback, which a process with a network would reach
    private static string HostAddress() =>
        System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up && n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address)
            .FirstOrDefault(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(a))?.ToString() ?? "127.0.0.1";

    /// <summary>The script's path; null on Windows, where a shell script is not a program.</summary>
    public string? PrintEnvironmentAndFail { get; }

    public void Dispose()
    {
        Listener?.Dispose();
        try { if (Directory.Exists(folder)) Directory.Delete(folder, true); } catch (IOException) { }
    }
}
