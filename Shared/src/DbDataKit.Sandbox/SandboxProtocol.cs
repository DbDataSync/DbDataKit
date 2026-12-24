using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Sandbox;

/// <summary>
/// What a caller and the launcher say on one connection, which is one run. Each message is one line of JSON.
/// <list type="number">
/// <item>The caller sends its request (<see cref="SandboxRequest"/>).</item>
/// <item>The launcher answers <c>{"id":"…"}</c>, the run's id: its folder is <c>runs/&lt;id&gt;</c> under the launcher's root, made for the
/// caller's group. Or it answers a <see cref="SandboxResult"/> that says why there is no run, and closes.</item>
/// <item>The caller writes the run's inputs into the folder, then sends <c>{"start":true}</c>.</item>
/// <item>The launcher answers the run's <see cref="SandboxResult"/> when the run ends.</item>
/// <item>The caller reads the outputs in the folder, then closes the connection.</item>
/// </list>
/// A caller may instead send <c>{"limits":true}</c>; the launcher answers <c>{"limits":{...}}</c> with the ceilings of a request
/// (<see cref="SandboxLimits"/>) and closes, so a caller can fit its request to them before it asks for a run.
/// However the connection closes, by the caller or because the caller died, the launcher then stops the container if it still runs and deletes
/// the run's folder. No message names a folder: a caller reaches only the run it opened, for as long as it keeps the connection.
/// </summary>
public static class SandboxProtocol
{
    internal static async Task ServeAsync(SandboxLauncher launcher, Socket client, ILogger log, CancellationToken cancel)
    {
        using (client)
        await using (var stream = new NetworkStream(client, ownsSocket: false))
            await ServeAsync(launcher, stream, () => PeerCredentials(client), log, cancel);
    }

