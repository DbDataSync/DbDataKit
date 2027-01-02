using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Host;
using DbDataKit.Hosting.Startup;
using DbDataKit.Sandbox;
using DbDataKit.Secrets.Store;
using DbDataKit.Signer;

namespace DbDataHost;

/// <summary>
/// <c>dbdatakit signer ...</c>: the suite's signer. In the signer's own container, <c>serve</c> runs it and <c>machine</c> carries one command of its
/// machine to it; on the machine, <c>export-root</c>, <c>replace-keys</c>, <c>restore</c>, <c>confirm-restore</c>, <c>revoke-console</c>, <c>export-policy</c> and <c>status</c> run that command in the signer's
/// running container, which only root on the machine (the holder of the container platform's socket) can do.
/// Design: docs/suite-trust.md#the-signer
/// </summary>
public static partial class HostProgram
{
    private const string SignerUsage =
        "Usage: dbdatakit signer export-root <file|-> [--settings <file>]   (the passphrase is asked twice without echo, or the first line of piped standard input; - writes to standard output)\n" +
        "       dbdatakit signer replace-keys <file|-> [--settings <file>]   (the export file's passphrase, the same way; with -, standard input is the passphrase's line, then the file)\n" +
        "       dbdatakit signer forget-root <digest> [--settings <file>]   (after export-root -: the signer forgets the root once the file is kept)\n" +
        "       dbdatakit signer restore <file|-> [--settings <file>]   (a copy of the signer's records the host kept; - reads it from standard input)\n" +
        "       dbdatakit signer revoke-console [--settings <file>]   (the console lost the key of its certificate: it is issued a new one at its next start)\n" +
        "       dbdatakit signer export-policy <part> <file|-> [--settings <file>]   (a group's part of the policy, such as runner/eu, or host, for `dbdatakit policy import` on a machine that cannot reach the console)\n" +
        "       dbdatakit signer confirm-restore|status [--settings <file>]";

