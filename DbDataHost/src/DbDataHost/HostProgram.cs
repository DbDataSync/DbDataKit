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
/// sealed under a passphrase read from the first line of standard input, or read one another host wrote and derive the services' keys from it.</item>
/// <item><c>service unit [--settings &lt;file&gt;]</c>: prints the host service's systemd unit, which the install writes.</item>
/// <item><c>settings init --images &lt;images.json&gt; [--settings &lt;file&gt;]</c>: writes a settings file that names the images of a release, each by its
/// digest, when there is none; a file that is there is kept.</item>
/// <item><c>state grants [&lt;service&gt;] [--settings &lt;file&gt;]</c>: prints the statements that make each service's login on the external state server the
/// settings name.</item>
/// <item><c>state password &lt;service&gt; [--settings &lt;file&gt;]</c>: stores the password of the service's login, the first line of standard input, in the
/// service's own store, through its <c>secret set</c> in its running container.</item>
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
        "       dbdatakit key export|import <file> [--settings <file>]   (the passphrase is the first line of standard input)\n" +
        "       dbdatakit service unit [--settings <file>]\n" +
        "       dbdatakit settings init --images <images.json> [--settings <file>]\n" +
        "       dbdatakit state grants [<service>] [--settings <file>]\n" +
        "       dbdatakit state password <service> [--settings <file>]   (the password is the first line of standard input)\n" +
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
        if (command == "state") return await StateAsync(args, output, error, input ?? Console.In, stop);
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
        if (keyFile is not null) return await KeyAsync(command, keyFile, settings, input ?? Console.In, output, error, stop);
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
            await WriteAsync(output, await new ServiceHost(settings, new DockerServiceContainers(docker), loggers.CreateLogger<ServiceHost>()).StatusAsync(stop));
            return 0;
        }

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
        for (var i = 2; i < args.Length; i++)
        {
            if (args[i] == "--settings" && i + 1 < args.Length) path = args[++i];
            else if (args[i] == "--images" && i + 1 < args.Length && command == "settings init") images = args[++i];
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
            var release = HostInstall.ReadImages(images);
            if (HostInstall.WriteSettings(path, release))
            {
                await output.WriteLineAsync($"Wrote {path}: the console, the Gateway, the Runner and the Workspace, each from its image of release {release.Version}.");
                return 0;
            }
            var named = HostSettingsFile.Load(path).Services.ToDictionary(s => s.Name, s => s.Image, StringComparer.Ordinal);
            var other = release.Images.Where(i => named.TryGetValue(i.Key, out var image) && image != i.Value).Select(i => i.Key).ToList();
            await output.WriteLineAsync(other.Count == 0
                ? $"Kept {path}: it is the administrator's, and its services run the images of release {release.Version}."
                : $"Kept {path}: it is the administrator's. It names other images than release {release.Version} for {string.Join(", ", other)}; "
                  + "to run this release's, copy their lines from images.json into the file and restart the host service.");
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
    /// logins and their passwords itself.
    /// </summary>
    private static async Task<int> StateAsync(string[] args, TextWriter output, TextWriter error, TextReader input, CancellationToken stop)
    {
        var verb = args.Length > 1 ? args[1] : "";
        if (verb is not ("grants" or "password"))
        {
            await error.WriteLineAsync($"dbdatakit: state takes grants or password. {Usage}");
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
        if (verb == "password" && named is null)
        {
            await error.WriteLineAsync($"dbdatakit: state password names the service whose login's password it stores, like `dbdatakit state password runner`. {Usage}");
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

    /// <summary>The host's relay folder: <c>relay</c> beside the program, where its release puts the relay of each container's endpoint.</summary>
    public static string RelayFolder { get; set; } = Path.Combine(AppContext.BaseDirectory, "relay");

    private static async Task<int> KeyAsync(string command, string file, HostSettings settings, TextReader input, TextWriter output, TextWriter error, CancellationToken stop)
    {
        var line = await input.ReadLineAsync(stop);
        if (string.IsNullOrEmpty(line))
        {
            await error.WriteLineAsync("dbdatakit: the passphrase is the first line of standard input, and none came.");
            return 2;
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
