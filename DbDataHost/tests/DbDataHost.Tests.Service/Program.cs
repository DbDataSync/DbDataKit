using DbDataKit.Secrets;
using DbDataKit.Secrets.Store;
using DbDataKit.Secrets.Windows;

// host-test-service serve: opens the secret store in /volume with the key protection a service chooses, stores the secret `probe` when it is not
//   there, reads it back and writes the result to /volume/probe.result (`ok <value>` or `error <why>`), then waits until it is stopped.
// host-test-service key [<service>]: asks the host's endpoint for a key (this container's own, or the one named) and prints `key <bytes>` or the
//   refusal (exit 1).
// host-test-service health: asks the host how the services are and prints a line for each, or the refusal (exit 1).
// host-test-service logs [<service>]: asks the host for the output of this container (or of the one named) and prints it, or the refusal (exit 1).
// host-test-service open <folder>: opens the secret store in <folder> and prints the secret `probe`, or why it cannot (exit 1).
// host-test-service run: asks the host for a sandboxed run, as the Runner does: shares its own program, writes input.txt into the run's folder,
//   listens on probe.sock there, runs `host-test-service probe` in the run and prints the run's result, its output and the out.txt it left.
// host-test-service probe: inside a run, prints what the run sees: its account, its variables, any Kerberos file, its input, whether it can
//   connect out, and the answer of the socket its caller listens on through the relay; writes out.txt.
// host-test-service pair: asks for two runs at once, both with a relay socket named probe.sock: run B (`hold <mark>`) leaves a file, a socket and a
//   process named after a random mark and holds on while run A (`look`, the mark in the variable MARK) prints what it finds of them; prints both runs' results.
// host-test-service share-link: shares a folder that holds a link and prints the host's refusal.
// host-test-service unshared: asks for a run that reads the share of `run` without sharing it first, and prints the host's refusal.
var purpose = "DbDataHostTest"u8.ToArray();
var name = SecretName.Parse("dbdatakit:test:probe:value");
switch (args)
{
    case ["serve"]:
        Console.WriteLine("host-test-service serves");
        string result;
        try
        {
            result = "ok " + await Probe.OpenAndReadAsync("/volume", purpose, name, write: true);
        }
        catch (Exception e)
        {
            result = $"error {e.GetType().Name}: {e.Message} {e.InnerException?.Message}";
        }
        await File.WriteAllTextAsync("/volume/probe.result", result);
        using (var stop = new CancellationTokenSource())
        {
            using var term = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM, c =>
            {
                c.Cancel = true;
                stop.Cancel();
            });
            try
            {
                await Task.Delay(Timeout.Infinite, stop.Token);
            }
            catch (OperationCanceledException)
            {
            }
        }
        return 0;
    case ["key", ..]:
        try
        {
            var endpoint = Environment.GetEnvironmentVariable(HostApiProtocol.VariableName) ?? throw new InvalidOperationException($"{HostApiProtocol.VariableName} is not set");
            var key = HostApiProtocol.GetKey(endpoint, args.Length > 1 ? args[1] : null, TimeSpan.FromSeconds(10));
            Console.WriteLine($"key {key.Length}");
            return 0;
        }
        catch (Exception e)
        {
            Console.WriteLine(e.Message);
            return 1;
        }
    case ["health"]:
        try
        {
            var endpoint = Environment.GetEnvironmentVariable(HostApiProtocol.VariableName) ?? throw new InvalidOperationException($"{HostApiProtocol.VariableName} is not set");
            foreach (var service in HostApiProtocol.GetHealth(endpoint, TimeSpan.FromSeconds(10)))
                Console.WriteLine($"{service.Service} {service.State ?? "none"} {service.Image}");
            return 0;
        }
        catch (Exception e)
        {
            Console.WriteLine(e.Message);
            return 1;
        }
    case ["logs", ..]:
        try
        {
            var endpoint = Environment.GetEnvironmentVariable(HostApiProtocol.VariableName) ?? throw new InvalidOperationException($"{HostApiProtocol.VariableName} is not set");
            Console.Write(HostApiProtocol.GetLogs(endpoint, 50, args.Length > 1 ? args[1] : null, TimeSpan.FromSeconds(10)));
            return 0;
        }
        catch (Exception e)
        {
            Console.WriteLine(e.Message);
            return 1;
        }
    case ["open", var folder]:
        try
        {
            Console.WriteLine("ok " + await Probe.OpenAndReadAsync(folder, purpose, name, write: false));
            return 0;
        }
        catch (Exception e)
        {
            Console.WriteLine($"error {e.GetType().Name}: {e.Message}");
            return 1;
        }
    case ["run"]:
        try
        {
            return await Sandboxed.RunAsync();
        }
        catch (Exception e)
        {
            Console.WriteLine($"error {e.GetType().Name}: {e.Message}");
            return 1;
        }
    case ["probe"]:
        return await Sandboxed.ProbeAsync();
    case ["pair"]:
        return await Apart.PairAsync();
    case ["hold", var held]:
        return await Apart.HoldAsync(held);
    case ["look"]:
        return await Apart.LookAsync();
    case ["share-link"]:
        return await Apart.ShareLinkAsync();
    case ["unshared"]:
        return await Apart.UnsharedAsync();
    default:
        Console.Error.WriteLine("usage: host-test-service serve | key [<service>] | health | logs [<service>] | open <folder> | run | probe | pair | share-link | unshared");
        return 2;
}

