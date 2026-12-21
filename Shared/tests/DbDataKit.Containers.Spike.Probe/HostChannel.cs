using System.Buffers;
using System.Diagnostics;
using System.Formats.Tar;
using System.Globalization;
using System.IO.Pipelines;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Sandbox.Relay;

namespace DbDataKit.Containers.Spike;

// The host channel check (S25): the host process serves calls that start inside its containers through a relay process it starts in each
// container, carries a sandboxed run's frames to the Runner's container, and brokers the run's files. The same code runs on wslc, in the spike's
// Windows service (WslcHostContainers), and under Docker on Linux (spike-probe host-check, DockerHostContainers), so both platforms are checked
// with one transport. This file is compiled into both programs.

/// <summary>What the host does with containers for the host channel check: on wslc through its API, under Docker through its command line.</summary>
internal interface IHostContainers
{
    string Platform { get; }

    /// <summary>Makes a container network; returns the time it took.</summary>
    Task<long> CreateNetworkAsync(string name);

    /// <summary>Starts a service container from <paramref name="image"/> on one network under <paramref name="alias"/>, every capability dropped, running <c>spike-probe serve</c> on port 8080.</summary>
    Task StartServiceAsync(string name, string image, string network, string alias);

    /// <summary>Makes a volume, owned by <paramref name="uid"/> and <paramref name="gid"/> when they are given (root otherwise); returns the time it took.</summary>
    Task<long> CreateVolumeAsync(string name, int sizeMb, int? uid, int? gid);

    /// <summary>Starts a process in a running container, as the image's user, with its standard input and output as streams (a relay's).</summary>
    Task<IHostProcess> StartProcessAsync(string container, IReadOnlyList<string> command);

    /// <summary>Runs a command in a running container to its end: <paramref name="input"/> on its standard input, its output as bytes.</summary>
    Task<HostExec> ExecAsync(string container, IReadOnlyList<string> command, byte[]? input, TimeSpan timeout);

    /// <summary>Creates and starts a container with no network, every capability dropped and only <paramref name="volumes"/>; its first process is <paramref name="init"/>, whose standard input and output are the streams returned.</summary>
    Task<IHostProcess> StartContainerAsync(string name, string image, IReadOnlyList<HostVolume> volumes, IReadOnlyList<string> init);

    Task RemoveContainerAsync(string name);

    Task RemoveVolumeAsync(string name);

    Task RemoveNetworkAsync(string name);
}

/// <summary>A named volume mounted into a container.</summary>
internal sealed record HostVolume(string Name, string Path, bool ReadOnly);

/// <summary>A process the host started in a container: its standard input and output, what it wrote to its standard error, and its end.</summary>
internal interface IHostProcess : IAsyncDisposable
{
    Stream Input { get; }

    Stream Output { get; }

    string Errors { get; }

    /// <summary>Waits for the process to end; its exit code, or <see cref="int.MinValue"/> when it did not end in <paramref name="timeout"/>.</summary>
    Task<int> WaitAsync(TimeSpan timeout);

    void Kill();
}

/// <summary>Where the check writes what it found: a measurement, a requirement that fails the check when it does not hold, and raw output.</summary>
internal interface IHostReport
{
    IHostReport Measure(string name, object? value);

    void Require(bool holds, string what);

    void Raw(string heading, string text);

    /// <summary>The step the check starts now, so a check that hangs shows where.</summary>
    void Progress(string step);
}

/// <summary>The spike's images the check uses, and the run image's user.</summary>
internal sealed record HostChannelImages(string Base, string ServiceA, string ServiceB, string Run, int RunUid);

/// <summary>A command run to its end in a container: what it wrote, and how long it took.</summary>
internal sealed record HostExec(int ExitCode, byte[] Output, string Errors, long Milliseconds)
{
    public string Text => Encoding.UTF8.GetString(Output);

    /// <summary>The JSON the command printed, from its first brace, or null.</summary>
    public JsonNode? Json => Parse(Text);

