using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DbDataKit.Signer;

/// <summary>
/// The signer as a program of its own: it answers the signer's protocol on one Unix socket, which only the console's calls reach (through the host),
/// and the commands of the signer's machine on another, which only a process in the signer's own container reaches. The root ceremonies and the
/// confirmation of a restore are machine commands, never requests of the protocol, so the console cannot make them.
/// Design: docs/suite-trust.md#the-signer
/// </summary>
public static class SignerService
{
    /// <summary>The signer's folder of records, under its data folder.</summary>
    public const string RecordsFolder = "records";

    /// <summary>What the signer's key ring is for, mixed into the key its host gives it.</summary>
    public const string Purpose = "dbdatakit signer";

    /// <summary>Exports the root, sealed under a passphrase; the signer still holds it until <see cref="ForgetRoot"/>.</summary>
    public const string ExportRoot = "export-root";

    /// <summary>Takes the root out of the signer's store, given the digest of the export file that was written.</summary>
    public const string ForgetRoot = "forget-root";

    /// <summary>Makes a new issuing key and policy key with the root of an export file.</summary>
    public const string ReplaceKeys = "replace-keys";

    /// <summary>Lets the signer renew again after it found its records were restored.</summary>
    public const string ConfirmRestore = "confirm-restore";

    /// <summary>The signer's numbers.</summary>
    public const string Status = "status";

    /// <summary>Revokes the console's own certificate, so a console that lost its key is issued a new one.</summary>
    public const string RevokeConsole = "revoke-console";

    /// <summary>Puts back the records of a copy the host kept.</summary>
    public const string Restore = "restore";

    /// <summary>Signs a group's part of the last policy again, for a peer that cannot reach the console.</summary>
    public const string ExportPolicy = "export-policy";

    /// <summary>The longest command line of the machine: a restore carries the whole records file.</summary>
    public const int MaxMachineLine = 16 * 1024 * 1024;

    /// <summary>
    /// Answers the console's protocol on <paramref name="socket"/> and the machine's commands on <paramref name="machineSocket"/>, each connection on a
    /// task of its own, until <paramref name="stop"/>. The sockets' files are made again when they are left from an earlier run.
    /// </summary>
    public static async Task ServeAsync(SuiteSigner signer, string socket, string machineSocket, Action<string>? log, CancellationToken stop)
    {
        await signer.EnsureAsync(stop);
        using var protocol = Listen(socket);
        using var machine = Listen(machineSocket);
        log?.Invoke($"The signer answers on its socket `{Path.GetFileName(socket)}`, and the commands of its machine on `{Path.GetFileName(machineSocket)}`.");
        await Task.WhenAll(
            AcceptAsync(protocol, stream => SignerLines.ServeAsync(signer, stream, stop), log, stop),
            AcceptAsync(machine, stream => ServeMachineAsync(signer, stream, stop), log, stop));
    }

    private static Socket Listen(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Delete(path);
        var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        socket.Bind(new UnixDomainSocketEndPoint(path));
        socket.Listen();
        return socket;
    }

    private static async Task AcceptAsync(Socket listener, Func<Stream, Task> serve, Action<string>? log, CancellationToken stop)
    {
        try
        {
            while (true)
            {
                var connection = await listener.AcceptAsync(stop);
                _ = Task.Run(async () =>
                {
                    await using var stream = new NetworkStream(connection, ownsSocket: true);
                    try { await serve(stream); }
                    catch (Exception e) when (e is IOException or InvalidDataException or ObjectDisposedException or SocketException or OperationCanceledException)
                    {
                        // the caller closed the connection, or sent what is not a line; the next connection is served as ever
                        if (e is InvalidDataException) log?.Invoke($"The signer closed a connection: {e.Message}.");
                    }
                }, CancellationToken.None);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
    }

    // one command line, one answer line: {"call":"export-root","passphrase":...} -> {"sealed":...}, and {"error":...} for any refusal
    private static async Task ServeMachineAsync(SuiteSigner signer, Stream stream, CancellationToken stop)
    {
        var lines = new SignerLines(stream, MaxMachineLine);
        while (await lines.ReadAsync(stop) is { } line)
            await lines.WriteAsync((await AnswerMachineAsync(signer, line, stop)).ToJsonString(), stop);
    }

    /// <summary>The answer to one command of the signer's machine.</summary>
    public static async Task<JsonObject> AnswerMachineAsync(SuiteSigner signer, string line, CancellationToken stop)
    {
        JsonObject? request;
        try { request = JsonNode.Parse(line) as JsonObject; }
        catch (JsonException) { request = null; }
        if (request is null) return Error("a command is one JSON object on a line");
        string? Text(string name) => request[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        try
        {
            switch (Text("call"))
            {
                case ExportRoot:
                    if (Text("passphrase") is not { Length: > 0 } passphrase) return Error("export-root needs the passphrase");
                    return new JsonObject { ["sealed"] = await signer.SealRootAsync(passphrase, stop) };
                case ForgetRoot:
                    if (Text("digest") is not { } digest) return Error("forget-root needs the digest of the export file");
                    return await signer.ForgetRootAsync(digest, stop)
                        ? new JsonObject { ["forgotten"] = true }
                        : Error("the signer made no export with that digest since it started; export the root again");
                case ReplaceKeys:
                    if (Text("sealed") is not { } sealedText || Text("passphrase") is not { } given) return Error("replace-keys needs the export file's text and its passphrase");
                    await signer.ReplaceKeysAsync(sealedText, given, stop);
                    var replaced = await signer.StatusAsync(stop);
                    return new JsonObject { ["replaced"] = true, ["root"] = replaced.Root, ["key_list"] = replaced.KeyList };
                case ConfirmRestore:
                    return new JsonObject { ["confirmed"] = await signer.ConfirmRestoreAsync(stop) };
                case RevokeConsole:
                    return new JsonObject { ["revoked"] = new JsonArray([.. (await signer.RevokeConsoleAsync(stop)).Select(n => (JsonNode)n)]) };
                case ExportPolicy:
                    if (Text("part") is not { Length: > 0 } part) return Error("export-policy needs the part: a group such as runner/eu, or host");
                    return new JsonObject { ["policy"] = await signer.ExportPartAsync(part, stop) };
                case Restore:
                    if (Text("records") is not { Length: > 0 } records) return Error("restore needs the records of a copy");
                    var restored = await signer.RestoreRecordsAsync(records, stop);
                    return new JsonObject { ["restored"] = true, ["sequence"] = restored.Sequence, ["issued"] = restored.Issued };
                case Status:
                    var status = await signer.StatusAsync(stop);
                    return new JsonObject
                    {
                        ["root"] = status.Root,
                        ["root_held"] = status.RootHeld,
                        ["sequence"] = status.Sequence,
                        ["restored_at"] = status.RestoredAt?.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                        ["issued"] = status.Issued,
                        ["revoked"] = status.Revoked,
                        ["publisher"] = status.Publisher,
                        ["key_list"] = status.KeyList,
                    };
                default:
                    return Error($"the signer's machine has no command '{Text("call")}'");
            }
        }
        catch (Exception e) when (e is InvalidOperationException or InvalidDataException or SignerRefusedException)
        {
            return Error(e.Message);
        }
    }

    private static JsonObject Error(string why) => new() { ["error"] = why };
}
