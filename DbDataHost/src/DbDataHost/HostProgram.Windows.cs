using System.Runtime.Versioning;
using System.Text;
using DbDataKit.Host;
using DbDataKit.Signer;
using DbDataKit.Host.Front;
using DbDataKit.Hosting.WindowsService;
using DbDataKit.VmKeeper;
using Microsoft.Extensions.Logging;

namespace DbDataHost;

public static partial class HostProgram
{
    /// <summary>The Windows service the host runs as, and the source it writes to the Application event log under.</summary>
    public const string WindowsServiceName = "DbDataKit";

    // how long the guest has to shut down when the service stops, and how long the stop waits in all before it gives up on Hyper-V
    private static readonly TimeSpan VmStopGrace = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan VmStopLimit = TimeSpan.FromMinutes(3);
    // how long the start waits for the channel of a VM that has just started, and how often the front asks the host inside for its plan again
    private static readonly TimeSpan ChannelWait = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan PlanInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan CertificateInterval = TimeSpan.FromHours(1);

    /// <summary>The commands the host on Windows runs itself; every other command is passed to the host in the VM.</summary>
    internal static readonly IReadOnlySet<string> WindowsOwnCommands = new HashSet<string>(StringComparer.Ordinal) { "serve", "check", "status", "service", "upgrade" };

    /// <summary>
    /// The host on Windows, whose services run in the VM keeper's VM (<c>platform: vm</c>): <c>serve</c> starts the VM, serves the front and stops
    /// the VM when it stops; <c>service install</c> makes the VM and registers the Windows service; <c>status</c> prints the VM and the host
    /// inside's status; every other command is the host inside's, passed through the keeper's channel.
    /// Design: docs/host-service.md#on-windows-in-the-vm-keepers-vm
    /// </summary>
    [SupportedOSPlatform("windows")]
    [DbDataKit.Failures.FailureEdge("the host's windows command, before it exits")]
    private static async Task<int> WindowsAsync(string[] args, TextWriter output, TextWriter error, TextReader? input, CancellationToken stop, ILoggerFactory? logging, ReleaseTrust trust)
    {
        var path = HostSettingsFile.MachineDefaultPath;
        var words = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            // what follows -- is the command of the host in the VM, passed on as it is
            if (args[i] == "--")
            {
                words.AddRange(args[i..]);
                break;
            }
            if (args[i] == "--settings" && i + 1 < args.Length) path = args[++i];
            else words.Add(args[i]);
        }
        if (words.Count == 0)
        {
            await error.WriteLineAsync($"dbdatakit: name a command. {Usage}");
            return 2;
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
        if (!settings.OnVm)
        {
            await error.WriteLineAsync($"{path}: on Windows the host runs its services in the VM keeper's VM, with `platform: {HostSettings.VmPlatform}`; the platform named, {settings.Platform}, is a Linux socket.");
            return 1;
        }
        var keeper = new VmKeeper(settings.VmFolder, new HyperVVirtualMachines());
        try
        {
            switch (words[0])
            {
                case "service":
                    return await WindowsServiceCommandAsync(words, settings, path, keeper, input, output, error, stop, trust);
                case "check":
                    keeper.Read();
                    await output.WriteLineAsync($"The settings in {HostSettingsFile.Describe(path)} are right, and the VM keeper's VM is in {settings.Describe(settings.VmFolder)}.");
                    return 0;
                case "status":
                {
                    var (record, running) = await keeper.StatusAsync(stop);
                    await output.WriteLineAsync($"{"vm",-10} {record.Name}, {(running ? "running" : "stopped")}, {record.Os} {record.System.Version}, the host's release {record.Release}, in {keeper.Folder}");
                    if (!running) return 0;
                    return await PassAsync(keeper, ["status"], input, output, error, stop);
                }
                case "serve":
                {
                    using var ownLogging = logging is null ? OwnLogging(LogLevel.Information) : null;
                    return await ServeOnVmAsync(settings, keeper, logging ?? ownLogging!, stop);
                }
                case "upgrade":
                    return await WindowsUpgradeAsync(words, keeper, input, output, error, stop, trust.For(settings));
                case "signer" when words.Count > 2 && words[1] is SignerService.ExportRoot or SignerService.ReplaceKeys && words[2] != "-":
                    return await WindowsSignerFileAsync(words, keeper, input, output, error, stop);
                case "signer" when words.Count > 2 && words[1] == SignerService.Restore && words[2] != "-":
                {
                    // a copy of the signer's records, read here and given to the host in the VM on its standard input
                    string copy;
                    try
                    {
                        copy = await File.ReadAllTextAsync(words[2], stop);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        await error.WriteLineAsync($"dbdatakit: the copy {words[2]} cannot be read: {e.Message}");
                        return 1;
                    }
                    return await PassAsync(keeper, [words[0], words[1], "-", .. words.Skip(3)], new StringReader(copy), output, error, stop);
                }
                case "policy" when words.Count > 2 && words[1] == "import" && words[2] != "-":
                {
                    // a part of the policy, read here and given to the host in the VM on its standard input
                    string part;
                    try
                    {
                        part = await File.ReadAllTextAsync(words[2], stop);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        await error.WriteLineAsync($"dbdatakit: the policy {words[2]} cannot be read: {e.Message}");
                        return 1;
                    }
                    return await PassAsync(keeper, [words[0], words[1], "-", .. words.Skip(3)], new StringReader(part), output, error, stop);
                }
                default:
                    return await PassAsync(keeper, words, input, output, error, stop);
            }
        }
        catch (VmKeeperException e)
        {
            await error.WriteLineAsync(e.Message);
            return 1;
        }
    }

