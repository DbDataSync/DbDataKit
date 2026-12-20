using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DbDataKit.VmKeeper;

/// <summary>
/// The channel the keeper passes <c>dbdatakit</c> commands to the Linux host through, one command per connection (version 1). The keeper sends a
/// request: a 4-byte big-endian length and a JSON object <c>{"channel":1,"key":"&lt;base64&gt;","args":[...]}</c> of at most 64 KB; then the command's
/// standard input, and it closes its sending side to end it. The guest answers with frames, each a kind byte, a 4-byte big-endian length and that many
/// bytes: <see cref="Out"/> and <see cref="Error"/> carry the command's output as it comes, then <see cref="Exit"/> carries its exit code (4 bytes) and
/// ends the answer, or <see cref="Refused"/> carries why the request was refused (UTF-8) and ends it. The key is the one the keeper gave the guest in
/// its Ignition configuration: a connection that does not carry it is refused, so a process on the machine that can open a vsock connection to the VM
/// does not get root in it.
/// Design: docs/vm-keeper.md#the-channel
/// </summary>
public static class GuestChannel
{
    /// <summary>The version of the channel this code speaks.</summary>
    public const int Version = 1;

    /// <summary>How long the guest waits, after a command's exit code, for the keeper to close the connection before the guest closes it.</summary>
    public static readonly TimeSpan PeerCloseWait = TimeSpan.FromSeconds(10);

    /// <summary>The largest request, in bytes.</summary>
    public const int MaxRequest = 64 * 1024;

    /// <summary>A frame of the command's standard output.</summary>
    public const byte Out = 1;

    /// <summary>A frame of the command's standard error.</summary>
    public const byte Error = 2;

    /// <summary>The last frame: the command's exit code.</summary>
    public const byte Exit = 3;

    /// <summary>The last frame: the request was refused, and why.</summary>
    public const byte Refused = 4;

