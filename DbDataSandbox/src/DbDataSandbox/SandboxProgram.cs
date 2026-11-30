using System.Net.Sockets;
using DbDataKit.Sandbox;
using Microsoft.Extensions.Hosting.Systemd;
using Microsoft.Extensions.Logging;

namespace DbDataSandbox;

/// <summary>
/// The commands of <c>dbdatakit-sandbox</c>:
/// <list type="bullet">
/// <item><c>serve [--settings &lt;file&gt;]</c>: prepares the launcher (its folders, what a crash left behind, a probe run on the runtime) and
/// answers callers on its socket until it is stopped. A probe that fails stops the start, with the reason on standard error and exit code 1.</item>
/// <item><c>check [--settings &lt;file&gt;]</c>: reads the settings and runs the probe, then exits: 0 when the launcher could start.</item>
/// </list>
/// </summary>
public static class SandboxProgram
{
    private const string Usage = "Usage: dbdatakit-sandbox serve|check [--settings <file>]   (default " + SandboxSettingsFile.DefaultPath + ")";

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken stop)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            await output.WriteLineAsync(Usage);
            return args.Length == 0 ? 2 : 0;
        }
        var command = args[0];
        var path = SandboxSettingsFile.DefaultPath;
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i] == "--settings" && i + 1 < args.Length) path = args[++i];
            else
            {
                await error.WriteLineAsync($"dbdatakit-sandbox: '{args[i]}' is not an option. {Usage}");
                return 2;
            }
        }
        if (command is not ("serve" or "check"))
        {
            await error.WriteLineAsync($"dbdatakit-sandbox: '{command}' is not a command. {Usage}");
            return 2;
        }

        SandboxProgramSettings settings;
        try
        {
            settings = SandboxSettingsFile.Load(path);
        }
        catch (SandboxSettingsException e)
        {
            await error.WriteLineAsync(e.Message);
            return 1;
        }

        using var logging = LoggerFactory.Create(b => b.AddSimpleConsole(o => o.SingleLine = true).SetMinimumLevel(LogLevel.Information));
        using var platform = new DockerApi(settings.Platform);
        var launcher = new SandboxLauncher(settings.Launcher, platform, logging.CreateLogger<SandboxLauncher>());
        try
        {
            await launcher.PrepareAsync(stop);
        }
        catch (SandboxLauncherStartException e)
        {
            await error.WriteLineAsync(e.Message);
            return 1;
        }
        if (command == "check")
        {
            await output.WriteLineAsync($"The sandbox launcher can start: the probe ran on '{settings.Launcher.ContainerRuntime}' through {settings.Platform}.");
            return 0;
        }

        using var listener = Listen(settings.Socket);
        if (SandboxSettingsFile.GroupId(settings.SocketGroup) is { } group && !SandboxFolders.SetGroup(settings.Socket, (int)group))
            await error.WriteLineAsync($"The launcher could not give its socket {settings.Socket} to the group {settings.SocketGroup}; only its own group may open it.");
        await output.WriteLineAsync($"The sandbox launcher answers on {settings.Socket}.");
        if (SystemdHelpers.IsSystemdService()) new SystemdNotifier().Notify(ServiceState.Ready);
        await launcher.ServeAsync(listener, stop);
        File.Delete(settings.Socket);
        return 0;
    }

    // The socket file is open to its owner and group (0660), the group the suite's services run in; the launcher then serves only the accounts
    // it lists, read from the socket, so the file's mode is not the only gate.
    private static Socket Listen(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Delete(path);
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, (UnixFileMode)0x1B0);
        listener.Listen(64);
        return listener;
    }
}
