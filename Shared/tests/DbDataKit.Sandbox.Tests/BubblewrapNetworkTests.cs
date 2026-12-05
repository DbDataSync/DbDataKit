using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace DbDataKit.Sandbox.Tests;

/// <summary>
/// Bubblewrap (<c>bwrap</c>) on Linux: a process started in a sandbox with a network namespace of its own cannot connect anywhere, neither to a
/// listener this machine can reach on the loopback nor to an outside address. The probe is bash's <c>/dev/tcp</c>, so the test needs no program of
/// its own inside the sandbox. The tests skip where Bubblewrap is missing or cannot make a namespace, and fail there with
/// <c>DBDATAKIT_TEST_REQUIRE_BWRAP=true</c> (the Linux CI job sets it).
/// </summary>
public sealed class BubblewrapNetworkTests
{
    private const string Bash = "/usr/bin/bash";

    // The system folders read-only, a fresh /proc, /dev and /tmp, every namespace new (the network one too), no capabilities, an empty environment.
    private static readonly string[] Sandbox =
    [
        "--ro-bind", "/usr", "/usr", "--symlink", "usr/bin", "/bin", "--symlink", "usr/lib", "/lib", "--symlink", "usr/lib64", "/lib64",
        "--proc", "/proc", "--dev", "/dev", "--tmpfs", "/tmp",
        "--unshare-all", "--die-with-parent", "--cap-drop", "ALL", "--clearenv", "--",
    ];

    [Fact]
    public async Task A_sandboxed_process_cannot_connect_to_a_listener_the_machine_reaches_on_the_loopback()
    {
        NeedBubblewrap();
        // kept listening for the whole test: the service the sandboxed process must not reach
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var connect = $"exec 3<>/dev/tcp/127.0.0.1/{port}";

        var outside = await RunAsync(Bash, "-c", connect);
        Assert.True(outside.ExitCode == 0, "outside the sandbox the listener answers: " + outside.Error);
        using (var accepted = await listener.AcceptTcpClientAsync(TestContext.Current.CancellationToken)) { }

        var inside = await RunAsync("bwrap", [.. Sandbox, Bash, "-c", connect]);
        Assert.NotEqual(0, inside.ExitCode);
        Assert.Contains("Connection refused", inside.Error, StringComparison.Ordinal);
        Assert.False(listener.Pending(), "the listener saw a connection from inside the sandbox");
    }

    [Fact]
    public async Task A_sandboxed_process_has_no_route_to_an_outside_address()
    {
        NeedBubblewrap();
        // a documentation address (RFC 5737): nothing is ever reached, and inside the sandbox the connect fails at once for want of a route
        var inside = await RunAsync("bwrap", [.. Sandbox, Bash, "-c", "exec 3<>/dev/tcp/192.0.2.1/443"]);
        Assert.NotEqual(0, inside.ExitCode);
        Assert.Contains("Network is unreachable", inside.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Starting_a_sandbox_costs_a_few_milliseconds_more_than_starting_the_process()
    {
        NeedBubblewrap();
        const int runs = 20;
        var plain = await TimeAsync(runs, "/usr/bin/true");
        var sandboxed = await TimeAsync(runs, "bwrap", [.. Sandbox, "/usr/bin/true"]);
        // reported, not asserted: the figure depends on the machine
        TestContext.Current.TestOutputHelper?.WriteLine($"start of /usr/bin/true, mean of {runs}: {plain.TotalMilliseconds / runs:F1} ms plain, {sandboxed.TotalMilliseconds / runs:F1} ms in Bubblewrap");
    }

    private static async Task<TimeSpan> TimeAsync(int runs, string program, params string[] arguments)
    {
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < runs; i++)
        {
            var result = await RunAsync(program, arguments);
            Assert.True(result.ExitCode == 0, $"{program} failed: {result.Error}");
        }
        return watch.Elapsed;
    }

    private static async Task<(int ExitCode, string Error)> RunAsync(string program, params string[] arguments)
    {
        var info = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var error = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        await process.WaitForExitAsync(timeout.Token);
        await output;
        return (process.ExitCode, await error);
    }

    private static void NeedBubblewrap()
    {
        var why = WhyNoBubblewrap();
        if (why is null) return;
        Assert.False(string.Equals(Environment.GetEnvironmentVariable("DBDATAKIT_TEST_REQUIRE_BWRAP"), "true", StringComparison.OrdinalIgnoreCase), "Bubblewrap is required but " + why);
        Assert.Skip(why);
    }

    // null when bwrap starts a sandbox with every namespace new on this machine; otherwise why not
    private static string? WhyNoBubblewrap()
    {
        if (!OperatingSystem.IsLinux()) return "Bubblewrap exists on Linux only";
        if (!File.Exists(Bash)) return $"{Bash} is not on this machine";
        try
        {
            var info = new ProcessStartInfo("bwrap") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
            foreach (var argument in Sandbox) info.ArgumentList.Add(argument);
            info.ArgumentList.Add("/usr/bin/true");
            using var probe = Process.Start(info)!;
            probe.StandardOutput.ReadToEnd();
            var error = probe.StandardError.ReadToEnd();
            if (!probe.WaitForExit(10_000)) { probe.Kill(entireProcessTree: true); return "bwrap did not finish its probe in 10 seconds"; }
            return probe.ExitCode == 0 ? null : "bwrap could not start a sandbox here (user namespaces off or restricted?): " + error.Trim();
        }
        catch (System.ComponentModel.Win32Exception e)
        {
            return "bwrap is not installed (" + e.Message + ")";
        }
    }
}
