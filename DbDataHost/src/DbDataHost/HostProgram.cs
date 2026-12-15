using DbDataKit.Host;
using DbDataKit.Sandbox;
using Microsoft.Extensions.Hosting.Systemd;
using Microsoft.Extensions.Logging;

namespace DbDataHost;

/// <summary>
/// The commands of <c>dbdatakit</c>, the host service:
/// <list type="bullet">
/// <item><c>serve [--settings &lt;file&gt;]</c>: starts the services the settings name (adopting the containers already running as they ask), then
/// watches them and starts again one that stops, until it is stopped. Stopping it leaves the containers running.</item>
/// <item><c>check [--settings &lt;file&gt;]</c>: reads the settings and asks the container platform whether it answers, then exits: 0 when both are right.</item>
/// <item><c>status [--settings &lt;file&gt;]</c>: prints each service's container, whether it runs and its health.</item>
/// <item><c>key export &lt;file&gt; [--settings &lt;file&gt;]</c> and <c>key import &lt;file&gt; [--settings &lt;file&gt;]</c>: write the host's master key,
/// sealed under a passphrase, or read one another host wrote and derive the services' keys from it. At a terminal the passphrase is asked without
/// echo (twice for an export); otherwise it is the first line of standard input.</item>
/// <item><c>service unit [--settings &lt;file&gt;]</c>: prints the host service's systemd unit, which the install writes.</item>
/// <item><c>settings init --images &lt;images.json&gt; [--state-database postgres|none] [--settings &lt;file&gt;]</c>: writes a settings file that names the
/// images of a release, each by its digest, when there is none, with the state container the host starts from the release's PostgreSQL image
/// (<c>postgres</c>, the default) or with no state database (<c>none</c>); a file that is there is kept.</item>
/// <item><c>state grants [&lt;service&gt;] [--settings &lt;file&gt;]</c>: prints the statements that make each service's login on the external state server the
/// settings name.</item>
/// <item><c>state password &lt;service&gt; [--settings &lt;file&gt;]</c>: stores the password of the service's login, the first line of standard input, in the
/// service's own store, through its <c>secret set</c> in its running container.</item>
/// <item><c>state reset &lt;service&gt; [--settings &lt;file&gt;]</c>: with the state container the host starts, gives the service's login a new password and
/// stores it in the service's own store in one step, then starts the service again; for when the two no longer match.</item>
/// <item><c>upgrade --images &lt;images.json&gt; [--admin &lt;login&gt;] [--settings &lt;file&gt;]</c>: with the host service stopped, checks the release, pulls its
/// images, keeps a way back of the state and the host folders, and writes the release's images into the settings; <c>upgrade rollback</c> puts the
/// state, the host folders and the old images back, and <c>upgrade finish</c> drops the way back. An external state server's administrator login is
/// named with <c>--admin</c>, its password the first line of standard input.</item>
/// <item>Any other command is the console's: the host runs <c>dbdatakit-console</c> with the same words in the console's running container and prints
/// what it answers, checked (<see cref="ConsoleCommands"/>); <c>--settings &lt;file&gt;</c> among the words is the host's and is not passed on.</item>
/// </list>
/// The commands are for the machine's administrator: they read the host's settings and reach the container platform's socket, which root holds.
/// Design: docs/host-service.md
/// </summary>
public static class HostProgram
{
    private static readonly string Usage =
        $"Usage: dbdatakit serve|check|status [--settings <file>]   (default {HostSettingsFile.DefaultPath})\n" +
        "       dbdatakit key export|import <file> [--settings <file>]   (the passphrase is asked without echo, or the first line of piped standard input)\n" +
        "       dbdatakit service unit [--settings <file>]\n" +
        "       dbdatakit settings init --images <images.json> [--state-database postgres|none] [--settings <file>]\n" +
        "       dbdatakit state grants [<service>] [--settings <file>]\n" +
        "       dbdatakit state password <service> [--settings <file>]   (the password is the first line of standard input)\n" +
        "       dbdatakit state reset <service> [--settings <file>]\n" +
        "       dbdatakit upgrade --images <images.json> [--admin <login>] [--settings <file>]\n" +
        "       dbdatakit upgrade rollback|finish [--admin <login>] [--settings <file>]   (the --admin login's password is the first line of standard input)\n" +
        "       dbdatakit <any other command> [--settings <file>]   (asked of the console: runs as `dbdatakit-console <command>` in its container)";

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken stop, ILoggerFactory? logging = null, TextReader? input = null)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            await output.WriteLineAsync(Usage);
            return args.Length == 0 ? 2 : 0;
        }
        var command = args[0];
        if (command is "service" or "settings") return await InstallAsync(args, output, error);
        if (command == "state") return await StateAsync(args, output, error, input ?? Console.In, stop, logging);
        if (command == "upgrade") return await UpgradeAsync(args, output, error, input ?? Console.In, stop, logging);
        if (!ConsoleCommands.HostCommands.Contains(command)) return await ConsoleAsync(args, output, error, input ?? (Console.IsInputRedirected ? Console.In : null), stop);
        var first = 1;
        string? keyFile = null;
        if (command == "key")
        {
            if (args.Length < 3 || args[1] is not ("export" or "import"))
            {
                await error.WriteLineAsync($"dbdatakit: key takes export or import and a file. {Usage}");
                return 2;
            }
            command = "key " + args[1];
            keyFile = args[2];
            first = 3;
        }
        var path = HostSettingsFile.DefaultPath;
        for (var i = first; i < args.Length; i++)
        {
            if (args[i] != "--settings" || i + 1 == args.Length)
            {
                await error.WriteLineAsync($"dbdatakit: '{args[i]}' is not an option of {command}. {Usage}");
                return 2;
            }
            path = args[++i];
        }
        if (!OperatingSystem.IsLinux())
        {
            await error.WriteLineAsync("dbdatakit: the host service runs on Linux.");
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
        if (keyFile is not null) return await KeyAsync(command, keyFile, settings, input, output, error, stop);
        using var docker = new DockerApi(settings.Platform);
        if (!await docker.PingAsync(stop))
        {
            await error.WriteLineAsync($"No container platform answers on {settings.Platform}: start Docker (or rootful Podman's socket), or name its socket as `platform` in {path}.");
            return 1;
        }
        if (command == "check")
        {
            await output.WriteLineAsync($"The settings in {path} are right, and the container platform answers on {settings.Platform}.");
            return 0;
        }

        using var ownLogging = logging is null ? LoggerFactory.Create(b => b.AddSimpleConsole(o => o.SingleLine = true).SetMinimumLevel(LogLevel.Information)) : null;
        var loggers = logging ?? ownLogging!;
        if (command == "status")
        {
            var platform = new DockerServiceContainers(docker);
            await WriteAsync(output, await new ServiceHost(settings, platform, loggers.CreateLogger<ServiceHost>()).StatusAsync(stop));
            if (WayBack(settings, path, platform) is { } pending)
                await output.WriteLineAsync($"{"upgrade",-10} to release {pending.Release} on {pending.Taken:yyyy-MM-dd HH:mm} UTC, with its way back: `dbdatakit upgrade rollback` goes back, `dbdatakit upgrade finish` keeps it");
            return 0;
        }

        // one serve at a time, and none while an upgrade or a rollback runs: each holds the lock until it ends
        IDisposable running;
        try
        {
            running = HostLock.Acquire(settings.Folders);
        }
        catch (HostUpgradeException)
        {
            await error.WriteLineAsync($"dbdatakit: another host service, or an upgrade or a rollback, runs on {settings.Folders} (it holds {HostLock.PathIn(settings.Folders)}); the host does not start a second time.");
            return 1;
        }
        using var held = running;

        // the master key the services' keys come from, made at the first start; and the relay that serves each container's endpoint
        var master = new HostMasterKey(settings.KeyFolder);
        try
        {
            master.Ensure();
        }
        catch (Exception e) when (e is DbDataKit.Secrets.Store.KeyPermissionException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            await error.WriteLineAsync($"The host's master key in {settings.KeyFolder} cannot be used: {e.Message}");
            return 1;
        }
        var api = new HostApi(master.ServiceKey, loggers.CreateLogger<HostApi>()) { State = settings.State, Stopping = stop };
        var processes = new DockerContainerProcesses(settings.Platform);
        await using var endpoints = new HostEndpoints(RelayFolder, api, processes, loggers.CreateLogger<HostEndpoints>());
        if (endpoints.Check() is { } noRelay)
        {
            await error.WriteLineAsync(noRelay);
            return 1;
        }
        // the Runner's and the Workspace's sandboxed runs, from the runtime image the settings name; the runs an earlier host left are removed first
        var runs = new HostRuns(settings.Prefix, settings.Runtime, RelayFolder, docker, processes, endpoints.OpenAsync, loggers.CreateLogger<HostRuns>());
        if (settings.Runtime is null)
            loggers.CreateLogger<HostRuns>().LogWarning("The settings in {Path} name no runtime image (`runtime`), so the host runs no sandboxed runs; the Runner and the Workspace then do what their sandbox.missing says.", path);
        try
        {
            await runs.CleanAsync(stop);
        }
        catch (Exception e) when (e is InvalidOperationException or ContainerPlatformUnavailableException)
        {
            await error.WriteLineAsync($"The host could not remove the sandboxed runs an earlier host left on {settings.Platform}: {e.Message}");
            return 1;
        }
        api.Runs = runs;
        var host = new ServiceHost(settings, new DockerServiceContainers(docker), loggers.CreateLogger<ServiceHost>()) { Endpoints = endpoints };
        api.Statuses = host.StatusAsync;
        api.Logs = host.LogsAsync;

        IReadOnlyList<ServiceStatus> started;
        try
        {
            started = await host.StartAsync(stop);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            return 0;
        }
        await WriteAsync(output, started);
        if (SystemdHelpers.IsSystemdService()) new SystemdNotifier().Notify(ServiceState.Ready);
        await host.WatchAsync(stop);
        await output.WriteLineAsync("The host service stopped; the service containers keep running.");
        return 0;
    }

    /// <summary>
    /// The two commands the install runs: <c>service unit</c> prints the unit, with the folder the host may write read from the settings when they
    /// are there, and <c>settings init</c> writes the first settings file from a release's image list.
    /// </summary>
    private static async Task<int> InstallAsync(string[] args, TextWriter output, TextWriter error)
    {
        var command = args[0] + (args.Length > 1 ? " " + args[1] : "");
        if (command is not ("service unit" or "settings init"))
        {
            await error.WriteLineAsync($"dbdatakit: '{command}' is not a command. {Usage}");
            return 2;
        }
        var path = HostSettingsFile.DefaultPath;
        string? images = null;
        var stateDatabase = HostInstall.StateContainerEngine;
        for (var i = 2; i < args.Length; i++)
        {
            if (args[i] == "--settings" && i + 1 < args.Length) path = args[++i];
            else if (args[i] == "--images" && i + 1 < args.Length && command == "settings init") images = args[++i];
            else if (args[i] == "--state-database" && i + 1 < args.Length && command == "settings init") stateDatabase = args[++i];
            else
            {
                await error.WriteLineAsync($"dbdatakit: '{args[i]}' is not an option of {command}. {Usage}");
                return 2;
            }
        }
        if (!OperatingSystem.IsLinux())
        {
            await error.WriteLineAsync("dbdatakit: the host service runs on Linux.");
            return 2;
        }
        path = Path.GetFullPath(path);
        try
        {
            if (command == "service unit")
            {
                var folders = File.Exists(path) ? HostSettingsFile.Load(path).Folders : HostSettingsFile.DefaultFolders;
                await output.WriteAsync(HostInstall.Unit(Path.Combine(AppContext.BaseDirectory, "dbdatakit"), path, folders));
                return 0;
            }
            if (images is null)
            {
                await error.WriteLineAsync($"dbdatakit: settings init needs --images, the release's images.json. {Usage}");
                return 2;
            }
            HostInstall.CheckStateDatabase(stateDatabase);
            var release = HostInstall.ReadImages(images);
            if (HostInstall.WriteSettings(path, release, stateDatabase))
            {
                await output.WriteLineAsync($"Wrote {path}: the console, the Gateway, the Runner and the Workspace, each from its image of release {release.Version}, " + (stateDatabase == HostInstall.StateContainerEngine
                    ? $"and their state database in a PostgreSQL container the host starts ({release.State})."
                    : "and no state database: name yours in its state: section before the first start."));
                return 0;
            }
            var named = HostSettingsFile.Load(path).Services.ToDictionary(s => s.Name, s => s.Image, StringComparer.Ordinal);
            var other = release.Images.Where(i => named.TryGetValue(i.Key, out var image) && image != i.Value).Select(i => i.Key).ToList();
            await output.WriteLineAsync(other.Count == 0
                ? $"Kept {path}: it is the administrator's, and its services run the images of release {release.Version}."
                : $"Kept {path}: it is the administrator's. It names other images than release {release.Version} for {string.Join(", ", other)}; "
                  + $"to run this release's, stop the host service and run `dbdatakit upgrade --images {Path.GetFullPath(images)}`, which keeps a way back.");
            return 0;
        }
        catch (Exception e) when (e is HostSettingsException or IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync(e is HostSettingsException ? e.Message : $"dbdatakit: {e.Message}");
            return 1;
        }
    }

    /// <summary>
    /// The commands for an external state server: <c>state grants</c> prints the statements an administrator runs to make each service's login, and
    /// <c>state password</c> gives one login's password to its service's store. A state container the host starts needs neither: the host makes the
    /// logins and their passwords itself, and <c>state reset</c> makes a service's password again when its login and its store no longer agree.
    /// </summary>
    private static async Task<int> StateAsync(string[] args, TextWriter output, TextWriter error, TextReader input, CancellationToken stop, ILoggerFactory? logging)
    {
        var verb = args.Length > 1 ? args[1] : "";
        if (verb is not ("grants" or "password" or "reset"))
        {
            await error.WriteLineAsync($"dbdatakit: state takes grants, password or reset. {Usage}");
            return 2;
        }
        var path = HostSettingsFile.DefaultPath;
        string? named = null;
        for (var i = 2; i < args.Length; i++)
        {
            if (args[i] == "--settings" && i + 1 < args.Length) path = args[++i];
            else if (!args[i].StartsWith('-') && named is null) named = args[i];
            else
            {
                await error.WriteLineAsync($"dbdatakit: '{args[i]}' is not an option of state {verb}. {Usage}");
                return 2;
            }
        }
        if (verb is "password" or "reset" && named is null)
        {
            await error.WriteLineAsync($"dbdatakit: state {verb} names the service whose login's password it {(verb == "reset" ? "makes again" : "stores")}, like `dbdatakit state {verb} runner`. {Usage}");
            return 2;
        }
        if (!OperatingSystem.IsLinux())
        {
            await error.WriteLineAsync("dbdatakit: the host service runs on Linux.");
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
        if (settings.State is not { } state)
        {
            await error.WriteLineAsync($"dbdatakit: {path} names no state database (`state`), so each service's own settings file names its database and login.");
            return 1;
        }
        if (verb == "reset")
        {
            if (state.Image is null)
            {
                await error.WriteLineAsync($"dbdatakit: {path} names an external state server, whose administrator sets the {named}'s password there; then give it to the {named}'s store with `dbdatakit state password {named}`.");
                return 1;
            }
            if (settings.Services.FirstOrDefault(s => s.Name == named) is not { } reset)
            {
                await error.WriteLineAsync($"dbdatakit: {path} does not run a service named '{named}'; it runs {string.Join(", ", settings.Services.Select(s => s.Name))}.");
                return 1;
            }
            return await ResetAsync(settings, path, reset, output, error, stop, logging);
        }
        if (state.Image is not null)
        {
            await error.WriteLineAsync($"dbdatakit: {path} has the host start the state database (`state.image`), and the host makes each service's login and stores its password itself.");
            return 1;
        }
        var services = settings.Services.Where(s => named is null || s.Name == named).ToList();
        if (services.Count == 0)
        {
            await error.WriteLineAsync($"dbdatakit: {path} does not run a service named '{named}'; it runs {string.Join(", ", settings.Services.Select(s => s.Name))}.");
            return 1;
        }

        if (verb == "grants")
        {
            await output.WriteLineAsync($"-- run as an administrator of the server in {path}; the database {HostStateServer.DatabaseOf(state.Connection)} must be there");
            foreach (var each in services)
                foreach (var line in HostStateServer.Grants(state, each.Name))
                    await output.WriteLineAsync(line);
            return 0;
        }

        var password = await input.ReadLineAsync(stop);
        if (string.IsNullOrEmpty(password))
        {
            await error.WriteLineAsync("dbdatakit: the password is the first line of standard input, and none came.");
            return 2;
        }
        using var docker = new DockerApi(settings.Platform);
        if (!await docker.PingAsync(stop))
        {
            await error.WriteLineAsync($"No container platform answers on {settings.Platform}: start Docker (or rootful Podman's socket), or name its socket as `platform` in {path}.");
            return 1;
        }
        var platform = new DockerServiceContainers(docker);
        var service = services[0];
        var container = $"{settings.Prefix}-{service.Name}";
        var found = await platform.FindAsync(container, stop);
        if (found is not { State: ServiceContainerState.Running } || found.Host != settings.Prefix)
        {
            await error.WriteLineAsync($"dbdatakit: the {service.Name}'s container {container} is not running; start the host service first, and give the password while the {service.Name} waits for it.");
            return 1;
        }
        var (ok, problem) = await HostStateServer.StorePasswordAsync(platform, found.Id, service, password, stop);
        if (!ok)
        {
            await error.WriteLineAsync($"dbdatakit: {problem}");
            return 1;
        }
        await output.WriteLineAsync($"Stored the password of the {service.Name}'s login {HostStateServer.LoginOf(service.Name)} in the {service.Name}'s own store, as {HostStateServer.PasswordSecret}.");
        return 0;
    }

    /// <summary>
    /// <c>state reset &lt;service&gt;</c>: the host's own relay serves the endpoint of the short-lived container the password is stored from, with the
    /// service's key derived from the host's master key, as the host service does for the service's own container.
    /// </summary>
    private static async Task<int> ResetAsync(HostSettings settings, string path, HostedService service, TextWriter output, TextWriter error, CancellationToken stop, ILoggerFactory? logging)
    {
        using var docker = new DockerApi(settings.Platform);
        if (!await docker.PingAsync(stop))
        {
            await error.WriteLineAsync($"No container platform answers on {settings.Platform}: start Docker (or rootful Podman's socket), or name its socket as `platform` in {path}.");
            return 1;
        }
        using var ownLogging = logging is null ? LoggerFactory.Create(b => b.AddSimpleConsole(o => o.SingleLine = true).SetMinimumLevel(LogLevel.Warning)) : null;
        var loggers = logging ?? ownLogging!;
        var master = new HostMasterKey(settings.KeyFolder);
        var api = new HostApi(master.ServiceKey, loggers.CreateLogger<HostApi>()) { State = settings.State, Stopping = stop };
        await using var endpoints = new HostEndpoints(RelayFolder, api, new DockerContainerProcesses(settings.Platform), loggers.CreateLogger<HostEndpoints>());
        if (endpoints.Check() is { } noRelay)
        {
            await error.WriteLineAsync(noRelay);
            return 1;
        }
        var host = new ServiceHost(settings, new DockerServiceContainers(docker), loggers.CreateLogger<ServiceHost>()) { Endpoints = endpoints };
        string? problem;
        try
        {
            problem = await host.ResetStateLoginAsync(service, stop);
        }
        catch (Exception e) when (e is InvalidOperationException or ContainerPlatformUnavailableException)
        {
            problem = e.Message;
        }
        if (problem is not null)
        {
            await error.WriteLineAsync($"dbdatakit: the {service.Name}'s state login was not reset: {problem}");
            return 1;
        }
        await output.WriteLineAsync($"The {service.Name}'s login {HostStateServer.LoginOf(service.Name)} has a new password, stored in the {service.Name}'s own store as {HostStateServer.PasswordSecret}, and the {service.Name} starts again with it.");
        return 0;
    }

    /// <summary>
    /// A command that is not the host's own: the console of this machine answers it. The words are passed on as they were typed, without the host's
    /// <c>--settings &lt;file&gt;</c>, with what was piped into this command on the console's standard input (nothing when standard input is a
    /// terminal); the answer's text is printed, cleaned, and its exit code returned.
    /// </summary>
    private static async Task<int> ConsoleAsync(string[] args, TextWriter output, TextWriter error, TextReader? input, CancellationToken stop)
    {
        var path = HostSettingsFile.DefaultPath;
        var words = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--settings" && i + 1 < args.Length) path = args[++i];
            else words.Add(args[i]);
        }
        if (words.Count == 0)
        {
            await error.WriteLineAsync($"dbdatakit: name a command. {Usage}");
            return 2;
        }
        if (!OperatingSystem.IsLinux())
        {
            await error.WriteLineAsync("dbdatakit: the host service runs on Linux.");
            return 2;
        }
        HostSettings settings;
        try
        {
            settings = HostSettingsFile.Load(path);
        }
        catch (HostSettingsException e)
        {
            await error.WriteLineAsync($"dbdatakit: '{words[0]}' is not a command of the host service, and the host asks the console for it with the settings in {path}: {e.Message}");
            return 1;
        }
        byte[]? piped = null;
        if (input is not null)
        {
            var buffer = new char[ConsoleCommands.MaxInputBytes + 1];
            var read = 0;
            int got;
            while (read < buffer.Length && (got = await input.ReadAsync(buffer.AsMemory(read), stop)) > 0) read += got;
            piped = System.Text.Encoding.UTF8.GetBytes(buffer, 0, read);
            if (piped.Length > ConsoleCommands.MaxInputBytes)
            {
                await error.WriteLineAsync($"dbdatakit: the host passes at most {ConsoleCommands.MaxInputBytes} bytes of standard input to the console.");
                return 2;
            }
        }
        using var docker = new DockerApi(settings.Platform);
        if (!await docker.PingAsync(stop))
        {
            await error.WriteLineAsync($"No container platform answers on {settings.Platform}: start Docker (or rootful Podman's socket), or name its socket as `platform` in {path}.");
            return 1;
        }
        try
        {
            var answer = await ConsoleCommands.AskAsync(settings, new DockerServiceContainers(docker), words, stop, piped);
            await output.WriteAsync(answer.Output);
            await error.WriteAsync(answer.Errors);
            return answer.ExitCode;
        }
        catch (ConsoleCommandException e)
        {
            await error.WriteLineAsync($"dbdatakit: {e.Message}");
            return 1;
        }
    }

    /// <summary>
    /// The upgrade commands: <c>upgrade --images</c> upgrades the services to a release's images with a way back, <c>upgrade rollback</c> goes back,
    /// <c>upgrade finish</c> drops the way back. Each runs with the host service stopped and leaves the services stopped for its next start.
    /// </summary>
    private static async Task<int> UpgradeAsync(string[] args, TextWriter output, TextWriter error, TextReader input, CancellationToken stop, ILoggerFactory? logging)
    {
        var verb = args.Length > 1 && args[1] is "rollback" or "finish" ? args[1] : "";
        var path = HostSettingsFile.DefaultPath;
        string? images = null, admin = null;
        for (var i = verb.Length == 0 ? 1 : 2; i < args.Length; i++)
        {
            if (args[i] == "--settings" && i + 1 < args.Length) path = args[++i];
            else if (args[i] == "--images" && i + 1 < args.Length && verb.Length == 0) images = args[++i];
            else if (args[i] == "--admin" && i + 1 < args.Length) admin = args[++i];
            else
            {
                await error.WriteLineAsync($"dbdatakit: '{args[i]}' is not an option of upgrade{(verb.Length == 0 ? "" : " " + verb)}. {Usage}");
                return 2;
            }
        }
        if (verb.Length == 0 && images is null)
        {
            await error.WriteLineAsync($"dbdatakit: upgrade needs --images, the release's images.json with its SHA256SUMS beside it; or rollback or finish. {Usage}");
            return 2;
        }
        if (!OperatingSystem.IsLinux())
        {
            await error.WriteLineAsync("dbdatakit: the host service runs on Linux.");
            return 2;
        }
        HostSettings settings;
        ReleaseImages? release = null;
        try
        {
            settings = HostSettingsFile.Load(path);
            // the release is checked before anything else: a file whose hash the release does not list changes nothing
            if (images is not null) release = HostRelease.Read(images);
        }
        catch (HostSettingsException e)
        {
            await error.WriteLineAsync(e.Message);
            return 1;
        }
        HostAdminLogin? login = null;
        if (admin is not null)
        {
            var password = await input.ReadLineAsync(stop);
            if (string.IsNullOrEmpty(password))
            {
                await error.WriteLineAsync($"dbdatakit: the password of {admin} is the first line of standard input, and none came.");
                return 2;
            }
            login = new HostAdminLogin(admin, password);
        }
        using var docker = new DockerApi(settings.Platform);
        if (!await docker.PingAsync(stop))
        {
            await error.WriteLineAsync($"No container platform answers on {settings.Platform}: start Docker (or rootful Podman's socket), or name its socket as `platform` in {path}.");
            return 1;
        }
        using var ownLogging = logging is null ? LoggerFactory.Create(b => b.AddSimpleConsole(o => o.SingleLine = true).SetMinimumLevel(LogLevel.Information)) : null;
        var upgrade = new HostUpgrade(settings, path, new DockerServiceContainers(docker), (logging ?? ownLogging!).CreateLogger<HostUpgrade>());
        try
        {
            if (verb == "rollback")
            {
                var back = await upgrade.RollbackAsync(login, stop);
                await output.WriteLineAsync($"Rolled back the upgrade to release {back.Release}: the state database {back.Database} and the host folders are as they were before it, and {path} names the images the services ran then. Start the host service: systemctl start {HostInstall.UnitName}");
                return 0;
            }
            if (verb == "finish")
            {
                var kept = await upgrade.FinishAsync(login, stop);
                await output.WriteLineAsync($"Kept the upgrade to release {kept.Release}: the way back ({kept.Copy} and the copies of the host folders) is dropped.");
                return 0;
            }
            var changes = await upgrade.UpgradeAsync(release!, login, stop);
            if (changes.Count == 0 && release!.Runtime == settings.Runtime)
            {
                await output.WriteLineAsync($"The services in {path} run the images of release {release.Version} already; nothing changed.");
                return 0;
            }
            foreach (var (service, from, to) in changes) await output.WriteLineAsync($"{service,-10} {from} -> {to}");
            await output.WriteLineAsync($"Upgraded {path} to the images of release {release!.Version}, with a way back. Start the host service: systemctl start {HostInstall.UnitName}. " +
                "Each service's new image migrates the state at its first start. `dbdatakit upgrade rollback` goes back to the images, the state and the host folders of before; `dbdatakit upgrade finish` keeps the upgrade and drops the way back.");
            return 0;
        }
        catch (Exception e) when (e is HostUpgradeException or HostSettingsException or IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync($"dbdatakit: {e.Message}");
            return 1;
        }
    }

    // the way back an upgrade left on this machine, or null; a record that cannot be read is reported by the upgrade commands, not by status
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private static HostRollbackRecord? WayBack(HostSettings settings, string path, IServiceContainers platform)
    {
        try
        {
            return new HostUpgrade(settings, path, platform).Pending();
        }
        catch (Exception e) when (e is HostUpgradeException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>The host's relay folder: <c>relay</c> beside the program, where its release puts the relay of each container's endpoint.</summary>
    public static string RelayFolder { get; set; } = Path.Combine(AppContext.BaseDirectory, "relay");

    private static async Task<int> KeyAsync(string command, string file, HostSettings settings, TextReader? input, TextWriter output, TextWriter error, CancellationToken stop)
    {
        string? line;
        if (input is null && !Console.IsInputRedirected)
        {
            // a person at a terminal types the passphrase without echo, as `secret key-backup` asks it; a passphrase being chosen is asked twice
            var terminal = new DbDataKit.Secrets.Cli.SystemConsole();
            line = terminal.ReadSecret("Passphrase: ");
            if (string.IsNullOrEmpty(line))
            {
                await error.WriteLineAsync("dbdatakit: no passphrase was typed; nothing done.");
                return 2;
            }
            if (command == "key export" && terminal.ReadSecret("Confirm passphrase: ") != line)
            {
                await error.WriteLineAsync("dbdatakit: the passphrases do not match; nothing done.");
                return 2;
            }
        }
        else
        {
            line = await (input ?? Console.In).ReadLineAsync(stop);
            if (string.IsNullOrEmpty(line))
            {
                await error.WriteLineAsync("dbdatakit: the passphrase is the first line of standard input, and none came.");
                return 2;
            }
        }
        using var passphrase = DbDataKit.Secrets.SecretValue.From(line);
        var master = new HostMasterKey(settings.KeyFolder);
        try
        {
            if (command == "key export")
            {
                master.Ensure();
                master.Export(file, passphrase);
                await output.WriteLineAsync($"The host's master key is in {file}, sealed under the passphrase. Keep the file out of git and the passphrase apart from it; `dbdatakit key import` reads it on the machine that takes this host's place.");
            }
            else
            {
                var result = await master.ImportAsync(file, passphrase, stop);
                await output.WriteLineAsync($"The host derives the services' keys from the master key {result.ActiveKeyId} of {file} from its next start. Restart the host service.");
            }
            return 0;
        }
        catch (Exception e) when (e is DbDataKit.Secrets.Store.SecretStoreException or DbDataKit.Secrets.Store.KeyPermissionException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync($"dbdatakit: {e.Message}");
            return 1;
        }
    }

    private static async Task WriteAsync(TextWriter output, IReadOnlyList<ServiceStatus> statuses)
    {
        foreach (var s in statuses)
        {
            var state = s.Problem is not null ? $"not started: {s.Problem}"
                : s.State is null ? "no container"
                : s.State.Value.ToString().ToLowerInvariant() + (s.Health is null ? "" : $", {s.Health}");
            await output.WriteLineAsync($"{s.Service,-10} {state}");
        }
    }
}