    /// <summary>
    /// Runs <paramref name="words"/> in the host in the VM and prints its answer. A command that asks for a secret is asked here, without echo, when
    /// this program has a terminal: the host in the VM has none and reads the first line of its standard input instead.
    /// </summary>
    private static async Task<int> PassAsync(VmKeeper keeper, IReadOnlyList<string> words, TextReader? input, TextWriter output, TextWriter error, CancellationToken stop)
    {
        var (piped, asked) = await InputForAsync(words, input, error, stop);
        if (!asked) return 1;
        await output.FlushAsync(stop);
        await error.FlushAsync(stop);
        await using var standardOutput = new WriterStream(output);
        await using var standardError = new WriterStream(error);
        try
        {
            return await keeper.RunAsync(words, piped, standardOutput, standardError, TimeSpan.Zero, stop);
        }
        finally
        {
            if (piped is not null) await piped.DisposeAsync();
        }
    }

    /// <summary>
    /// The standard input to pass with <paramref name="words"/>: the secret the command asks for, asked here without echo when this program has a
    /// terminal, or what is piped in. False when the person typed nothing, or two entries that differ.
    /// </summary>
    private static async Task<(Stream? Piped, bool Asked)> InputForAsync(IReadOnlyList<string> words, TextReader? input, TextWriter error, CancellationToken stop)
    {
        if (input is null && !Console.IsInputRedirected && DbDataKit.Cli.HiddenInput.HasTerminal && SecretPrompt(words) is { } prompt)
        {
            var typed = DbDataKit.Cli.HiddenInput.Read(prompt.Ask);
            if (string.IsNullOrEmpty(typed)) return (null, false);
            if (prompt.Confirm && DbDataKit.Cli.HiddenInput.Read("Confirm: ") != typed)
            {
                await error.WriteLineAsync("dbdatakit: the two entries differ.");
                return (null, false);
            }
            return (new MemoryStream(Encoding.UTF8.GetBytes(typed + "\n")), true);
        }
        if (input is not null) return (new MemoryStream(Encoding.UTF8.GetBytes(await input.ReadToEndAsync(stop))), true);
        return (Console.IsInputRedirected ? Console.OpenStandardInput() : null, true);
    }

    private const string WindowsUpgradeUsage =
        "Usage: dbdatakit upgrade --release <zip> --release-file images.json --release-file SHA256SUMS --release-file release.sigstore.json [--load-images <archive>]... [--gvisor <gVisor's archive>] [--trust-release-commit <commit>]... [--settings <file>]\n" +
        "       dbdatakit upgrade rollback [--admin <login>] [--settings <file>]";