    private static JsonNode? Parse(string text)
    {
        var start = text.IndexOf('{');
        if (start < 0) return null;
        try
        {
            return JsonNode.Parse(text[start..]);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    public override string ToString() => $"exit {ExitCode} in {Milliseconds} ms\n{(Output.Length > 8000 ? $"({Output.Length} bytes)" : Text)}\n{Errors}".Trim();

    /// <summary>Runs a process the host started with streams to its end: writes <paramref name="input"/> to its standard input and closes it, and reads its output to the end.</summary>
    public static async Task<HostExec> RunAsync(IHostProcess process, byte[]? input, TimeSpan timeout)
    {
        var watch = Stopwatch.StartNew();
        var reading = ReadAllAsync(process.Output);
        if (input is not null)
        {
            await process.Input.WriteAsync(input);
            await process.Input.FlushAsync();
        }
        await process.Input.DisposeAsync();
        var code = await process.WaitAsync(timeout);
        if (code == int.MinValue) process.Kill();
        var output = await Task.WhenAny(reading, Task.Delay(TimeSpan.FromSeconds(15))) == reading ? await reading : [];
        return new HostExec(code, output, process.Errors, watch.ElapsedMilliseconds);
    }

    public static async Task<byte[]> ReadAllAsync(Stream stream)
    {
        using var all = new MemoryStream();
        var buffer = new byte[64 * 1024];
        try
        {
            int n;
            while ((n = await stream.ReadAsync(buffer)) > 0) all.Write(buffer, 0, n);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or System.Runtime.InteropServices.COMException)
        {
            // the process ended with its stream; what was read is kept
        }
        return all.ToArray();
    }
}

/// <summary>
/// Two connected streams in memory: what one end writes, the other reads. Disposing one end ends the other's reads, and its writes fail with an
/// <see cref="IOException"/>; a read on an end that was disposed answers the end of the stream, as a closed socket does, never another error, since
/// a relay's channel ends every connection it carries when one of them fails with an error it does not expect.
/// </summary>
internal sealed class PipeEnd : Stream
{
    private readonly PipeReader reader;
    private readonly PipeWriter writer;
    private volatile bool disposed;

    private PipeEnd(PipeReader reader, PipeWriter writer)
    {
        this.reader = reader;
        this.writer = writer;
    }

    public static (Stream A, Stream B) Pair()
    {
        var one = new Pipe();
        var two = new Pipe();
        return (new PipeEnd(one.Reader, two.Writer), new PipeEnd(two.Reader, one.Writer));
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (disposed || buffer.Length == 0) return 0;
        try
        {
            var result = await reader.ReadAsync(cancellationToken);
            var data = result.Buffer;
            if (data.IsEmpty)
            {
                reader.AdvanceTo(data.End);
                return 0;
            }
            var n = (int)Math.Min(buffer.Length, data.Length);
            data.Slice(0, n).CopyTo(buffer.Span);
            reader.AdvanceTo(data.GetPosition(n));
            return n;
        }
        catch (InvalidOperationException) when (disposed)
        {
            // this end was disposed while the read waited
            return 0;
        }
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count).GetAwaiter().GetResult();

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var result = await writer.WriteAsync(buffer, cancellationToken);
        if (result.IsCompleted) throw new IOException("The other end of the connection was closed.");
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer, offset, count).GetAwaiter().GetResult();

    public override void Flush() { }

    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing && !disposed)
        {
            disposed = true;
            writer.Complete();
            reader.CancelPendingRead();
            reader.Complete();
        }
        base.Dispose(disposing);
    }
}

/// <summary>
/// The host's API as the spike stands it in: HTTP/1.1 on each connection a relay carried, answered by the host process itself. The caller is the
/// container whose relay carried the connection, never what the request says: <c>/whoami</c> answers that container's name and echoes the
/// <c>X-Caller</c> header a request sends to claim another; <c>/bytes?mb=N</c> sends N MiB.
/// </summary>
internal sealed class HostApi
{
    private int calls;

    /// <summary>The requests answered so far.</summary>
    public int Calls => calls;

    /// <summary>A connection from the container <paramref name="caller"/>: the end the relay's channel writes to and reads from.</summary>
    public Stream Accept(string caller)
    {
        var (client, server) = PipeEnd.Pair();
        _ = Task.Run(() => ServeAsync(server, caller));
        return client;
    }

