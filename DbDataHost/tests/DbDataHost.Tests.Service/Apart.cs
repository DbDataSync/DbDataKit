using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using DbDataKit.Sandbox;
using DbDataKit.Secrets.Store;

/// <summary>Two runs of one service at once, kept apart; and the host's rules for shares, seen from a service.</summary>
internal static class Apart
{
    private const string Relay = "probe.sock";
    private const string InsideRelay = "/tmp/dbdatakit-relay/" + Relay;
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(90);

    private static HostSandboxClient Client() =>
        new(Environment.GetEnvironmentVariable(HostApiProtocol.VariableName) ?? throw new InvalidOperationException($"{HostApiProtocol.VariableName} is not set"), "/tmp/runs");

    private static Task ShareSelfAsync(HostSandboxClient sandbox) =>
        sandbox.ShareOnceAsync(Sandboxed.Share, folder =>
        {
            foreach (var file in Directory.GetFiles(AppContext.BaseDirectory)) File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
        }, CancellationToken.None);

    private static SandboxRequest Request(string name, string[] arguments, Dictionary<string, string>? variables = null) =>
        new(name, "dotnet", ["dotnet", $"/input/{Sandboxed.Share}/host-test-service.dll", .. arguments], [Sandboxed.Share], variables, 256, 1, 64, 120) { Relay = Relay };

    public static async Task<int> PairAsync()
    {
        var sandbox = Client();
        await ShareSelfAsync(sandbox);
        var mark = Guid.NewGuid().ToString("N");

        // run B holds its relay connection open until run A has looked
        await using var b = await sandbox.CreateRunAsync(Request("host-pair-b", ["hold", mark]), CancellationToken.None);
        var held = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var listenB = Listen(b.Folder, async (line, stream) =>
        {
            held.TrySetResult(line);
            await release.Task;
            await stream.WriteAsync("go\n"u8.ToArray());
        });
        var runB = b.StartAsync(CancellationToken.None);
        var first = await Task.WhenAny(held.Task, runB).WaitAsync(Wait);
        if (first == runB)
        {
            var early = await runB;
            Console.WriteLine($"b ended before it held: {early.ExitCode} {early.Failure} {early.Stdout} {early.Stderr}");
            return 1;
        }
        Console.WriteLine("b: " + await held.Task);

        // run A, at the same time, with a relay socket of the same name
        await using var a = await sandbox.CreateRunAsync(Request("host-pair-a", ["look"], new() { ["MARK"] = mark }), CancellationToken.None);
        using var listenA = Listen(a.Folder, async (line, stream) => await stream.WriteAsync(Encoding.UTF8.GetBytes($"run a's caller got {line}\n")));
        var resultA = await a.StartAsync(CancellationToken.None);
        release.TrySetResult();
        var resultB = await runB.WaitAsync(Wait);

        Console.WriteLine($"a exit: {resultA.ExitCode}{(resultA.Failure is null ? "" : " failure: " + resultA.Failure)}");
        Console.Write(resultA.Stdout);
        Console.Write(resultA.Stderr);
        Console.WriteLine($"b exit: {resultB.ExitCode}{(resultB.Failure is null ? "" : " failure: " + resultB.Failure)}");
        Console.Write(resultB.Stderr);
        Console.WriteLine("a's folder: " + string.Join(",", Directory.EnumerateFileSystemEntries(a.Folder).Select(Path.GetFileName).Order(StringComparer.Ordinal)));
        Console.WriteLine("b's folder: " + string.Join(",", Directory.EnumerateFileSystemEntries(b.Folder).Select(Path.GetFileName).Order(StringComparer.Ordinal)));
        return resultA.ExitCode == 0 && resultB.ExitCode == 0 ? 0 : 1;
    }

    // in run B: a file, a socket and a process named after the mark, then the relay connection held until the caller answers
    public static async Task<int> HoldAsync(string mark)
    {
        await File.WriteAllTextAsync($"/work/b-{mark}.txt", "run b's file");
        using var own = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        own.Bind(new UnixDomainSocketEndPoint($"/tmp/b-{mark}.sock"));
        own.Listen();
        using var relay = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await relay.ConnectAsync(new UnixDomainSocketEndPoint(InsideRelay));
        await using var stream = new NetworkStream(relay);
        await stream.WriteAsync(Encoding.UTF8.GetBytes($"held {mark}\n"));
        using var reader = new StreamReader(stream);
        var answer = await reader.ReadLineAsync();
        return answer == "go" ? 0 : 3;
    }