    /// <summary>
    /// <c>upgrade</c> on Windows, with the service DbDataKit stopped: <c>upgrade --release</c> moves the host in the VM to a release through the VM's
    /// seed disk (<see cref="VmKeeper.UpgradeReleaseAsync"/>), and <c>upgrade rollback</c> goes back from it through the channel, the host handing
    /// back to its image of before (<see cref="VmKeeper.RollbackReleaseAsync"/>). Each leaves the VM running with its host started, for the service's
    /// next start to serve.
    /// Design: docs/host-service.md#upgrade-the-host-in-the-vm
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static async Task<int> WindowsUpgradeAsync(List<string> words, VmKeeper keeper, TextReader? input, TextWriter output, TextWriter error, CancellationToken stop, ReleaseTrust trust)
    {
        var verb = words.Count > 1 && !words[1].StartsWith("--", StringComparison.Ordinal) ? words[1] : "";
        if (verb is "finish")
        {
            await error.WriteLineAsync("dbdatakit: on Windows the upgrade is kept from the console's Bindings page, \"What the host runs\" (Keep the upgrade): " +
                "the host in the VM drops its way back while it serves.");
            return 2;
        }
        if (verb is not ("" or "rollback"))
        {
            await error.WriteLineAsync($"dbdatakit: upgrade takes --release, or rollback.\n{WindowsUpgradeUsage}");
            return 2;
        }
        string? zip = null, admin = null, gvisor = null;
        var files = new List<string>();
        var archives = new List<string>();
        var trusted = new List<string>();
        for (var i = verb.Length == 0 ? 1 : 2; i < words.Count; i++)
        {
            var value = i + 1 < words.Count ? words[i + 1] : null;
            switch (words[i])
            {
                case "--release" when verb.Length == 0 && value is not null && zip is null: zip = value; i++; break;
                case "--release-file" when verb.Length == 0 && value is not null: files.Add(value); i++; break;
                case "--load-images" when verb.Length == 0 && value is not null: archives.Add(value); i++; break;
                case "--gvisor" when verb.Length == 0 && value is not null && gvisor is null: gvisor = value; i++; break;
                case "--trust-release-commit" when verb.Length == 0 && value is not null: trusted.Add(value); i++; break;
                case "--admin" when verb == "rollback" && value is not null && admin is null: admin = value; i++; break;
                case "--images" when verb.Length == 0:
                    await error.WriteLineAsync("dbdatakit: on Windows, upgrade takes the host's release zip and its files, which the VM installs from its seed disk: " +
                        $"--release dbdatakit-v<version>-linux-x64.zip --release-file images.json --release-file SHA256SUMS --release-file release.sigstore.json.\n{WindowsUpgradeUsage}");
                    return 2;
                default:
                    await error.WriteLineAsync($"dbdatakit: '{words[i]}' is not an option of upgrade{(verb.Length == 0 ? "" : " " + verb)}, or it is given twice or without its value.\n{WindowsUpgradeUsage}");
                    return 2;
            }
        }
        if (verb.Length == 0 && zip is null)
        {
            await error.WriteLineAsync($"dbdatakit: upgrade needs --release, the host's release zip.\n{WindowsUpgradeUsage}");
            return 2;
        }
        // the seed disk changes only while the VM is off, and the service would start the VM again: it is stopped first
        var scm = new WindowsServiceControlManager();
        if (scm.GetConfig(WindowsServiceName) is not null && scm.QueryStatus(WindowsServiceName).State != ServiceRunState.Stopped)
        {
            await error.WriteLineAsync($"dbdatakit: the service {WindowsServiceName} runs; stop it first (`Stop-Service {WindowsServiceName}`), then run the command again. " +
                "The upgrade shuts the VM down, and the services stop until it has started them again.");
            return 1;
        }
        var name = keeper.Read().Name;
        if (verb == "rollback")
        {
            var options = admin is null ? new List<string>() : ["--admin", admin];
            var (piped, asked) = await InputForAsync(["upgrade", "rollback", .. options], input, error, stop);
            if (!asked) return 1;
            await output.WriteLineAsync($"The host in the VM {name} rolls back, and hands over to its host image of before.");
            await output.FlushAsync(stop);
            await using var standardOutput = new WriterStream(output);
            await using var standardError = new WriterStream(error);
            var before = keeper.Read().Release;
            try
            {
                await StartVmAsync(keeper, stop);
                var (record, report, code) = await keeper.RollbackReleaseAsync(options, piped, standardOutput, standardError, stop);
                if (code != 0)
                {
                    await error.WriteLineAsync($"dbdatakit: the host in the VM {name} did not roll back, and nothing changed; it runs release {before} as before. The VM runs; start the service: Start-Service {WindowsServiceName}");
                    return code;
                }
                await output.WriteLineAsync($"Rolled the host in the VM {name} back from release {before} to {record.Release}. The VM runs; start the service: Start-Service {WindowsServiceName}");
                return report!.Outcome == "failed" ? 1 : 0;
            }
            finally
            {
                if (piped is not null) await piped.DisposeAsync();
            }
        }
        var version = ReleaseZipName().Match(Path.GetFileName(zip!)) is { Success: true } match
            ? match.Groups[1].Value
            : throw new VmKeeperException($"{zip} is not named as the host's release zip is (dbdatakit-v<version>-linux-x64.zip).");
        var commits = TrustedCommits(trusted);
        var release = new DbDataKit.VmKeeper.HostRelease(version, zip!, files, commits);
        CheckRelease(release, trust.WithCommits(commits));
        var from = keeper.Read().Release;
        await output.WriteLineAsync($"The VM {name} shuts down, and starts again on a seed disk of release {version}; the host in it applies the release by an upgrade and a handover. This takes a few minutes.");
        await output.FlushAsync(stop);
        var (upgraded, seed) = await keeper.UpgradeReleaseAsync(release, archives, VmStopGrace, stop, gvisor ?? GvisorBesideProgram(AppContext.BaseDirectory));
        await output.WriteAsync(seed.Log);
        if (seed.Outcome == "upgraded")
        {
            await output.WriteLineAsync($"Upgraded the host in the VM {name} from release {from} to {upgraded.Release}: the host moved to the release's host image by a handover, and its services to the release's images, with a way back. " +
                $"`dbdatakit upgrade rollback` goes back. The VM runs; start the service: Start-Service {WindowsServiceName}");
            return 0;
        }
        await error.WriteLineAsync($"dbdatakit: the VM {name} did not move to release {version}, and its host runs release {upgraded.Release}: the seed's output above says why. " +
            $"The VM runs; start the service: Start-Service {WindowsServiceName}");
        return 1;
    }