    private async Task ServeAsync(Stream stream, string caller)
    {
        await using var _ = stream;
        var buffer = new byte[16 * 1024];
        var filled = 0;
        try
        {
            while (true)
            {
                int end;
                while ((end = buffer.AsSpan(0, filled).IndexOf("\r\n\r\n"u8)) < 0)
                {
                    if (filled == buffer.Length) return;
                    var n = await stream.ReadAsync(buffer.AsMemory(filled));
                    if (n == 0) return;
                    filled += n;
                }
                var head = Encoding.ASCII.GetString(buffer, 0, end).Split("\r\n");
                var rest = filled - (end + 4);
                Buffer.BlockCopy(buffer, end + 4, buffer, 0, rest);
                filled = rest;
                var target = head[0].Split(' ') is [_, var t, ..] ? t : "/";
                var path = target.Split('?')[0];
                var query = target.Contains('?') ? target[(target.IndexOf('?') + 1)..] : "";
                var claimed = head.Skip(1).Select(h => h.Split(':', 2)).Where(h => h.Length == 2 && h[0].Trim().Equals("X-Caller", StringComparison.OrdinalIgnoreCase))
                    .Select(h => h[1].Trim()).FirstOrDefault() ?? "";
                Interlocked.Increment(ref calls);
                switch (path)
                {
                    case "/whoami":
                        await WriteAsync(stream, "200 OK", "application/json",
                            Encoding.UTF8.GetBytes(new JsonObject { ["caller"] = caller, ["claimed"] = claimed }.ToJsonString()));
                        break;
                    case "/bytes":
                        {
                            var mb = query.StartsWith("mb=", StringComparison.Ordinal) && int.TryParse(query[3..], NumberStyles.None, CultureInfo.InvariantCulture, out var m) ? m : 1;
                            var length = (long)mb << 20;
                            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: {length}\r\n\r\n"));
                            var chunk = new byte[64 * 1024];
                            for (long sent = 0; sent < length; sent += chunk.Length) await stream.WriteAsync(chunk);
                            await stream.FlushAsync();
                            break;
                        }
                    default:
                        await WriteAsync(stream, "404 Not Found", "text/plain", Encoding.UTF8.GetBytes("the host API has no " + path));
                        break;
                }
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException)
        {
            // the relay closed the connection
        }
    }

    private static async Task WriteAsync(Stream stream, string status, string type, byte[] body)
    {
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\n\r\n"));
        await stream.WriteAsync(body);
        await stream.FlushAsync();
    }
}

/// <summary>
/// The host channel check (S25), on either platform:
/// <list type="number">
/// <item>the host starts a relay process in each of two service containers (<c>spike-probe relay --socket</c>), serving a Unix socket inside that
/// container and carrying its frames over the process's standard streams; a call from either container reaches the host's API, which names the
/// container whose relay carried it, whatever the request claims;</item>
/// <item>two container networks: the two services on one reach each other, and a third service on the other reaches neither;</item>
/// <item>a run on a volume of its own, with no network: the host copies its inputs into the volume, mounts a read-only volume of shared files it
/// made, starts the relay as the run's first process and carries the run's connections to the Runner's socket inside the Runner's container
/// (through a second relay there, <c>spike-probe relay --connect</c>), then hands the run's outputs back.</item>
/// </list>
/// Each step's time is measured.
/// </summary>
internal sealed class HostChannelCheck(IHostContainers containers, IHostReport report, HostChannelImages images)
{
    public const string NetA = "s25-net-a";
    public const string NetB = "s25-net-b";
    public const string SvcA = "s25-svc-a";
    public const string SvcB = "s25-svc-b";
    public const string SvcC = "s25-svc-c";
    public const string HostSocket = "/tmp/dbdatakit-host/host.sock";
    public const string RunnerSocket = "/tmp/runner/runner.sock";
    public const string RunSocket = "/tmp/dbdatakit-relay/runner.sock";
    private const string Package = "s25-package";
    private const string RunVolume = "s25-run-1";
    private const string Run = "s25-run-1";
    private const string Filler = "s25-package-fill";