    /// <summary>
    /// Runs <paramref name="args"/> on the guest through <paramref name="connection"/>: sends the request and <paramref name="input"/> (none when null),
    /// copies the command's output to <paramref name="output"/> and <paramref name="error"/>, and returns its exit code. A refusal or an answer cut short
    /// throws a <see cref="VmKeeperException"/> with the reason.
    /// </summary>
    public static async Task<int> RunAsync(Stream connection, byte[] key, IReadOnlyList<string> args, Stream? input, Stream output, Stream error, Action? endInput, CancellationToken ct)
    {
        var request = new JsonObject { ["channel"] = Version, ["key"] = Convert.ToBase64String(key), ["args"] = new JsonArray(args.Select(a => (JsonNode)a!).ToArray()) };
        var body = Encoding.UTF8.GetBytes(request.ToJsonString());
        if (body.Length > MaxRequest) throw new VmKeeperException($"The command is longer than the channel's {MaxRequest} bytes.");
        var length = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, body.Length);
        await connection.WriteAsync(length, ct);
        await connection.WriteAsync(body, ct);
        await connection.FlushAsync(ct);
        // the input goes while the answer comes, so a command that prints before it reads does not wait on a full buffer
        var sending = Task.Run(async () =>
        {
            if (input is not null) await input.CopyToAsync(connection, ct);
            await connection.FlushAsync(ct);
            endInput?.Invoke();
        }, ct);
        try
        {
            var header = new byte[5];
            while (true)
            {
                if (!await ReadFullyAsync(connection, header, ct)) throw new VmKeeperException("The channel closed before the command's exit code came.");
                var size = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(1));
                if (size < 0 || size > 1 << 20) throw new VmKeeperException($"The channel sent a frame of {size} bytes, which is not one of its frames.");
                var payload = new byte[size];
                if (!await ReadFullyAsync(connection, payload, ct)) throw new VmKeeperException("The channel closed in the middle of a frame.");
                switch (header[0])
                {
                    case Out: await output.WriteAsync(payload, ct); await output.FlushAsync(ct); break;
                    case Error: await error.WriteAsync(payload, ct); await error.FlushAsync(ct); break;
                    case Exit when size == 4: return BinaryPrimitives.ReadInt32BigEndian(payload);
                    case Refused: throw new VmKeeperException("The host service in the VM refused the command: " + Encoding.UTF8.GetString(payload));
                    default: throw new VmKeeperException($"The channel sent a frame of kind {header[0]}, which is not one of its frames.");
                }
            }
        }
        finally
        {
            try
            {
                await sending;
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or ObjectDisposedException)
            {
                // the command ended without reading all its input, or the connection is gone: the exit code or the error above says what happened
            }
        }
    }

    /// <summary>
    /// Serves every connection <paramref name="accept"/> gives, each at once on its own, until <paramref name="ct"/> is cancelled, then waits for the
    /// commands that run. A connection that fails is written to <paramref name="log"/> with its error, and the others go on.
    /// </summary>
    public static async Task ListenAsync(Func<CancellationToken, Task<Stream>> accept, byte[] key, string program, TextWriter log, CancellationToken ct)
    {
        var serving = new List<Task>();
        while (true)
        {
            Stream connection;
            try
            {
                connection = await accept(ct);
            }
            catch (Exception e) when (e is ObjectDisposedException or OperationCanceledException && ct.IsCancellationRequested)
            {
                break;
            }
            serving.RemoveAll(t => t.IsCompleted);
            serving.Add(ServeOneAsync(connection));
        }
        await Task.WhenAll(serving);

        async Task ServeOneAsync(Stream connection)
        {
            await using (connection)
            {
                try
                {
                    await ServeAsync(connection, connection, key, program, ct);
                    // the host reads the exit code and closes; the guest closes after it, so no connection is left for Hyper-V to tear down
                    // as the guest shuts down
                    if (connection is IOrderlyClose orderly && !await orderly.EndAndWaitForCloseAsync(PeerCloseWait))
                        await log.WriteLineAsync($"The keeper did not close a connection of the channel within {PeerCloseWait.TotalSeconds} s of its command's end; the guest closed it.");
                }
                catch (Exception e) when (e is IOException or VmKeeperException or OperationCanceledException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    await log.WriteLineAsync($"A command of the keeper's channel ended with an error: {e}");
                }
            }
        }
    }

    /// <summary>
    /// Serves one request on the guest: reads it from <paramref name="input"/>, checks its version and key against <paramref name="key"/>, runs
    /// <paramref name="program"/> with its words, passing the rest of <paramref name="input"/> as the command's standard input, and writes the frames to
    /// <paramref name="output"/>. Returns the command's exit code, or 2 for a refused request.
    /// </summary>
    public static async Task<int> ServeAsync(Stream input, Stream output, byte[] key, string program, CancellationToken ct)
    {
        string[] args;
        try
        {
            args = await ReadRequestAsync(input, key, ct);
        }
        catch (VmKeeperException e)
        {
            await WriteFrameAsync(output, Refused, Encoding.UTF8.GetBytes(e.Message), ct);
            return 2;
        }

        var start = new ProcessStartInfo(program) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"{program} did not start.");
        try
        {
            var gate = new SemaphoreSlim(1, 1);
            async Task Pump(Stream from, byte kind)
            {
                var buffer = new byte[16 * 1024];
                int read;
                while ((read = await from.ReadAsync(buffer, ct)) > 0)
                {
                    await gate.WaitAsync(ct);
                    try
                    {
                        await WriteFrameAsync(output, kind, buffer.AsMemory(0, read), ct);
                    }
                    finally
                    {
                        gate.Release();
                    }
                }
            }
            var feeding = Task.Run(async () =>
            {
                try
                {
                    await input.CopyToAsync(process.StandardInput.BaseStream, ct);
                }
                catch (IOException)
                {
                    // the command closed its input before the keeper's ended: it reads no more, which is its own business
                }
                finally
                {
                    try { process.StandardInput.Close(); } catch (IOException) { }
                }
            }, ct);
            var pumps = new[] { Pump(process.StandardOutput.BaseStream, Out), Pump(process.StandardError.BaseStream, Error) };
            // a frame that cannot be written means the keeper went away: the command is ended, so the other stream ends too
            if (await Task.WhenAny(pumps) is { IsCompletedSuccessfully: false } && !process.HasExited) process.Kill(entireProcessTree: true);
            await Task.WhenAll(pumps);
            await process.WaitForExitAsync(ct);
            var code = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(code, process.ExitCode);
            // the exit code ends the answer; input the keeper may still be sending, which the command never read, is not waited for
            await WriteFrameAsync(output, Exit, code, ct);
            if (feeding.IsCompleted) await feeding;
            return process.ExitCode;
        }
        finally
        {
            // a keeper that went away, or a stop of the channel, ends the command too: a command that follows something, such as the journal,
            // would otherwise run on with nobody reading it
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
    }

    private static async Task<string[]> ReadRequestAsync(Stream input, byte[] key, CancellationToken ct)
    {
        var length = new byte[4];
        if (!await ReadFullyAsync(input, length, ct)) throw new VmKeeperException("the request ended before its length.");
        var size = BinaryPrimitives.ReadInt32BigEndian(length);
        if (size <= 0 || size > MaxRequest) throw new VmKeeperException($"a request of {size} bytes is not one the channel takes (at most {MaxRequest}).");
        var body = new byte[size];
        if (!await ReadFullyAsync(input, body, ct)) throw new VmKeeperException("the request ended before its last byte.");
        JsonNode? request;
        try
        {
            request = JsonNode.Parse(body);
        }
        catch (JsonException e)
        {
            throw new VmKeeperException("the request is not JSON: " + e.Message, e);
        }
        if (request is not JsonObject fields) throw new VmKeeperException("the request is not a JSON object.");
        if (fields["channel"] is not JsonValue versionValue || !versionValue.TryGetValue<int>(out var version) || version != Version)
            throw new VmKeeperException($"the request speaks version {fields["channel"]?.ToJsonString() ?? "(none)"} of the channel; this host speaks version {Version}.");
        byte[] given;
        try
        {
            given = Convert.FromBase64String(fields["key"]?.GetValue<string>() ?? "");
        }
        catch (Exception e) when (e is FormatException or InvalidOperationException)
        {
            throw new VmKeeperException("the request's key is not base64.", e);
        }
        if (!CryptographicOperations.FixedTimeEquals(given, key)) throw new VmKeeperException("the request does not carry the channel's key.");
        if (fields["args"] is not JsonArray words || words.Count == 0 || words.Any(w => w is not JsonValue v || !v.TryGetValue<string>(out _)))
            throw new VmKeeperException("the request names no command (args is a list of words).");
        var args = words.Select(w => w!.GetValue<string>()).ToArray();
        if (args[0] == "channel") throw new VmKeeperException("the channel does not pass the command channel itself.");
        return args;
    }

    private static async Task WriteFrameAsync(Stream output, byte kind, ReadOnlyMemory<byte> payload, CancellationToken ct)
    {
        var header = new byte[5];
        header[0] = kind;
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(1), payload.Length);
        await output.WriteAsync(header, ct);
        await output.WriteAsync(payload, ct);
        await output.FlushAsync(ct);
    }

    private static async Task<bool> ReadFullyAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(read), ct);
            if (n == 0) return false;
            read += n;
        }
        return true;
    }

    /// <summary>Reads the channel's key from <paramref name="file"/>: the base64 the keeper's Ignition configuration wrote there.</summary>
    public static byte[] ReadKey(string file)
    {
        try
        {
            return Convert.FromBase64String(File.ReadAllText(file).Trim());
        }
        catch (FormatException e)
        {
            throw new VmKeeperException($"{file} does not hold the channel's key in base64.", e);
        }
    }
}
