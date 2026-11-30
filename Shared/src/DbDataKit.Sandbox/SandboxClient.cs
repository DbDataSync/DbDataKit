using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace DbDataKit.Sandbox;

/// <summary>
/// What the Runner and the Workspace call the sandbox launcher with: one request per connection on the launcher's socket. A service on the host
/// and a service in a container with the socket mounted call it the same way, and the launcher reads the caller's account from the socket.
/// </summary>
public sealed class SandboxClient(string socketPath)
{
    /// <summary>The launcher's socket.</summary>
    public string SocketPath { get; } = socketPath;

    /// <summary>
    /// Sends one request and waits for its result. When nothing answers on the socket, the result's <see cref="SandboxResult.Unavailable"/> says
    /// so, as when the launcher found no container platform.
    /// </summary>
    public async Task<SandboxResult> RunAsync(SandboxRequest request, CancellationToken cancel)
    {
        if (!File.Exists(SocketPath))
            return SandboxResult.NoPlatform($"No sandbox launcher answers on {SocketPath}: the socket is not there.");
        using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(SocketPath), cancel);
        }
        catch (SocketException e)
        {
            return SandboxResult.NoPlatform($"No sandbox launcher answers on {SocketPath}: {e.Message}");
        }
        await using var stream = new NetworkStream(socket, ownsSocket: false);
        await stream.WriteAsync(Encoding.UTF8.GetBytes(request.ToJson()), cancel);
        socket.Shutdown(SocketShutdown.Send);
        var result = await JsonSerializer.DeserializeAsync<SandboxResult>(stream, SandboxRequest.Json, cancel);
        return result ?? throw new InvalidDataException($"The sandbox launcher on {SocketPath} answered with nothing.");
    }
}