    private static readonly TimeSpan Short = TimeSpan.FromSeconds(60);
    private readonly List<string> madeContainers = [];
    private readonly List<string> madeVolumes = [];
    private readonly List<string> madeNetworks = [];
    private readonly List<IHostProcess> processes = [];
    private readonly List<RelayChannel> channels = [];
    private readonly HostApi api = new();

    /// <summary>Runs the three parts, then <paramref name="whileRunning"/> (a platform's own checks on the running services), and removes what it made.</summary>
    public async Task RunAsync(Func<IHostContainers, Task>? whileRunning = null)
    {
        report.Measure("platform", containers.Platform);
        try
        {
            await ServicesAsync();
            await NetworksAsync();
            await HostApiAsync();
            await RunAsync();
            if (whileRunning is not null)
            {
                report.Progress("the platform's own checks");
                await whileRunning(containers);
            }
        }
        finally
        {
            report.Progress("clean up");
            await CleanUpAsync();
            report.Progress("done");
        }
    }

    // ---- the services on two networks ----

    private async Task ServicesAsync()
    {
        report.Progress("the networks and the three service containers");
        var a = await containers.CreateNetworkAsync(NetA);
        madeNetworks.Add(NetA);
        var b = await containers.CreateNetworkAsync(NetB);
        madeNetworks.Add(NetB);
        report.Measure("2. make a container network ms", $"{a}, {b}");
        var watch = Stopwatch.StartNew();
        foreach (var (name, image, network, alias) in new[] { (SvcA, images.ServiceA, NetA, "svc-a"), (SvcB, images.ServiceB, NetA, "svc-b"), (SvcC, images.ServiceB, NetB, "svc-c") })
        {
            await containers.StartServiceAsync(name, image, network, alias);
            madeContainers.Add(name);
        }
        foreach (var name in new[] { SvcA, SvcB, SvcC }) await WaitServingAsync(name, "http://localhost:8080/health");
        report.Measure("start three service containers and their servers ms", watch.ElapsedMilliseconds);
    }

    private async Task WaitServingAsync(string container, string url)
    {
        JsonNode? answer = null;
        var waited = Stopwatch.StartNew();
        for (var i = 0; i < 30 && !Ok(answer) && waited.Elapsed < TimeSpan.FromSeconds(90); i++)
        {
            if (i > 0) await Task.Delay(1000);
            answer = (await Probe(container, "call", url.StartsWith("unix:", StringComparison.Ordinal)
                ? ["--unix", url[5..], "--path", "/health"] : ["--url", url, "--no-proxy"])).Json;
        }
        report.Require(Ok(answer), $"{container} serves {url}: {S(answer, "error")}");
        if (!Ok(answer)) throw new InvalidOperationException($"{container} does not serve {url}, so the check stops here.");
    }

    private async Task NetworksAsync()
    {
        report.Progress("2. the two networks");
        var ab = (await Probe(SvcA, "call", ["--url", "http://svc-b:8080/health", "--no-proxy"])).Json;
        var ac = (await Probe(SvcA, "call", ["--url", "http://svc-c:8080/health", "--no-proxy", "--timeout", "5"])).Json;
        var ca = (await Probe(SvcC, "call", ["--url", "http://svc-a:8080/health", "--no-proxy", "--timeout", "5"])).Json;
        var own = (await Probe(SvcC, "dns", ["--name", "svc-c"])).Json;
        var address = S(own, "names.0.addresses").Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        var byAddress = address.Length == 0 ? null : (await Probe(SvcA, "tcp", [$"{address}:8080", "--timeout-ms", "3000"])).Json;
        report.Measure("2. network A: svc-a reaches svc-b by name", Ok(ab) ? $"yes, {S(ab, "ms")} ms" : "no: " + S(ab, "error"))
            .Measure("2. svc-a (network A) reaches svc-c (network B) by name", Ok(ac) ? "yes" : "no: " + First(S(ac, "error")));
        report.Measure("2. svc-c (network B) reaches svc-a by name", Ok(ca) ? "yes" : "no: " + First(S(ca, "error")));
        report.Measure("2. svc-a reaches svc-c's address " + address, byAddress is null ? "(svc-c has no address)" : S(byAddress, "results.0.connected") == "true" ? "yes" : "no: " + S(byAddress, "results.0.error"));
        report.Require(Ok(ab), "two services on one network reach each other by name");
        report.Require(!Ok(ac) && !Ok(ca), "a service on the other network is not reached by name, in either direction");
        report.Require(address.Length > 0 && S(byAddress, "results.0.connected") != "true", "a service on the other network is not reached by its address");
    }

