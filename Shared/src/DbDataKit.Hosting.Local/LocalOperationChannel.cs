using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Operations;

namespace DbDataKit.Hosting.Local;

/// <summary>
/// A service's own commands over its local channel: the running service answers operations by name (<see cref="OperationMessages"/>) on a socket in its volume, so a command
/// run in its container, as its account, reaches it without the network, and a command that would open the service's files under it can ask first whether it runs.
/// Design: docs/host-service.md#a-services-own-commands
/// </summary>
public static class LocalOperationChannel
{
    /// <summary>The longest socket path used in the volume; a longer one does not fit a Unix socket address (108 bytes on Linux), so the channel is in the platform's runtime folder instead.</summary>
    public const int MaxSocketPath = 100;

    /// <summary>The folder of a service's sockets in its volume.</summary>
    public const string RunFolderName = "run";

    /// <summary>
    /// Where the service <paramref name="program"/> whose volume is <paramref name="volume"/> keeps its channel: the socket <c>run/local/channel.sock</c> in the volume. The name carries a short hash
    /// of the volume, so two services of one kind on a machine (a test's, a development machine's) never share a channel; on Windows it is the pipe's name.
    /// </summary>
    public static LocalChannelOptions InVolume(string program, string volume)
    {
        var full = Path.GetFullPath(volume);
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(full)))[..10];
        var directory = Path.Combine(full, RunFolderName, "local");
        var fits = Encoding.UTF8.GetByteCount(Path.Combine(directory, "channel.sock")) <= MaxSocketPath;
        return new LocalChannelOptions($"{program}-{hash}") { Directory = fits ? directory : null };
    }

    /// <summary>Starts the channel at <paramref name="options"/> answering with <paramref name="handler"/>. The caller disposes it when the service stops.</summary>
    public static LocalChannelServer Serve(LocalChannelOptions options, OperationMessageHandler handler)
    {
        // the folder that holds the channel's folder (the volume's run) is made for the service's account alone, as the service's other sockets there
        // need: a folder the channel made first must not be open to other accounts
        if (!OperatingSystem.IsWindows() && options.Directory is { } folder && Path.GetDirectoryName(Path.GetFullPath(folder)) is { } parent && !Directory.Exists(parent))
            Directory.CreateDirectory(parent, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var server = new LocalChannelServer(options, handler.HandleAsync);
        server.Start();
        return server;
    }

    /// <summary>The caller of every call on a local channel: the account the service runs as, holding every role, since the operating system decided who could connect.</summary>
    public static OperationCaller Caller() => OperationCaller.Of(Environment.UserName, [OperationRoles.Admin], OperationConnection.CommandLine);
}

/// <summary>Stops a service's local channel when its start or its run ends, whichever way: <c>await using</c> it over the variable the start sets.</summary>
public sealed class LocalChannelStop(Func<LocalChannelServer?> channel) : IAsyncDisposable
{
    public ValueTask DisposeAsync() => channel() is { } started ? started.DisposeAsync() : ValueTask.CompletedTask;
}

/// <summary>
/// The command's side of <see cref="LocalOperationChannel"/>: it calls the running service named <paramref name="service"/> (<c>runner</c>) on the channel at
/// <paramref name="options"/>. A service that is starting may not listen yet, so a call waits up to <paramref name="wait"/> for it before it says that nothing answers.
/// </summary>
public sealed class LocalOperationClient(LocalChannelOptions options, string service, TimeSpan? wait = null) : IOperationChannel
{
    private readonly TimeSpan _wait = wait ?? TimeSpan.FromSeconds(10);

    /// <summary>The service's name, as a sentence names it.</summary>
    public string Service => service;

    public async Task<bool> AnswersAsync(CancellationToken cancellation = default)
    {
        try
        {
            await using var client = await LocalChannelClient.ConnectAsync(options, TimeSpan.FromSeconds(2), cancellation).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or SocketException or TimeoutException)
        {
            // recovery: nothing that answers on the channel means the service is not running, which is the answer asked for
            return false;
        }
    }

    public async Task<OperationAnswer> CallAsync(string operation, JsonObject input, CancellationToken cancellation = default)
    {
        var until = DateTimeOffset.UtcNow + _wait;
        while (true)
        {
            try
            {
                await using var client = await LocalChannelClient.ConnectAsync(options, TimeSpan.FromSeconds(5), cancellation).ConfigureAwait(false);
                return OperationMessages.Read(await client.SendAsync(OperationMessages.Request(operation, input), cancellation).ConfigureAwait(false));
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new OperationChannelUnavailableException(
                    $"The operating system does not let this account reach the {service}'s local channel ({options.Endpoint}): run the command as the {service}'s account, in its container.", ex);
            }
            catch (Exception ex) when (ex is IOException or SocketException or TimeoutException)
            {
                // retry: a service that is starting opens its channel within a few seconds; past the wait the exception is wrapped below
                if (DateTimeOffset.UtcNow < until)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(250), cancellation).ConfigureAwait(false);
                    continue;
                }
                throw new OperationChannelUnavailableException(
                    $"The {service} is not running: nothing answered on its local channel ({options.Endpoint}) within {_wait.TotalSeconds:0} seconds. Start it, or, while it is stopped, give the command --recovery to change its files directly.", ex);
            }
        }
    }
}
