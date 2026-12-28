using DbDataKit.Runner.Connections;
using DbDataKit.Runner.Api;
using System.Globalization;
using System.Net.Http;
using DbDataKit.Cli;
using DbDataKit.Hosting.Cli;
using DbDataKit.Hosting.Startup;
using DbDataKit.Monitoring;
using DbDataKit.Runner;
using DbDataKit.Runner.Scheduler;
using DbDataKit.State;
using DbDataKit.Web.Trust;

namespace DbDataRunner.Server;

/// <summary>
/// The command line, in the grammar every DbData product shares (plan 13, C02): <c>dbdatakit-runner server run|id</c>, <c>pair</c> (the console's join command), <c>state</c>, <c>service</c>, <c>cert</c> and <c>health check</c>, and the runner's own
/// nouns: <c>runs list</c>, <c>tasks list|run|pause|resume</c> and <c>package install</c>. <c>--repo</c> names the server's directory (<see cref="RunnerSettings.DirectoryVariable"/> by default), as it does for the other
/// products' server verbs. The verbs that are not <c>server run</c> read and write the same state the server does, so they work with the server stopped (what they queue, a running server runs).
/// </summary>
public static class RunnerCli
{
    public const string Program = "dbdatakit-runner";

    /// <summary>Where <c>health check</c> asks when the server's settings file pins no address: the server's default address.</summary>
    public const string HealthUrl = "https://localhost:7840/health/live";

    private const string Where = "[--repo <server directory>]";

    public static Task<int> RunAsync(string[] args) => RunAsync(args, CliContext.Console());