    // ---- the host API through a relay in each service container ----

    private async Task<RelayChannel> StartRelayAsync(string container, IReadOnlyList<string> arguments, Func<CancellationToken, Task<Stream>>? connect, string label)
    {
        var watch = Stopwatch.StartNew();
        var process = await containers.StartProcessAsync(container, ["spike-probe", "relay", .. arguments]);
        processes.Add(process);
        var channel = new RelayChannel(process.Output, process.Input, RelayEnd.Starter, connect);
        channels.Add(channel);
        _ = channel.Start();
        try
        {
            await channel.Ready.WaitAsync(TimeSpan.FromSeconds(30));
        }
        catch (Exception e) when (e is TimeoutException or IOException)
        {
            report.Raw($"the relay in {container} ({label})", $"{channel.Broken}\n{process.Errors}");
            throw new InvalidOperationException($"The relay in {container} ({label}) did not say it was ready: {channel.Broken ?? e.Message}; it wrote: {process.Errors}", e);
        }
        report.Measure($"start a relay process in a running container and wait for it to listen ms ({label})", watch.ElapsedMilliseconds);
        return channel;
    }

    private async Task HostApiAsync()
    {
        report.Progress("1. a relay for the host API in svc-a and svc-b");
        foreach (var name in new[] { SvcA, SvcB })
        {
            var caller = name;
            await StartRelayAsync(name, ["--socket", HostSocket], _ => Task.FromResult(api.Accept(caller)), $"1. {name}'s host API");
        }
        report.Progress("1. calls to the host through the relays");
        var asked = 0;
        foreach (var (name, other) in new[] { (SvcA, SvcB), (SvcB, SvcA) })
        {
            var call = (await Probe(name, "call", ["--unix", HostSocket, "--path", "/whoami", "--header", "X-Caller=" + other, "--repeat", "50"])).Json;
            asked += 50;
            var body = TryParse(S(call, "body"));
            report.Measure($"1. {name} asks the host who it is, claiming to be {other}: the host answers", S(body, "caller") is { Length: > 0 } c ? $"{c} (claimed {S(body, "claimed")})" : "no answer: " + S(call, "error"))
                .Measure($"1. {name}: a call to the host through its relay ms (first, then mean, min, max of 50 on one connection)",
                    $"{S(call, "ms")}; {S(call, "meanMs")}, {S(call, "minMs")}, {S(call, "maxMs")}");
            report.Require(Ok(call) && S(body, "caller") == name, $"the host tells {name} apart by the relay that carried its call, whatever it claims");
        }
        var bytes = (await Probe(SvcA, "call", ["--unix", HostSocket, "--path", "/bytes?mb=64", "--count-bytes", "--timeout", "120"])).Json;
        report.Measure("1. 64 MiB from the host to svc-a through its relay MiB/s", Ok(bytes) ? S(bytes, "mibPerSecond") : "failed: " + S(bytes, "error"));
        report.Require(Ok(bytes), "64 MiB pass from the host to a container through its relay");
        report.Measure("1. calls the host answered", $"{api.Calls} (asked {asked + 1})");
    }

    // ---- a run on its own volume, through the relays and the host ----