    [DbDataKit.Failures.FailureEdge("the host's signer command, before it exits")]
    private static async Task<int> SignerAsync(string[] args, TextWriter output, TextWriter error, TextReader? input, CancellationToken stop)
    {
        var call = args.Length > 1 ? args[1] : null;
        // in the signer's own container
        if (call == "serve") return await SignerServeAsync(args, output, error, stop);
        if (call == "machine") return await SignerMachineAsync(input ?? Console.In, output, error, stop);
        if (call == "rewrap-keys") return await SignerRewrapAsync(output, error);

        string? file = null;
        var first = 2;
        if (call is SignerService.ExportRoot or SignerService.ReplaceKeys or SignerService.Restore)
        {
            if (args.Length < 3 || (args[2].StartsWith('-') && args[2] != "-"))
            {
                await error.WriteLineAsync($"dbdatakit: signer {call} takes {(call == SignerService.Restore ? "a copy of the signer's records" : "the export file")}. {SignerUsage}");
                return 2;
            }
            file = args[2];
            first = 3;
            // in the host's container a file elsewhere than the folders it mounts would stay in the container: the root would seem exported and be lost
            if (file != "-" && HostContainerSelf.NotOnTheMachine(file) is { } elsewhere)
            {
                await error.WriteLineAsync($"dbdatakit: {elsewhere}");
                return 2;
            }
        }
        else if (call == SignerService.ExportPolicy)
        {
            if (args.Length < 4 || args[2].StartsWith('-') || (args[3].StartsWith('-') && args[3] != "-"))
            {
                await error.WriteLineAsync($"dbdatakit: signer export-policy takes the part (a group such as runner/eu, or host) and the file to write. {SignerUsage}");
                return 2;
            }
            file = args[3];
            first = 4;
            if (file != "-" && HostContainerSelf.NotOnTheMachine(file) is { } elsewhere)
            {
                await error.WriteLineAsync($"dbdatakit: {elsewhere}");
                return 2;
            }
        }
        else if (call == SignerService.ForgetRoot)
        {
            if (args.Length < 3 || args[2].StartsWith('-'))
            {
                await error.WriteLineAsync($"dbdatakit: signer forget-root takes the digest the export printed. {SignerUsage}");
                return 2;
            }
            first = 3;
        }
        else if (call is not (SignerService.ConfirmRestore or SignerService.Status or SignerService.RevokeConsole))
        {
            await error.WriteLineAsync(SignerUsage);
            return 2;
        }
        var path = HostSettingsFile.MachineDefaultPath;
        for (var i = first; i < args.Length; i++)
        {
            if (args[i] != "--settings" || i + 1 == args.Length)
            {
                await error.WriteLineAsync($"dbdatakit: '{args[i]}' is not an option of signer {call}. {SignerUsage}");
                return 2;
            }
            path = args[++i];
        }
        HostSettings settings;
        try
        {
            settings = HostSettingsFile.Load(path);
        }
        catch (HostSettingsException e)
        {
            await error.WriteLineAsync(e.Message);
            return 1;
        }

        var request = new JsonObject { ["call"] = call };
        if (call == SignerService.ForgetRoot) request["digest"] = args[2];
        if (call == SignerService.ExportPolicy) request["part"] = args[2];
        // the file - is standard output for export-root, and for replace-keys the rest of standard input after the passphrase's line: how the host on
        // Windows keeps the file on Windows while the command runs in its VM
        var piped = file == "-";
        if (call == SignerService.Restore)
        {
            // the copy is sealed under the host's master key: opened here, and the signer takes the records it holds
            string copy;
            try
            {
                copy = piped ? await (input ?? Console.In).ReadToEndAsync(stop) : await File.ReadAllTextAsync(file!, stop);
                request["records"] = new HostSignerCopies(settings, HostMasterKey.For(settings, path)).Open(copy, piped ? "the copy on standard input" : file!);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or HostSettingsException or DbDataKit.Secrets.Store.KeyPermissionException)
            {
                await error.WriteLineAsync($"dbdatakit: the copy cannot be restored: {e.Message}");
                return 1;
            }
        }
        else if (piped && call == SignerService.ReplaceKeys)
        {
            var reader = input ?? Console.In;
            if (await reader.ReadLineAsync(stop) is not { Length: > 0 } given || await reader.ReadToEndAsync(stop) is not { Length: > 0 } sealedText)
            {
                await error.WriteLineAsync("dbdatakit: with -, replace-keys reads the passphrase from the first line of standard input and the export file's text from the rest.");
                return 2;
            }
            request["passphrase"] = given;
            request["sealed"] = sealedText;
        }
        else if (call is SignerService.ExportRoot or SignerService.ReplaceKeys)
        {
            if (call == SignerService.ExportRoot && !piped && File.Exists(file))
            {
                await error.WriteLineAsync($"dbdatakit: {file} is there already; the root is exported once, to a new file.");
                return 1;
            }
            if (call == SignerService.ReplaceKeys)
            {
                try
                {
                    request["sealed"] = await File.ReadAllTextAsync(file!, stop);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    await error.WriteLineAsync($"dbdatakit: the export file {file} cannot be read: {e.Message}");
                    return 1;
                }
            }
            if (await PassphraseAsync(input, error, confirm: call == SignerService.ExportRoot, stop) is not { } passphrase) return 2;
            request["passphrase"] = passphrase;
        }

        using var docker = new DockerApi(settings.Platform);
        if (!await docker.PingAsync(stop))
        {
            await error.WriteLineAsync($"No container platform answers on {settings.Platform}: start Docker (or rootful Podman's socket), or name its socket as `platform` in {HostSettingsFile.Describe(path)}.");
            return 1;
        }
        var platform = new DockerServiceContainers(docker);
        var name = $"{settings.Prefix}-{HostSigner.Service}";
        if (await platform.FindAsync(name, stop) is not { State: ServiceContainerState.Running } found)
        {
            await error.WriteLineAsync(HostSigner.RunsFor(settings)
                ? $"dbdatakit: the signer's container {name} is not running on {settings.Platform}; `dbdatakit status` says why."
                : $"dbdatakit: this machine runs no signer: the signer runs on the machine whose host runs the console.");
            return 1;
        }
        async Task<JsonObject?> AskAsync(JsonObject asked)
        {
            var (code, stdout, stderr) = await platform.ExecAsync(found.Id, [HostContainerSpec.ProgramPath, "signer", "machine"],
                Encoding.UTF8.GetBytes(asked.ToJsonString() + "\n"), stop);
            JsonObject? answer = null;
            try { answer = code == 0 ? JsonNode.Parse(stdout) as JsonObject : null; }
            catch (System.Text.Json.JsonException) { answer = null; }
            if (answer is null)
            {
                await error.WriteLineAsync($"dbdatakit: the signer did not answer the command: {(stderr.Trim() is { Length: > 0 } said ? said : stdout.Trim())}");
                return null;
            }
            if (answer["error"]?.GetValue<string>() is { } refused)
            {
                await error.WriteLineAsync($"dbdatakit: the signer refused: {refused}");
                return null;
            }
            return answer;
        }
        if (await AskAsync(request) is not { } answer) return 1;
        switch (call)
        {
            case SignerService.ForgetRoot:
                await output.WriteLineAsync("The signer no longer holds the suite's root.");
                break;
            case SignerService.ExportPolicy when file == "-":
                await output.WriteAsync(answer["policy"]!.GetValue<string>());
                break;
            case SignerService.ExportPolicy:
                try
                {
                    await File.WriteAllTextAsync(file!, answer["policy"]!.GetValue<string>(), stop);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    await error.WriteLineAsync($"dbdatakit: the policy could not be written to {file}: {e.Message}");
                    return 1;
                }
                await output.WriteLineAsync($"The part of the policy for {args[2]} is in {file}, signed by the suite's policy key. On a machine of that group that cannot reach the console, `dbdatakit policy import {Path.GetFileName(file)}` gives it to the services there.");
                break;
            case SignerService.ExportRoot when piped:
                // the signer keeps the root until whoever writes the file asks it to forget it, with the file's digest
                var piece = answer["sealed"]!.GetValue<string>();
                await output.WriteAsync(piece);
                await error.WriteLineAsync($"The suite's root is on standard output, sealed under the passphrase. Once it is kept, `dbdatakit signer forget-root {SuiteSigner.Digest(piece)}` takes it out of the signer.");
                break;
            case SignerService.ExportRoot:
                // a new file only its owner reads, read back before the signer forgets the root: a file that was not written never costs the root
                var sealedText = answer["sealed"]!.GetValue<string>();
                var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
                if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                try
                {
                    await using (var written = new FileStream(file!, options))
                    {
                        await written.WriteAsync(Encoding.UTF8.GetBytes(sealedText), stop);
                        written.Flush(flushToDisk: true);
                    }
                    if (await File.ReadAllTextAsync(file!, stop) != sealedText) throw new IOException($"{file} does not hold what was written to it.");
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    await error.WriteLineAsync($"dbdatakit: the export file {file} could not be written, so the signer keeps the root: {e.Message}");
                    return 1;
                }
                if (await AskAsync(new JsonObject { ["call"] = SignerService.ForgetRoot, ["digest"] = SuiteSigner.Digest(sealedText) }) is null)
                {
                    await error.WriteLineAsync($"dbdatakit: the root is in {file}, and the signer still holds it too; run `dbdatakit signer forget-root {SuiteSigner.Digest(sealedText)}`.");
                    return 1;
                }
                await output.WriteLineAsync($"The suite's root is in {file}, sealed under the passphrase, and the signer no longer holds it. Keep the file and the passphrase apart, off this machine; `dbdatakit signer replace-keys` reads it.");
                break;
            case SignerService.ReplaceKeys:
                await output.WriteLineAsync($"The signer made a new issuing key, policy key and publisher key under the root {answer["root"]}, and the root signed their key list {answer["key_list"]}. Each server and machine refuses what the old keys sign once it holds the new list, and renews its certificate at its next check: calls between them stop until both ends have renewed, up to ten minutes. Versions signed with the old publisher key stay, and new ones are signed with the new key.");
                break;
            case SignerService.Restore:
                await output.WriteLineAsync($"The signer holds the records of the copy now: policy number {answer["sequence"]}, {answer["issued"]} certificates. A server or machine that holds a higher policy number tells the signer it was restored, and it renews nothing until `dbdatakit signer confirm-restore`; one that joined after the copy joins again.");
                break;
            case SignerService.RevokeConsole:
                var revoked = answer["revoked"] as JsonArray ?? [];
                await output.WriteLineAsync(revoked.Count == 0
                    ? "The signer had issued no current certificate to the console; the console is issued one at its next start."
                    : $"The signer revoked {string.Join(", ", revoked.Select(r => (string?)r))}. Restart the console: it is issued a new certificate, and the next policy lists the old one as revoked.");
                break;
            case SignerService.ConfirmRestore:
                await output.WriteLineAsync(answer["confirmed"]?.GetValue<bool>() == true
                    ? "The signer renews certificates again."
                    : "The signer had not found a restore; nothing changed.");
                break;
            default:
                await output.WriteLineAsync($"root {answer["root"]}{(answer["root_held"]?.GetValue<bool>() == true ? " (the signer still holds it: export it)" : "")}");
                await output.WriteLineAsync($"policy number {answer["sequence"]}{(answer["restored_at"] is { } restored ? $", restore found {restored}: run `dbdatakit signer confirm-restore`" : "")}");
                await output.WriteLineAsync($"certificates {answer["issued"]}, revoked {answer["revoked"]}");
                await output.WriteLineAsync($"publisher key {answer["publisher"]}");
                await output.WriteLineAsync(answer["key_list"] is { } keyList ? $"key list {keyList}" : "key list none: run `dbdatakit signer replace-keys` to make the keys again with one");
                break;
        }
        return 0;
    }

    // a passphrase typed without echo (twice when it is being chosen), or the first line of piped standard input
    private static async Task<string?> PassphraseAsync(TextReader? input, TextWriter error, bool confirm, CancellationToken stop)
    {
        if (input is null && !Console.IsInputRedirected)
        {
            var typed = DbDataKit.Cli.HiddenInput.Read("Passphrase: ");
            if (string.IsNullOrEmpty(typed))
            {
                await error.WriteLineAsync("dbdatakit: no passphrase was typed; nothing done.");
                return null;
            }
            if (confirm && DbDataKit.Cli.HiddenInput.Read("Confirm passphrase: ") != typed)
            {
                await error.WriteLineAsync("dbdatakit: the passphrases do not match; nothing done.");
                return null;
            }
            return typed;
        }
        var line = await (input ?? Console.In).ReadLineAsync(stop);
        if (string.IsNullOrEmpty(line))
        {
            await error.WriteLineAsync("dbdatakit: the passphrase is the first line of standard input, and none came.");
            return null;
        }
        return line;
    }

    // in the signer's container: its secret store under the key the host gives the container, its records, and its two sockets
    // the trust domain the host's settings name (--trust-domain), written into the root the signer makes at its first start
    private static async Task<int> SignerServeAsync(string[] args, TextWriter output, TextWriter error, CancellationToken stop)
    {
        if (Environment.GetEnvironmentVariable(HostApiProtocol.VariableName) is not { Length: > 0 } endpoint)
        {
            await error.WriteLineAsync($"dbdatakit: signer serve runs in the signer's container, which the host starts with {HostApiProtocol.VariableName}.");
            return 2;
        }
        var at = Array.IndexOf(args, HostSigner.TrustDomainOption);
        var trustDomain = at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
        if (trustDomain is not null && DbDataKit.Trust.SuiteTrustDomain.Problem(trustDomain) is { } problem)
        {
            await error.WriteLineAsync($"dbdatakit: the signer could not start: {problem}.");
            return 2;
        }
        var data = ServiceContainerSpec.DataPath;
        try
        {
            using var store = OpenSignerStore(endpoint);
            using var signer = new SuiteSigner(store, store, Path.Combine(data, SignerService.RecordsFolder), trustDomain: trustDomain);
            await SignerService.ServeAsync(signer, HostSigner.SocketPath, HostSigner.MachineSocketPath, message => output.WriteLine(message), stop);
            return 0;
        }
        catch (Exception e) when (e is SecretStoreException or KeyPermissionException or IOException or UnauthorizedAccessException or InvalidDataException or SocketException)
        {
            await error.WriteLineAsync($"dbdatakit: the signer could not start: {e.Message}");
            return 1;
        }
    }

    // the signer's secret store in its folder, under the key its host gives its container
    private static EncryptedFileSecretStore OpenSignerStore(string endpoint)
    {
        var data = ServiceContainerSpec.DataPath;
        var keys = SecretKeys.Open(data, new SecretKeyOptions(), new HostKeyProtector(endpoint, Encoding.UTF8.GetBytes(SignerService.Purpose)));
        return new EncryptedFileSecretStore(SecretKeys.StoreDirectory(data), keys);
    }

    // in a helper container of the signer's image, during `dbdatakit key rotate`: the signer's data keys written again under the key the host gives now
    private static async Task<int> SignerRewrapAsync(TextWriter output, TextWriter error)
    {
        if (Environment.GetEnvironmentVariable(HostApiProtocol.VariableName) is not { Length: > 0 } endpoint)
        {
            await error.WriteLineAsync($"dbdatakit: signer rewrap-keys runs in a container of the signer's, which the host starts with {HostApiProtocol.VariableName}.");
            return 2;
        }
        try
        {
            using var store = OpenSignerStore(endpoint);
            await output.WriteLineAsync($"wrote {store.RewrapKeys()} key(s) again under the key ring's protection");
            return 0;
        }
        catch (Exception e) when (e is SecretStoreException or KeyPermissionException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            await error.WriteLineAsync($"dbdatakit: the signer's key ring could not be written again: {e.Message}");
            return 1;
        }
    }

    // in the signer's container: one command line from standard input to the signer's machine socket, and its answer to standard output
    private static async Task<int> SignerMachineAsync(TextReader input, TextWriter output, TextWriter error, CancellationToken stop)
    {
        var line = await input.ReadLineAsync(stop);
        if (string.IsNullOrEmpty(line))
        {
            await error.WriteLineAsync("dbdatakit: signer machine takes one command line on standard input.");
            return 2;
        }
        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(HostSigner.MachineSocketPath), stop);
            await using var stream = new NetworkStream(socket, ownsSocket: false);
            var lines = new SignerLines(stream, SignerService.MaxMachineLine);
            await lines.WriteAsync(line, stop);
            await output.WriteLineAsync(await lines.ReadAsync(stop) ?? "");
            return 0;
        }
        catch (Exception e) when (e is IOException or SocketException or InvalidDataException)
        {
            await error.WriteLineAsync($"dbdatakit: the signer of the host service on `{ServicePaths.ThisMachine}` does not answer the machine's commands in its container: {e.Message}");
            return 1;
        }
    }
}
