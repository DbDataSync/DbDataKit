using System.Net.Http;
using DbDataKit.Cli;
using DbDataKit.Hosting.Cli;
using DbDataKit.Hosting.Local;
using DbDataKit.Hosting.Startup;
using DbDataKit.State;
using DbDataKit.Web.Auth;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server;

/// <summary>
/// The command line, in the grammar every DbData product shares (plan 13, C02): <c>dbdatakit-console server run</c>, <c>service</c>, <c>health check</c>, and the console's own <c>user list|invite</c>. <c>--repo</c> names the console's directory
/// (<see cref="ConsoleSettings.DirectoryVariable"/> by default).
/// </summary>
public static class ConsoleCli
{
    public const string Program = "dbdatakit-console";

    /// <summary>Where <c>health check</c> asks when the console's settings file pins no address: the console's default address, as a container sees it.</summary>
    public const string HealthUrl = "https://localhost:7800/health/live";

    public static Task<int> RunAsync(string[] args) => RunAsync(args, CliContext.Console());

    public static Task<int> RunAsync(string[] args, CliContext context) => RunAsync(args, context, environment: null);

    /// <summary>The command line as a person runs it, reading <paramref name="environment"/> (the process's when null): a refusal of the state engine or of a secret key ends with its words and exit code 1.</summary>
    public static Task<int> RunAsync(string[] args, CliContext context, Func<string, string?>? environment) => DbDataKit.State.ServiceStateEngine.RunRefusingCleanlyAsync(
        () => DbDataKit.Secrets.Store.KeyPermissionException.RunRefusingCleanlyAsync(() => Router(environment).RunAsync(args, context), context.Error), context.Error);

    public static NounRouter Router(Func<string, string?>? environment = null, Func<DbDataKit.State.Engines.Snapshots.MoveOptions, DbDataKit.State.Engines.Snapshots.MoveOptions>? configureMove = null) => new(Program,
    [
        ServerNoun.Create((args, context) => RunServerAsync(args, context, environment)),
        InstanceNoun(environment),
        HostNoun(environment),
        TrustNoun(environment),
        GroupKeyNoun(environment),
        UserNoun(environment),
        SetupNoun(environment),
        ReleaseNoun(environment),
        StateNoun(environment, configureMove),
        SecretNoun(environment),
        KnowledgeCli(environment),
        HealthNoun.Create(new HttpHealthProbe(LoopbackTolerantClient()), HealthUrl,
            repo => ListenPorts.ReadPinned(ConsoleState.SettingsFileIn(Path.GetFullPath(repo ?? ConsoleSettings.DefaultDirectory(environment)))), "--repo <console directory>"),
    ], ConsoleHost.Version);

    /// <summary>The console's certificate is self-signed, so a probe of its own address cannot validate it; it is accepted for a loopback address only, where the answer is this machine and the probe reads a status code and no body.</summary>
    private static HttpClient LoopbackTolerantClient() => new(new HttpClientHandler
    {
        ServerCertificateCustomValidationCallback = (request, _, _, errors) => errors == System.Net.Security.SslPolicyErrors.None || request.RequestUri is { IsLoopback: true },
    });

    private static string DirectoryOf(CliArgs parsed, Func<string, string?>? environment) =>
        Path.GetFullPath(parsed.Get("repo") ?? ConsoleSettings.DefaultDirectory(environment));