    private async Task RunAsync()
    {
        report.Progress("3. the Runner's socket and its inbound relay");
        // the Runner in svc-a listens on a socket inside its own container
        var runner = await containers.StartProcessAsync(SvcA, ["spike-probe", "serve", "--name", "runner", "--socket", RunnerSocket]);
        processes.Add(runner);
        await WaitServingAsync(SvcA, "unix:" + RunnerSocket);
        var direct = (await Probe(SvcA, "call", ["--unix", RunnerSocket, "--path", "/bytes?mb=64", "--count-bytes", "--timeout", "120"])).Json;
        report.Measure("3. 64 MiB over a Unix socket inside svc-a, with no relay (for comparison) MiB/s", Ok(direct) ? S(direct, "mibPerSecond") : "failed: " + S(direct, "error"));
        // the second relay in the Runner's container opens connections the host carries in, to the Runner's socket
        var inbound = await StartRelayAsync(SvcA, ["--connect", RunnerSocket], null, "3. the Runner's inbound relay");
        var total = Stopwatch.StartNew();

        report.Progress("3. the package volume");
        // the package version's shared files: a volume the host makes and fills once, mounted read-only into its runs
        var watch = Stopwatch.StartNew();
        await containers.CreateVolumeAsync(Package, 256, null, null);
        madeVolumes.Add(Package);
        var package = Tar(("package/model.sql", "select 1 as answer"u8.ToArray()), ("package/package.json", """{"name":"spike","version":"1"}"""u8.ToArray()));
        var fill = await ContainerAsync(Filler, images.Base, [new HostVolume(Package, "/package", false)], ["tar", "-x", "--no-same-owner", "-C", "/", "-f", "-"], package);
        report.Raw("fill the package volume", fill.ToString());
        report.Require(fill.ExitCode == 0, "the host fills the package volume through a container of its own: " + fill.Errors);
        report.Measure("3. make the package volume and fill it (a container of its own) ms", watch.ElapsedMilliseconds);

        // the run's own volume, owned by the run image's user
        watch.Restart();
        await containers.CreateVolumeAsync(RunVolume, 256, images.RunUid, images.RunUid);
        madeVolumes.Add(RunVolume);
        report.Measure("3. make the run's volume ms", watch.ElapsedMilliseconds);

        report.Progress("3. the run's container and its relay");
        // the run's container: no network, its volume and the package read-only, the relay as its first process
        watch.Restart();
        var relay = await containers.StartContainerAsync(Run, images.Run, [new HostVolume(RunVolume, "/work", false), new HostVolume(Package, "/package", true)],
            ["spike-probe", "relay", "--socket", RunSocket]);
        madeContainers.Add(Run);
        processes.Add(relay);
        var carried = 0;
        var channel = new RelayChannel(relay.Output, relay.Input, RelayEnd.Starter, async cancel =>
        {
            // a connection the run opened, carried by the host into the Runner's container
            Interlocked.Increment(ref carried);
            var (here, there) = PipeEnd.Pair();
            await inbound.AddAsync(there, cancel);
            return here;
        });
        channels.Add(channel);
        _ = channel.Start();
        try
        {
            await channel.Ready.WaitAsync(TimeSpan.FromSeconds(30));
        }
        catch (Exception e) when (e is TimeoutException or IOException)
        {
            throw new InvalidOperationException($"The run's relay did not say it was ready: {channel.Broken ?? e.Message}; it wrote: {relay.Errors}", e);
        }
        report.Measure("3. start the run's container with the relay as its first process, until it listens ms", watch.ElapsedMilliseconds);

        report.Progress("3. the inputs");
        // the inputs, copied into the run's volume by the host
        var inputs = Tar(("in/a.txt", Encoding.UTF8.GetBytes("the first input\n")), ("in/b.json", """{"rows":3}"""u8.ToArray()),
            ("in/large.bin", new byte[4 << 20]));
        var copy = await containers.ExecAsync(Run, ["tar", "-x", "-C", "/work", "-f", "-"], inputs, Short);
        report.Raw("copy the inputs in", copy.ToString());
        report.Require(copy.ExitCode == 0, "the host copies the inputs into the run's volume: " + copy.Errors);
        report.Measure("3. copy the inputs into the run's volume (3 files, 4 MiB) ms", copy.Milliseconds);

        report.Progress("3. the run's command");
        // the run's command, beside its relay
        var task = await containers.ExecAsync(Run, ["spike-probe", "run-task", "--socket", RunSocket, "--in", "/work/in", "--package", "/package",
            "--out", "/work/out", "--mb", "64"], null, TimeSpan.FromMinutes(3));
        report.Raw("the run's command", task.ToString());
        var t = task.Json;
        report.Measure("3. the run's command ms (a dotnet process start included)", task.Milliseconds)
            .Measure("3. the run reads its inputs", S(t, "inputs"))
            .Measure("3. the run reads the package", S(t, "package"))
            .Measure("3. the run writes the package volume", S(t, "packageWrite"))
            .Measure("3. the run reaches the Runner (its socket in the Runner's container, through two relays and the host)", S(t, "runner.body"))
            .Measure("3. a call from the run to the Runner ms (first, then mean, min, max of 50 on one connection)",
                $"{S(t, "runner.ms")}; {S(t, "runner.meanMs")}, {S(t, "runner.minMs")}, {S(t, "runner.maxMs")}")
            .Measure("3. 64 MiB from the Runner to the run through two relays and the host MiB/s", S(t, "bytes.mibPerSecond"))
            .Measure("3. the run reaches svc-a:8080 directly", S(t, "network.results.0.connected") == "true" ? "yes" : "no: " + S(t, "network.results.0.error"))
            .Measure("3. connections the host carried from the run", carried);
        report.Require(task.ExitCode == 0 && Ok(t), "the run's command ran: " + S(t, "error") + task.Errors);
        report.Require(S(t, "runner.ok") == "true" && TryParse(S(t, "runner.body")) is { } h && S(h, "name") == "runner",
            "the run reaches the Runner's socket inside the Runner's container through the relays and the host");
        report.Require(S(t, "inputs").Contains("a.txt", StringComparison.Ordinal) && S(t, "inputs").Contains("large.bin 4194304", StringComparison.Ordinal),
            "the run finds the inputs the host copied into its volume");
        report.Require(S(t, "package").Contains("model.sql", StringComparison.Ordinal), "the run reads the package volume");
        report.Require(S(t, "packageWrite").StartsWith("refused", StringComparison.Ordinal), "the run cannot write the package volume");
        report.Require(S(t, "network.results.0.connected") != "true", "the run has no network");

        report.Progress("3. the outputs");
        // the outputs, handed back by the host
        var back = await containers.ExecAsync(Run, ["tar", "-c", "-C", "/work/out", "-f", "-", "."], null, Short);
        var outputs = Untar(back.Output);
        report.Raw("hand the outputs back", $"exit {back.ExitCode} in {back.Milliseconds} ms, {back.Output.Length} bytes: {string.Join(", ", outputs.Select(o => $"{o.Key} {o.Value.Length}"))}\n{back.Errors}");
        report.Measure("3. hand the outputs back to the host (2 files, 1 MiB) ms", back.Milliseconds)
            .Measure("3. outputs the host received", string.Join(", ", outputs.Select(o => $"{o.Key} {o.Value.Length} bytes")));
        report.Require(back.ExitCode == 0 && outputs.TryGetValue("result.json", out var result) && Encoding.UTF8.GetString(result).Contains("\"runner\"", StringComparison.Ordinal),
            "the host hands the run's outputs back");

        report.Progress("3. the end of the run");
        // the run ends: its relay's input closes, the container and its volume go
        watch.Restart();
        // the channel stops writing before the relay's input closes, so a Close frame is never written into a closed pipe
        await channel.EndWritingAsync();
        await relay.Input.DisposeAsync();
        var relayEnd = await relay.WaitAsync(TimeSpan.FromSeconds(15));
        await containers.RemoveContainerAsync(Run);
        madeContainers.Remove(Run);
        await containers.RemoveVolumeAsync(RunVolume);
        madeVolumes.Remove(RunVolume);
        report.Measure("3. end the run (close the relay, remove the container and its volume) ms", $"{watch.ElapsedMilliseconds} (the relay exited {(relayEnd == int.MinValue ? "not in 15 s" : relayEnd.ToString(CultureInfo.InvariantCulture))})");
        report.Measure("3. the whole run, from the package volume to its removal ms", total.ElapsedMilliseconds);
    }

