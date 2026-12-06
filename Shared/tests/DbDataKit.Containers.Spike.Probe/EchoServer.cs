using System.Buffers.Binary;
using System.IO.Pipelines;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Containers.Spike.Probe;

/// <summary>
/// The HTTP server a spike service container runs, standing in for a service behind the front:
/// <list type="bullet">
/// <item><c>/health</c>: its name, user and clock;</item>
/// <item><c>/echo</c>: the request as the container received it, the address it came from, and the front's header checked with the shared key;</item>
/// <item><c>/bytes?mb=N</c>: N MiB, for throughput through the front and directly;</item>
/// <item><c>POST /spike.Stream/Pull</c>: a server stream in gRPC's framing over HTTP/2 (five-byte prefix per message, <c>grpc-status</c> in the
/// trailers), so a run proves what gRPC needs of a path (HTTP/2 end to end, streaming, trailers) without generated code.</item>
/// </list>
/// It listens with HTTP/1.1 on <c>--http</c>, with HTTP/2 without TLS on <c>--h2c</c>, and with HTTP/1.1 on the Unix socket <c>--socket</c>, which
/// it opens to its group (mode 0770) so another container's user in that group can connect.
/// </summary>
internal static class EchoServer
{
    public static async Task RunAsync(Options options)
    {
        var name = options.Get("name") ?? Environment.MachineName;
        var keyFile = options.Get("key-file");
        var socket = options.Get("socket");
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.ConfigureKestrel(kestrel =>
        {
            if (options.Get("http") is { } http) kestrel.ListenAnyIP(int.Parse(http, System.Globalization.CultureInfo.InvariantCulture), l => l.Protocols = HttpProtocols.Http1);
            if (options.Get("h2c") is { } h2c) kestrel.ListenAnyIP(int.Parse(h2c, System.Globalization.CultureInfo.InvariantCulture), l => l.Protocols = HttpProtocols.Http2);
            if (socket is not null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(socket)!);
                File.Delete(socket);
                kestrel.ListenUnixSocket(socket, l => l.Protocols = HttpProtocols.Http1);
            }
        });
        var app = builder.Build();
        byte[]? key = null;
        byte[]? Key()
        {
            if (key is null && keyFile is not null && File.Exists(keyFile)) key = Convert.FromBase64String(File.ReadAllText(keyFile).Trim());
            return key;
        }

        app.MapGet("/health", () => Results.Text(Health(name).ToJsonString(Output.Compact), "application/json"));
        app.MapGet("/echo", (HttpContext context) => Results.Text(Echo(name, context, Key()).ToJsonString(Output.Indented), "application/json"));
        app.MapGet("/bytes", async (HttpContext context) =>
        {
            var mb = int.TryParse(context.Request.Query["mb"], out var n) ? n : 1;
            context.Response.ContentType = "application/octet-stream";
            context.Response.ContentLength = (long)mb << 20;
            var buffer = new byte[1 << 16];
            for (long sent = 0; sent < (long)mb << 20; sent += buffer.Length)
                await context.Response.Body.WriteAsync(buffer, context.RequestAborted);
        });
        app.MapPost("/spike.Stream/Pull", (HttpContext context) => StreamAsync(context));
        await app.StartAsync();
        if (socket is not null)
            File.SetUnixFileMode(socket, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute);
        Console.Error.WriteLine($"spike-probe serve: {name} is listening");
        await app.WaitForShutdownAsync();
    }

    internal static JsonObject Health(string name)
    {
        var status = Inspect.ReadStatus();
        return new JsonObject
        {
            ["name"] = name,
            ["uid"] = status.TryGetValue("Uid", out var uid) ? uid.Split('\t')[0] : "",
            ["utc"] = DateTimeOffset.UtcNow.ToString("O"),
            ["unixMs"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        };
    }

    internal static JsonObject Echo(string name, HttpContext context, byte[]? key)
    {
        var headers = new JsonObject();
        foreach (var (header, value) in context.Request.Headers)
            if (header is not ("Authorization" or "Cookie")) headers[header] = value.ToString();
        var front = new JsonObject { ["present"] = context.Request.Headers.ContainsKey(FrontHeader.Name) };
        if (key is null)
        {
            front["signed"] = false;
            front["refusal"] = "the container has no key file";
        }
        else
        {
            var (claims, refusal) = FrontHeader.Verify(context.Request.Headers[FrontHeader.Name], key, DateTimeOffset.UtcNow, TimeSpan.FromSeconds(60));
            front["signed"] = claims is not null;
            if (refusal is not null) front["refusal"] = refusal;
            if (claims is not null)
            {
                front["client"] = claims.Client;
                front["clientPort"] = claims.ClientPort;
                front["user"] = claims.User;
                front["authenticationType"] = claims.AuthenticationType;
                front["sidCount"] = claims.Sids.Length;
                front["sids"] = new JsonArray(claims.Sids.Take(10).Select(s => (JsonNode)JsonValue.Create(s)!).ToArray());
            }
        }
        return new JsonObject
        {
            ["name"] = name,
            ["protocol"] = context.Request.Protocol,
            ["remote"] = $"{context.Connection.RemoteIpAddress}:{context.Connection.RemotePort}",
            ["local"] = $"{context.Connection.LocalIpAddress}:{context.Connection.LocalPort}",
            ["path"] = context.Request.Path.Value,
            ["front"] = front,
            ["headers"] = headers,
        };
    }

    // One request message (count and size, two big-endian 32-bit integers), then count messages of size bytes, then grpc-status 0 in the trailers.
    private static async Task StreamAsync(HttpContext context)
    {
        var request = await ReadMessageAsync(context.Request.BodyReader, context.RequestAborted);
        var count = request.Length >= 8 ? BinaryPrimitives.ReadInt32BigEndian(request) : 10;
        var size = request.Length >= 8 ? BinaryPrimitives.ReadInt32BigEndian(request.AsSpan(4)) : 1024;
        context.Response.ContentType = "application/grpc";
        context.Response.Headers["grpc-encoding"] = "identity";
        var message = new byte[5 + size];
        BinaryPrimitives.WriteInt32BigEndian(message.AsSpan(1), size);
        for (var i = 0; i < count; i++)
        {
            BinaryPrimitives.WriteInt32BigEndian(message.AsSpan(5), i);
            await context.Response.Body.WriteAsync(message, context.RequestAborted);
            if (i % 64 == 0) await context.Response.Body.FlushAsync(context.RequestAborted);
        }
        context.Response.AppendTrailer("grpc-status", "0");
        context.Response.AppendTrailer("grpc-message", $"sent {count} messages of {size} bytes");
    }

    private static async Task<byte[]> ReadMessageAsync(PipeReader reader, CancellationToken cancel)
    {
        var buffer = new MemoryStream();
        while (true)
        {
            var read = await reader.ReadAsync(cancel);
            foreach (var segment in read.Buffer) buffer.Write(segment.Span);
            reader.AdvanceTo(read.Buffer.End);
            var bytes = buffer.ToArray();
            if (bytes.Length >= 5)
            {
                var length = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(1));
                if (bytes.Length >= 5 + length) return bytes.AsSpan(5, length).ToArray();
            }
            if (read.IsCompleted) return [];
        }
    }
}
