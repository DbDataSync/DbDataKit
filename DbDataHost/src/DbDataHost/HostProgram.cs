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
/// </list>
/// Design: docs/host-service.md
/// </summary>
public static class HostProgram
{
    private static readonly string Usage = $"Usage: dbdatakit serve|check|status [--settings <file>]   (default {HostSettingsFile.DefaultPath})";

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken stop, ILoggerFactory? logging = null)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            await output.WriteLineAsync(Usage);
            return args.Length == 0 ? 2 : 0;
        }
        var command = args[0];
        if (command is not ("serve" or "check" or "status"))
        {
            await error.WriteLineAsync($"dbdatakit: '{command}' is not a command. {Usage}");
            return 2;
        }
        var path = HostSettingsFile.DefaultPath;
        for (var i = 1; i < args.Length; i++)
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
        var host = new ServiceHost(settings, new DockerServiceContainers(docker), (logging ?? ownLogging!).CreateLogger<ServiceHost>());
        if (command == "status")
        {
            await WriteAsync(output, await host.StatusAsync(stop));
            return 0;
        }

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
