using System.Net;
using System.Net.Sockets;

namespace DbDataKit.Server.Servers.Tests;

/// <summary>
/// A program started on a port from <see cref="Programs.FreePort"/> that another program bound first ends at its ports step;
/// <see cref="RealProcess.StartOnFreePortsAsync"/> starts it again on new ports, and <see cref="RealProcess.StartUntilItEndsAsync"/> does the same for
/// a program the test expects to end.
/// </summary>
public sealed class RealProcessTests
{
    private static TcpListener Held(out int port)
    {
        // held on purpose for the whole test, as another program on the machine holds a port; ExclusiveAddressUse on Windows only (false on Linux asks
        // for SO_REUSEPORT, and the program could then share the port)
        port = Programs.FreePort();
        var held = new TcpListener(IPAddress.Loopback, port);
        if (OperatingSystem.IsWindows()) held.ExclusiveAddressUse = true;
        held.Start();
        return held;
    }

    [Fact]
    public async Task A_runner_whose_port_another_program_took_first_starts_again_on_a_new_port()
    {
        var directory = Directory.CreateTempSubdirectory("ddk-realprocess-").FullName;
        using var held = Held(out var taken);
        var given = new List<int>();
        RealProcess? runner = null;
        try
        {
            (runner, var url) = await RealProcess.StartOnFreePortsAsync(
                () =>
                {
                    var port = given.Count == 0 ? taken : Programs.FreePort();
                    given.Add(port);
                    return new Uri($"https://127.0.0.1:{port}");
                },
                url => RealProcess.Start(Programs.Runner, ["server", "run", "--repo", directory, "--listen", url.AbsoluteUri.TrimEnd('/')]),
                url => new Uri(url, "/health"),
                TimeSpan.FromSeconds(90));

            Assert.Equal(2, given.Count);
            Assert.Equal(given[1], url.Port);
            Assert.NotEqual(taken, url.Port);
        }
        finally
        {
            if (runner is not null) await runner.DisposeAsync();
            TestFolders.Delete(directory);
        }
    }

    [Fact]
    public async Task A_program_expected_to_end_that_ended_on_a_taken_port_is_started_again_and_its_own_end_is_returned()
    {
        var directory = Directory.CreateTempSubdirectory("ddk-realprocess-").FullName;
        using var held = Held(out var taken);
        var starts = 0;
        RealProcess? ended = null;
        try
        {
            // the second start has a port of its own and a listen setting the Runner refuses, so it ends at its start for a reason of its own
            (ended, var exit) = await RealProcess.StartUntilItEndsAsync(
                () => RealProcess.Start(Programs.Runner, ["server", "run", "--repo", directory, "--listen", starts++ == 0 ? $"https://127.0.0.1:{taken}" : "http://127.0.0.1:1"]),
                TimeSpan.FromSeconds(90));

            Assert.Equal(2, starts);
            Assert.NotEqual(0, exit);
            Assert.NotEqual(-1, exit);
            Assert.False(ended.LostAPort, ended.Output);
        }
        finally
        {
            if (ended is not null) await ended.DisposeAsync();
            TestFolders.Delete(directory);
        }
    }
}
