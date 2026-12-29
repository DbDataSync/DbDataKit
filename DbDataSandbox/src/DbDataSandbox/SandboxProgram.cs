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
/// <item><c>install --serve &lt;account&gt; [--runtime runc|runsc] [--settings &lt;file&gt;] [--to &lt;folder&gt;] [--unit-dir &lt;folder&gt;]</c>: what a
/// service's install runs, as root: copies the program to <c>--to</c> (default <c>/opt/dbdatakit-sandbox</c>), so it outlives the product it came
/// with; adds the account to the settings file (made when missing) with the release's runtimes; makes the launcher's folders; and writes its
/// systemd unit (default <c>/etc/systemd/system</c>). It does not start the launcher.</item>
/// </list>
/// On Windows the same commands run the launcher on wslc, answering on a named pipe (default settings
/// <c>%ProgramData%\DbDataKit\sandbox\sandbox.yaml</c>), and <c>install --serve &lt;account&gt; [--settings &lt;file&gt;] [--to &lt;folder&gt;]</c>
/// registers it as the Windows service <c>DbDataSandbox</c> (default <c>--to</c>: <c>%ProgramFiles%\DbDataKit\sandbox</c>).
/// </summary>
public static class SandboxProgram
{
    private static readonly string Usage = "Usage: dbdatakit-sandbox serve|check [--settings <file>]   (default " + SandboxSettingsFile.Describe(SandboxSettingsFile.DefaultPathHere) + ")\n" +
        (OperatingSystem.IsWindows()
            ? "       dbdatakit-sandbox install --serve <account> [--settings <file>] [--to <folder>]"
            : "       dbdatakit-sandbox install --serve <account> [--runtime runc|runsc] [--settings <file>] [--to <folder>] [--unit-dir <folder>]");

    /// <summary>Where <c>install</c> puts the program unless told otherwise.</summary>
    public const string DefaultProgramFolder = "/opt/dbdatakit-sandbox";

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, CancellationToken stop, ILoggerFactory? hostLogging = null)
    {
        if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
        {
            await output.WriteLineAsync(Usage);
            return args.Length == 0 ? 2 : 0;
        }
        var command = args[0];
        var path = SandboxSettingsFile.DefaultPathHere;
        string? serve = null, runtime = null, unitDirGiven = null, toGiven = null;
        var to = DefaultProgramFolder;
        var unitDir = "/etc/systemd/system";
        for (var i = 1; i < args.Length; i++)
        {
            var known = i + 1 < args.Length && (args[i] == "--settings" || (command == "install" && args[i] is "--serve" or "--runtime" or "--to" or "--unit-dir"));
            if (!known)
            {
                await error.WriteLineAsync($"dbdatakit-sandbox: '{args[i]}' is not an option of {command}. {Usage}");
                return 2;
            }
            var value = args[++i];
            switch (args[i - 1])
            {
                case "--settings": path = value; break;
                case "--serve": serve = value; break;
                case "--runtime": runtime = value; break;
                case "--to": to = toGiven = value; break;
                default: unitDir = unitDirGiven = value; break;
            }
        }
        if (command is not ("serve" or "check" or "install"))
        {
            await error.WriteLineAsync($"dbdatakit-sandbox: '{command}' is not a command. {Usage}");
            return 2;
        }
#if WINDOWS
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
        {
            if (command == "install")
            {
                if (serve is null || runtime is not null || unitDirGiven is not null)
                {
                    await error.WriteLineAsync($"dbdatakit-sandbox install: on Windows it takes --serve <account> (the service's account, like NT SERVICE\\DbDataRunner), --settings and --to. {Usage}");
                    return 2;
                }
                return await Windows.WindowsLauncher.InstallAsync(path, serve, toGiven ?? Windows.WindowsLauncher.DefaultProgramFolder, output, error);
            }
            using var windowsLogging = hostLogging is null ? LoggerFactory.Create(b => b.AddSimpleConsole(o => o.SingleLine = true).SetMinimumLevel(LogLevel.Information)) : null;
            return await Windows.WindowsLauncher.ServeAsync(path, command == "check", hostLogging ?? windowsLogging!, output, error, stop);
        }
#endif
        if (OperatingSystem.IsWindows())
        {
            await error.WriteLineAsync("dbdatakit-sandbox: this build runs the launcher on Linux; on Windows, run the build in the Windows package of the Runner or the Workspace.");
            return 2;
        }
        if (command == "install") return await InstallAsync(path, serve, runtime, to, unitDir, output, error);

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

    private static async Task<int> InstallAsync(string path, string? serve, string? runtime, string to, string unitDir, TextWriter output, TextWriter error)
    {
        if (serve is null)
        {
            await error.WriteLineAsync($"dbdatakit-sandbox install: --serve names the account of the service that calls the launcher. {Usage}");
            return 2;
        }
        if (runtime is not (null or SandboxLauncherSettings.RuncRuntime or SandboxLauncherSettings.GvisorRuntime))
        {
            await error.WriteLineAsync($"dbdatakit-sandbox install: --runtime takes runc or runsc, not '{runtime}'.");
            return 2;
        }
        try
        {
            var here = Path.GetFullPath(AppContext.BaseDirectory).TrimEnd('/');
            var target = Path.GetFullPath(to).TrimEnd('/');
            if (here != target)
            {
                foreach (var file in Directory.EnumerateFiles(here, "*", SearchOption.AllDirectories))
                {
                    var copy = Path.Combine(target, Path.GetRelativePath(here, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                    File.Copy(file, copy, overwrite: true);
                }
                await output.WriteLineAsync($"Copied the sandbox launcher to {target}.");
            }
            var runtimes = SandboxInstall.ShippedRuntimes(Path.Combine(target, "runtimes.yaml"));
            var existing = File.Exists(path) ? await File.ReadAllTextAsync(path) : null;
            var text = SandboxInstall.Settings(existing, path, serve, runtimes, runtime);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            await File.WriteAllTextAsync(path, text);
            var settings = SandboxSettingsFile.Load(path);
            SandboxFolders.Prepare(settings.Launcher);
            await output.WriteLineAsync($"{(existing is null ? "Wrote" : "Updated")} {path}: the launcher serves {serve}, on the container runtime {settings.Launcher.ContainerRuntime}.");
            Directory.CreateDirectory(unitDir);
            var unit = Path.Combine(unitDir, "dbdatakit-sandbox.service");
            // under `dotnet dbdatakit-sandbox.dll` (how an install runs it) the unit starts it the same way, so it needs no DOTNET_ROOT
            var program = Environment.ProcessPath is { } host && Path.GetFileName(host) == "dotnet"
                ? $"{host} {Path.Combine(target, "dbdatakit-sandbox.dll")}"
                : Path.Combine(target, "dbdatakit-sandbox");
            await File.WriteAllTextAsync(unit, SandboxInstall.Unit(program, Path.GetFullPath(path), settings));
            await output.WriteLineAsync($"Wrote the unit {unit}. Start the launcher with: systemctl daemon-reload && systemctl enable --now dbdatakit-sandbox");
            return 0;
        }
        catch (Exception e) when (e is SandboxSettingsException or IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync($"dbdatakit-sandbox install: {e.Message}");
            return 1;
        }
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