    // in run A: every path, socket and process it can find, and what its relay reaches; the mark comes as a variable, so no command line of run A
    // holds it
    public static async Task<int> LookAsync()
    {
        var mark = Environment.GetEnvironmentVariable("MARK") ?? throw new InvalidOperationException("MARK is not set");
        var prune = "\\( -path /proc -o -path /sys \\) -prune -o";
        var named = await ShellAsync($"find / {prune} -name '*{mark}*' -print 2>/dev/null");
        Console.WriteLine("named after b's mark: " + (named.Count == 0 ? "none" : string.Join(",", named)));
        // the runtime's own diagnostic sockets in /tmp belong to this run's processes
        var sockets = (await ShellAsync($"find / {prune} -type s -print 2>/dev/null")).Where(s => !s.StartsWith("/tmp/dotnet-diagnostic-", StringComparison.Ordinal));
        Console.WriteLine("sockets: " + string.Join(",", sockets.Order(StringComparer.Ordinal)));
        var unix = File.ReadLines("/proc/net/unix").Skip(1).Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(p => p.Length > 7).Select(p => p[7])
            .Where(s => !s.StartsWith("/tmp/dotnet-diagnostic-", StringComparison.Ordinal)).Distinct().Order(StringComparer.Ordinal);
        Console.WriteLine("unix sockets bound: " + string.Join(",", unix));
        var commands = Directory.EnumerateDirectories("/proc").Where(d => Path.GetFileName(d).All(char.IsAsciiDigit))
            .Select(d => { try { return File.ReadAllText(Path.Combine(d, "cmdline")).Replace('\0', ' '); } catch (IOException) { return ""; } }).ToList();
        Console.WriteLine($"processes naming b's mark: {commands.Count(c => c.Contains(mark, StringComparison.Ordinal))} of {commands.Count}");
        Console.WriteLine("mounts: " + string.Join(",", File.ReadLines("/proc/self/mounts").Select(l => l.Split(' ')[1])
            .Where(m => m.StartsWith("/work", StringComparison.Ordinal) || m.StartsWith("/input", StringComparison.Ordinal) || m.StartsWith("/host", StringComparison.Ordinal)
                || m.StartsWith("/volume", StringComparison.Ordinal) || m.StartsWith("/data", StringComparison.Ordinal) || m.StartsWith("/var/run", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)));
        Console.WriteLine("work: " + string.Join(",", Directory.EnumerateFileSystemEntries("/work").Select(Path.GetFileName).Order(StringComparer.Ordinal)));
        var shared = await ShellAsync($"stat -c '%a %n' /input/{Sandboxed.Share} /input/{Sandboxed.Share}/host-test-service.dll");
        Console.WriteLine("share modes: " + string.Join(",", shared));
        Console.WriteLine("share writable: " + (await ShellAsync($"touch /input/{Sandboxed.Share}/x 2>/dev/null && echo yes || echo no")).Single());
        using (var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(InsideRelay));
            await using var stream = new NetworkStream(socket);
            await stream.WriteAsync("ping from a\n"u8.ToArray());
            using var reader = new StreamReader(stream);
            Console.WriteLine("relay: " + await reader.ReadLineAsync());
        }
        await File.WriteAllTextAsync("/work/a.txt", "run a's file");
        return 0;
    }

    public static async Task<int> ShareLinkAsync()
    {
        try
        {
            await Client().ShareOnceAsync("test/linked", folder =>
            {
                File.WriteAllText(Path.Combine(folder, "job.txt"), "a file");
                File.CreateSymbolicLink(Path.Combine(folder, "passwd"), "/etc/passwd");
            }, CancellationToken.None);
            Console.WriteLine("shared");
            return 0;
        }
        catch (SandboxRefusedException e)
        {
            Console.WriteLine("refused: " + e.Message);
            return 1;
        }
    }

    public static async Task<int> UnsharedAsync()
    {
        try
        {
            await using var run = await Client().CreateRunAsync(Request("host-unshared", ["look"]), CancellationToken.None);
            Console.WriteLine("accepted " + run.Id);
            return 0;
        }
        catch (SandboxRefusedException e)
        {
            Console.WriteLine("refused: " + e.Message);
            return 1;
        }
    }

    // a listener on the relay's socket in a run's folder: each connection's first line goes to the handler with the connection
    private static Socket Listen(string folder, Func<string, NetworkStream, Task> handle)
    {
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(Path.Combine(folder, Relay)));
        listener.Listen();
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    var client = await listener.AcceptAsync();
                    _ = Task.Run(async () =>
                    {
                        using (client)
                        await using (var stream = new NetworkStream(client))
                        {
                            using var reader = new StreamReader(stream, leaveOpen: true);
                            var line = await reader.ReadLineAsync() ?? "";
                            await handle(line, stream);
                        }
                    });
                }
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException)
            {
                // the run ended and its listener with it
            }
        });
        return listener;
    }

    private static async Task<List<string>> ShellAsync(string command)
    {
        using var process = Process.Start(new ProcessStartInfo("sh", ["-c", command]) { RedirectStandardOutput = true, UseShellExecute = false })
            ?? throw new InvalidOperationException("sh did not start");
        var text = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        return text.Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
    }
}
