using System.Runtime.Versioning;
using DbDataKit.Hosting.WindowsService;
using DbDataKit.Sandbox;
using DbDataKit.Sandbox.Wslc;
using DbDataKit.Security.Acl;
using Microsoft.Extensions.Logging;

namespace DbDataSandbox.Windows;

/// <summary>
/// <c>dbdatakit-sandbox</c> on Windows: the launcher on wslc, answering on a named pipe, run as the Windows service <c>DbDataSandbox</c> under
/// its virtual account <c>NT SERVICE\DbDataSandbox</c>. wslc is supported for development workloads only, so the Windows launcher is for
/// development and test installs; production runs on Linux.
/// Design: docs/sandbox.md#windows-wslc
/// </summary>
[SupportedOSPlatform("windows10.0.19041.0")]
internal static class WindowsLauncher
{
    /// <summary>The Windows service's name; its account is the virtual account <c>NT SERVICE\DbDataSandbox</c>.</summary>
    public const string ServiceName = "DbDataSandbox";

    /// <summary>The Application event-log source the service writes under; <c>install</c> registers it, since the service's account cannot.</summary>
    public const string EventLogSource = "dbdatakit-sandbox";

    /// <summary>Where <c>install</c> puts the program unless told otherwise: <c>%ProgramFiles%\DbDataKit\sandbox</c>.</summary>
    public static string DefaultProgramFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "DbDataKit", "sandbox");

    private const string DevelopmentOnly =
        "The sandbox launcher on Windows runs on wslc, which Microsoft supports for development workloads only: use it for development and test " +
        "installs, and run production on Linux.";

    /// <summary>
    /// <c>serve</c> and <c>check</c>: starts the wslc session, loads the images an administrator put in the launcher's <c>images</c> folder,
    /// removes what an earlier launcher left, runs the probe, and (for <c>serve</c>) answers callers on the pipe until <paramref name="stop"/> fires.
    /// </summary>
    [DbDataKit.Failures.FailureEdge("the launcher's serving loop")]
    public static async Task<int> ServeAsync(string path, bool check, ILoggerFactory logging, TextWriter output, TextWriter error, CancellationToken stop)
    {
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
        var log = logging.CreateLogger("DbDataSandbox");
        using var platform = new WslcContainers(settings.Session, settings.Launcher, logging.CreateLogger<WslcContainers>());
        var launcher = new SandboxLauncher(settings.Launcher, platform, logging.CreateLogger<SandboxLauncher>());
        try
        {
            platform.StartSession();
            await platform.LoadMissingImagesAsync(settings.Launcher.Runtimes, Path.Combine(settings.Launcher.Root, "images"), stop);
            await launcher.PrepareAsync(stop);
        }
        catch (Exception e) when (e is SandboxLauncherStartException or ContainerPlatformUnavailableException or InvalidOperationException)
        {
            DbDataKit.Failures.FailureLog.Fail(log, e, "the start of the sandbox launcher");
            await error.WriteLineAsync(e.Message);
            return 1;
        }
        if (check)
        {
            await output.WriteLineAsync($"The sandbox launcher can start: the probe ran in the wslc session '{settings.Session.Name}'. {DevelopmentOnly}");
            return 0;
        }
        await output.WriteLineAsync($@"The sandbox launcher answers on \\.\pipe\{settings.Pipe}. {DevelopmentOnly}");
        await SandboxPipe.ServeAsync(launcher, settings.Pipe, log, stop);
        return 0;
    }

    /// <summary>
    /// <c>install --serve &lt;account&gt;</c>, as an administrator: copies the program to <paramref name="to"/>, adds the account to the settings
    /// file (made when missing) with the release's wslc runtimes, makes the launcher's folder for the service's account alone and registers the
    /// service under its virtual account with its event-log source. It sets no machine-wide wslc policy, which would hold for every user of wslc
    /// on the machine, and it does not start the service.
    /// </summary>
    public static async Task<int> InstallAsync(string path, string serve, string to, TextWriter output, TextWriter error)
    {
        if (!AclHelper.IsElevatedAdministrator())
        {
            await error.WriteLineAsync("dbdatakit-sandbox install: run it as an administrator; it registers a Windows service.");
            return 1;
        }
        try
        {
            var here = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));
            var target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(to));
            if (!string.Equals(here, target, StringComparison.OrdinalIgnoreCase))
            {
                foreach (var file in Directory.EnumerateFiles(here, "*", SearchOption.AllDirectories))
                {
                    var copy = Path.Combine(target, Path.GetRelativePath(here, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                    File.Copy(file, copy, overwrite: true);
                }
                await output.WriteLineAsync($"Copied the sandbox launcher to {target}.");
            }
            var runtimes = SandboxInstall.ShippedRuntimes(Path.Combine(target, "runtimes.wslc.yaml"));
            var serviceSid = WindowsServiceAccounts.VirtualAccountSid(ServiceName);
            var root = Path.GetDirectoryName(Path.GetFullPath(path))!;
            // the launcher's folder and its settings belong to the service, SYSTEM and the Administrators; the services it serves reach only the
            // run folders it gives them
            Directory.CreateDirectory(root);
            AclHelper.Restrict(root, ["SYSTEM", "Administrators", serviceSid]);
            var existing = File.Exists(path) ? await File.ReadAllTextAsync(path) : null;
            await File.WriteAllTextAsync(path, SandboxInstall.WindowsSettings(existing, path, serve, runtimes));
            await output.WriteLineAsync($"{(existing is null ? "Wrote" : "Updated")} {path}: the launcher serves {serve}.");
            if (runtimes.Count == 0)
                await output.WriteLineAsync($"No runtime image for wslc came with this release: list one under `runtimes` in {SandboxSettingsFile.Describe(path)} before the service starts.");

            // under `dotnet dbdatakit-sandbox.dll` (a package built on another system has no .exe) the service starts it the same way
            var underDotnet = Environment.ProcessPath is { } host && string.Equals(Path.GetFileName(host), "dotnet.exe", StringComparison.OrdinalIgnoreCase);
            string[] serveArguments = ["serve", "--settings", Path.GetFullPath(path)];
            var spec = new ServiceInstallSpec
            {
                Name = ServiceName,
                DisplayName = "DbDataKit sandbox launcher",
                Description = "Runs author code in wslc containers for the Runner and the Workspace (development and test installs).",
                BinaryPath = underDotnet ? Environment.ProcessPath! : Path.Combine(target, "dbdatakit-sandbox.exe"),
                Arguments = underDotnet ? [Path.Combine(target, "dbdatakit-sandbox.dll"), .. serveArguments] : serveArguments,
                Account = ServiceAccount.Virtual(ServiceName),
                StartMode = ServiceStartMode.AutomaticDelayed,
                EventLogSource = EventLogSource,
            };
            new ServiceProvisioner(new WindowsServiceControlManager()).Install(spec);
            await output.WriteLineAsync($@"Registered the service {ServiceName} under NT SERVICE\{ServiceName}, writing to the Application event log as {EventLogSource}. Start it with: sc.exe start {ServiceName}");

            await output.WriteLineAsync(DevelopmentOnly);
            return 0;
        }
        catch (Exception e) when (e is SandboxSettingsException or IOException or UnauthorizedAccessException or ServiceControlException or ServiceInstallException)
        {
            await error.WriteLineAsync($"dbdatakit-sandbox install: {e.Message}");
            return 1;
        }
    }
}