    /// <summary>
    /// Serves one connection. <paramref name="caller"/> reads the caller's account from the connection itself (a Unix socket's peer credentials, a
    /// named pipe client's token); it is called once the first message is read, as a named pipe allows only then.
    /// </summary>
    internal static async Task ServeAsync(SandboxLauncher launcher, Stream stream, Func<SandboxCaller> caller, ILogger log, CancellationToken cancel)
    {
        try
        {
            var reader = new LineReader(stream, launcher.Settings.MaxRequestBytes);
            var request = await reader.ReadAsync(cancel);
            if (request is null) return;
            var account = caller();
            if (!account.IsServed(launcher.Settings))
            {
                var served = account.Sid is null
                    ? string.Join(", ", launcher.Settings.ServedAccounts.Order())
                    : string.Join(", ", launcher.Settings.ServedSids.Order(StringComparer.OrdinalIgnoreCase));
                await WriteAsync(stream, SandboxResult.Refuse($"The launcher does not serve the account {account}; it serves {served}."), cancel);
                return;
            }
            if (reader.TooLong)
            {
                await WriteAsync(stream, SandboxResult.Refuse($"The request is longer than {launcher.Settings.MaxRequestBytes} bytes."), cancel);
                return;
            }
            if (IsLimits(request))
            {
                await WriteAsync(stream, new JsonObject { ["limits"] = JsonSerializer.SerializeToNode(SandboxLimits.Of(launcher.Settings), SandboxRequest.Json) }, cancel);
                return;
            }
            if (SandboxShare.IsShare(request, out var sharePath))
            {
                await ShareAsync(launcher, stream, reader, sharePath!, account, log, cancel);
                return;
            }
            if (SandboxShare.IsUnshare(request, out var unsharePath))
            {
                object removal;
                try
                {
                    var (done, refusal) = launcher.Unshare(unsharePath!, account);
                    removal = done is null ? SandboxResult.Refuse(refusal!) : done.ToJson();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // recovery: the caller is answered with the failure
                    log.LogError(e, "The sandbox launcher could not remove the shared folder {Path}.", unsharePath);
                    removal = SandboxResult.Failed($"The launcher could not remove the shared folder '{unsharePath}': {e.Message}");
                }
                await WriteAsync(stream, removal, cancel);
                return;
            }
            var (run, answer) = await launcher.OpenAsync(request, account, cancel);
            if (run is null)
            {
                await WriteAsync(stream, answer!, cancel);
                return;
            }
            await using (run)
            {
                log.LogInformation("Opened the run {Id} ({CallerRun}) for the account {Account}.", run.Id, run.Request.Run, account);
                await WriteAsync(stream, new JsonObject { ["id"] = run.Id }, cancel);
                var start = await reader.ReadAsync(cancel);
                if (start is null) return;
                if (!IsStart(start))
                {
                    await WriteAsync(stream, SandboxResult.Refuse("The launcher expected {\"start\":true}."), cancel);
                    return;
                }
                var execution = run.StartAsync(cancel);
                // the caller's next read is its close; a caller that closes during the run stops it
                var closed = reader.ReadToEndAsync(cancel);
                if (await Task.WhenAny(execution, closed) == closed)
                {
                    log.LogInformation("The caller of the run {Id} closed it before it ended.", run.Id);
                    await closed;
                    return;
                }
                await WriteAsync(stream, await execution, cancel);
                await closed;
            }
        }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or HttpRequestException or ObjectDisposedException)
        {
            // recovery: the caller went away, or the launcher is stopping: there is no one to answer, and the run was closed above
            log.LogWarning(e, "The sandbox launcher lost a caller.");
        }
    }

    private static async Task ShareAsync(SandboxLauncher launcher, Stream stream, LineReader reader, string path, SandboxCaller caller, ILogger log, CancellationToken cancel)
    {
        string? id, folder, refusal;
        try
        {
            (id, folder, refusal) = SandboxShare.Open(launcher.Settings, path, caller);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // recovery: the caller is answered with the failure
            log.LogError(e, "The sandbox launcher could not make a staging folder to share {Path}.", path);
            await WriteAsync(stream, SandboxResult.Failed($"The launcher could not make the staging folder: {e.Message}"), cancel);
            return;
        }
        if (refusal is not null)
        {
            await WriteAsync(stream, SandboxResult.Refuse(refusal), cancel);
            return;
        }
        try
        {
            await WriteAsync(stream, new JsonObject { ["id"] = id }, cancel);
            var seal = await reader.ReadAsync(cancel);
            if (seal is null) return;
            if (!SandboxShare.IsSeal(seal))
            {
                await WriteAsync(stream, SandboxResult.Refuse("The launcher expected {\"seal\":true}."), cancel);
                return;
            }
            string? why;
            try
            {
                why = SandboxShare.Seal(launcher.Settings, folder!, path, caller, log);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // recovery: the caller is answered with the failure
                log.LogError(e, "The sandbox launcher could not share {Path}.", path);
                why = $"The launcher could not share the folder '{path}': {e.Message}";
            }
            await WriteAsync(stream, why is null ? new SandboxResult(0, "", "", false) : SandboxResult.Refuse(why), cancel);
            await reader.ReadToEndAsync(cancel);
        }
        finally
        {
            SandboxFolders.Delete(folder!, log);
        }
    }

    internal static bool IsLimits(string line)
    {
        try
        {
            return JsonNode.Parse(line) is JsonObject { Count: 1 } o && o["limits"] is JsonValue v && v.TryGetValue<bool>(out var limits) && limits;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static bool IsStart(string line)
    {
        try
        {
            return JsonNode.Parse(line) is JsonObject { Count: 1 } o && o["start"] is JsonValue v && v.TryGetValue<bool>(out var start) && start;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static async Task WriteAsync(Stream stream, object message, CancellationToken cancel)
    {
        var bytes = message is JsonNode node ? Encoding.UTF8.GetBytes(node.ToJsonString()) : JsonSerializer.SerializeToUtf8Bytes(message, message.GetType(), SandboxRequest.Json);
        await stream.WriteAsync(bytes, cancel);
        await stream.WriteAsync("\n"u8.ToArray(), cancel);
        await stream.FlushAsync(cancel);
    }

    // struct ucred { pid_t pid; uid_t uid; gid_t gid; }, read with SO_PEERCRED (17) at SOL_SOCKET (1) on Linux
    private static SandboxCaller PeerCredentials(Socket client)
    {
        if (!OperatingSystem.IsLinux()) return new SandboxCaller(-1, -1);
        Span<byte> credentials = stackalloc byte[12];
        client.GetRawSocketOption(1, 17, credentials);
        return new SandboxCaller(BitConverter.ToUInt32(credentials[4..8]), (int)BitConverter.ToUInt32(credentials[8..12]));
    }

    /// <summary>Reads lines of UTF-8, each at most a given number of bytes; a longer line is read to its end and dropped.</summary>
    internal sealed class LineReader(Stream stream, int maxBytes)
    {
        private readonly byte[] buffer = new byte[16384];
        private int start;
        private int end;

        /// <summary>True when the last line read was longer than the limit (it reads as empty).</summary>
        public bool TooLong { get; private set; }

        /// <summary>The next line without its end, or null at the end of the stream.</summary>
        public async Task<string?> ReadAsync(CancellationToken cancel)
        {
            using var line = new MemoryStream();
            TooLong = false;
            while (true)
            {
                var newline = Array.IndexOf(buffer, (byte)'\n', start, end - start);
                var take = (newline < 0 ? end : newline) - start;
                if (line.Length + take > maxBytes) TooLong = true;
                else line.Write(buffer, start, take);
                start += take;
                if (newline >= 0)
                {
                    start++;
                    return TooLong ? "" : Encoding.UTF8.GetString(line.GetBuffer(), 0, (int)line.Length);
                }
                start = end = 0;
                var read = await stream.ReadAsync(buffer, cancel);
                if (read == 0) return line.Length > 0 || TooLong ? (TooLong ? "" : Encoding.UTF8.GetString(line.GetBuffer(), 0, (int)line.Length)) : null;
                end = read;
            }
        }

        /// <summary>Reads and drops what the other side still sends, until it closes.</summary>
        public async Task ReadToEndAsync(CancellationToken cancel)
        {
            while (await ReadAsync(cancel) is not null) { }
        }
    }
}