internal static class Probe
{
    public static async Task<string> OpenAndReadAsync(string folder, byte[] purpose, SecretName name, bool write)
    {
        var store = new EncryptedFileSecretStore(SecretKeys.StoreDirectory(folder), SecretKeys.Open(folder, new SecretKeyOptions(), KeyProtectors.ForService(purpose)));
        if (write && !await store.ExistsAsync(name)) await store.SetAsync(name, SecretValue.From("stored-" + DateTime.UtcNow.Ticks));
        using var value = await store.TryResolveAsync(SecretRef.Parse("secret:" + name)) ?? throw new InvalidOperationException("the secret is not in the store");
        return value.RevealString();
    }
}

internal static class Sandboxed
{
    internal const string Share = "test/host-test-service";

    public static async Task<int> RunAsync()
    {
        var endpoint = Environment.GetEnvironmentVariable(HostApiProtocol.VariableName) ?? throw new InvalidOperationException($"{HostApiProtocol.VariableName} is not set");
        var sandbox = new DbDataKit.Sandbox.HostSandboxClient(endpoint, "/tmp/runs");
        var limits = await sandbox.LimitsAsync(CancellationToken.None);
        Console.WriteLine($"limits: {limits.MemoryMb} MiB, {limits.TimeoutSeconds} s");
        await sandbox.ShareOnceAsync(Share, folder =>
        {
            foreach (var file in Directory.GetFiles(AppContext.BaseDirectory)) File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
        }, CancellationToken.None);
        var request = new DbDataKit.Sandbox.SandboxRequest("host-probe", "dotnet", ["dotnet", $"/input/{Share}/host-test-service.dll", "probe"], [Share],
            new Dictionary<string, string> { ["PROBE"] = "1" }, 256, 1, 64, 120) { Relay = "probe.sock" };
        await using var run = await sandbox.CreateRunAsync(request, CancellationToken.None);
        await File.WriteAllTextAsync(Path.Combine(run.Folder, "input.txt"), "hello from the caller");
        using var listener = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified);
        listener.Bind(new System.Net.Sockets.UnixDomainSocketEndPoint(Path.Combine(run.Folder, "probe.sock")));
        listener.Listen();
        var answering = Task.Run(async () =>
        {
            using var client = await listener.AcceptAsync();
            await using var stream = new System.Net.Sockets.NetworkStream(client);
            using var reader = new StreamReader(stream);
            var line = await reader.ReadLineAsync();
            await stream.WriteAsync(System.Text.Encoding.UTF8.GetBytes($"pong {line}\n"));
        });
        var result = await run.StartAsync(CancellationToken.None);
        Console.WriteLine($"exit: {result.ExitCode}{(result.Failure is null ? "" : " failure: " + result.Failure)}");
        Console.Write(result.Stdout);
        Console.Write(result.Stderr);
        var output = Path.Combine(run.Folder, "out.txt");
        Console.WriteLine("out: " + (File.Exists(output) ? await File.ReadAllTextAsync(output) : "none"));
        if (answering.IsCompleted) await answering;
        return result.ExitCode;
    }

    public static async Task<int> ProbeAsync()
    {
        Console.WriteLine("uid: " + File.ReadLines("/proc/self/status").First(l => l.StartsWith("Uid:", StringComparison.Ordinal)).Split('\t', StringSplitOptions.RemoveEmptyEntries)[1]);
        Console.WriteLine("variables: " + string.Join(",", Environment.GetEnvironmentVariables().Keys.Cast<string>().Order(StringComparer.Ordinal)));
        var kerberos = new List<string>();
        foreach (var folder in new[] { "/tmp", "/work", "/input", "/etc", "/var", "/volume", "/data", "/root", "/home" }.Where(Directory.Exists))
        {
            try
            {
                kerberos.AddRange(Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                    .Where(f => Path.GetFileName(f) is var n && (n.EndsWith(".keytab", StringComparison.Ordinal) || n.StartsWith("krb5cc", StringComparison.Ordinal))));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
        Console.WriteLine("kerberos files: " + (kerberos.Count == 0 ? "none" : string.Join(",", kerberos)));
        Console.WriteLine("mounts: " + string.Join(",", File.ReadLines("/proc/self/mounts").Select(l => l.Split(' ')[1]).Where(m => m.StartsWith("/work", StringComparison.Ordinal) || m.StartsWith("/input", StringComparison.Ordinal) || m.StartsWith("/data", StringComparison.Ordinal) || m.StartsWith("/volume", StringComparison.Ordinal)).Order(StringComparer.Ordinal)));
        Console.WriteLine("input: " + await File.ReadAllTextAsync("/work/input.txt"));
        try
        {
            using var tcp = new System.Net.Sockets.TcpClient();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await tcp.ConnectAsync("1.1.1.1", 80, timeout.Token);
            Console.WriteLine("network: connected");
        }
        catch (Exception e) when (e is System.Net.Sockets.SocketException or OperationCanceledException)
        {
            Console.WriteLine("network: failed");
        }
        using (var socket = new System.Net.Sockets.Socket(System.Net.Sockets.AddressFamily.Unix, System.Net.Sockets.SocketType.Stream, System.Net.Sockets.ProtocolType.Unspecified))
        {
            await socket.ConnectAsync(new System.Net.Sockets.UnixDomainSocketEndPoint("/tmp/dbdatakit-relay/probe.sock"));
            await using var stream = new System.Net.Sockets.NetworkStream(socket);
            await stream.WriteAsync("ping\n"u8.ToArray());
            using var reader = new StreamReader(stream);
            Console.WriteLine("caller: " + await reader.ReadLineAsync());
        }
        await File.WriteAllTextAsync("/work/out.txt", "made in the run");
        return 0;
    }
}