    public static async Task<int> RunAsync(string[] args, CliContext context)
    {
        // Ctrl+C and the service manager's stop both end `server run` cleanly.
        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) => { e.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += onCancel;
        using var terminate = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM, c => { c.Cancel = true; stop.Cancel(); });
        try { return await DbDataKit.State.ServiceStateEngine.RunRefusingCleanlyAsync(() => DbDataKit.Secrets.Store.KeyPermissionException.RunRefusingCleanlyAsync(
            () => Router().RunAsync(args, context with { Cancellation = context.Cancellation.CanBeCanceled ? context.Cancellation : stop.Token }), context.Error), context.Error); }
        finally { Console.CancelKeyPress -= onCancel; }
    }

    public static NounRouter Router(Func<string, string?>? environment = null) => new(Program,
    [
        ServerNoun.Create((args, context) => RunServerAsync(args, context, environment))
            .With([ServerIdVerb.Create(args =>
            {
                // the group's id: every instance of a group shares one, kept in its state
                var directory = DirectoryOf(args, environment);
                return ServerIdVerb.Known(Path.Combine(directory, "server.yaml"), RunnerState.Open(directory, RunnerSettings.StateFrom(directory, environment), environment));
            })]),
        JoinPairCommand.Create(new PairCommandOptions(Program, args => DirectoryOf(args, environment))),
        RunsNoun(environment),
        TasksNoun(environment),
        RunnerLabelVerbs.Create(environment),
        OutboundNoun(environment),
        GroupKeyNoun(environment),
        RunnerLineageNoun.Create(environment),
        PackageNoun(environment),
        StateNoun(environment),
        SecretNoun(environment),
        RunnerCert.CertNoun(environment),
        HealthNoun.Create(new HttpHealthProbe(LoopbackTolerantClient()), HealthUrl,
            repo => ListenPorts.ReadPinned(Path.Combine(Path.GetFullPath(repo ?? RunnerSettings.DefaultDirectory(environment)), "server.yaml"))),
    ], RunnerServer.Version);

    /// <summary>
    /// The shared <c>secret</c> verbs over the runner's own store (<see cref="RunnerSecretStore"/>), in the folders the server itself uses: in a host's
    /// container, <c>dbdatakit-runner secret set dbdatakit:server:state:host</c> stores the password of the runner's state login. The store
    /// is opened, and its key made, only when a verb runs; a value comes from a hidden prompt or standard input, never an argument.
    /// </summary>
    private static Noun SecretNoun(Func<string, string?>? environment)
    {
        var directory = RunnerSettings.DefaultDirectory(environment);
        var shared = DbDataKit.Secrets.Cli.SecretNoun.Create(() => SecretCliOf(directory, environment),
            context => DbDataKit.Secrets.Cli.SecretNoun.Captured(context, new DbDataKit.Secrets.Cli.InputConsole(context.In)),
            (new DbDataKit.Hosting.Local.LocalOperationClient(LocalChannelOf(directory, environment), "runner"), "runner"));
        return new Noun("secret", "The runner's own secrets: the password of its state login (dbdatakit:server:state:<name>) and what its connections refer to", shared.Verbs);
    }

    /// <summary>The runner's local channel: the socket in its volume that its own commands call it on (<see cref="DbDataKit.Hosting.Local.LocalOperationChannel"/>).</summary>
    public static DbDataKit.Hosting.Local.LocalChannelOptions LocalChannelOf(string directory, Func<string, string?>? environment = null) =>
        DbDataKit.Hosting.Local.LocalOperationChannel.InVolume(Program, RunnerSettings.VolumeOf(Path.GetFullPath(directory), environment));

    // the runner's own store as the shared secret commands see it, opened when a command or a call needs it
    private static DbDataKit.Secrets.Cli.SecretCli SecretCliOf(string directory, Func<string, string?>? environment)
    {
        var store = new RunnerSecretStore(directory, environment).Open();
        return new DbDataKit.Secrets.Cli.SecretCli(new DbDataKit.Secrets.SecretResolverChain([store]), store, store, () => []);
    }

    /// <summary>
    /// <c>outbound show|set|clear</c> over the group's outbound list in its runner.yaml (the list the Packages page edits). A <c>set</c> that would cut off a connection of the runner names it and needs
    /// <c>--yes</c>; each change is audited as the person at this machine. A running server applies it within its refresh interval.
    /// </summary>
    private static Noun OutboundNoun(Func<string, string?>? environment)
    {
        StateDatabase Open(CliArgs args)
        {
            var directory = DirectoryOf(args, environment);
            return RunnerState.Open(directory, RunnerSettings.StateFrom(directory, environment), environment, RunnerSettings.GroupOf(DirectoryOf(args, environment)));
        }

        return OutboundCommand.Create(new OutboundCommandOptions(Program, ["repo"], "[--repo <server directory>]",
            args => new GroupOutboundList(GroupConfigOf(args, environment)),
            (args, outcome, detail) => new AuditLog(Open(args), RunnerState.ServiceId).Record(new AuditEvent("person", RunnerActor.Local().Id, OutboundCommand.SetVerb, outcome, ViaKind: "command",
                TargetKind: "group", TargetId: RunnerSettings.GroupOf(DirectoryOf(args, environment)), Detail: System.Text.Json.JsonSerializer.Serialize(detail))),
            (args, list) =>
            {
                var directory = DirectoryOf(args, environment);
                var state = Open(args);
                var settings = new RunnerSettings(directory, new Uri(RunnerSettings.DefaultListen));
                var catalog = new DbDataKit.Runner.Connections.LayeredConnectionCatalog(new DbDataKit.Runner.Connections.DirectoryConnectionCatalog(settings.ToHostSettings().ConnectionsDirectory),
                    new DbDataKit.Runner.Connections.StoredConnectionCatalog(new ConnectionCopies(state)));
                return RunnerOutbound.Problems(catalog, RunnerOutbound.Names(state, settings.ToHostSettings().ConnectionsDirectory), list);
            }));
    }

    /// <summary>
    /// <c>group-key show|reset</c> over the runner group's key (<see cref="RunnerGroupSecrets"/>): whether this instance holds it, and the way back
    /// when it is lost on every instance and in the console. The key protects only the logins sent to the group, which the reset removes.
    /// </summary>
    private static Noun GroupKeyNoun(Func<string, string?>? environment)
    {
        StateDatabase Open(CliArgs args)
        {
            var directory = DirectoryOf(args, environment);
            return RunnerState.Open(directory, RunnerSettings.StateFrom(directory, environment), environment, RunnerSettings.GroupOf(DirectoryOf(args, environment)));
        }

        return DbDataKit.Web.Trust.GroupKeyCommand.Create(new DbDataKit.Web.Trust.GroupKeyCommandOptions(Program, ["repo"], "[--repo <server directory>]",
            args =>
            {
                var store = new RunnerSecretStore(DirectoryOf(args, environment), environment);
                return new RunnerGroupSecrets(Open(args), () => store.Open(), store.Provider, () => store.Exists).Key;
            },
            Discard: null,
            (args, outcome, detail) => new AuditLog(Open(args), RunnerState.ServiceId).Record(new AuditEvent("person", RunnerActor.Local().Id, DbDataKit.Web.Trust.GroupKeyCommand.ResetVerb, outcome, ViaKind: "command",
                TargetKind: "group", TargetId: RunnerSettings.GroupOf(DirectoryOf(args, environment)), Detail: System.Text.Json.JsonSerializer.Serialize(detail)))));
    }

    /// <summary>The shared <c>state show|test|grants</c> verbs over the runner's state: the database the environment or <c>server.yaml</c> names (<c>--engine</c> overrides the engine), built from <see cref="RunnerState.Modules"/>.</summary>
    private static Noun StateNoun(Func<string, string?>? environment) => DbDataKit.State.Cli.StateVerbs.Create(new DbDataKit.State.Cli.StateVerbContext(
        Program, "the runner",
        args =>
        {
            var directory = DirectoryOf(args, environment);
            return DbDataKit.State.Cli.StateTarget.From(RunnerState.Resolve(directory, environment, args.Get("engine"), "--engine"), RunnerState.PathIn(directory), () => RunnerState.StateSecrets(directory, environment), RunnerState.SettingsFile(directory));
        },
        RunnerState.Modules, RunnerState.ScopeOf(), ["engine", "repo"], "[--engine sqlserver|postgres] [--repo <server directory>]") { ServerEnginesOnly = true });

    /// <summary>The server's certificate is self-signed, so a probe of its own address cannot validate it; it is accepted for a loopback address only, where the answer is this machine and the probe reads a status code and no body.</summary>
    private static HttpClient LoopbackTolerantClient() => new(new HttpClientHandler
    {
        ServerCertificateCustomValidationCallback = (request, _, _, errors) => errors == System.Net.Security.SslPolicyErrors.None || request.RequestUri is { IsLoopback: true },
    });

    private static string DirectoryOf(CliArgs args, Func<string, string?>? environment) =>
        Path.GetFullPath(args.Get("repo") ?? RunnerSettings.DefaultDirectory(environment));

    private static string DirectoryOf(IReadOnlyList<string> args, Func<string, string?>? environment)
    {
        // the last one wins, so an option given to the service command after the registered default overrides it
        var i = -1;
        for (var k = 0; k < args.Count; k++) if (args[k] == "--repo") i = k;
        return Path.GetFullPath(i >= 0 && i + 1 < args.Count ? args[i + 1] : RunnerSettings.DefaultDirectory(environment));
    }

    private static async Task<int> RunServerAsync(string[] args, CliContext context, Func<string, string?>? environment)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string> { FolderPermissions.FlagName, DevelopmentFlag.FlagName }, new HashSet<string> { "repo", "listen" });
        if (parsed.Unknown.Count > 0 || parsed.Words.Count > 0)
        {
            await context.Error.WriteLineAsync($"Unexpected: {string.Join(' ', parsed.Unknown.Concat(parsed.Words))}. Usage: server run [--repo <server directory>] [--listen https://<address>:<port>] [--skip-folder-permissions-check] [--development].");
            return CliExit.Usage;
        }
        IReadOnlyList<Uri>? listenFlag = null;
        if (parsed.Get("listen") is { } listenText)
        {
            try { listenFlag = ListenPorts.ParseFlag(listenText); }
            catch (FormatException e)
            {
                await context.Error.WriteLineAsync($"--listen is an https address or a list of them, such as https://127.0.0.1:7840. {e.Message}");
                return CliExit.Usage;
            }
        }

        // every step of the start is reported the same way in every server: the step that failed and why, in the startup-failure file, and a non-zero exit
        var directory = DirectoryOf(args, environment);
        var service = SuiteServices.Runner;
        RunnerSettings? settings = null;
        StateDatabase? state = null;
        System.Security.Cryptography.X509Certificates.X509Certificate2? certificate = null;
        Microsoft.AspNetCore.Builder.WebApplication? app = null;
        ListenChoice? listen = null;
        var settingsExit = (int?)null;
        var local = new DbDataKit.Operations.OperationMessageHandler(DbDataKit.Hosting.Local.LocalOperationChannel.Caller());
        DbDataKit.Hosting.Local.LocalChannelServer? channel = null;
        await using var channelStops = new DbDataKit.Hosting.Local.LocalChannelStop(() => channel);
        var result = await new StartupSequence(new StartupOptions
            {
                Service = service,
                DataFolder = directory,
                LogsRoot = SuiteServices.LogsRootFor(service, directory),
                Version = RunnerServer.Version,
                Warning = line => context.Error.WriteLine(line),
            })
            .Step(StartupStep.Folder, step =>
            {
                var settingsFile = Path.Combine(directory, "server.yaml");
                SkipFolderPermissions skip;
                try
                {
                    skip = SkipFolderPermissions.Read(parsed.Has(FolderPermissions.FlagName), settingsFile);
                    _ = DbDataKit.Sandbox.SandboxServiceSettings.Load(settingsFile);   // the sandbox: section, read strictly before anything starts
                    _ = DbDataKit.Runner.Connectors.HostedConnectionSettings.Load(settingsFile);   // the connections: section (the hosted calls' audit and handle limits), read strictly before anything starts
                    DbDataKit.Outbound.OutboundSettings.RefuseInFile(settingsFile, RunnerOutbound.WhereEdited);   // the outbound list is the group's, in its runner.yaml: a line left in server.yaml stops the start
                    DbDataKit.Logs.LogSettings.RefuseIn(settingsFile, RunnerGroupConfig.LogsKept);   // the logs: section is the group's, in its runner.yaml: a section left in server.yaml stops the start
                    _ = DbDataKit.Outbound.OutboundSettings.ReadRefresh(settingsFile);   // how often the list is read again, read strictly before anything starts
                    var resolvedState = RunnerState.Resolve(directory, environment);
                    // in a host's container with no state named: the host's state database, written into server.yaml with this runner's own login
                    // Design: docs/host-service.md#the-state-database
                    if (DbDataKit.State.Cli.HostStateSettings.WriteIfMissing(resolvedState.Settings, RunnerState.SettingsFile(directory), RunnerState.ScopeOf(RunnerSettings.GroupOf(directory)), service.Program, environment, line => context.Error.WriteLine(line)))
                        resolvedState = RunnerState.Resolve(directory, environment);
                    ServiceStateEngine.Require(resolvedState.Settings, RunnerSettings.ServiceName, "Runner", RunnerState.SettingsFile(directory), resolvedState.Sources.Engine);
                    // --listen, else the port pinned in server.yaml, else a free port of the Runner's sub-block (pinned once the server listens on it)
                    listen = ListenPorts.ResolveAll(service, listenFlag, Path.Combine(directory, "server.yaml"), new Uri(RunnerSettings.DefaultListen), step.Options.ExcludedPorts());
                    settings = new RunnerSettings(directory, listen.Address) { Volume = RunnerSettings.VolumeOf(directory, environment), ListenAll = listen.Addresses, State = resolvedState.Settings, StateSources = resolvedState.Sources, Channels = RunnerSettings.ChannelsOf(RunnerSettings.VolumeOf(directory, environment)), StrayChannels = RunnerSettings.StrayChannelsOf(RunnerSettings.VolumeOf(directory, environment)), MaxArtifactBytes = RunnerSettings.MaxArtifactBytesFrom(environment), ActivationMaxWait = RunnerSettings.ActivationMaxWaitFrom(environment), Group = RunnerSettings.GroupOf(directory), TaskEnvironment = RunnerSettings.TaskEnvironmentFrom(environment), SkipFolderPermissionsCheck = skip.IsOn, Development = parsed.Has(DevelopmentFlag.FlagName) };
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or DbDataKit.Outbound.OutboundSettingsException or DbDataKit.Logs.LogSettingsException)
                {
                    settingsExit = CliExit.Usage;
                    throw;
                }
                // the development flag gives every call without a token a person: only on this machine, and never under a service manager
                if (settings.Development) DevelopmentFlag.Check(listen.Addresses, DbDataKit.Hosting.DbDataHostExtensions.ServiceManager());
                step.CheckFolderPermissions(settings.Directory, skip, settingsFile);
                Directory.CreateDirectory(settings.Directory);
                if (settings.Volume != settings.Directory)
                {
                    step.CheckFolderPermissions(settings.Volume, skip, settingsFile);
                    Directory.CreateDirectory(settings.Volume);
                }
                // the runner's own commands reach it on its local channel from here on, before its state is open, so its state login can be stored while it waits
                // Design: docs/host-service.md#a-services-own-commands
                local.Serve(new DbDataKit.Secrets.Cli.SecretOperations(() => SecretCliOf(settings.Directory, environment)).All, new DbDataKit.Operations.OperationPipeline());
                channel = DbDataKit.Hosting.Local.LocalOperationChannel.Serve(LocalChannelOf(settings.Directory, environment), local);
            })
            .Step(StartupStep.Certificate, _ => certificate = DbDataKit.Hosting.Certificates.DirectoryCertificate.Load(settings!.Volume, new RunnerSecretStore(settings.Directory, environment).Open, renewWhenDue: false))
            .Step(StartupStep.State, _ =>
            {
                DbDataKit.State.Cli.HostStateSettings.WaitForPassword(settings!.State, () => RunnerState.StateSecrets(settings.Directory, environment), service.Program, environment, line => context.Error.WriteLine(line), cancellation: context.Cancellation);
                state = RunnerState.Open(settings!.Directory, settings.State, environment, settings.Group);
                app = RunnerServer.Build(settings, certificate!, line => context.Error.WriteLine(line), state);
            })
            .Step(StartupStep.Ports, (step, ct) => step.BindAsync(listen!, app!.StartAsync, cancellationToken: ct))
            .Step(StartupStep.Join, (_, ct) => RunnerServer.JoinAsync(app!, settings!, certificate!, state!, ct))
            .RunAsync(context.Cancellation);
        if (!result.Succeeded)
        {
            await context.Error.WriteLineAsync(result.Summary());
            if (app is not null) await app.DisposeAsync();
            return settingsExit ?? result.ExitCode;
        }

        await context.Out.WriteLineAsync($"Serving on {listen!.Address} (instance {RunnerServer.InstanceId(state!)}, state on {state!.Dialect.Engine}, channels {string.Join(", ", settings!.Channels)}). A console it has not joined makes the command that joins it on its Add a server page.");
        try
        {
            // the host's own lifetime: Ctrl+C, SIGTERM, systemd and the Windows service manager all stop it the same way; the runner stops its tasks with their grace period first
            await Microsoft.Extensions.Hosting.HostingAbstractionsHostExtensions.WaitForShutdownAsync(app!, context.Cancellation);
        }
        catch (InvalidOperationException ex)
        {
            // for instance, the task host is missing: said once, with what to do
            await context.Error.WriteLineAsync(ex.Message);
            return CliExit.Failure;
        }
        finally
        {
            await app!.DisposeAsync();
        }

        return CliExit.Ok;
    }

    // ---- local verbs, on the same state the server uses

    // the bindings of the runner's packages are bindings.yaml of its copy, which the commands read and write as the server does
    private static StateDatabase OpenState(CliArgs parsed, Func<string, string?>? environment)
    {
        var state = RunnerState.Open(DirectoryOf(parsed, environment), RunnerSettings.StateFrom(DirectoryOf(parsed, environment), environment), environment);
        RunnerConfigCopyApi.UseBindings(state, RunnerConfigCopyApi.Open(RunnerSettings.VolumeOf(DirectoryOf(parsed, environment), environment)));
        return state;
    }

    /// <summary>The group's settings file (<c>runner.yaml</c>) in this runner's copy of the console's configuration, the one the server reads.</summary>
    private static GroupConfigFile GroupConfigOf(CliArgs parsed, Func<string, string?>? environment) =>
        RunnerGroupConfig.Open(RunnerConfigCopyApi.Open(RunnerSettings.VolumeOf(DirectoryOf(parsed, environment), environment)));

    private static RunnerControl ControlOf(CliArgs parsed, StateDatabase state, Func<string, string?>? environment) =>
        RunnerControl.ForCommands(state, RunnerSettings.ChannelsOf(RunnerSettings.VolumeOf(DirectoryOf(parsed, environment), environment)), Path.Combine(DirectoryOf(parsed, environment), DbDataKit.Recovery.RecoveryFiles.RunnerCacheFolder));

    private static readonly string RunSchema = DataSchemas.Object(
        [("id", DataSchemas.String), ("package", DataSchemas.String), ("channel", DataSchemas.String), ("task", DataSchemas.String), ("version", DataSchemas.String), ("attempt", DataSchemas.Integer), ("outcome", DataSchemas.String), ("started", DataSchemas.String)],
        "id", "outcome", "started");

    private static Noun RunsNoun(Func<string, string?>? environment) => new("runs", "The run history of the tasks",
    [
        new Verb("list", "The runs, newest first: when, how it ended, which task and version, the attempt and why it failed", EffectClass.OfflineOnly,
            $"[--package <name>] [--channel <name>] [--task <name>] [--outcome <outcome>] [--limit <n>] {Where}",
            (args, context) => RunsListAsync(args, context, environment),
            DataSchemas.Object([("runs", DataSchemas.ListOf(RunSchema))], "runs")),
        new Verb("cancel", "Stop a run: one not started is cancelled, one that runs is asked to stop and its process is ended after the grace period (a running server does it); it is not retried", EffectClass.TargetDataWrites,
            $"<run id> {Where}", (args, context) => RunsCancelAsync(args, context, environment),
            DataSchemas.Object([("run_id", DataSchemas.String), ("task", DataSchemas.String), ("state", DataSchemas.String)], "run_id", "state")),
    ]);

    private static async Task<int> RunsCancelAsync(string[] args, CliContext context, Func<string, string?>? environment)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string>(), new HashSet<string> { "repo" });
        if (parsed.Unknown.Count > 0 || parsed.Words.Count != 1)
        {
            await context.Error.WriteLineAsync($"Usage: runs cancel <run id> {Where}");
            return CliExit.Usage;
        }
        if (!Guid.TryParse(parsed.Words[0], out var id))
        {
            await context.Error.WriteLineAsync($"'{parsed.Words[0]}' is not a run id: write the id 'runs list' shows, such as 0f8c2a1e-5b7d-4c3e-9a61-2d4e8f0b7c95.");
            return CliExit.Usage;
        }

        var state = OpenState(parsed, environment);
        // the same act as the operation run cancel, audited the same way; the server that holds the run stops it at its next heartbeat
        var (outcome, task) = ControlOf(parsed, state, environment).CancelRun(id, RunnerActor.Local());
        switch (outcome)
        {
            case RunCancelOutcome.Unknown:
                await context.Error.WriteLineAsync(RunCancelText.Unknown(id));
                return CliExit.Failure;
            case RunCancelOutcome.AlreadyEnded:
                await context.Error.WriteLineAsync(RunCancelText.AlreadyEnded(id));
                return CliExit.Failure;
        }
        context.Data["run_id"] = id.ToString();
        context.Data["task"] = task?.ToString();
        context.Data["state"] = RunCancelText.State(outcome);
        await context.Out.WriteLineAsync(outcome == RunCancelOutcome.Cancelled
            ? $"Cancelled the run {id} of {task}: it had not started."
            : $"Asked the run {id} of {task} to stop. A running server stops it within a few seconds, and ends its process if it has not stopped after the grace period.");
        return CliExit.Ok;
    }

    private static async Task<int> RunsListAsync(string[] args, CliContext context, Func<string, string?>? environment)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string>(), new HashSet<string> { "package", "channel", "task", "outcome", "limit", "repo" });
        if (parsed.Unknown.Count > 0 || parsed.Words.Count > 0)
        {
            await context.Error.WriteLineAsync($"Usage: runs list [--package <name>] [--channel <name>] [--task <name>] [--outcome <outcome>] [--limit <n>] {Where}");
            return CliExit.Usage;
        }

        RunOutcome? outcome = null;
        if (parsed.Get("outcome") is { } text)
        {
            if (!RunOutcomeNames.TryParse(text, out var one))
            {
                await context.Error.WriteLineAsync(RunOutcomeNames.NotAnOutcome(text));
                return CliExit.Usage;
            }
            outcome = one;
        }

        var limit = 20;
        if (parsed.Get("limit") is { } limitText && (!int.TryParse(limitText, NumberStyles.None, CultureInfo.InvariantCulture, out limit) || limit is < 1 or > 1000))
        {
            await context.Error.WriteLineAsync("--limit is a whole number from 1 to 1000.");
            return CliExit.Usage;
        }

        string? package = parsed.Get("package"), channel = parsed.Get("channel"), task = parsed.Get("task");
        if (task is not null && (package is null || channel is null))
        {
            await context.Error.WriteLineAsync("--task needs --package and --channel.");
            return CliExit.Usage;
        }

        var state = OpenState(parsed, environment);
        var runs = new RunStore(state, RunnerState.EngineService).Read(new RunQuery(RunnerState.EngineService, task is null ? null : $"{package}/{channel}/{task}", outcome, Limit: limit, Package: package, Channel: channel));
        if (runs.Count == 0) await context.Out.WriteLineAsync("No run yet.");
        foreach (var run in runs)
        {
            var failure = run.Run.Failure is { } f ? $"  {f.Kind}: {f.Message}" : "";
            await context.Out.WriteLineAsync($"{run.Run.Started.UtcDateTime:yyyy-MM-dd HH:mm:ss}  {RunOutcomeNames.Of(run.Run.Outcome),-10} {run.Run.JobId}  v{run.PackageVersion}  attempt {run.Attempt}  {run.Id}{failure}");
        }

        context.Data["runs"] = runs.Select(r => new Dictionary<string, object?>
        {
            ["id"] = r.Id.ToString(),
            ["package"] = r.Package,
            ["channel"] = r.Channel,
            ["task"] = TaskRef.TryParse(r.Run.JobId, out var reference) ? reference.Task : r.Run.JobId,
            ["version"] = r.PackageVersion,
            ["attempt"] = r.Attempt,
            ["outcome"] = RunOutcomeNames.Of(r.Run.Outcome),
            ["started"] = r.Run.Started.UtcDateTime.ToString("O"),
        }).ToList();
        return CliExit.Ok;
    }

    private static Noun TasksNoun(Func<string, string?>? environment) => new("tasks", "The scheduled tasks of the installed packages",
    [
        new Verb("list", "The tasks of the channels this runner serves: version, next due, the last run, whether paused, and a problem with the task's row", EffectClass.OfflineOnly, Where,
            (args, context) => TasksListAsync(args, context, environment),
            DataSchemas.Object([("tasks", DataSchemas.ListOf(DataSchemas.Object([("task", DataSchemas.String), ("version", DataSchemas.String), ("paused", DataSchemas.Boolean)], "task", "version", "paused")))], "tasks")),
        new Verb("run", "Queue a run of the task now, apart from its schedule (a running server runs it); inputs are name=value words; with --dry-run (only for a task whose manifest declares the capability dry-run; any other is refused) the task reads what it reads and nothing is written or sent, and the log lists what would have been", EffectClass.TargetDataWrites,
            $"<package>/<channel>/<task> [name=value ...] [--dry-run] {Where}", (args, context) => TaskActAsync("run", args, context, environment),
            DataSchemas.Object([("task", DataSchemas.String), ("queued", DataSchemas.Boolean), ("run_id", DataSchemas.String), ("dry_run", DataSchemas.Boolean)], "task", "queued")),
        new Verb("pause", "Stop the task from being queued at its scheduled times (a run going is not touched; run-now still works)", EffectClass.TargetDataWrites,
            $"<package>/<channel>/<task> {Where}", (args, context) => TaskActAsync("pause", args, context, environment),
            DataSchemas.Object([("task", DataSchemas.String), ("paused", DataSchemas.Boolean)], "task", "paused")),
        new Verb("resume", "Let a paused task be queued at its scheduled times again", EffectClass.TargetDataWrites,
            $"<package>/<channel>/<task> {Where}", (args, context) => TaskActAsync("resume", args, context, environment),
            DataSchemas.Object([("task", DataSchemas.String), ("paused", DataSchemas.Boolean)], "task", "paused")),
    ]);

    private static async Task<int> TasksListAsync(string[] args, CliContext context, Func<string, string?>? environment)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string>(), new HashSet<string> { "repo" });
        if (parsed.Unknown.Count > 0 || parsed.Words.Count > 0)
        {
            await context.Error.WriteLineAsync($"Usage: tasks list {Where}");
            return CliExit.Usage;
        }

        var state = OpenState(parsed, environment);
        var status = ControlOf(parsed, state, environment).Status();
        if (status.Tasks.Count == 0) await context.Out.WriteLineAsync("No task: install a package with 'package install'.");
        foreach (var t in status.Tasks)
        {
            var last = t.LastRun is { } run ? $"last {RunOutcomeNames.Of(run.Run.Outcome)} {run.Run.Started.UtcDateTime:yyyy-MM-dd HH:mm}" : "never run";
            var next = t.NextDue is { } due ? $"next {due.UtcDateTime:yyyy-MM-dd HH:mm}" : "no schedule";
            await context.Out.WriteLineAsync($"{t.Task}  v{t.Version}  {next}  {last}{(t.Paused ? $"  PAUSED by {t.PausedBy}" : "")}{(t.Problem is null ? "" : $"  PROBLEM: {t.Problem}")}{(t.WaitingReason is null ? "" : $"  WAITING: {t.WaitingReason}")}");
        }

        context.Data["tasks"] = status.Tasks.Select(t => new Dictionary<string, object?> { ["task"] = t.Task.ToString(), ["version"] = t.Version, ["paused"] = t.Paused, ["next_due"] = t.NextDue?.UtcDateTime.ToString("O"), ["problem"] = t.Problem, ["waiting_reason"] = t.WaitingReason }).ToList();
        return CliExit.Ok;
    }

    private static async Task<int> TaskActAsync(string act, string[] args, CliContext context, Func<string, string?>? environment)
    {
        var parsed = CliArgs.Parse(args, act == "run" ? new HashSet<string> { "dry-run" } : new HashSet<string>(), new HashSet<string> { "repo" });
        var usage = act == "run" ? $"Usage: tasks run <package>/<channel>/<task> [name=value ...] [--dry-run] {Where}" : $"Usage: tasks {act} <package>/<channel>/<task> {Where}";
        if (parsed.Unknown.Count > 0 || parsed.Words.Count == 0 || (act != "run" && parsed.Words.Count != 1))
        {
            await context.Error.WriteLineAsync(usage);
            return CliExit.Usage;
        }
        if (!TaskRef.TryParse(parsed.Words[0], out var task))
        {
            await context.Error.WriteLineAsync($"'{parsed.Words[0]}' is not a task reference: write package/channel/task, each a name such as orders-sync/prod/extract.");
            return CliExit.Usage;
        }

        var inputs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var word in parsed.Words.Skip(1))
        {
            var at = word.IndexOf('=');
            if (at < 1)
            {
                await context.Error.WriteLineAsync($"'{word}' is not an input: write name=value.");
                return CliExit.Usage;
            }
            inputs[word[..at]] = word[(at + 1)..];
        }

        var state = OpenState(parsed, environment);
        var control = ControlOf(parsed, state, environment);
        var actor = RunnerActor.Local();
        try
        {
            switch (act)
            {
                case "run":
                    var dry = parsed.Has("dry-run");
                    // only a task that declares a dry run gets one; any other would ignore the word and run for real
                    // Design: docs/integrations.md#8-dry-run-and-trial-runs
                    var dryDeclared = await control.SupportsDryRunAsync(task);
                    if (dry && dryDeclared == false)
                    {
                        control.Refused(RunnerControl.RunVerb, task, actor, "a dry run of a task that does not declare one would run for real");
                        await context.Error.WriteLineAsync(RunnerScheduler.DryRunRefusal(task));
                        return CliExit.Failure;
                    }

                    if (!(dry && dryDeclared == true) && await control.IsDdlAsync(task) == true)
                    {
                        await context.Error.WriteLineAsync($"{task} creates, alters or drops tables, so it starts only from the console after a person approves its statements.{(dryDeclared == true ? " Use --dry-run to read what it would do." : "")}");
                        return CliExit.Failure;
                    }

                    var result = control.RunNow(task, inputs, actor, dry);
                    context.Data["task"] = task.ToString();
                    context.Data["queued"] = result.Queued;
                    context.Data["dry_run"] = dry;
                    context.Data["run_id"] = result.RunId?.ToString();
                    await context.Out.WriteLineAsync(result.Queued
                        ? $"Queued {(dry ? "a dry run of " : "")}{task} (run {result.RunId}). A running server starts it within a few seconds.{(dry ? " The log of the run lists what it would have sent; nothing is written." : "")}"
                        : $"{task} is queued or running already; nothing was queued.");
                    return result.Queued ? CliExit.Ok : CliExit.Failure;
                case "pause":
                    control.Pause(task, actor);
                    context.Data["task"] = task.ToString();
                    context.Data["paused"] = true;
                    await context.Out.WriteLineAsync($"Paused {task}. A run going is not touched; 'tasks run' still starts one.");
                    return CliExit.Ok;
                default:
                    control.Resume(task, actor);
                    context.Data["task"] = task.ToString();
                    context.Data["paused"] = false;
                    await context.Out.WriteLineAsync($"Resumed {task}.");
                    return CliExit.Ok;
            }
        }
        catch (UnknownTaskException ex)
        {
            await context.Error.WriteLineAsync(ex.Message);
            return CliExit.Failure;
        }
        catch (RunRequestRefusedException ex)
        {
            await context.Error.WriteLineAsync(ex.Message);
            return CliExit.Failure;
        }
    }

    private static Noun PackageNoun(Func<string, string?>? environment) => new("package", "Packages in a runner: install into this runner's own state (the development path), build and test an integration, and the publishing settings",
    [
        new Verb("require-signatures", "Show, or with on or off set, whether this runner refuses a version that is not signed (plan 30 section 6.2; the signature check itself is not built yet, so 'on' refuses every publish)", EffectClass.TargetDataWrites,
            $"[on|off] {Where}", (args, context) => PackageRequireSignaturesAsync(args, context, environment),
            DataSchemas.Object([("require_signatures", DataSchemas.Boolean)], "require_signatures")),
        new Verb("require-trial-run", "Show, or with on or off set, whether a version reaches production only after a trial run: a run that succeeded in a channel other than prod, where its connections are bound to that channel's own (plan 27a IX16; a dry run does not count)", EffectClass.TargetDataWrites,
            $"[on|off] {Where}", (args, context) => PackageRequireTrialRunAsync(args, context, environment),
            DataSchemas.Object([("require_trial_run", DataSchemas.Boolean)], "require_trial_run")),
        new Verb("allow-production-binding", "Choose, as an explicit and recorded act, that a channel other than prod uses the connection prod uses for a slot of the package (plan 27a IX17): what the task sends or writes there reaches production's far side. Without --confirm nothing changes; --revoke takes the choice back", EffectClass.TargetDataWrites,
            $"<package> <slot> <channel> [--confirm] [--revoke] [--note <text>] {Where}", (args, context) => PackageAllowProductionBindingAsync(args, context, environment),
            DataSchemas.Object([("package", DataSchemas.String), ("slot", DataSchemas.String), ("channel", DataSchemas.String), ("allowed", DataSchemas.Boolean)], "package", "slot", "channel", "allowed")),
        new Verb("install", "Put a package into this runner's own state, served at once: reads a package/1 manifest and a directory of files, stores them, makes them the channel's active version and replaces the channel's task schedule", EffectClass.TargetDataWrites,
            $"<manifest.yaml> <directory> [--channel <name>] {Where}", (args, context) => PackageInstallAsync(args, context, environment),
            DataSchemas.Object([("package", DataSchemas.String), ("channel", DataSchemas.String), ("version", DataSchemas.Integer), ("changed", DataSchemas.Boolean), ("files", DataSchemas.Integer), ("tasks", DataSchemas.StringList)], "package", "channel", "version", "changed")),
        new Verb("bind", "Bind connection slots of a package in a channel, in this runner's own state (the development path, beside install): each word is <slot>=<connection>, a connection of this runner's catalog; a production connection shared with another channel is refused, as on the Packages screen", EffectClass.TargetDataWrites,
            $"<package> <slot>=<connection>... [--channel <name>] {Where}", (args, context) => PackageBindAsync(args, context, environment),
            DataSchemas.Object([("package", DataSchemas.String), ("channel", DataSchemas.String), ("slots", DataSchemas.StringList)], "package", "channel", "slots")),
        new Verb("build", IntegrationVerbs.BuildSummary, EffectClass.RepoFilesOnly,
            $"<project directory> --out <directory> {IntegrationVerbs.Options}", (args, context) => IntegrationVerbs.BuildAsync(args, context, environment), IntegrationVerbs.BuildSchema),
        new Verb("test", IntegrationVerbs.TestSummary, EffectClass.RepoFilesOnly,
            $"<project directory> {IntegrationVerbs.Options}", (args, context) => IntegrationVerbs.TestAsync(args, context, environment), IntegrationVerbs.TestSchema),
    ]);

    private static async Task<int> PackageInstallAsync(string[] args, CliContext context, Func<string, string?>? environment)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string>(), new HashSet<string> { "channel", "repo" });
        if (parsed.Unknown.Count > 0 || parsed.Words.Count != 2)
        {
            await context.Error.WriteLineAsync($"Usage: package install <manifest.yaml> <directory> [--channel <name>] {Where}");
            return CliExit.Usage;
        }

        var channel = parsed.Get("channel") ?? DbDataKit.Dialect.ReleaseChannelNames.Dev;
        var state = OpenState(parsed, environment);
        try
        {
            var installed = RunnerPackageInstaller.Install(state, parsed.Words[0], parsed.Words[1], channel, "local:" + Environment.UserName, GroupConfigOf(parsed, environment));
            await context.Out.WriteLineAsync(installed.Changed
                ? $"Installed {installed.Package} on {channel}: version {installed.Version}, {installed.Files} file(s), tasks {string.Join(", ", installed.Tasks)}."
                : $"{installed.Package} on {channel} is at version {installed.Version} already with this content; its task schedule was refreshed.");
            context.Data["package"] = installed.Package;
            context.Data["channel"] = installed.Channel;
            context.Data["version"] = installed.Version;
            context.Data["changed"] = installed.Changed;
            context.Data["files"] = installed.Files;
            context.Data["tasks"] = installed.Tasks.ToList();
            return CliExit.Ok;
        }
        catch (PackageInstallException ex)
        {
            await context.Error.WriteLineAsync(ex.Message);
            return CliExit.Failure;
        }
    }

    // Binds through the same service layer as the publishing API's bind, so the names, the production check and the audit are the API's; a package
    // whose version declares a slot can then be installed in the channel.
    private static async Task<int> PackageBindAsync(string[] args, CliContext context, Func<string, string?>? environment)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string>(), new HashSet<string> { "channel", "repo" });
        var slots = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var word in parsed.Words.Skip(1))
        {
            var equals = word.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0 || equals == word.Length - 1 || !slots.TryAdd(word[..equals], word[(equals + 1)..])) { slots.Clear(); break; }
        }

        if (parsed.Unknown.Count > 0 || parsed.Words.Count < 2 || slots.Count != parsed.Words.Count - 1)
        {
            await context.Error.WriteLineAsync($"Usage: package bind <package> <slot>=<connection>... [--channel <name>] {Where}");
            return CliExit.Usage;
        }

        var (package, channel) = (parsed.Words[0], parsed.Get("channel") ?? DbDataKit.Dialect.ReleaseChannelNames.Dev);
        var state = OpenState(parsed, environment);
        try
        {
            var bound = new RunnerPublishing(state).Bind(package, channel, slots, null, new RunnerActor("local:" + Environment.UserName, "local:" + Environment.UserName, "command"));
            await context.Out.WriteLineAsync($"{package} in {channel}: {string.Join(", ", bound.Select(b => $"{b.Slot} -> {b.BoundTo}"))}.");
            context.Data["package"] = package;
            context.Data["channel"] = channel;
            context.Data["slots"] = slots.Keys.Order(StringComparer.Ordinal).ToList();
            return CliExit.Ok;
        }
        catch (RunnerPublishException ex)
        {
            await context.Error.WriteLineAsync(ex.Message);
            return CliExit.Failure;
        }
    }

    private static async Task<int> PackageAllowProductionBindingAsync(string[] args, CliContext context, Func<string, string?>? environment)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string> { "confirm", "revoke" }, new HashSet<string> { "repo", "note" });
        if (parsed.Unknown.Count > 0 || parsed.Words.Count != 3)
        {
            await context.Error.WriteLineAsync($"Usage: package allow-production-binding <package> <slot> <channel> [--confirm] [--revoke] [--note <text>] {Where}");
            return CliExit.Usage;
        }

        var (package, slot, channel) = (parsed.Words[0], parsed.Words[1], parsed.Words[2]);
        var channels = DbDataKit.Connections.Bindings.ReleaseChannelsFile.Read(RunnerSettings.VolumeOf(DirectoryOf(parsed, environment), environment));
        if (DbDataKit.Dialect.ReleaseChannelNames.IsProduction(channels, channel))
        {
            await context.Error.WriteLineAsync($"{channel} is a production channel, which uses production's connection by being production; the choice is for a channel that is not production.");
            return CliExit.Usage;
        }

        var publisher = new DefinitionPublisher(OpenState(parsed, environment), RunnerPackages.Kinds(), null, "runner");
        var actor = RunnerActor.Local();
        context.Data["package"] = package;
        context.Data["slot"] = slot;
        context.Data["channel"] = channel;
        if (parsed.Has("revoke"))
        {
            var revoked = false;
            publisher.BindingStore.Change(RunnerPublishing.Kind, package, channel, current =>
            {
                if (!current.ProductionConfirmed.ContainsKey(slot)) return current;
                revoked = true;
                var grants = new Dictionary<string, BindingGrant>(current.ProductionConfirmed, StringComparer.Ordinal);
                grants.Remove(slot);
                return current with { ProductionConfirmed = grants };
            }, RunnerPublishing.ChangeBy(actor, $"Take back the confirmation that {package} {slot} uses production's connection in {channel}"));
            context.Data["allowed"] = false;
            await context.Out.WriteLineAsync(revoked ? $"Taken back: {channel} no longer may use production's connection for {slot} of {package}." : $"There was no confirmation for {slot} of {package} in {channel}.");
            return CliExit.Ok;
        }

        if (!parsed.Has("confirm"))
        {
            context.Data["allowed"] = false;
            await context.Error.WriteLineAsync($"{PostureSetting.ProductionBindingOnNonProduction.Effect} Nothing was changed. To accept this for {slot} of {package} in {channel}, run again with --confirm.");
            return CliExit.Failure;
        }

        if (!publisher.ChannelBindingsOf(channel, RunnerPublishing.Kind, package).Slots.ContainsKey(slot))
        {
            context.Data["allowed"] = false;
            await context.Error.WriteLineAsync($"The slot '{slot}' of '{package}' is not bound in '{channel}': bind it first, then confirm its connection.");
            return CliExit.Failure;
        }

        publisher.BindingStore.Change(RunnerPublishing.Kind, package, channel, current => current.ProductionConfirmed.ContainsKey(slot) ? current
            : current with { ProductionConfirmed = new Dictionary<string, BindingGrant>(current.ProductionConfirmed, StringComparer.Ordinal) { [slot] = new BindingGrant(actor.Id, DateTimeOffset.UtcNow, parsed.Get("note")) } },
            RunnerPublishing.ChangeBy(actor, $"Confirm that {package} {slot} uses production's connection in {channel}"));
        context.Data["allowed"] = true;
        await context.Out.WriteLineAsync($"Recorded: {channel} may use production's connection for {slot} of {package} (by {actor.Id}, in the group's bindings.yaml).");
        return CliExit.Ok;
    }

    private static async Task<int> PackageRequireTrialRunAsync(string[] args, CliContext context, Func<string, string?>? environment)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string>(), new HashSet<string> { "repo" });
        if (parsed.Unknown.Count > 0 || parsed.Words.Count > 1 || (parsed.Words.Count == 1 && parsed.Words[0] is not ("on" or "off")))
        {
            await context.Error.WriteLineAsync($"Usage: package require-trial-run [on|off] {Where}");
            return CliExit.Usage;
        }

        var publishing = new RunnerPublishing(OpenState(parsed, environment)) { Config = GroupConfigOf(parsed, environment) };
        if (parsed.Words.Count == 1) publishing.SetRequireTrialRun(parsed.Words[0] == "on", RunnerActor.Local());
        await context.Out.WriteLineAsync($"A trial run is {(publishing.RequireTrialRun ? "required: a version is promoted to a production channel only after a run of it succeeded in a channel that is not production" : "not required: a version may be promoted to a production channel without one")}.");
        context.Data["require_trial_run"] = publishing.RequireTrialRun;
        return CliExit.Ok;
    }

    private static async Task<int> PackageRequireSignaturesAsync(string[] args, CliContext context, Func<string, string?>? environment)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string>(), new HashSet<string> { "repo" });
        if (parsed.Unknown.Count > 0 || parsed.Words.Count > 1 || (parsed.Words.Count == 1 && parsed.Words[0] is not ("on" or "off")))
        {
            await context.Error.WriteLineAsync($"Usage: package require-signatures [on|off] {Where}");
            return CliExit.Usage;
        }

        var publishing = new RunnerPublishing(OpenState(parsed, environment)) { Config = GroupConfigOf(parsed, environment) };
        if (parsed.Words.Count == 1) publishing.SetRequireSignatures(parsed.Words[0] == "on", RunnerActor.Local());
        await context.Out.WriteLineAsync($"Signatures are {(publishing.RequireSignatures ? "required: a version that is not signed is refused" : "not required: a version is accepted unsigned and recorded as such")}.");
        context.Data["require_signatures"] = publishing.RequireSignatures;
        return CliExit.Ok;
    }
}