    private static async Task<int> RunServerAsync(string[] args, CliContext context, Func<string, string?>? environment)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string> { FolderPermissions.FlagName, DevelopmentFlag.FlagName }, new HashSet<string> { "repo", "listen", "peers-listen", "public-url", "web-root", "state-engine", "state-connection" });
        if (parsed.Unknown.Count > 0 || parsed.Words.Count > 0)
        {
            await context.Error.WriteLineAsync($"Unexpected: {string.Join(' ', parsed.Unknown.Concat(parsed.Words))}. Usage: server run [--repo <console directory>] [--listen https://<name>:<port>] [--peers-listen https://<address>:<port>] [--public-url https://<name>:<port>] [--state-engine sqlserver|postgres --state-connection <connection string>] [--skip-folder-permissions-check] [--development]");
            return CliExit.Usage;
        }
        IReadOnlyList<Uri>? listenFlag = null;
        if (parsed.Get("listen") is { } listenText)
        {
            try { listenFlag = ListenPorts.ParseFlag(listenText); }
            catch (FormatException e)
            {
                await context.Error.WriteLineAsync($"--listen is an https address or a list of them, such as https://localhost:7800. {e.Message}");
                return CliExit.Usage;
            }
        }

        Uri? peersListen = null;
        if (parsed.Get("peers-listen") is { } peersText && (!Uri.TryCreate(peersText, UriKind.Absolute, out peersListen) || peersListen.Scheme != Uri.UriSchemeHttps))
        {
            await context.Error.WriteLineAsync("--peers-listen is the https address of the console's listener for peers, such as https://0.0.0.0:7802.");
            return CliExit.Usage;
        }

        Uri? publicUrl = null;
        if (parsed.Get("public-url") is { } given && (!Uri.TryCreate(given, UriKind.Absolute, out publicUrl) || publicUrl.Scheme != Uri.UriSchemeHttps))
        {
            await context.Error.WriteLineAsync("--public-url is the https address people open the console at, such as https://console.example.");
            return CliExit.Usage;
        }

        // every step of the start is reported the same way in every server: the step that failed and why, in the startup-failure file, and a non-zero exit
        var directory = DirectoryOf(parsed, environment);
        var service = SuiteServices.Console;
        ConsoleSettings? settings = null;
        System.Security.Cryptography.X509Certificates.X509Certificate2? certificate = null;
        Microsoft.AspNetCore.Builder.WebApplication? app = null;
        ListenChoice? listen = null;
        var settingsExit = (int?)null;
        var local = new DbDataKit.Operations.OperationMessageHandler(LocalOperationChannel.Caller());
        LocalChannelServer? channel = null;
        await using var channelStops = new LocalChannelStop(() => channel);
        var result = await new StartupSequence(new StartupOptions
            {
                Service = service,
                DataFolder = directory,
                LogsRoot = SuiteServices.LogsRootFor(service, directory),
                Version = ConsoleHost.Version,
                Warning = line => context.Error.WriteLine(line),
            })
            .Step(StartupStep.Folder, step =>
            {
                ResolvedState state;
                var settingsFile = ConsoleState.SettingsFileIn(directory);
                SkipFolderPermissions skip;
                try
                {
                    // the logs: section is logs.yml's, in the configuration repository: a section left in settings.yaml is named with the file it moved to
                    DbDataKit.Logs.LogSettings.RefuseIn(settingsFile, ConsoleLogsFile.LogsKept);
                    // a section no reader takes is a mistake in the file (a misspelt name, a section of an earlier release): stop here, naming it
                    ConsoleSettingsFile.RefuseUnknownSections(settingsFile);
                    skip = SkipFolderPermissions.Read(parsed.Has(FolderPermissions.FlagName), settingsFile);
                    state = ConsoleState.Resolve(directory, environment, parsed.Get("state-engine"), parsed.Get("state-connection"));
                    // in a host's container with no state named: the host's state database, written into settings.yaml with the console's own login
                    // Design: docs/host-service.md#the-state-database
                    if (DbDataKit.State.Cli.HostStateSettings.WriteIfMissing(state.Settings, settingsFile, ConsoleState.Scope, service.Program, environment, line => context.Error.WriteLine(line)))
                        state = ConsoleState.Resolve(directory, environment, parsed.Get("state-engine"), parsed.Get("state-connection"));
                    ServiceStateEngine.Require(state.Settings, ConsoleSettings.ServiceName, "console", settingsFile, state.Sources.Engine);
                    // --listen, else the port pinned in settings.yaml, else a free port of the console's sub-block (pinned once the console listens on it)
                    listen = ListenPorts.ResolveAll(service, listenFlag, ConsoleState.SettingsFileIn(directory), new Uri(ConsoleSettings.DefaultListen), step.Options.ExcludedPorts());
                }
                catch (Exception ex) when (ex is InvalidOperationException or DbDataKit.Logs.LogSettingsException)
                {
                    settingsExit = DbDataKit.State.Cli.StateExit.Settings;
                    throw;
                }
                settings = new ConsoleSettings(directory, listen.Address, publicUrl, state.Settings)
                    { Volume = ConsoleSettings.VolumeOf(directory, environment), ListenAll = listen.Addresses, PeersListen = peersListen, StateSources = state.Sources, SkipFolderPermissionsCheck = skip.IsOn, Development = parsed.Has(DevelopmentFlag.FlagName) };
                // the development flag gives every request a person: only on this machine, and never under a service manager
                if (settings.Development) DevelopmentFlag.Check(listen.Addresses, DbDataKit.Hosting.DbDataHostExtensions.ServiceManager());
                step.CheckFolderPermissions(settings.Directory, skip, settingsFile);
                Directory.CreateDirectory(settings.Directory);
                if (settings.Volume != settings.Directory)
                {
                    step.CheckFolderPermissions(settings.Volume, skip, settingsFile);
                    Directory.CreateDirectory(settings.Volume);
                }
                // the console's own commands reach it on its local channel from here on, before its state is open, so its state login can be stored while it waits
                // Design: docs/host-service.md#a-services-own-commands
                local.Serve(new DbDataKit.Secrets.Cli.SecretOperations(() => SecretCliOf(settings.Directory, environment)).All, new DbDataKit.Operations.OperationPipeline());
                channel = LocalOperationChannel.Serve(LocalChannelOf(settings.Directory, environment), local);
            })
            // the suite's signer: a console whose host runs it in its own container is refused while its store holds keys of a signer in its process
            // Design: docs/suite-trust.md#the-signer
            .Step(StartupStep.Keys, async (_, ct) =>
            {
                using var store = ConsoleSecrets.Open(settings!.Directory, environment);
                await using var signer = ConsoleSignerChannel.FromEnvironment(store, store, settings.Volume, environment: environment);
                await signer.CheckAsync(ct);
            })
            .Step(StartupStep.Certificate, _ => certificate = DbDataKit.Hosting.Certificates.DirectoryCertificate.Load(settings!.Volume, () => ConsoleSecrets.Open(settings.Directory, environment)))
            .Step(StartupStep.State, _ =>
            {
                DbDataKit.State.Cli.HostStateSettings.WaitForPassword(settings!.State ?? new(), () => new DbDataKit.Secrets.SecretResolverChain([ConsoleSecrets.Open(settings.Directory, environment), new DbDataKit.Secrets.EnvSecretProvider(environment)]),
                    service.Program, environment, line => context.Error.WriteLine(line), cancellation: context.Cancellation);
                app = ConsoleHost.Build(settings!, certificate!, line => context.Error.WriteLine(line), parsed.Get("web-root"));
                // the state is opened when it is first asked for: ask here, so a state that cannot be opened is this step's failure
                app.Services.GetRequiredService<StateDatabase>();
                // with the state open, the channel answers `user invite` too, through the console's own pipeline and audit
                local.Serve([.. new DbDataKit.Secrets.Cli.SecretOperations(() => SecretCliOf(settings.Directory, environment)).All, app.Services.GetRequiredService<UserOperations>().CreateInvite,
                    .. app.Services.GetRequiredService<ConsoleIdentityHomeOperations>().All],
                    app.Services.GetRequiredService<DbDataKit.Operations.OperationPipeline>());
            })
            .Step(StartupStep.Ports, (step, ct) => step.BindAsync(listen!, app!.StartAsync, null, ct))
            // the console joins no console: its join step writes the join requests of the servers its settings list
            .Step(StartupStep.Join, async (_, ct) =>
            {
                var servers = ConsoleSetupServers.Read(settings!.SettingsPath);
                if (servers.Count == 0) return;
                // each peer joins at the console's listener for peers, pinned to the suite's root
                var root = (await app!.Services.GetRequiredService<ConsoleSuiteTrust>().StatusAsync(ct)).Root;
                var at = new UriBuilder(ServerJoin.AddressFor(listen!.Address)) { Port = app.Services.GetRequiredService<ConsolePeersListener>().Port }.Uri;
                var written = await ConsoleSetupServers.WriteRequestsAsync(servers, app.Services.GetRequiredService<ConsoleJoins>(), at, root, app.Services.GetService<TimeProvider>(), ct);
                foreach (var path in written) context.Out.WriteLine($"Wrote the join request {path}; the server that takes it joins this console at its start.");
            })
            .RunAsync(context.Cancellation);
        if (!result.Succeeded)
        {
            await context.Error.WriteLineAsync(result.Summary());
            if (app is not null) await app.DisposeAsync();
            return settingsExit ?? result.ExitCode;
        }

        try
        {
            await context.Out.WriteLineAsync($"The console is on {listen!.Address} (people open it at {settings!.Public}). The first administrator opens the setup link in {Path.Combine(settings.Directory, "FIRST-RUN.txt")} (it is in the log too; `dbdatakit-console setup link` makes a new one).");
            // the host's own lifetime: Ctrl+C, SIGTERM, systemd and the Windows service manager all stop it the same way
            await Microsoft.Extensions.Hosting.HostingAbstractionsHostExtensions.WaitForShutdownAsync(app!, context.Cancellation);
        }
        finally
        {
            await app!.DisposeAsync();
        }
        return CliExit.Ok;
    }

    /// <summary>The console's local channel: the socket in its volume that its own commands call it on (<see cref="LocalOperationChannel"/>).</summary>
    public static LocalChannelOptions LocalChannelOf(string directory, Func<string, string?>? environment = null) =>
        LocalOperationChannel.InVolume(Program, ConsoleSettings.VolumeOf(Path.GetFullPath(directory), environment));

    // the console's own store as the shared secret commands see it, opened when a command or a call needs it
    private static DbDataKit.Secrets.Cli.SecretCli SecretCliOf(string directory, Func<string, string?>? environment)
    {
        var store = ConsoleSecrets.Open(directory, environment);
        return new DbDataKit.Secrets.Cli.SecretCli(new DbDataKit.Secrets.SecretResolverChain([store]), store, store, () => []);
    }

    // ---- instance ----

    private static (ConsoleInstances Instances, InstanceRegistry Registry) OpenInstances(CliArgs parsed, Func<string, string?>? environment)
    {
        var directory = DirectoryOf(parsed, environment);
        Directory.CreateDirectory(directory);
        var store = ConsoleSecrets.Open(directory, environment);
        var volume = ConsoleSettings.VolumeOf(directory, environment);
        var registry = new InstanceRegistry(Path.Combine(volume, DbDataKit.Recovery.RecoveryFiles.ConsoleInstancesFile));
        // the console's own suite certificate and the root it holds: a command line checks a server's certificate against the root, while the running
        // console also checks that it issued it and has not revoked it
        var client = new DbDataKit.Trust.SuiteClient(new DbDataKit.Trust.SuiteTrustFolder(DbDataKit.Trust.SuiteTrustFolder.In(volume), new DbDataKit.Trust.SecretStoreSuiteKeys(store, store)));
        return (new ConsoleInstances(registry, client), registry);
    }

    // the console's side of the suite's trust, opened by a command that revokes or reads it while the console may be stopped: the signer is the one
    // the running console uses, through the host or in this process
    private static ConsoleSuiteTrust OpenTrust(CliArgs parsed, Func<string, string?>? environment)
    {
        var directory = DirectoryOf(parsed, environment);
        var store = ConsoleSecrets.Open(directory, environment);
        var volume = ConsoleSettings.VolumeOf(directory, environment);
        var signer = ConsoleSignerChannel.FromEnvironment(store, store, volume, environment: environment);
        return new ConsoleSuiteTrust(new DbDataKit.Signer.SignerClient(signer), store, store, volume,
            () => null, () => [], owned: signer);
    }

    private static Noun InstanceNoun(Func<string, string?>? environment) => new("instance", "The servers this console manages",
    [
        new Verb("list", "The servers: name, address, product, version, and whether each answers (--offline reads only the list)", EffectClass.OfflineOnly, "[--offline] [--repo <console directory>]",
            (args, context) => InstanceListAsync(args, context, environment),
            DataSchemas.Object([("instances", DataSchemas.ListOf(DataSchemas.Object(
                [("id", DataSchemas.String), ("name", DataSchemas.String), ("url", DataSchemas.String), ("peer", DataSchemas.String), ("reachable", DataSchemas.Boolean), ("ready", DataSchemas.Boolean), ("product", DataSchemas.String), ("version", DataSchemas.String), ("problem", DataSchemas.String)],
                "id", "name", "url", "peer")))], "instances")),
        new Verb("remove", "Forget a server and revoke its suite certificates, which every peer learns from the next policy the console publishes", EffectClass.RepoFilesOnly, "<id or name> [--repo <console directory>]",
            (args, context) => InstanceRemoveAsync(args, context, environment), DataSchemas.Object([("removed", DataSchemas.String)], "removed")),
    ]);

    private static async Task<int> InstanceListAsync(string[] args, CliContext context, Func<string, string?>? environment)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string> { "offline" }, new HashSet<string> { "repo" });
        if (parsed.Unknown.Count > 0 || parsed.Words.Count > 0) { await context.Error.WriteLineAsync("Usage: instance list [--offline] [--repo <console directory>]"); return CliExit.Usage; }
        var (instances, registry) = OpenInstances(parsed, environment);
        foreach (var problem in registry.Problems) await context.Error.WriteLineAsync(problem);
        var all = parsed.Has("offline")
            ? instances.All().Select(i => new InstanceStatus(i, false, null, null, null, i.ApiVersion, null)).ToList()
            : (await instances.StatusOfAllAsync(context.Cancellation)).ToList();
        if (all.Count == 0) await context.Out.WriteLineAsync("No server has joined. Make a join token with: setup invite");
        foreach (var s in all)
        {
            var state = parsed.Has("offline") ? "" : s.Reachable ? (s.Ready == true ? "  ready" : "  not ready") : $"  unreachable: {s.Problem}";
            var generation = s.KnownGeneration is { } g ? $"  generation {g}{(s.OutsideSupport is null ? "" : "  ** outside N-1: " + s.OutsideSupport)}" : "";
            await context.Out.WriteLineAsync($"{s.Instance.Name}  {s.Instance.Url}  {s.Product ?? "?"} {s.Version ?? ""}{state}{generation}  id {s.Instance.InstanceId}");
        }
        context.Data["instances"] = all.Select(s => new Dictionary<string, object?>
        {
            ["id"] = s.Instance.InstanceId, ["name"] = s.Instance.Name, ["url"] = s.Instance.Url.AbsoluteUri, ["peer"] = s.Instance.Peer.ToString(),
            ["reachable"] = parsed.Has("offline") ? null : s.Reachable, ["ready"] = s.Ready, ["product"] = s.Product, ["version"] = s.Version, ["problem"] = s.Problem,
            ["generation"] = s.KnownGeneration, ["outside_n_minus_1"] = s.OutsideSupport,
        }).ToList();
        return CliExit.Ok;
    }

    private static Noun TrustNoun(Func<string, string?>? environment) => new("trust", "The suite's authority: its root, the certificates of the peers and the policy it publishes",
    [
        new Verb("status", "The suite's root, whether the console still holds it, the policy's number, and the certificates issued and revoked", EffectClass.OfflineOnly, "[--repo <console directory>]",
            (args, context) => TrustStatusAsync(args, context, environment),
            DataSchemas.Object([("root", DataSchemas.String), ("root_held", DataSchemas.Boolean), ("sequence", DataSchemas.Integer), ("issued", DataSchemas.Integer), ("revoked", DataSchemas.Integer),
                ("restored_at", DataSchemas.String), ("policy_problem", DataSchemas.String)], "root", "root_held", "sequence", "issued", "revoked")),
        new Verb("export-root", "Write the suite's root, sealed with a passphrase read from standard input, to a file, and take it off the console", EffectClass.RepoFilesOnly, "<file> [--repo <console directory>]",
            (args, context) => TrustExportRootAsync(args, context, environment), DataSchemas.Object([("file", DataSchemas.String)], "file")),
        new Verb("replace-keys", "Make a new issuing key and policy key with the sealed root in a file (passphrase from standard input), when the console's were stolen", EffectClass.RepoFilesOnly,
            "<file> [--repo <console directory>]", (args, context) => TrustReplaceKeysAsync(args, context, environment), DataSchemas.Object([("root", DataSchemas.String)], "root")),
        new Verb("confirm-restore", "Confirm that the console, restored from a backup, may renew peers' certificates again", EffectClass.RepoFilesOnly, "[--repo <console directory>]",
            (args, context) => TrustConfirmRestoreAsync(args, context, environment), DataSchemas.Object([("confirmed", DataSchemas.Boolean)], "confirmed")),
    ]);

    private static async Task<int> TrustStatusAsync(string[] args, CliContext context, Func<string, string?>? environment)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string>(), new HashSet<string> { "repo" });
        if (parsed.Unknown.Count > 0 || parsed.Words.Count != 0) { await context.Error.WriteLineAsync("Usage: trust status [--repo <console directory>]"); return CliExit.Usage; }
        using var trust = OpenTrust(parsed, environment);
        var status = await trust.StatusAsync(context.Cancellation);
        await context.Out.WriteLineAsync($"The suite's root is {Thumbprints.Format(status.Root)}; " + (status.RootHeld
            ? "the signer still holds it: export it with `trust export-root <file>` and keep the file off this machine."
            : "it is kept only in its sealed export."));
        await context.Out.WriteLineAsync($"The policy is number {status.Sequence}; {status.Issued} certificates are current, {status.Revoked} of them revoked.");
        if (status.RestoredAt is { } restored) await context.Out.WriteLineAsync($"The signer's records were restored from a backup (found at {restored:u}); it renews no certificate until `trust confirm-restore`.");
        if (status.PolicyProblem is { } problem) await context.Out.WriteLineAsync($"The policy file cannot be used, so the signer signs the last one that could: {problem}");
        await context.Out.WriteLineAsync($"The keys are held by {status.Signer}.");
        context.Data["root"] = Thumbprints.Format(status.Root);
        context.Data["root_held"] = status.RootHeld;
        context.Data["sequence"] = status.Sequence;
        context.Data["issued"] = status.Issued;
        context.Data["revoked"] = status.Revoked;
        context.Data["signer"] = status.Signer;
        if (status.RestoredAt is { } at) context.Data["restored_at"] = at.ToString("O");
        if (status.PolicyProblem is { } said) context.Data["policy_problem"] = said;
        return CliExit.Ok;
    }

    private static async Task<int> TrustExportRootAsync(string[] args, CliContext context, Func<string, string?>? environment)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string>(), new HashSet<string> { "repo" });
        if (parsed.Unknown.Count > 0 || parsed.Words.Count != 1) { await context.Error.WriteLineAsync("Usage: trust export-root <file> [--repo <console directory>] (the passphrase is the first line of standard input)"); return CliExit.Usage; }
        var file = Path.GetFullPath(parsed.Words[0]);
        if (File.Exists(file)) { await context.Error.WriteLineAsync($"{file} is there already; name a new file."); return CliExit.Failure; }
        if (await PassphraseAsync(context) is not { } passphrase) return CliExit.Usage;
        using var trust = OpenTrust(parsed, environment);
        string sealedText;
        try { sealedText = await trust.ExportRootAsync(passphrase, context.Cancellation); }
        catch (InvalidOperationException ex) { await context.Error.WriteLineAsync(ex.Message); return CliExit.Failure; }
        try { await File.WriteAllTextAsync(file, sealedText, context.Cancellation); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the root left the console's store: it is printed rather than lost
            await context.Error.WriteLineAsync($"{file} could not be written ({ex.Message}); the sealed root follows on standard output. Keep it.");
            await context.Out.WriteLineAsync(sealedText);
            return CliExit.Failure;
        }
        await context.Out.WriteLineAsync($"The suite's root is sealed in {file} and no longer held by the signer. Keep the file and its passphrase apart, off this machine.");
        context.Data["file"] = file;
        return CliExit.Ok;
    }

    private static async Task<int> TrustReplaceKeysAsync(string[] args, CliContext context, Func<string, string?>? environment)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string>(), new HashSet<string> { "repo" });
        if (parsed.Unknown.Count > 0 || parsed.Words.Count != 1) { await context.Error.WriteLineAsync("Usage: trust replace-keys <file> [--repo <console directory>] (the passphrase is the first line of standard input)"); return CliExit.Usage; }
        if (await PassphraseAsync(context) is not { } passphrase) return CliExit.Usage;
        using var trust = OpenTrust(parsed, environment);
        try { await trust.ReplaceKeysAsync(await File.ReadAllTextAsync(parsed.Words[0], context.Cancellation), passphrase, context.Cancellation); }
        catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or IOException or UnauthorizedAccessException) { await context.Error.WriteLineAsync(ex.Message); return CliExit.Failure; }
        await context.Out.WriteLineAsync("The issuing key and the policy key are new, with a key list the root signed. Start the console again: it publishes the policy with the new list, each peer refuses what the old keys sign once it holds the list, and renews its certificate at its next check; calls between peers stop until both ends have renewed, up to ten minutes.");
        context.Data["root"] = Thumbprints.Format(trust.RootFingerprint);
        return CliExit.Ok;
    }

    private static async Task<int> TrustConfirmRestoreAsync(string[] args, CliContext context, Func<string, string?>? environment)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string>(), new HashSet<string> { "repo" });
        if (parsed.Unknown.Count > 0 || parsed.Words.Count != 0) { await context.Error.WriteLineAsync("Usage: trust confirm-restore [--repo <console directory>]"); return CliExit.Usage; }
        using var trust = OpenTrust(parsed, environment);
        bool confirmed;
        try { confirmed = await trust.ConfirmRestoreAsync(context.Cancellation); }
        catch (InvalidOperationException ex) { await context.Error.WriteLineAsync(ex.Message); return CliExit.Failure; }
        await context.Out.WriteLineAsync(confirmed
            ? "Confirmed: the signer renews peers' certificates again. Forget again any server or machine that was forgotten after the backup was made."
            : "The signer's records were not restored from a backup; there is nothing to confirm.");
        context.Data["confirmed"] = confirmed;
        return CliExit.Ok;
    }

    // the passphrase of a sealed root: the first line of standard input, never an argument (which other users of the machine can read)
    private static async Task<string?> PassphraseAsync(CliContext context)
    {
        var line = await context.In.ReadLineAsync(context.Cancellation);
        if (line is { Length: >= 12 }) return line;
        await context.Error.WriteLineAsync("The passphrase is the first line of standard input, 12 characters or more.");
        return null;
    }

    private static Noun HostNoun(Func<string, string?>? environment) => new("host", "The machines whose host service joined this console with `dbdatakit join`",
    [
        new Verb("list", "The machines that joined: id, name, the services each may join, and when", EffectClass.OfflineOnly, "[--repo <console directory>]",
            (args, context) => HostListAsync(args, context, environment),
            DataSchemas.Object([("hosts", DataSchemas.ListOf(DataSchemas.Object(
                [("id", DataSchemas.String), ("machine", DataSchemas.String), ("services", DataSchemas.StringList), ("joined", DataSchemas.String), ("made_by", DataSchemas.String)],
                "id", "machine", "services", "joined")))], "hosts")),
        new Verb("forget", "Forget a machine, so its host gets no more join tokens; its services stay listed until 'instance remove'", EffectClass.RepoFilesOnly, "<id or machine> [--repo <console directory>]",
            (args, context) => HostForgetAsync(args, context, environment), DataSchemas.Object([("forgot", DataSchemas.String)], "forgot")),
    ]);

    private static async Task<int> HostListAsync(string[] args, CliContext context, Func<string, string?>? environment)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string>(), new HashSet<string> { "repo" });
        if (parsed.Unknown.Count > 0 || parsed.Words.Count != 0) { await context.Error.WriteLineAsync("Usage: host list [--repo <console directory>]"); return CliExit.Usage; }
        var database = OpenState(parsed, environment);
        var hosts = new ConsoleHosts(database, new ConsoleJoins(database)).List();
        static string ServicesOf(JoinedHost h) => string.Join(", ", h.Grants.Select(g => g.Group is { } group ? $"{g.Service}:{group}" : g.Service));
        if (hosts.Count == 0) await context.Out.WriteLineAsync("No machine has joined with `dbdatakit join`.");
        foreach (var h in hosts)
            await context.Out.WriteLineAsync($"{h.Id}  {h.Machine}  {ServicesOf(h)}  joined {h.JoinedAt.UtcDateTime:u} with a token of {h.MadeByName ?? h.MadeBy}");
        context.Data["hosts"] = hosts.Select(h => new Dictionary<string, object?>
        {
            ["id"] = h.Id, ["machine"] = h.Machine, ["services"] = h.Grants.Select(g => g.Group is { } group ? $"{g.Service}:{group}" : g.Service).ToList(),
            ["joined"] = h.JoinedAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture), ["made_by"] = h.MadeByName ?? h.MadeBy,
        }).ToList();
        return CliExit.Ok;
    }

    private static async Task<int> HostForgetAsync(string[] args, CliContext context, Func<string, string?>? environment)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string>(), new HashSet<string> { "repo" });
        if (parsed.Unknown.Count > 0 || parsed.Words.Count != 1) { await context.Error.WriteLineAsync("Usage: host forget <id or machine> [--repo <console directory>]"); return CliExit.Usage; }
        var database = OpenState(parsed, environment);
        JoinedHost? forgot;
        using var trust = OpenTrust(parsed, environment);
        try { forgot = await new ConsoleHosts(database, new ConsoleJoins(database), trust: trust).ForgetAsync(parsed.Words[0], Environment.UserName, "command", context.Cancellation); }
        catch (ArgumentException ex) { await context.Error.WriteLineAsync(ex.Message); return CliExit.Failure; }
        if (forgot is null) { await context.Error.WriteLineAsync($"No machine is called '{parsed.Words[0]}'. 'host list' shows them."); return CliExit.Failure; }
        await context.Out.WriteLineAsync($"Forgot the machine {forgot.Machine} ({forgot.Id}): its host gets no more join tokens. Its services stay listed until 'instance remove'.");
        context.Data["forgot"] = forgot.Id;
        return CliExit.Ok;
    }

    private static async Task<int> InstanceRemoveAsync(string[] args, CliContext context, Func<string, string?>? environment)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string>(), new HashSet<string> { "repo" });
        if (parsed.Unknown.Count > 0 || parsed.Words.Count != 1) { await context.Error.WriteLineAsync("Usage: instance remove <id or name> [--repo <console directory>]"); return CliExit.Usage; }
        var (opened, registry) = OpenInstances(parsed, environment);
        // the server's suite certificates are revoked in the console's state; the running console publishes the list at its next publication
        using var trust = OpenTrust(parsed, environment);
        var instances = new ConsoleInstances(registry, opened.Client, trust);
        var found = registry.Find(parsed.Words[0]);
        if (found is null || !await instances.RemoveAsync(found.InstanceId, context.Cancellation))
        {
            await context.Error.WriteLineAsync($"No server is called '{parsed.Words[0]}'. 'instance list' shows them.");
            return CliExit.Failure;
        }
        await context.Out.WriteLineAsync($"Forgot {found.Name} ({found.InstanceId}) and revoked its suite certificates; every peer refuses them once it holds the console's next policy.");
        context.Data["removed"] = found.InstanceId;
        return CliExit.Ok;
    }

    // ---- group-key ----

    private static Noun GroupKeyNoun(Func<string, string?>? environment) => new("group-key", "The console's copies of the keys of the Runner and Gateway groups it manages",
    [
        new Verb("take", "Replace the console's copy of a group's key with the key an instance of the group holds (it sends only a key that opens the group's state): the repair of a copy that is lost or wrong",
            EffectClass.RepoFilesOnly, "<server id or name> [--from <instance address>] [--repo <console directory>]",
            (args, context) => GroupKeyTakeAsync(args, context, environment),
            DataSchemas.Object([("server", DataSchemas.String), ("instance", DataSchemas.String), ("changed", DataSchemas.Boolean)], "server", "instance", "changed")),
    ]);

    private static async Task<int> GroupKeyTakeAsync(string[] args, CliContext context, Func<string, string?>? environment)
    {
        const string Usage = "Usage: group-key take <server id or name> [--from <instance address>] [--repo <console directory>]";
        var parsed = CliArgs.Parse(args, new HashSet<string>(), new HashSet<string> { "repo", "from" });
        if (parsed.Unknown.Count > 0 || parsed.Words.Count != 1) { await context.Error.WriteLineAsync(Usage); return CliExit.Usage; }
        Uri? from = null;
        if (parsed.Get("from") is { Length: > 0 } address && !Uri.TryCreate(address.Trim(), UriKind.Absolute, out from))
        {
            await context.Error.WriteLineAsync("--from is the address of an instance of the group, such as https://runner-2.example:7840.");
            return CliExit.Usage;
        }
        var directory = DirectoryOf(parsed, environment);
        var (instances, registry) = OpenInstances(parsed, environment);
        if (registry.Find(parsed.Words[0]) is not { } group) { await context.Error.WriteLineAsync($"No server is registered as '{parsed.Words[0]}' ('instance list' shows them)."); return CliExit.Failure; }
        // the call is the console's own, made from its machine by the account that runs the command: no person is signed in
        var nobody = new CurrentUser(new Microsoft.AspNetCore.Http.HttpContextAccessor(), new AuthOptions { Product = ConsoleHost.Auth },
            new PasskeyOptions { RelyingPartyId = "localhost", RelyingPartyName = ConsoleHost.Auth.Name, Origins = new HashSet<string>() });
        // the console's token is signed with a management key the signer signs for this command, as it does for the running console
        using var keys = OpenTrust(parsed, environment);
        var relay = new ConsoleRelay(instances, keys, nobody, Microsoft.Extensions.Logging.Abstractions.NullLogger<ConsoleRelay>.Instance);
        var groupKeys = new ConsoleGroupKeys(ConsoleSecrets.Open(directory, environment), instances, relay, new AuditLog(OpenState(parsed, environment), ConsoleState.ServiceId), nobody);
        var take = await groupKeys.TakeAsync(group, from, context.Cancellation, byCommand: Environment.UserName,
            send: (target, ct) => relay.CallAsConsoleAsync(target, ServerRole.Admin, HttpMethod.Post, ConsoleGroupKeys.SendPath, new { }, ct));
        if (!take.Ok) { await context.Error.WriteLineAsync(take.Error); return CliExit.Failure; }
        await context.Out.WriteLineAsync(take.Changed
            ? $"The console's copy of {group.Name}'s key is now the key {take.Instance} holds. Join the instances that were refused again."
            : $"The console's copy of {group.Name}'s key is already the key {take.Instance} holds; nothing changed.");
        context.Data["server"] = group.Name;
        context.Data["instance"] = take.Instance;
        context.Data["changed"] = take.Changed;
        return CliExit.Ok;
    }

    // ---- release ----

    private static Noun ReleaseNoun(Func<string, string?>? environment) => new("release", "The releases of the console (plan 21 CH02): ordered promotions with one approval. Approving, starting and resuming need a signed-in person with the roles on each server: they are the console's API and its Releases screen",
    [
        new Verb("list", "The releases: name, state, where it stopped", EffectClass.OfflineOnly, "[--repo <console directory>]",
            (args, context) => ReleaseAsync(args, context, environment, show: false),
            DataSchemas.Object([("releases", DataSchemas.ListOf(DataSchemas.Object([("id", DataSchemas.String), ("name", DataSchemas.String), ("state", DataSchemas.String), ("items", DataSchemas.Integer), ("stoppedReason", DataSchemas.String)], "id", "name", "state", "items")))], "releases")),
        new Verb("show", "One release with its items, their state and the error of the one that failed", EffectClass.OfflineOnly, "<id> [--repo <console directory>]",
            (args, context) => ReleaseAsync(args, context, environment, show: true),
            DataSchemas.Object([("id", DataSchemas.String), ("name", DataSchemas.String), ("state", DataSchemas.String), ("approvedBy", DataSchemas.String), ("stoppedReason", DataSchemas.String),
                ("items", DataSchemas.ListOf(DataSchemas.Object([("position", DataSchemas.Integer), ("target", DataSchemas.String), ("name", DataSchemas.String), ("version", DataSchemas.Integer), ("fromChannel", DataSchemas.String), ("toChannel", DataSchemas.String), ("state", DataSchemas.String), ("error", DataSchemas.String)], "position", "target", "name", "version", "fromChannel", "toChannel", "state")))], "id", "name", "state", "items")),
    ]);

    private static async Task<int> ReleaseAsync(string[] args, CliContext context, Func<string, string?>? environment, bool show)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string>(), new HashSet<string> { "repo" });
        var usage = show ? "Usage: release show <id> [--repo <console directory>]" : "Usage: release list [--repo <console directory>]";
        if (parsed.Unknown.Count > 0 || parsed.Words.Count != (show ? 1 : 0)) { await context.Error.WriteLineAsync(usage); return CliExit.Usage; }
        var store = new ReleaseStore(OpenState(parsed, environment));
        if (!show)
        {
            var all = store.List();
            if (all.Count == 0) await context.Out.WriteLineAsync("No release yet. They are made on the console's Releases screen.");
            foreach (var r in all) await context.Out.WriteLineAsync($"{r.Name}  {r.State}  {r.Items.Count} item(s){(r.StoppedReason is null ? "" : "  " + r.StoppedReason)}  id {r.Id}");
            context.Data["releases"] = all.Select(r => new Dictionary<string, object?> { ["id"] = r.Id, ["name"] = r.Name, ["state"] = r.State, ["items"] = r.Items.Count, ["stoppedReason"] = r.StoppedReason }).ToList();
            return CliExit.Ok;
        }

        if (store.Get(parsed.Words[0]) is not { } release) { await context.Error.WriteLineAsync($"There is no release '{parsed.Words[0]}'."); return CliExit.Failure; }
        await context.Out.WriteLineAsync($"{release.Name}  {release.State}{(release.ApprovedBy is null ? "" : "  approved by " + release.ApprovedBy)}");
        foreach (var i in release.Items) await context.Out.WriteLineAsync($"  {i.Describe()}  {i.State}{(i.Error is null ? "" : ": " + i.Error)}");
        if (release.StoppedReason is not null) await context.Out.WriteLineAsync(release.StoppedReason);
        context.Data["id"] = release.Id;
        context.Data["name"] = release.Name;
        context.Data["state"] = release.State;
        context.Data["approvedBy"] = release.ApprovedBy;
        context.Data["stoppedReason"] = release.StoppedReason;
        context.Data["items"] = release.Items.Select(i => new Dictionary<string, object?> { ["position"] = i.Position, ["target"] = i.Target, ["name"] = i.Name, ["version"] = i.Version, ["fromChannel"] = i.FromChannel, ["toChannel"] = i.ToChannel, ["state"] = i.State, ["error"] = i.Error }).ToList();
        return CliExit.Ok;
    }

    // ---- state ----

    /// <summary>The shared <c>state</c> verbs over the console's state: its settings come from the flags, the environment and <c>settings.yaml</c> in its directory (<see cref="ConsoleState.Resolve"/>; <c>state move</c> and <c>state init</c> write that file), its file is <c>state.db</c> in its directory, and a password that is a secret reference is looked up in its store, then the environment.</summary>
    private static Noun StateNoun(Func<string, string?>? environment, Func<DbDataKit.State.Engines.Snapshots.MoveOptions, DbDataKit.State.Engines.Snapshots.MoveOptions>? configureMove = null) => DbDataKit.State.Cli.StateVerbs.Create(new DbDataKit.State.Cli.StateVerbContext(
        Program, "the console",
        args =>
        {
            var directory = DirectoryOf(args, environment);
            return DbDataKit.State.Cli.StateTarget.From(
                ConsoleState.Resolve(directory, environment, args.Get("engine"), engineFlagName: "--engine"),
                Path.Combine(ConsoleSettings.VolumeOf(directory, environment), DbDataKit.Recovery.RecoveryFiles.SqliteState),
                () => new DbDataKit.Secrets.SecretResolverChain([ConsoleSecrets.Open(directory, environment), new DbDataKit.Secrets.EnvSecretProvider(environment)]),
                ConsoleState.SettingsFileIn(directory));
        },
        ConsoleState.Modules, ConsoleState.Scope, ["engine", "repo"], "[--engine sqlserver|postgres] [--repo <console directory>]") { ConfigureMove = configureMove, ServerEnginesOnly = true });

    // ---- secret ----

    /// <summary>
    /// The shared <c>secret</c> verbs over the console's own store (<see cref="ConsoleSecrets"/>): in a host's container,
    /// <c>dbdatakit-console secret set dbdatakit:server:state:host</c> stores the password of the console's state login. The store is opened,
    /// and its key made, only when a verb runs; a value comes from a hidden prompt or standard input, never an argument.
    /// </summary>
    private static Noun SecretNoun(Func<string, string?>? environment)
    {
        var directory = ConsoleSettings.DefaultDirectory(environment);
        var shared = DbDataKit.Secrets.Cli.SecretNoun.Create(() => SecretCliOf(directory, environment),
            context => DbDataKit.Secrets.Cli.SecretNoun.Captured(context, new DbDataKit.Secrets.Cli.InputConsole(context.In)),
            (new LocalOperationClient(LocalChannelOf(directory, environment), "console"), "console"));
        return new Noun("secret", "The console's own secrets: the password of its state login (dbdatakit:server:state:<name>)", shared.Verbs);
    }

    // ---- user ----

    /// <summary>
    /// <c>knowledge check|orphans|context</c> over the two projects in the console's directory (plan 27a KN17): the same checks the Knowledge page shows, with the agents' budgets read from the agent files in the directory. The index commands (<c>search</c>, <c>show</c>, <c>about</c>,
    /// <c>index</c>) need a running index and a caller, so they come with the serving layer's <c>knowledge</c> module; <c>--repo</c> names the console's directory.
    /// </summary>
    private static Noun KnowledgeCli(Func<string, string?>? environment)
    {
        var directory = new AsyncLocal<string?>();
        string Directory_() => directory.Value ?? ConsoleSettings.DefaultDirectory(environment);
        ConsoleKnowledge Knowledge() => new(ConsoleDirectory(Directory_()));
        ConsoleAgents Agents(ConsoleKnowledge knowledge) => new(ConsoleDirectory(Directory_()), null!, new NoAgentModels(), new DescribedConsoleOperations(), knowledge);
        var host = new DbDataKit.Knowledge.Cli.KnowledgeHost
        {
            Projects = () => [.. new[] { "install", "project" }.Select(n => Knowledge().Folder(n)!).Where(f => Directory.Exists(f.Path)).Select(f => new DbDataKit.Knowledge.Cli.CheckTarget(f.Project, f.Name))],
            FromFolder = path => new DbDataKit.Knowledge.Cli.CheckTarget(DbDataKit.Knowledge.KnowledgeProject.Load(path), Path.GetFileName(Path.GetFullPath(path)) == "install-knowledge" ? "install" : "project"),
            Catalog = () => Knowledge() is { HasCatalog: true } k ? k.Catalog : null,
            Agents = () => { var k = Knowledge(); return Agents(k).BudgetInputs(); },
            Context = (agent, inPlay) => { var k = Knowledge(); return Agents(k).ContextFor(agent, inPlay); },
            BudgetNote = "An agent's tools are counted as the console's own operations; the operations of the servers it manages are known only to the running console, so they are left out here. The Knowledge page's Check tab counts them.",
        };
        var noun = DbDataKit.Knowledge.Cli.KnowledgeNoun.Create(host);
        // every verb takes --repo, the console's directory, as the other nouns of this command line do
        return new Noun(noun.Name, noun.Summary, [.. noun.Verbs.Select(v => v with
        {
            Usage = v.Usage + " [--repo <console directory>]",
            Run = (args, context) =>
            {
                var rest = new List<string>();
                for (var i = 0; i < args.Length; i++)
                    if (args[i] == "--repo" && i + 1 < args.Length) directory.Value = Path.GetFullPath(args[++i]);
                    else if (args[i].StartsWith("--repo=", StringComparison.Ordinal)) directory.Value = Path.GetFullPath(args[i]["--repo=".Length..]);
                    else rest.Add(args[i]);
                return v.Run([.. rest], context);
            },
        })]);
    }

    /// <summary>The address a link to the console starts with when <c>--url</c> is not given: the one pinned in its <c>settings.yaml</c>, else the default.</summary>
    private static string AddressOf(string directory)
    {
        try { return ListenPorts.ReadPinned(ConsoleState.SettingsFileIn(directory))?.GetLeftPart(UriPartial.Authority) ?? ConsoleSettings.DefaultListen; }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException) { return ConsoleSettings.DefaultListen; }
    }

    private static ConsoleSettings ConsoleDirectory(string directory) => new(Path.GetFullPath(directory), new Uri(ConsoleSettings.DefaultListen));

    private static Noun UserNoun(Func<string, string?>? environment) => new("user", "The people who can sign in to the console",
    [
        new Verb("list", "The break-glass administrators: name, whether enabled, and how many ways each can sign in", EffectClass.OfflineOnly, "[--repo <console directory>]",
            (args, context) => UserListAsync(args, context, environment),
            DataSchemas.Object([("users", DataSchemas.ListOf(DataSchemas.Object(
                [("id", DataSchemas.String), ("name", DataSchemas.String), ("enabled", DataSchemas.Boolean), ("credentials", DataSchemas.Integer), ("email", DataSchemas.String), ("emailVerified", DataSchemas.Boolean)],
                "id", "name", "enabled", "credentials")))], "users")),
        new Verb("invite", "Print an invitation for a break-glass administrator: a new one, or an existing one who has lost their way in (everyone else is invited at the identity home)", EffectClass.RepoFilesOnly, "(--email <address> | --user <id>) [--url <address>] [--repo <console directory>] [--recovery]",
            (args, context) => UserInviteAsync(args, context, environment),
            DataSchemas.Object([("url", DataSchemas.String), ("expires", DataSchemas.String)], "url", "expires")),
        new Verb("set-email", "Set a break-glass administrator's email address", EffectClass.RepoFilesOnly, "--user <id> --email <address> [--repo <console directory>]",
            (args, context) => UserSetEmailAsync(args, context, environment),
            DataSchemas.Object([("id", DataSchemas.String), ("email", DataSchemas.String)], "id", "email")),
    ]);

    private static Noun SetupNoun(Func<string, string?>? environment) => new("setup", "First-run setup of this install",
    [
        new Verb("identity-home", "Show or choose the Gateway group whose identity home people sign in to the console through (identity.home of settings.yaml)", EffectClass.RepoFilesOnly,
            "[<group, id or name of a Gateway>] [--repo <console directory>] [--recovery]",
            (args, context) => SetupIdentityHomeAsync(args, context, environment),
            DataSchemas.Object([("setting", DataSchemas.String), ("server", DataSchemas.String), ("issuer", DataSchemas.String), ("warning", DataSchemas.String)])),
        new Verb("link", "Make a new setup link for the first administrator, on this machine, while the console has no user (the link works once and ends after setup.link_lifetime_hours, 24 by default)", EffectClass.RepoFilesOnly, "[--url <address>] [--repo <console directory>]",
            (args, context) => SetupLinkAsync(args, context, environment),
            DataSchemas.Object([("url", DataSchemas.String), ("expires", DataSchemas.String)], "url", "expires")),
        new Verb("invite", "Make a single-use join token for the services of a machine's host service (host), or for one server, and print the command to run on that machine", EffectClass.RepoFilesOnly,
            "host [<service>[:<group>]...] --machine <name> [--vault-node] | <gateway|runner|workspace|proxy-x64|proxy-x32> [--group <group>]   [--role <role>[,<role>...]] [--minutes <n>] [--url <console address>] [--peers-url <address of its listener for peers>] [--repo <console directory>]",
            (args, context) => SetupInviteAsync(args, context, environment),
            DataSchemas.Object([("command", DataSchemas.String), ("request", DataSchemas.String), ("product", DataSchemas.String), ("token_id", DataSchemas.String), ("expires", DataSchemas.String), ("role", DataSchemas.StringList), ("group", DataSchemas.String),
                ("console", DataSchemas.String), ("suite_root", DataSchemas.String), ("token", DataSchemas.String), ("services", DataSchemas.StringList), ("machine", DataSchemas.String),
                ("vault_node", DataSchemas.Boolean)],
                "command", "product", "token_id", "expires", "role", "console", "suite_root")),
    ]);

    /// <summary>
    /// <c>setup identity-home</c>: the operations <c>identity-home show</c> and <c>identity-home set</c>, run by the console over its local channel. With <c>--recovery</c>, while it is stopped, the command
    /// writes <c>identity.home</c> itself and the console registers at that Gateway's home when it starts.
    /// Design: Shared/src/DbDataKit.Identity/README.md#how-a-console-signs-people-in
    /// </summary>
    private static async Task<int> SetupIdentityHomeAsync(string[] args, CliContext context, Func<string, string?>? environment)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string> { "recovery" }, new HashSet<string> { "repo" });
        if (parsed.Unknown.Count > 0 || parsed.Words.Count > 1) { await context.Error.WriteLineAsync("Usage: setup identity-home [<group, id or name of a Gateway>] [--repo <console directory>] [--recovery]"); return CliExit.Usage; }
        var directory = DirectoryOf(parsed, environment);
        var gateway = parsed.Words.Count == 1 ? parsed.Words[0] : null;
        var running = new LocalOperationClient(LocalChannelOf(directory, environment), "console");
        if (parsed.Has("recovery")) return await SetupIdentityHomeStoppedAsync(parsed, context, environment, running, gateway);

        DbDataKit.Operations.OperationAnswer answer;
        try
        {
            answer = gateway is null
                ? await running.CallAsync("identity-home show", [], context.Cancellation)
                : await running.CallAsync("identity-home set", new System.Text.Json.Nodes.JsonObject { ["gateway"] = gateway }, context.Cancellation);
        }
        // recovery: the command ends with what the channel said
        catch (DbDataKit.Operations.OperationChannelUnavailableException ex) { await context.Error.WriteLineAsync(ex.Message); return CliExit.Failure; }
        if (answer.Error is { } error)
        {
            await context.Error.WriteLineAsync(error.Text);
            return error.Kind == DbDataKit.Operations.OperationErrorKinds.Input ? CliExit.Usage : CliExit.Failure;
        }

        if (gateway is null)
        {
            var shown = System.Text.Json.JsonSerializer.Deserialize<IdentityHomeShown>(answer.Output!, DbDataKit.Operations.OperationJson.Options)!;
            await context.Out.WriteLineAsync($"identity.home: {shown.Setting ?? "not set"}");
            await context.Out.WriteLineAsync(shown.Server is null ? "Nobody signs in through an identity home yet." : $"People sign in through the identity home of {shown.Name} at {shown.Issuer}");
            foreach (var each in shown.Gateways) await context.Out.WriteLineAsync($"  {each.Name}  group {each.Group ?? "none"}  id {each.Id}");
            if (shown.Problem is { } problem) await context.Out.WriteLineAsync(problem);
            if (shown.Setting is { } setting) context.Data["setting"] = setting;
            if (shown.Server is { } server) context.Data["server"] = server;
            if (shown.Issuer is { } issuer) context.Data["issuer"] = issuer;
            return CliExit.Ok;
        }

        var chosen = System.Text.Json.JsonSerializer.Deserialize<IdentityHomeChosen>(answer.Output!, DbDataKit.Operations.OperationJson.Options)!;
        await context.Out.WriteLineAsync($"People sign in through the identity home of {chosen.Name} at {chosen.Issuer}");
        context.Data["server"] = chosen.Server;
        context.Data["issuer"] = chosen.Issuer;
        if (chosen.Warning is { } warning)
        {
            await context.Out.WriteLineAsync(warning);
            context.Data["warning"] = warning;
        }
        return CliExit.Ok;
    }

    private static async Task<int> SetupIdentityHomeStoppedAsync(CliArgs parsed, CliContext context, Func<string, string?>? environment, LocalOperationClient running, string? gateway)
    {
        if (gateway is null) { await context.Error.WriteLineAsync("Name the Gateway: setup identity-home <group, id or name> --recovery."); return CliExit.Usage; }
        if (await running.AnswersAsync(context.Cancellation))
        {
            await context.Error.WriteLineAsync("The console is running, so --recovery would change its settings under it: run `setup identity-home` without --recovery, and the running console makes the change.");
            return CliExit.Failure;
        }
        var directory = DirectoryOf(parsed, environment);
        var (_, registry) = OpenInstances(parsed, environment);
        var servers = registry.All();
        var (found, why) = ConsoleIdentitySettings.Resolve(gateway, servers);
        if (found is null) { await context.Error.WriteLineAsync($"The identity home was not changed: {why}."); return CliExit.Failure; }
        var name = ConsoleIdentitySettings.NameFor(found, servers);
        try { ConsoleIdentitySettings.Write(ConsoleState.SettingsFileIn(directory), name); }
        // recovery: the command ends with why the file was not written
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException) { await context.Error.WriteLineAsync(ex.Message); return CliExit.Failure; }
        new AuditLog(OpenState(parsed, environment), ConsoleState.ServiceId).Record(new AuditEvent("person", Environment.UserName, ConsoleHome.SetUpVerb, ViaKind: "command", TargetKind: "server", TargetId: found.InstanceId,
            Detail: System.Text.Json.JsonSerializer.Serialize(new { server = found.Name, what = "chosen" })));
        await context.Out.WriteLineAsync($"identity.home is {name}. The console registers at the identity home of {found.Name} when it starts.");
        context.Data["setting"] = name;
        context.Data["server"] = found.InstanceId;
        return CliExit.Ok;
    }

    /// <summary>
    /// <c>setup invite</c>: a join token in the console's state and the <c>pair</c> command that uses it, printed once. It opens the console's own state and
    /// certificate, so it runs on the console's machine as an account that can read its folder; the console's Add a server screen makes the same token.
    /// </summary>
    private static async Task<int> SetupInviteAsync(string[] args, CliContext context, Func<string, string?>? environment)
    {
        const string usage = "Usage: setup invite <gateway|runner|workspace|proxy-x64|proxy-x32> [--role <role>[,<role>...]] [--group <group>] [--minutes <n>] [--url <console address>] [--peers-url <address of its listener for peers>] [--repo <console directory>]";
        var parsed = CliArgs.Parse(args, new HashSet<string> { "vault-node" }, new HashSet<string> { "repo", "role", "group", "minutes", "url", "peers-url", "machine" });
        var host = parsed.Words.Count > 0 && parsed.Words[0].Equals(ConsoleHosts.Product, StringComparison.OrdinalIgnoreCase);
        if (parsed.Unknown.Count > 0 || (host ? parsed.Get("group") is not null : parsed.Words.Count != 1 || parsed.Get("machine") is not null || parsed.Has("vault-node")))
        {
            await context.Error.WriteLineAsync(usage);
            await context.Error.WriteLineAsync($"       setup invite host [<service>[:<group>]...] --machine <name> [--vault-node] [--role <role>[,<role>...]] [--minutes <n>] [--url <console address>] [--peers-url <address of its listener for peers>] [--repo <console directory>]   (services: {ConsoleHosts.ServiceList})");
            return CliExit.Usage;
        }
        var product = parsed.Words[0].ToLowerInvariant();
        if (!host && !ConsoleJoins.Products.ContainsKey(product)) { await context.Error.WriteLineAsync($"'{parsed.Words[0]}' is not a server that joins the console: {ConsoleJoins.ProductList}, or host for the services of a machine's host service."); return CliExit.Usage; }
        var ceiling = JoinTokens.DefaultCeiling;
        if (parsed.Get("role") is { } roles && (!ServerRoles.TryParse(roles.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries), out ceiling) || ceiling == ServerRole.None))
        {
            await context.Error.WriteLineAsync($"'{roles}' is not a role ceiling: give roles separated by commas ({string.Join(", ", ServerRoles.Names(ServerRoles.All))}).");
            return CliExit.Usage;
        }
        TimeSpan? lifetime = null;
        if (parsed.Get("minutes") is { } minutes)
        {
            if (!int.TryParse(minutes, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var m) || m < 1 || m > JoinTokens.MaxLifetime.TotalMinutes)
            {
                await context.Error.WriteLineAsync($"--minutes is a whole number from 1 to {JoinTokens.MaxLifetime.TotalMinutes:0}.");
                return CliExit.Usage;
            }
            lifetime = TimeSpan.FromMinutes(m);
        }
        var scope = new JoinScope(product, ceiling, parsed.Get("group"));
        if (scope.Problem() is { } problem) { await context.Error.WriteLineAsync($"The join token cannot be made: {problem}."); return CliExit.Usage; }
        IReadOnlyList<HostGrant> grants = [];
        var machine = "";
        if (host)
        {
            // the machine the token joins: the joining host must state it, and its certificate names it
            try { machine = ConsoleHosts.CheckMachine(parsed.Get("machine")); }
            catch (ArgumentException ex)
            {
                // recovery: a machine's name that is not one is a usage error, and the message says what a name is
                await context.Error.WriteLineAsync($"The machine's join token cannot be made: {ex.Message}");
                return CliExit.Usage;
            }
            // runner:eu names the Runner's group; every service gets the ceiling --role gives
            grants = [.. parsed.Words.Skip(1).Select(w => w.Split(':', 2)).Select(p => new HostGrant(p[0].ToLowerInvariant(), p.Length > 1 ? p[1] : null, [.. ServerRoles.Names(ceiling)]))];
            try { ConsoleHosts.Check(grants); }
            catch (ArgumentException ex) { await context.Error.WriteLineAsync($"The machine's join token cannot be made: {ex.Message}"); return CliExit.Usage; }
        }

        var directory = DirectoryOf(parsed, environment);
        var given = (parsed.Get("url") ?? AddressOf(directory)).TrimEnd('/');
        if (!Uri.TryCreate(given, UriKind.Absolute, out var address) || address.Scheme != Uri.UriSchemeHttps || address.AbsolutePath != "/")
        {
            await context.Error.WriteLineAsync($"The console's address '{given}' cannot be used: it is https://, a host and a port.");
            return CliExit.Usage;
        }
        address = ServerJoin.AddressFor(address);
        // the listener for peers is two ports above the web address unless the console was started with --peers-listen elsewhere, which --peers-url names
        int? peersPort = null;
        if (parsed.Get("peers-url") is { } peersText)
        {
            if (!Uri.TryCreate(peersText.TrimEnd('/'), UriKind.Absolute, out var peersUrl) || peersUrl.Scheme != Uri.UriSchemeHttps || peersUrl.AbsolutePath != "/"
                || !string.Equals(peersUrl.Host, address.Host, StringComparison.OrdinalIgnoreCase))
            {
                await context.Error.WriteLineAsync($"--peers-url '{peersText}' cannot be used: it is https://, the host of the console's address ({address.Host}) and the port of its listener for peers.");
                return CliExit.Usage;
            }
            peersPort = peersUrl.Port;
        }
        var database = OpenState(parsed, environment);
        // a joining server or machine pins the suite's root, which the console makes at its first start
        string fingerprint;
        using var trust = OpenTrust(parsed, environment);
        try
        {
            fingerprint = (await trust.StatusAsync(context.Cancellation)).Root;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or InvalidOperationException or InvalidDataException
            or SuiteTrustRefusedException or DbDataKit.Signer.SignerUnreachableException)
        {
            await context.Error.WriteLineAsync($"The suite's signer of the console in {directory} cannot be read: {ex.Message} Run the command as the console's account, once the console has started.");
            return CliExit.Failure;
        }
        // servers and machines join at the console's listener for peers; the token is recorded with the signer, which issues only for a token it recorded
        var joins = new ConsoleJoins(database, peersPort: () => peersPort ?? new ConsoleSettings(directory, address).PeersAddress.Port, suite: trust);
        address = joins.PeersAddress(address);
        var minted = host
            ? await new ConsoleHosts(database, joins).MintAsync(machine, grants, Environment.UserName, $"{Environment.UserName} (command line)", lifetime, actorKind: "command", ct: context.Cancellation)
            : await joins.MintAsync(scope, Environment.UserName, $"{Environment.UserName} (command line)", lifetime, actorKind: "command", ct: context.Cancellation);
        var command = host ? ConsoleHosts.Command(address, minted.Token, fingerprint, machine) : ConsoleJoins.Command(product, address, minted.Token, fingerprint);
        if (host)
        {
            await context.Out.WriteLineAsync(grants.Count == 0
                ? $"Run this on {machine}, as root, before {minted.Record.ExpiresAt.UtcDateTime:u}. It works once, and gives the machine's host its suite certificate; it lets the machine join no service:"
                : $"Run this on {machine}, as root, before {minted.Record.ExpiresAt.UtcDateTime:u}. It works once, and lets the machine join {string.Join(", ", grants.Select(g => g.Group is { } gr ? $"{g.Service} (group {gr})" : g.Service))}:");
            await context.Out.WriteLineAsync($"    {command}");
            context.Data["token"] = minted.Token;
            context.Data["services"] = grants.Select(g => g.Group is { } gr ? $"{g.Service}:{gr}" : g.Service).ToList();
            context.Data["machine"] = machine;
            // the host of the console's machine asks for this at setup: a policy that names no zones keeps its OpenBao node on the machine it names
            if (parsed.Has("vault-node"))
            {
                var (written, said) = trust.NameDefaultVaultNode(machine);
                if (written) new ConsoleConfigRepository(directory).Commit([trust.PolicyPath], $"Name {machine} as the machine of the vault node of zone {DbDataKit.Trust.TrustPolicy.DefaultZone}");
                await context.Out.WriteLineAsync(said);
                context.Data["vault_node"] = written;
            }
        }
        else
        {
            await context.Out.WriteLineAsync($"Run this on the {product}'s machine, as an administrator, before {minted.Record.ExpiresAt.UtcDateTime:u}. It works once:");
            await context.Out.WriteLineAsync($"    {command}");
        }
        if (address.IsLoopback)
            await context.Out.WriteLineAsync($"The command names {address.GetLeftPart(UriPartial.Authority)}, which only a server on this machine reaches. For another machine, make it with --url and the address that machine reaches the console at.");
        context.Data["command"] = command;
        // the same join as the text of join-request.yaml, for a caller that writes the file itself: the host service, into the server's host folder
        if (!host) context.Data["request"] = JoinRequestFile.From(address.GetLeftPart(UriPartial.Authority), Thumbprints.Format(fingerprint), minted.Token).Text();
        context.Data["console"] = address.GetLeftPart(UriPartial.Authority);
        context.Data["suite_root"] = Thumbprints.Format(fingerprint);
        context.Data["product"] = product;
        context.Data["token_id"] = minted.Record.Id;
        context.Data["expires"] = minted.Record.ExpiresAt.UtcDateTime.ToString("O");
        context.Data["role"] = ServerRoles.Names(ceiling).ToList();
        if (scope.Group is { } group) context.Data["group"] = group;
        return CliExit.Ok;
    }

    /// <summary>
    /// <c>setup link</c> (plan 23a FQ19): the console's first-run invitation made again, on the machine itself (it opens the console's own state and settings, which only an account that can read the directory can do; there is no API for it, so a remote
    /// caller cannot ask for one). It replaces every unused link, rewrites <c>FIRST-RUN.txt</c>, and the audit records that it was made and by which account. Once the console has a user there is no setup link to make.
    /// </summary>
    private static async Task<int> SetupLinkAsync(string[] args, CliContext context, Func<string, string?>? environment)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string>(), new HashSet<string> { "repo", "url" });
        if (parsed.Unknown.Count > 0 || parsed.Words.Count > 0) { await context.Error.WriteLineAsync("Usage: setup link [--url <address>] [--repo <console directory>]"); return CliExit.Usage; }
        var directory = DirectoryOf(parsed, environment);
        SetupLinkSettings settings;
        try { settings = SetupLinkSettingsFile.Load(Path.Combine(directory, ConsoleSettings.SettingsFileName), ConsoleSetupServers.Settings); }
        catch (InvalidOperationException ex) { await context.Error.WriteLineAsync(ex.Message); return CliExit.Failure; }
        var database = OpenState(parsed, environment);
        if (new IdentityUserStore(database).Any())
        {
            await context.Error.WriteLineAsync("The console has a user already, so there is no setup link to make. To let someone in, make an invitation: dbdatakit-console user invite --email <address>.");
            return CliExit.Failure;
        }
        var baseUrl = (parsed.Get("url") ?? AddressOf(directory)).TrimEnd('/');
        var link = SetupLink.Make(new IdentityInviteStore(database), settings, baseUrl);
        try
        {
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(Path.Combine(directory, BootstrapInvite.FileName), SetupLink.FileText(link, ConsoleHost.Auth.SetupLinkCommand));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await context.Error.WriteLineAsync($"Could not write {BootstrapInvite.FileName}: {ex.Message} (the link is below and works).");
        }
        // who made it and when it ends; never the code
        new AuditLog(database, ConsoleState.ServiceId).Record(new AuditEvent("person", Environment.UserName, "setup.link", ViaKind: "command", TargetKind: "setup", TargetId: "first-administrator",
            Detail: System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?> { ["expires"] = link.ExpiresAtUtc.UtcDateTime.ToString("O") })));
        await context.Out.WriteLineAsync($"A setup link for the first administrator. It works once and ends {link.ExpiresAtUtc:u}:");
        await context.Out.WriteLineAsync($"    {link.Url}");
        context.Data["url"] = link.Url;
        context.Data["expires"] = link.ExpiresAtUtc.UtcDateTime.ToString("O");
        return CliExit.Ok;
    }

    /// <summary>Opens the state database the way the server does. It is made if there is none, so an invitation can be printed before the first start.</summary>
    private static StateDatabase OpenState(CliArgs parsed, Func<string, string?>? environment)
    {
        var directory = DirectoryOf(parsed, environment);
        return ConsoleState.Open(directory, ConsoleState.Resolve(directory, environment).Settings, environment);
    }

    private static async Task<int> UserListAsync(string[] args, CliContext context, Func<string, string?>? environment)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string>(), new HashSet<string> { "repo" });
        if (parsed.Unknown.Count > 0 || parsed.Words.Count > 0) { await context.Error.WriteLineAsync("Usage: user list [--repo <console directory>]"); return CliExit.Usage; }
        var database = OpenState(parsed, environment);
        var users = new IdentityUserStore(database);
        var all = users.List();
        if (all.Count == 0) await context.Out.WriteLineAsync("No user yet. Start the console and redeem the invitation it writes, or run: user invite");
        foreach (var user in all)
            await context.Out.WriteLineAsync(
                $"{user.DisplayName}  {(user.Enabled ? "enabled" : "disabled")}  {users.CredentialsOf(user.Id).Count} way(s) to sign in  " +
                $"{(user.EmailVerified ? user.Email : user.Email is null ? "no email (set one: user set-email)" : user.Email + " (not verified: set it with user set-email)")}  id {user.Id}");
        context.Data["users"] = all.Select(u => new Dictionary<string, object?>
        {
            ["id"] = u.Id, ["name"] = u.DisplayName, ["enabled"] = u.Enabled, ["credentials"] = users.CredentialsOf(u.Id).Count, ["email"] = u.Email, ["emailVerified"] = u.EmailVerified,
        }).ToList();
        return CliExit.Ok;
    }

    /// <summary>
    /// <c>user invite</c>: the operation <c>invite create</c>, run by the console. While the console runs it is a call on its local channel; with <c>--recovery</c>, while it is stopped, the
    /// command runs the same operation on the console's state itself, and is refused while the console answers. <c>--url</c> names the address the link opens at, in place of the console's own.
    /// Design: docs/host-service.md#a-services-own-commands
    /// </summary>
    [DbDataKit.Failures.FailureEdge("the user invite command, before it exits")]
    private static async Task<int> UserInviteAsync(string[] args, CliContext context, Func<string, string?>? environment)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string> { "recovery" }, new HashSet<string> { "repo", "user", "url", "email" });
        if (parsed.Unknown.Count > 0 || parsed.Words.Count > 0) { await context.Error.WriteLineAsync("Usage: user invite (--email <address> | --user <id>) [--url <address>] [--repo <console directory>] [--recovery]"); return CliExit.Usage; }
        // A new account is for a person, named by their address in the list and the audit: so it is asked for.
        var email = parsed.Get("email");
        if (parsed.Get("user") is null == string.IsNullOrWhiteSpace(email))
        {
            await context.Error.WriteLineAsync("Name who the invitation is for: --email <address> for a new user, or --user <id> to give an existing user another way in ('user list' shows the ids).");
            return CliExit.Usage;
        }
        var input = new System.Text.Json.Nodes.JsonObject();
        if (parsed.Get("user") is { } forUser) input["for_user_id"] = forUser;
        else input["email"] = email;
        var directory = DirectoryOf(parsed, environment);
        var running = new LocalOperationClient(LocalChannelOf(directory, environment), "console");
        DbDataKit.Operations.OperationAnswer answer;
        if (!parsed.Has("recovery"))
        {
            try { answer = await running.CallAsync("invite create", input, context.Cancellation); }
            catch (DbDataKit.Operations.OperationChannelUnavailableException ex) { await context.Error.WriteLineAsync(ex.Message); return CliExit.Failure; }
        }
        else if (await running.AnswersAsync(context.Cancellation))
        {
            await context.Error.WriteLineAsync("The console is running, so --recovery would change its state under it: run `user invite` without --recovery, and the running console makes the invitation.");
            return CliExit.Failure;
        }
        else
        {
            // the console is stopped: the same operation, on its state, recorded in its audit as a command
            var database = OpenState(parsed, environment);
            var operations = new UserOperations(new IdentityUserStore(database), new IdentitySessionStore(database), new IdentityInviteStore(database), new Microsoft.AspNetCore.Http.HttpContextAccessor(),
                new InviteLinkAddress(() => AddressOf(directory)));
            var pipeline = new DbDataKit.Operations.OperationPipeline(new DbDataKit.Operations.OperationPipelineOptions
            {
                Audit = new ConsoleOperationAudit(new AuditLog(database, ConsoleState.ServiceId), Microsoft.Extensions.Logging.Abstractions.NullLogger<ConsoleOperationAudit>.Instance),
            });
            var result = await pipeline.InvokeAsync(operations.CreateInvite, LocalOperationChannel.Caller(), input, cancellation: context.Cancellation);
            answer = new DbDataKit.Operations.OperationAnswer(result.Output, null, result.Error);
        }
        if (answer.Error is { } error)
        {
            await context.Error.WriteLineAsync(error.Text);
            return error.Kind == DbDataKit.Operations.OperationErrorKinds.Input ? CliExit.Usage : CliExit.Failure;
        }
        var made = System.Text.Json.JsonSerializer.Deserialize<DbDataKit.Web.Auth.Controllers.CreatedInvite>(answer.Output!, DbDataKit.Operations.OperationJson.Options)!;
        // the code goes in the fragment, which a browser never sends to a server and an access log never records; --url gives the address before it
        var url = parsed.Get("url") is { } at ? $"{at.TrimEnd('/')}/invite#{made.Url.Split('#', 2)[1]}" : made.Url;
        await context.Out.WriteLineAsync($"An invitation to an account of the console, valid until {made.ExpiresAtUtc:u}:");
        await context.Out.WriteLineAsync($"    {url}");
        context.Data["url"] = url;
        context.Data["expires"] = made.ExpiresAtUtc.UtcDateTime.ToString("O");
        return CliExit.Ok;
    }

    private static async Task<int> UserSetEmailAsync(string[] args, CliContext context, Func<string, string?>? environment)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string>(), new HashSet<string> { "repo", "user", "email" });
        if (parsed.Unknown.Count > 0 || parsed.Words.Count > 0 || parsed.Get("user") is not { Length: > 0 } id || parsed.Get("email") is not { Length: > 0 } email)
        {
            await context.Error.WriteLineAsync("Usage: user set-email --user <id> --email <address> [--repo <console directory>]");
            return CliExit.Usage;
        }
        var users = new IdentityUserStore(OpenState(parsed, environment));
        if (users.Get(id) is null)
        {
            await context.Error.WriteLineAsync($"No user has the id '{id}'. 'user list' shows them.");
            return CliExit.Failure;
        }
        try
        {
            var user = users.SetVerifiedEmail(id, email);
            await context.Out.WriteLineAsync($"{user.DisplayName} is {user.Email} now; a Windows account or an identity home person with that address signs in as this user.");
            context.Data["id"] = user.Id;
            context.Data["email"] = user.Email;
            return CliExit.Ok;
        }
        catch (AccountConflictException ex)
        {
            await context.Error.WriteLineAsync(ex.Message);
            return CliExit.Failure;
        }
    }
}
