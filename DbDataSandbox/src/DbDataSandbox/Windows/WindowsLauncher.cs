using System.Runtime.Versioning;
using DbDataKit.Hosting.WindowsService;
using DbDataKit.Sandbox;
using DbDataKit.Sandbox.Wslc;
using DbDataKit.Security.Acl;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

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

    /// <summary>Where <c>install</c> puts the program unless told otherwise: <c>%ProgramFiles%\DbDataKit\sandbox</c>.</summary>
    public static string DefaultProgramFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "DbDataKit", "sandbox");

    private const string PolicyKey = @"Software\Policies\WSL";
    private const string AllowlistKey = PolicyKey + @"\WSLContainerRegistryAllowlist";

    private const string DevelopmentOnly =
        "The sandbox launcher on Windows runs on wslc, which Microsoft supports for development workloads only: use it for development and test " +
        "installs, and run production on Linux.";

    /// <summary>
    /// <c>serve</c> and <c>check</c>: starts the wslc session, loads the images an administrator put in the launcher's <c>images</c> folder,
    /// removes what an earlier launcher left, runs the probe, and (for <c>serve</c>) answers callers on the pipe until <paramref name="stop"/> fires.
    /// </summary>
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
            log.LogError(e, "The sandbox launcher cannot start.");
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
    /// file (made when missing) with the release's wslc runtimes, makes the launcher's folder for the service's account alone, registers the service
    /// under its virtual account, and sets wslc's machine policy: no privileged container or added capability, and images pulled only from the
    /// registries of the release's runtimes. It does not start the service.
    /// </summary>
    public static async Task<int> InstallAsync(string path, string serve, string to, TextWriter output, TextWriter error)
    {
        if (!AclHelper.IsElevatedAdministrator())
        {
            await error.WriteLineAsync("dbdatakit-sandbox install: run it as an administrator; it registers a Windows service and sets wslc's machine policy.");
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
                await output.WriteLineAsync($"No runtime image for wslc came with this release: list one under `runtimes` in {path} before the service starts.");

            var spec = new ServiceInstallSpec
            {
                Name = ServiceName,
                DisplayName = "DbDataKit sandbox launcher",
                Description = "Runs author code in wslc containers for the Runner and the Workspace (development and test installs).",
                BinaryPath = Path.Combine(target, "dbdatakit-sandbox.exe"),
                Arguments = ["serve", "--settings", Path.GetFullPath(path)],
                Account = ServiceAccount.Virtual(ServiceName),
                StartMode = ServiceStartMode.AutomaticDelayed,
            };
            var manager = new WindowsServiceControlManager();
            if (manager.GetConfig(ServiceName) is null) manager.Create(spec, password: null);
            else manager.Reconfigure(spec, password: null);
            await output.WriteLineAsync($@"Registered the service {ServiceName} under NT SERVICE\{ServiceName}. Start it with: sc.exe start {ServiceName}");

            var registries = SetPolicy(runtimes.Values);
            await output.WriteLineAsync("Set wslc's machine policy: AllowWSLContainerPrivileged is 0" +
                (registries.Count > 0 ? $", and WSLContainerRegistryAllowlist lists {string.Join(", ", registries)}" : "") +
                ". The policy holds for every account on this machine that uses wslc.");
            await output.WriteLineAsync(DevelopmentOnly);
            return 0;
        }
        catch (Exception e) when (e is SandboxSettingsException or IOException or UnauthorizedAccessException or ServiceControlException)
        {
            await error.WriteLineAsync($"dbdatakit-sandbox install: {e.Message}");
            return 1;
        }
    }

    /// <summary>
    /// Sets <c>AllowWSLContainerPrivileged</c> to 0 and adds the registry of each image to <c>WSLContainerRegistryAllowlist</c>, keeping the
    /// registries already listed; returns the registries the list now holds.
    /// </summary>
    private static List<string> SetPolicy(IEnumerable<string> images)
    {
        using (var policy = Registry.LocalMachine.CreateSubKey(PolicyKey, writable: true))
            policy.SetValue("AllowWSLContainerPrivileged", 0, RegistryValueKind.DWord);
        var wanted = images.Select(SandboxInstall.RegistryOf).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (wanted.Count == 0) return [];
        using var allowlist = Registry.LocalMachine.CreateSubKey(AllowlistKey, writable: true);
        var listed = allowlist.GetValueNames().Select(n => allowlist.GetValue(n) as string).OfType<string>().Where(v => v.Length > 0).ToList();
        var next = 1;
        foreach (var registry in wanted.Where(r => !listed.Contains(r, StringComparer.OrdinalIgnoreCase)))
        {
            while (allowlist.GetValue("AllowedRegistry" + next) is not null) next++;
            allowlist.SetValue("AllowedRegistry" + next, registry, RegistryValueKind.String);
            listed.Add(registry);
        }
        return listed;
    }
}
