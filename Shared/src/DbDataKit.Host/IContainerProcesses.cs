using System.Buffers.Binary;
using System.Globalization;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;

namespace DbDataKit.Host;

/// <summary>
/// Processes the host starts in a running service container, with their standard input and output as streams: the relay of the container's
/// endpoint. On Linux it is Docker's exec (<see cref="DockerContainerProcesses"/>, Docker or rootful Podman); on Windows, wslc's process calls.
/// Design: docs/host-service.md#the-host-api
/// </summary>
public interface IContainerProcesses
{
    /// <summary>Starts <paramref name="command"/> in the running container <paramref name="container"/>, as the container's own account.</summary>
    Task<IContainerProcess> StartAsync(string container, IReadOnlyList<string> command, CancellationToken cancel);
}

/// <summary>A process the host started in a container.</summary>
public interface IContainerProcess : IAsyncDisposable
{
    /// <summary>Its standard input; disposing it closes the process's input.</summary>
    Stream Input { get; }

    /// <summary>Its standard output; it ends when the process ends.</summary>
    Stream Output { get; }

    /// <summary>What it wrote to its standard error so far, up to 64 KB.</summary>
    string Errors { get; }
}

/// <summary>
/// Docker's exec as the way to start a process in a service container: the exec is made with its three streams attached, then started on a
/// connection of its own that the engine hands over to the process (<c>Upgrade: tcp</c>). What the host writes on it is the process's standard input;
/// what comes back is its standard output and standard error, each piece behind a header of 8 bytes (the stream, three zero bytes, the length).
/// Closing the host's side of the connection for writing closes the process's input.
/// </summary>
public sealed class DockerContainerProcesses(string socketPath) : IContainerProcesses
{
    private const string ApiVersion = "v1.44";

    public async Task<IContainerProcess> StartAsync(string container, IReadOnlyList<string> command, CancellationToken cancel)
    {
        string exec;
        using (var http = new HttpClient(new SocketsHttpHandler { ConnectCallback = async (_, token) => await ConnectAsync(token) }) { BaseAddress = new Uri($"http://docker/{ApiVersion}/") })
        {
            var body = new JsonObject
            {
                ["Cmd"] = new JsonArray([.. command.Select(c => (JsonNode)c)]),
                ["AttachStdin"] = true,
                ["AttachStdout"] = true,
                ["AttachStderr"] = true,
                ["Tty"] = false,
            };
            using var created = await http.PostAsJsonAsync($"containers/{Uri.EscapeDataString(container)}/exec", body, cancel);
            var text = await created.Content.ReadAsStringAsync(cancel);
            if (!created.IsSuccessStatusCode)
                throw new InvalidOperationException($"The container platform could not make a process in the container {container} ({(int)created.StatusCode}): {text.Trim()}");
            exec = JsonNode.Parse(text)!["Id"]!.GetValue<string>();
        }

        var stream = await ConnectAsync(cancel);
        try
        {
            var start = Encoding.UTF8.GetBytes("""{"Detach":false,"Tty":false}""");
            var head = $"POST /{ApiVersion}/exec/{exec}/start HTTP/1.1\r\nHost: docker\r\nContent-Type: application/json\r\nConnection: Upgrade\r\nUpgrade: tcp\r\n" +
                $"Content-Length: {start.Length.ToString(CultureInfo.InvariantCulture)}\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head), cancel);
            await stream.WriteAsync(start, cancel);
            await stream.FlushAsync(cancel);
            var answer = await ReadHeadAsync(stream, cancel);
            var status = answer.Split(' ', 3) is [_, var code, ..] ? code : "";
            // the engine answers 101 and hands the connection over; an older engine answers 200 and does the same
            if (status is not ("101" or "200"))
                throw new InvalidOperationException($"The container platform could not start a process in the container {container}: {answer.Split("\r\n")[0]}");
            return new DockerProcess(stream);
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }
    }

    private async ValueTask<NetworkStream> ConnectAsync(CancellationToken cancel)
    {
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cancel);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    // the answer's head, read a byte at a time so nothing of the process's own output is taken with it
    private static async Task<string> ReadHeadAsync(Stream stream, CancellationToken cancel)
    {
        var head = new List<byte>();
        var one = new byte[1];
        while (head.Count < 16 * 1024)
        {
            if (await stream.ReadAsync(one, cancel) == 0) break;
            head.Add(one[0]);
            if (head.Count >= 4 && head[^4] == '\r' && head[^3] == '\n' && head[^2] == '\r' && head[^1] == '\n') break;
        }
        return Encoding.ASCII.GetString([.. head]);
    }

    private sealed class DockerProcess : IContainerProcess
    {
        private const int MaxErrors = 64 * 1024;

        private readonly NetworkStream connection;
        private readonly StringBuilder errors = new();

        public DockerProcess(NetworkStream connection)
        {
            this.connection = connection;
            Input = new InputStream(connection);
            Output = new OutputStream(this);
        }

        public Stream Input { get; }

        public Stream Output { get; }

        public string Errors
        {
            get
            {
                lock (errors) return errors.ToString();
            }
        }

        public ValueTask DisposeAsync()
        {
            connection.Dispose();
            return ValueTask.CompletedTask;
        }

        // the process's standard output: the engine's frames are read here, standard output's bytes handed on and standard error's kept
        private sealed class OutputStream(DockerProcess process) : Stream
        {
            private readonly byte[] header = new byte[8];
            private long left;

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                while (true)
                {
                    if (left > 0)
                    {
                        var n = await process.connection.ReadAsync(buffer[..(int)Math.Min(buffer.Length, left)], cancellationToken);
                        if (n == 0) return 0;
                        left -= n;
                        return n;
                    }
                    if (!await FillAsync(header, cancellationToken)) return 0;
                    var length = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4));
                    if (header[0] == 2)
                    {
                        var text = new byte[length];
                        if (!await FillAsync(text, cancellationToken)) return 0;
                        lock (process.errors)
                            if (process.errors.Length < MaxErrors) process.errors.Append(Encoding.UTF8.GetString(text));
                        continue;
                    }
                    left = length;
                }
            }

            private async Task<bool> FillAsync(Memory<byte> target, CancellationToken cancel)
            {
                var at = 0;
                while (at < target.Length)
                {
                    var n = await process.connection.ReadAsync(target[at..], cancel);
                    if (n == 0) return false;
                    at += n;
                }
                return true;
            }

            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
                ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

            public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count).GetAwaiter().GetResult();

            public override void Flush() { }

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

            public override void SetLength(long value) => throw new NotSupportedException();

            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        // the process's standard input: written to the connection as it is; disposing it closes the connection for writing, which closes the input
        private sealed class InputStream(NetworkStream connection) : Stream
        {
            private bool closed;

            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => connection.WriteAsync(buffer, cancellationToken);

            public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
                connection.WriteAsync(buffer, offset, count, cancellationToken);

            public override void Write(byte[] buffer, int offset, int count) => connection.Write(buffer, offset, count);

            public override void Flush() { }

            public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

            public override void SetLength(long value) => throw new NotSupportedException();

            protected override void Dispose(bool disposing)
            {
                if (disposing && !closed)
                {
                    closed = true;
                    try
                    {
                        connection.Socket.Shutdown(SocketShutdown.Send);
                    }
                    catch (Exception e) when (e is SocketException or ObjectDisposedException)
                    {
                        // the connection is already gone, and the process's input with it
                    }
                }
                base.Dispose(disposing);
            }
        }
    }
}