    // a container of its own, waiting, in which the host runs one command with input on its standard input; then it is removed
    private async Task<HostExec> ContainerAsync(string name, string image, IReadOnlyList<HostVolume> volumes, IReadOnlyList<string> command, byte[] input)
    {
        var watch = Stopwatch.StartNew();
        var init = await containers.StartContainerAsync(name, image, volumes, ["sleep", "600"]);
        madeContainers.Add(name);
        await using (init)
        {
            var exec = await containers.ExecAsync(name, command, input, Short);
            await containers.RemoveContainerAsync(name);
            madeContainers.Remove(name);
            return exec with { Milliseconds = watch.ElapsedMilliseconds };
        }
    }

    private async Task CleanUpAsync()
    {
        foreach (var channel in channels)
        {
            try
            {
                await channel.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (Exception e) when (e is TimeoutException or IOException or ObjectDisposedException or OperationCanceledException)
            {
                report.Raw("clean up", "a relay's channel did not close: " + e.Message);
            }
        }
        foreach (var process in processes)
        {
            try
            {
                process.Kill();
                await process.DisposeAsync();
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                report.Raw("clean up", "a process had ended: " + e.Message);
            }
        }
        foreach (var (what, remove) in madeContainers.Select(c => (c, (Func<string, Task>)containers.RemoveContainerAsync))
            .Concat(madeVolumes.Select(v => (v, (Func<string, Task>)containers.RemoveVolumeAsync)))
            .Concat(madeNetworks.Select(n => (n, (Func<string, Task>)containers.RemoveNetworkAsync))).ToList())
        {
            try
            {
                await remove(what);
            }
            catch (Exception e)
            {
                report.Raw("clean up", $"{what} was not removed: {e}");
            }
        }
    }

    // ---- helpers ----

    private async Task<HostExec> Probe(string container, string command, IReadOnlyList<string> arguments)
    {
        var exec = await containers.ExecAsync(container, ["spike-probe", command, .. arguments], null, Short);
        report.Raw($"{container}: spike-probe {command} {string.Join(' ', arguments)}", exec.ToString());
        return exec;
    }

    private static byte[] Tar(params (string Name, byte[] Data)[] files)
    {
        using var stream = new MemoryStream();
        using (var writer = new TarWriter(stream, TarEntryFormat.Pax, leaveOpen: true))
        {
            foreach (var folder in files.Select(f => f.Name.Split('/')[0]).Distinct(StringComparer.Ordinal))
                writer.WriteEntry(new PaxTarEntry(TarEntryType.Directory, folder + "/") { Mode = (UnixFileMode)Convert.ToInt32("755", 8) });
            foreach (var (name, data) in files)
                writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { Mode = (UnixFileMode)Convert.ToInt32("644", 8), DataStream = new MemoryStream(data) });
        }
        return stream.ToArray();
    }