    // starts the VM unless it runs: the service's stop shut it down
    [SupportedOSPlatform("windows")]
    private static async Task StartVmAsync(VmKeeper keeper, CancellationToken stop)
    {
        if (!await new HyperVVirtualMachines().IsRunningAsync(keeper.Machine(keeper.Read()), stop)) await keeper.StartAsync(stop);
    }

    /// <summary>What a command of the host in the VM asks for without echo, which the host on Windows asks the person for: null when it asks nothing.</summary>
    /// <summary>
    /// <c>signer export-root|replace-keys &lt;file&gt;</c> on Windows: the file is on Windows and the signer in the VM, so the command runs in the VM
    /// with <c>-</c>, the root's export written to the file here and a replacement's file read from here.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static async Task<int> WindowsSignerFileAsync(IReadOnlyList<string> words, VmKeeper keeper, TextReader? input, TextWriter output, TextWriter error, CancellationToken stop)
    {
        var file = words[2];
        string[] passed = [words[0], words[1], "-", .. words.Skip(3)];
        var export = words[1] == SignerService.ExportRoot;
        if (export && File.Exists(file))
        {
            await error.WriteLineAsync($"dbdatakit: {file} is there already; the root is exported once, to a new file.");
            return 1;
        }
        var (piped, asked) = await InputForAsync(words, input, error, stop);
        if (!asked) return 1;
        if (!export)
        {
            // the passphrase's line, then the export file's text
            using var passphrase = new StreamReader(piped ?? Stream.Null);
            var line = await passphrase.ReadLineAsync(stop);
            string text;
            try
            {
                text = await File.ReadAllTextAsync(file, stop);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                await error.WriteLineAsync($"dbdatakit: the export file {file} cannot be read: {e.Message}");
                return 1;
            }
            return await PassAsync(keeper, passed, new StringReader(line + "\n" + text), output, error, stop);
        }
        var exported = new StringWriter();
        // the host in the VM says on standard error how to forget the root; this command does that itself once the file is kept
        var code = await PassAsync(keeper, passed, piped is null ? null : new StreamReader(piped), exported, TextWriter.Null, stop);
        if (code != 0)
        {
            await error.WriteLineAsync("dbdatakit: the signer in the VM did not export the root; it still holds it.");
            return code;
        }
        var sealedText = exported.ToString();
        try
        {
            await using (var written = new FileStream(file, FileMode.CreateNew, FileAccess.Write))
                await written.WriteAsync(Encoding.UTF8.GetBytes(sealedText), stop);
            if (await File.ReadAllTextAsync(file, stop) != sealedText) throw new IOException($"{file} does not hold what was written to it.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync($"dbdatakit: the export file {file} could not be written, so the signer keeps the root: {e.Message}");
            return 1;
        }
        var digest = SuiteSigner.Digest(sealedText);
        if (await PassAsync(keeper, ["signer", SignerService.ForgetRoot, digest], null, TextWriter.Null, error, stop) != 0)
        {
            await error.WriteLineAsync($"dbdatakit: the root is in {file}, and the signer still holds it too; run `dbdatakit signer forget-root {digest}`.");
            return 1;
        }
        await output.WriteLineAsync($"The suite's root is in {file}, sealed under the passphrase, and the signer no longer holds it. Keep the file and the passphrase apart, off this machine; `dbdatakit signer replace-keys` reads it.");
        return 0;
    }

    internal static (string Ask, bool Confirm)? SecretPrompt(IReadOnlyList<string> words)
    {
        string[] all = [.. words];
        var admin = Array.IndexOf(all, "--admin");
        if (admin >= 0 && admin + 1 < all.Length) return ($"Password of {all[admin + 1]}: ", false);
        var token = Array.IndexOf(all, "--token");
        return all switch
        {
            ["key", "export", ..] => ("Passphrase for the exported master key: ", true),
            ["key", "import", ..] => ("Passphrase of the exported master key: ", false),
            ["signer", SignerService.ExportRoot, ..] => ("Passphrase for the exported root: ", true),
            ["signer", SignerService.ReplaceKeys, ..] => ("Passphrase of the exported root: ", false),
            ["state", "password", var service, ..] => ($"Password of the {service}'s state login: ", true),
            ["join", ..] when token >= 0 && token + 1 < all.Length && all[token + 1] == "-" => ("Join token: ", false),
            ["secret", .. var rest] when DbDataKit.Secrets.Cli.SecretCli.PromptFor(rest) is { } ask => (ask.Prompt, ask.Confirm),
            // a service's own secret command (`runner secret set ...`), passed on as the console's is
            [var service, "secret", .. var rest] when DbDataKit.Hosting.Startup.SuiteServices.All.Any(s => s.ShortName == service) && DbDataKit.Secrets.Cli.SecretCli.PromptFor(rest) is { } ask
                => (ask.Prompt, ask.Confirm),
            _ => ((string, bool)?)null,
        };
    }

    /// <summary>
    /// <c>serve</c> on Windows: starts the VM unless it runs, waits for the host inside to answer, serves the front to its services' listeners at the
    /// VM's address until it is stopped, then asks the guest to shut down and waits a bounded time for Hyper-V to turn the VM off.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static async Task<int> ServeOnVmAsync(HostSettings settings, VmKeeper keeper, ILoggerFactory logging, CancellationToken stop)
    {
        var log = logging.CreateLogger("DbDataKit.Host");
        var platform = new HyperVVirtualMachines();
        var record = keeper.Read();
        var machine = keeper.Machine(record);
        Task? relay = null;
        using var relayStop = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var startedVm = !await platform.IsRunningAsync(machine, stop);
        if (!startedVm)
            log.LogInformation("The VM {Name} runs already; the host serves its front.", record.Name);
        else
        {
            await keeper.StartAsync(stop);
            log.LogInformation("The host started the VM {Name} ({Os} {Version}).", record.Name, record.Os, record.System.Version);
        }
        try
        {
            var plan = await PlanAsync(keeper, ChannelWait, stop);
            // the host in the VM's own record (each container's start, stop, crash and image change) goes into this service's event log too
            relay = RelayJournalAsync(keeper, logging.CreateLogger("DbDataKit.Host.Vm"), startedVm, relayStop.Token);
            var address = platform.Address(machine) ?? throw new VmKeeperException($"Hyper-V gives the VM {record.Name} no address on the keeper's network.");
            var routes = FrontRoutes.Of(plan.Settings(settings), (_, listener) => new Uri($"https://{address}:{listener.Port}/"));
            var web = routes.Where(r => !r.Tunnel).Select(r => r.Port).ToList();
            if (web.Count > 0 && settings.Front.Count == 0)
                throw new FrontException($"The services publish {string.Join(", ", web)}, which the front serves over TLS, and the settings name no certificate: list the names the front answers on under `front:`.");
            FrontFirewall.Allow(routes.Select(r => r.Port));
            var bound = web.Count > 0 ? FrontCertificates.Bind(settings.Front, web, DateTimeOffset.UtcNow) : new Dictionary<string, string>();
            var current = plan;
            var front = WindowsFront.Build(new FrontOptions { Routes = routes, Key = service => current.KeysOf(service)[0] }, logging);
            await front.StartAsync(stop);
            log.LogInformation("The front answers on {Ports} and forwards to the VM at {Address}.", string.Join(", ", routes.Select(r => $"{r.Port} ({r.Service} {r.Listener})")), address);
            try
            {
                var certificatesChecked = DateTimeOffset.UtcNow;
                using var timer = new PeriodicTimer(PlanInterval);
                while (await timer.WaitForNextTickAsync(stop))
                {
                    try
                    {
                        current = await PlanAsync(keeper, TimeSpan.Zero, stop);
                    }
                    catch (Exception e) when (e is VmKeeperException or HostSettingsException or IOException)
                    {
                        // recovery: the front keeps the keys it has
                        log.LogWarning(e, "The host could not ask the host in the VM for the front's keys; the front keeps the keys it has.");
                    }
                    if (web.Count > 0 && DateTimeOffset.UtcNow - certificatesChecked >= CertificateInterval)
                    {
                        certificatesChecked = DateTimeOffset.UtcNow;
                        try
                        {
                            var now = settings.Front.ToDictionary(n => n.Name, n => FrontCertificates.Find(n.Certificate, DateTimeOffset.UtcNow).Thumbprint, StringComparer.OrdinalIgnoreCase);
                            if (now.Any(n => bound.GetValueOrDefault(n.Key) != n.Value))
                            {
                                bound = FrontCertificates.Bind(settings.Front, web, DateTimeOffset.UtcNow);
                                log.LogInformation("The front serves the renewed certificates: {Certificates}.", string.Join(", ", bound.Select(b => $"{b.Key} {b.Value}")));
                            }
                        }
                        catch (FrontException e)
                        {
                            // recovery: the front serves the certificates it has
                            log.LogWarning(e, "The front could not check its certificates; it serves the ones it has.");
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                // the service stops
            }
            finally
            {
                await front.StopAsync(CancellationToken.None);
                await front.DisposeAsync();
            }
        }
        finally
        {
            // the relay ends before the VM's shutdown, whether the service stops or the front failed
            await relayStop.CancelAsync();
            if (relay is not null) await relay;
            await StopVmAsync(keeper, platform, machine, record.Name, log);
        }
        return 0;
    }

    /// <summary>
    /// Stops the VM within <see cref="VmStopLimit"/>: the guest is asked to shut down and given <see cref="VmStopGrace"/>, then turned off once Hyper-V
    /// has lost its heartbeat. A guest that still runs is left running (Windows shuts it down with itself), and a Hyper-V that does not turn the VM off
    /// in that time leaves it as it is; the log says so and what Hyper-V reports of it.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static async Task StopVmAsync(VmKeeper keeper, IVirtualMachines platform, VirtualMachine machine, string name, ILogger log)
    {
        var stopping = keeper.StopAsync(VmStopGrace, force: false, CancellationToken.None);
        try
        {
            if (await Task.WhenAny(stopping, Task.Delay(VmStopLimit)) == stopping)
            {
                var stopped = await stopping;
                log.LogInformation(stopped == VmStopped.ShutDown ? "The VM {Name} shut down." : "The VM {Name} shut down and was turned off, since it was not off {Grace} later.", name, VmStopGrace);
                return;
            }
            log.LogError("Hyper-V did not turn the VM {Name} off within {Limit} of the host's request to shut it down. The host stops and leaves the VM as Hyper-V has it; " +
                "Hyper-V's own event logs (Microsoft-Windows-Hyper-V-Worker-Admin, -VMMS-Admin) say more, and a restart of Windows ends it.", name, VmStopLimit);
        }
        catch (VmKeeperException e)
        {
            // recovery: the host stops and leaves the VM as it is
            log.LogError(e, "The VM {Name} did not stop when the host asked its guest to shut down: {Reason} The host stops and leaves the VM as it is; " +
                "Hyper-V's own event logs (Microsoft-Windows-Hyper-V-Worker-Admin, -VMMS-Admin) say more, and Windows shuts the VM down with itself.", name, e.Message);
        }
        var running = platform.IsRunningAsync(machine, CancellationToken.None);
        log.LogError("Hyper-V reports the VM {Name} as {State}.", name,
            await Task.WhenAny(running, Task.Delay(TimeSpan.FromSeconds(20))) == running ? (await running ? "not off" : "off") : "nothing: it did not answer within 20 seconds");
    }

    /// <summary>The host inside's plan for the front (<c>front show</c>), asked through the channel; with a <paramref name="wait"/>, a channel that does not answer yet is tried again.</summary>
    private static async Task<HostFrontPlan> PlanAsync(VmKeeper keeper, TimeSpan wait, CancellationToken stop)
    {
        var deadline = DateTime.UtcNow + wait;
        while (true)
        {
            using var said = new MemoryStream();
            using var problem = new MemoryStream();
            var code = await keeper.RunAsync(["front", "show"], null, said, problem, deadline - DateTime.UtcNow is var left && left > TimeSpan.Zero ? left : TimeSpan.Zero, stop);
            if (code == 0) return HostFrontPlan.Parse(Encoding.UTF8.GetString(said.ToArray()));
            // the host inside answers before its master key is made at its first start: it is tried again until the wait is over
            if (DateTime.UtcNow >= deadline)
                throw new VmKeeperException($"The host in the VM answered `front show` with exit code {code}: {Encoding.UTF8.GetString(problem.ToArray()).Trim()}");
            await Task.Delay(TimeSpan.FromSeconds(5), stop);
        }
    }

    /// <summary>
    /// <c>service install</c> on Windows: makes the VM in the host's folder from the options of <c>vm create</c> when there is none, registers the
    /// Windows service DbDataKit that runs <c>serve</c>, and starts it. <c>service uninstall</c> stops and removes the service and the front's firewall
    /// rules and certificate bindings, and keeps the VM with its data.
    /// </summary>
    [SupportedOSPlatform("windows")]
    private static async Task<int> WindowsServiceCommandAsync(List<string> words, HostSettings settings, string path, VmKeeper keeper, TextReader? input, TextWriter output, TextWriter error, CancellationToken stop, ReleaseTrust trust)
    {
        const string usage = ServiceUsage;
        if (words.Count < 2 || words[1] is not ("install" or "uninstall"))
        {
            await error.WriteLineAsync("dbdatakit: on Windows, service takes install or uninstall.\n" + usage);
            return 2;
        }
        var scm = new WindowsServiceControlManager();
        if (words[1] == "uninstall")
        {
            await new ServiceProvisioner(scm).UninstallAsync(WindowsServiceName, VmStopLimit + TimeSpan.FromMinutes(1), eventLogSource: WindowsServiceName);
            var ports = FrontPorts();
            FrontFirewall.Remove(ports);
            if (settings.Front.Count > 0) FrontCertificates.Unbind(settings.Front, ports);
            await output.WriteLineAsync($"Removed the service {WindowsServiceName} and the front's firewall rules; the VM and its data stay in {settings.Describe(settings.VmFolder)}.");
            return 0;
        }
        var (refused, joined) = await ServiceVmAsync(words, settings, keeper,
            () =>
            {
                Directory.CreateDirectory(settings.Folders);
                // the host's folder holds the VM's disks and the key of its channel: only SYSTEM and the administrators reach it
                DbDataKit.Security.Acl.AclHelper.Restrict(settings.Folders, ["SYSTEM", "Administrators"]);
            }, input, output, error, stop, trust);
        if (refused is { } code) return code;
        // under `dotnet dbdatakit.dll` (a build for another system has no .exe) the service starts it the same way
        var program = Environment.ProcessPath ?? throw new VmKeeperException("The program's own path is not known, so the service cannot be registered.");
        var underDotnet = string.Equals(Path.GetFileName(program), "dotnet.exe", StringComparison.OrdinalIgnoreCase);
        string[] serve = ["serve", "--settings", Path.GetFullPath(path)];
        new ServiceProvisioner(scm).Install(KeeperServiceSpec(program, underDotnet, serve));
        if (joined != 0)
        {
            await error.WriteLineAsync($"dbdatakit: the machine did not join (above). The service {WindowsServiceName} is registered and not started, and the VM is shut down with no service started: " +
                "run `Start-Service DbDataKit`, then `dbdatakit join ...` with a new command from the console.");
            return joined;
        }
        scm.Start(WindowsServiceName);
        await output.WriteLineAsync($"Registered and started the service {WindowsServiceName}, writing to the Application event log as {WindowsServiceName}. `dbdatakit status` shows the services once they run.");
        return 0;
    }

    private const string ServiceUsage = "Usage: dbdatakit service install [--settings <file>] [<the options of vm create but --folder>] [-- join <the console's join command>]\n" +
        "       (without --release, the release beside this program: the Scoop package carries its Linux zip, SHA256SUMS, release.sigstore.json and images.json;\n" +
        "        without --gvisor, gVisor's archive beside this program, which the Scoop package downloads from gVisor's own address)\n       dbdatakit service uninstall [--settings <file>]";

    /// <summary>
    /// What <c>service install</c> does before the Windows service is registered, apart from the Windows parts so that it runs over a stand-in VM platform: reads the options and the command after
    /// <c>--</c>, prepares the host's folder (<paramref name="prepare"/>), makes the VM when there is none, and has its host join a console when asked. <c>Refused</c> is the exit code of a command
    /// line that is not one, or of a token that was not typed, and ends the install; else <c>Joined</c> is the join's exit code (0 with no join).
    /// </summary>
    internal static async Task<(int? Refused, int Joined)> ServiceVmAsync(IReadOnlyList<string> words, HostSettings settings, VmKeeper keeper, Action prepare,
        TextReader? input, TextWriter output, TextWriter error, CancellationToken stop, ReleaseTrust trust)
    {
        const string usage = ServiceUsage;
        var single = new Dictionary<string, string>(StringComparer.Ordinal);
        var many = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var join = new List<string>();
        for (var i = 2; i < words.Count; i++)
        {
            if (words[i] == "--")
            {
                join = words.Skip(i + 1).ToList();
                if (join.Count == 0 || join[0] != "join")
                {
                    await error.WriteLineAsync($"dbdatakit: {JoinAfterDashes}\n" + usage);
                    return (2, 0);
                }
                break;
            }
            if (i + 1 < words.Count && VmCreateSingles.Contains(words[i]) && !single.ContainsKey(words[i])) single[words[i]] = words[++i];
            else if (i + 1 < words.Count && VmCreateRepeated.Contains(words[i])) (many.TryGetValue(words[i], out var list) ? list : many[words[i]] = []).Add(words[++i]);
            else
            {
                await error.WriteLineAsync($"dbdatakit: '{words[i]}' is not an option of service install, or it is given twice or without its value.\n" + usage);
                return (2, 0);
            }
        }
        prepare();
        var joined = 0;
        if (File.Exists(Path.Combine(settings.VmFolder, VmKeeper.RecordFileName)))
        {
            if (join.Count > 0)
                throw new VmKeeperException($"The VM in {settings.Describe(settings.VmFolder)} is there already, so the command after -- is for a new one. A host that runs joins a console with `dbdatakit join`.");
            if (single.Count + many.Count > 0)
                throw new VmKeeperException($"The VM in {settings.Describe(settings.VmFolder)} is there already, and the install was given the options of a new one ({string.Join(", ", single.Keys.Concat(many.Keys))}). " +
                    "Install without them to keep the VM, or upgrade its system with `dbdatakit vm upgrade`.");
            await output.WriteLineAsync($"Kept the VM {keeper.Read().Name} in {settings.Describe(settings.VmFolder)}.");
        }
        else
        {
            UseReleaseBesideProgram(AppContext.BaseDirectory, single, many);
            var made = VmCreateOf("service install", single, many, trust) with { JoinPending = join.Count > 0 };
            // a token asked for is asked before the VM is made, so the person types once and waits
            var (piped, asked) = join.Count == 0 ? (null, true) : await InputForAsync(join, input, error, stop);
            if (!asked) return (1, 0);
            var record = await keeper.CreateAsync(made, stop);
            await output.WriteLineAsync($"Made the VM {record.Name} in {keeper.Folder}: {record.Os} {record.System.Version}, {record.Cpus} CPUs, {record.MemoryMib} MiB, a data disk of {record.DataGib} GiB, the host's release {record.Release}.");
            if (join.Count > 0) joined = await JoinInVmAsync(keeper, join, piped, output, error, stop);
        }
        return (null, joined);
    }

    /// <summary>
    /// The release the Scoop package puts beside the program (the Linux zip with <c>SHA256SUMS</c>, <c>release.sigstore.json</c> and
    /// <c>images.json</c>), which <c>service install</c> takes for <c>--release</c> and its files when it is given neither. A release the options name is
    /// used as given, with the files they name. Several release zips beside the program are refused, since the program cannot tell which one is its own.
    /// gVisor's archive beside the program is taken for <c>--gvisor</c> when that is not given (<see cref="GvisorBesideProgram"/>).
    /// Design: docs/host-service.md#install
    /// </summary>
    internal static void UseReleaseBesideProgram(string folder, Dictionary<string, string> single, Dictionary<string, List<string>> many)
    {
        if (!single.ContainsKey("--gvisor") && GvisorBesideProgram(folder) is { } gvisor) single["--gvisor"] = gvisor;
        if (single.ContainsKey("--release")) return;
        var zips = Directory.Exists(folder)
            ? Directory.GetFiles(folder, "dbdatakit-v*-linux-x64.zip").Where(z => ReleaseZipName().IsMatch(Path.GetFileName(z))).Order(StringComparer.Ordinal).ToList()
            : new List<string>();
        if (zips.Count == 0) return;
        if (zips.Count > 1)
            throw new VmKeeperException($"{folder} holds {zips.Count} release zips ({string.Join(", ", zips.Select(Path.GetFileName))}); name the one to install with --release.");
        single["--release"] = zips[0];
        if (!many.ContainsKey("--release-file"))
            many["--release-file"] = new[] { "SHA256SUMS", "release.sigstore.json", "images.json" }.Select(f => Path.Combine(folder, f)).Where(File.Exists).ToList();
    }

    /// <summary>
    /// gVisor's archive of the pinned release beside the program, under the name its address gives it (<c>gvisor.tar.bz2</c>), or null when there is
    /// none. The Scoop package downloads it from gVisor's own address with the pinned hash; <c>service install</c> and <c>upgrade --release</c> take it
    /// when they are given no <c>--gvisor</c>, and the keeper checks it against the pin before it puts it on the seed disk.
    /// Design: docs/vm-keeper.md#gvisor
    /// </summary>
    internal static string? GvisorBesideProgram(string folder) =>
        Path.Combine(folder, GvisorPin.Current.ArchiveName) is var archive && File.Exists(archive) ? archive : null;

    /// <summary>
    /// The Windows service that serves the host: it starts with Windows, after Hyper-V's management service (<c>vmms</c>) that its VM needs, as
    /// LocalSystem, and the service manager restarts it when it ends with an error.
    /// </summary>
    internal static ServiceInstallSpec KeeperServiceSpec(string program, bool underDotnet, string[] serve) => new()
    {
        Name = WindowsServiceName,
        DisplayName = "DbDataKit",
        Description = "Runs the DbDataKit suite in its VM, and serves the suite's web addresses on this machine with Windows sign-in.",
        BinaryPath = program,
        Arguments = underDotnet ? [Path.Combine(AppContext.BaseDirectory, "dbdatakit.dll"), .. serve] : serve,
        // the host drives Hyper-V, binds the machine's certificates in HTTP.sys and keeps the firewall's rules, which take an administrator
        Account = ServiceAccount.LocalSystem,
        AllowLocalSystem = true,
        StartMode = ServiceStartMode.Automatic,
        // the VM is defined and started through Hyper-V's management service, which Windows starts in its own time
        Dependencies = ["vmms"],
        EventLogSource = WindowsServiceName,
    };

    // the ports the front may have served: every port of the front's listeners, since the host in the VM may not answer at an uninstall
    private static IReadOnlyList<int> FrontPorts() =>
        [.. DbDataKit.Hosting.Startup.SuiteServices.All.SelectMany(HostFrontListener.Of).Select(l => l.Port)];

    /// <summary>A stream that writes what the host in the VM says to a writer, as UTF-8 text.</summary>
    private sealed class WriterStream(TextWriter writer) : Stream
    {
        private readonly Decoder decoder = Encoding.UTF8.GetDecoder();

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => writer.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            var chars = new char[decoder.GetCharCount(buffer, offset, count)];
            decoder.GetChars(buffer, offset, count, chars, 0);
            writer.Write(chars);
        }
    }
}
