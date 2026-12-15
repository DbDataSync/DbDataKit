using DbDataKit.Cli;
using DbDataKit.Hosting.Cli;
using DbDataKit.Hosting.Startup;
using DbDataKit.Web.Trust;

namespace DbDataOdbcProxy;

/// <summary>
/// The command line, in the grammar every DbData server shares: <c>server run|pair|clients|unpair|id</c>, <c>pair</c> (the console's join command),
/// <c>service</c> and <c>health check</c>. <c>--repo</c> names the data folder (<see cref="ProxyProgram.DefaultFolder"/> by default). The program is
/// <c>dbdatakit-proxy-x64</c> or <c>dbdatakit-proxy-x32</c> by its build; both take the same commands.
/// Design: docs/odbc-proxy.md#the-proxy-as-a-windows-service
/// </summary>
public static class ProxyCli
{
    public static Task<int> RunAsync(string[] args) => RunAsync(args, CliContext.Console());

    public static async Task<int> RunAsync(string[] args, CliContext context)
    {
        // Ctrl+C and the service manager's stop both end `server run` cleanly.
        using var stop = new CancellationTokenSource();
        ConsoleCancelEventHandler onCancel = (_, e) => { e.Cancel = true; stop.Cancel(); };
        Console.CancelKeyPress += onCancel;
        using var terminate = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM, c => { c.Cancel = true; stop.Cancel(); });
        try { return await Router(ProxyProgram.Current).RunAsync(args, context with { Cancellation = context.Cancellation.CanBeCanceled ? context.Cancellation : stop.Token }); }
        finally { Console.CancelKeyPress -= onCancel; }
    }

    public static NounRouter Router(SuiteService service, Func<string, string?>? environment = null) => new(service.Program,
    [
        ServerNoun.Create((args, context) => RunServerAsync(service, args, context, environment))
            .With([.. PairingVerbs.Create(args => new PairingFiles(Path.Combine(DirectoryOf(service, args, environment), "server.yaml")))]),
        JoinPairCommand.Create(new PairCommandOptions(service.Program, args => DirectoryOf(service, args, environment),
            async _ =>
            {
                var (registered, problem) = await ServiceRestarter.RestartAsync(service.WindowsName, service.Program);
                return new ServiceRestartResult(registered, problem);
            })),
        ProxyService.Noun(ProxyServiceEnvironment.Real(service)),
        HealthNoun.Create(new HttpHealthProbe(LoopbackTolerantClient()), ProxyProgram.DefaultListen(service).ToString().Replace("0.0.0.0", "localhost", StringComparison.Ordinal) + "health/live",
            repo => ListenPorts.ReadPinned(Path.Combine(Path.GetFullPath(repo ?? ProxyProgram.DefaultFolder(service, environment)), "server.yaml"))),
    ], ProxyProgram.Version);

    /// <summary>The proxy's certificate is self-signed, so a probe of its own address cannot validate it; it is accepted for a loopback address only, where the answer is this machine and the probe reads a status code and no body.</summary>
    private static HttpClient LoopbackTolerantClient() => new(new HttpClientHandler
    {
        ServerCertificateCustomValidationCallback = (request, _, _, errors) => errors == System.Net.Security.SslPolicyErrors.None || request.RequestUri is { IsLoopback: true },
    });

    private static string DirectoryOf(SuiteService service, CliArgs args, Func<string, string?>? environment) =>
        Path.GetFullPath(args.Get("repo") ?? ProxyProgram.DefaultFolder(service, environment));

    private static string DirectoryOf(SuiteService service, IReadOnlyList<string> args, Func<string, string?>? environment)
    {
        // the last one wins, so an option given to the service command after the registered default overrides it
        var i = -1;
        for (var k = 0; k < args.Count; k++) if (args[k] == "--repo") i = k;
        return Path.GetFullPath(i >= 0 && i + 1 < args.Count ? args[i + 1] : ProxyProgram.DefaultFolder(service, environment));
    }

    private static async Task<int> RunServerAsync(SuiteService service, string[] args, CliContext context, Func<string, string?>? environment)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string> { FolderPermissions.FlagName }, new HashSet<string> { "repo", "listen", "flight-listen" });
        if (parsed.Unknown.Count > 0 || parsed.Words.Count > 0)
        {
            await context.Error.WriteLineAsync($"Unexpected: {string.Join(' ', parsed.Unknown.Concat(parsed.Words))}. Usage: server run [--repo <data folder>] [--listen https://<address>:<port>] [--flight-listen https://<address>:<port>] [--skip-folder-permissions-check].");
            return CliExit.Usage;
        }
        IReadOnlyList<Uri>? listenFlag = null;
        Uri? flightFlag = null;
        try
        {
            if (parsed.Get("listen") is { } listenText) listenFlag = ListenPorts.ParseFlag(listenText);
            if (parsed.Get("flight-listen") is { } flightText) flightFlag = ListenPorts.ParseFlag(flightText)[0];
        }
        catch (FormatException e)
        {
            await context.Error.WriteLineAsync($"--listen and --flight-listen take an https address, such as https://0.0.0.0:{service.Ports.Start}. {e.Message}");
            return CliExit.Usage;
        }

        // every step of the start is reported the same way in every server: the step that failed and why, in the startup-failure file, and a non-zero exit
        var directory = DirectoryOf(service, args, environment);
        var settingsFile = Path.Combine(directory, "server.yaml");
        ProxySettings? settings = null;
        System.Security.Cryptography.X509Certificates.X509Certificate2? certificate = null;
        Microsoft.AspNetCore.Builder.WebApplication? app = null;
        ListenChoice? listen = null;
        var flightChosen = false;
        var settingsExit = (int?)null;
        var result = await new StartupSequence(new StartupOptions
            {
                Service = service,
                DataFolder = directory,
                LogsRoot = SuiteServices.LogsRootFor(service, directory),
                Version = ProxyProgram.Version,
                Warning = line => context.Error.WriteLine(line),
            })
            .Step(StartupStep.Folder, step =>
            {
                SkipFolderPermissions skip;
                try
                {
                    skip = SkipFolderPermissions.Read(parsed.Has(FolderPermissions.FlagName), settingsFile);
                    // --listen, else the port pinned in server.yaml, else a free port of the program's block (pinned once the proxy listens on it); the Flight listener the same way
                    listen = ListenPorts.ResolveAll(service, listenFlag, settingsFile, ProxyProgram.DefaultListen(service), step.Options.ExcludedPorts());
                    var (flight, chosen) = flightFlag is { } named ? (named, false) : ProxyProgram.ResolveFlight(service, settingsFile, listen, step.Options.ExcludedPorts());
                    flightChosen = chosen;
                    settings = new ProxySettings(service, directory, listen.Addresses, flight) { SkipFolderPermissionsCheck = skip.IsOn };
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                {
                    settingsExit = CliExit.Usage;
                    throw;
                }
                step.CheckFolderPermissions(directory, skip, settingsFile);
                Directory.CreateDirectory(directory);
            })
            .Step(StartupStep.Certificate, _ =>
            {
                certificate = ProxyServer.Certificate(service, directory, line => context.Error.WriteLine(line));
                app = ProxyServer.Build(settings!, certificate, line => context.Error.WriteLine(line));
            })
            .Step(StartupStep.Ports, async (step, ct) =>
            {
                await step.BindAsync(listen!, app!.StartAsync, [settings!.FlightListen.Port], ct);
                if (flightChosen) ProxyProgram.PinFlight(settingsFile, settings.FlightListen);
            })
            .Step(StartupStep.Join, (_, ct) => ProxyServer.JoinAsync(app!, settings!, certificate!, ct))
            .RunAsync(context.Cancellation);
        if (!result.Succeeded)
        {
            await context.Error.WriteLineAsync(result.Summary());
            if (app is not null) await app.DisposeAsync();
            return settingsExit ?? result.ExitCode;
        }

        await context.Out.WriteLineAsync($"Serving on {listen!.Address}, Flight on {settings!.FlightListen} (instance {settings.InstanceId()}). Join it to a console with the pair command the console's Add server page shows.");
        try
        {
            await Microsoft.Extensions.Hosting.HostingAbstractionsHostExtensions.WaitForShutdownAsync(app!, context.Cancellation);
        }
        finally
        {
            await app!.DisposeAsync();
        }

        return CliExit.Ok;
    }
}