    private static Dictionary<string, byte[]> Untar(byte[] archive)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        try
        {
            using var reader = new TarReader(new MemoryStream(archive));
            while (reader.GetNextEntry() is { } entry)
            {
                if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) || entry.DataStream is null) continue;
                using var data = new MemoryStream();
                entry.DataStream.CopyTo(data);
                files[entry.Name.TrimStart('.', '/')] = data.ToArray();
            }
        }
        catch (Exception e) when (e is InvalidDataException or FormatException or EndOfStreamException)
        {
            files["(not a tar archive: " + e.Message + ")"] = [];
        }
        return files;
    }

    private static string First(string error) => error.Split(" | ")[0];

    private static JsonNode? TryParse(string text)
    {
        try
        {
            return text.Length == 0 ? null : JsonNode.Parse(text);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static bool Ok(JsonNode? node) => S(node, "ok") == "true";

    internal static string S(JsonNode? node, string path)
    {
        var current = node;
        foreach (var part in path.Split('.'))
        {
            if (current is JsonObject o && o.TryGetPropertyValue(part, out var next)) current = next;
            else if (current is JsonArray a && int.TryParse(part, out var i) && i < a.Count) current = a[i];
            else return "";
        }
        return current switch
        {
            null => "",
            JsonValue v => v.ToString(),
            _ => current.ToJsonString(),
        };
    }
}
