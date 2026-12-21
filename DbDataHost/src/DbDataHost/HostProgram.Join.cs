using System.Diagnostics;
using System.Net;
using DbDataKit.Host;
using DbDataKit.Hosting.Startup;
using DbDataKit.Web.Trust;

namespace DbDataHost;

public static partial class HostProgram
{
    /// <summary>
    /// <c>join</c>: spends the machine's single-use token on the console at <c>--console</c>, pinned to <c>--console-thumbprint</c>, for every service
    /// the settings name; keeps the console in the settings' <c>console:</c> section; and starts the host service again when systemd runs it on those
    /// settings. The token
    /// is the value of <c>--token</c>, as the console prints the command, or, with <c>--token -</c>, asked for without echo at a terminal or read
    /// from the first line of standard input.
    /// Design: docs/host-service.md#joining-a-console-on-another-machine
    /// </summary>
    private static async Task<int> JoinAsync(string[] args, TextWriter output, TextWriter error, TextReader? input, CancellationToken stop)
    {
        string? console = null, thumbprintText = null, token = null, machine = null;
        var path = HostSettingsFile.MachineDefaultPath;
        for (var i = 1; i < args.Length; i++)
        {
            if (i + 1 == args.Length || args[i] is not ("--console" or "--console-thumbprint" or "--token" or "--machine" or "--settings"))
            {
                await error.WriteLineAsync($"dbdatakit: '{args[i]}' is not an option of join. {Usage}");
                return 2;
            }
            var value = args[++i];
            switch (args[i - 1])
            {
                case "--console": console = value; break;
                case "--console-thumbprint": thumbprintText = value; break;
                case "--token": token = value; break;
                case "--machine": machine = value; break;
                default: path = value; break;
            }
        }
        if (console is null || thumbprintText is null || token is null)
        {
            await error.WriteLineAsync($"dbdatakit: join needs --console, --token and --console-thumbprint, as the console printed the command. {Usage}");
            return 2;
        }
        if (JoinAddresses.Problem(console) is { } wrongAddress)
        {
            await error.WriteLineAsync($"dbdatakit: --console is '{console}': {wrongAddress}.");
            return 2;
        }
        if (Thumbprints.Parse(thumbprintText) is not { } thumbprint)
        {
            await error.WriteLineAsync($"dbdatakit: --console-thumbprint is '{thumbprintText}', which is not sha256: and 64 hex digits, as the console printed it.");
            return 2;
        }
        machine ??= MachineName();
        if (Uri.CheckHostName(machine) is UriHostNameType.Unknown or UriHostNameType.Basic)
        {
            await error.WriteLineAsync($"dbdatakit: --machine is '{machine}', which is not a host name or an address the console can call this machine at.");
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
            if (settings.Services.Any(s => s.Service == SuiteServices.Console))
                throw new HostSettingsException($"{path}: `services.console` runs a console on this machine, and its services join it with no command. Remove `services.console` to join the console at {console} instead.");
        }
        catch (HostSettingsException e)
        {
            await error.WriteLineAsync(e.Message);
            return 1;
        }
        var remote = new HostConsole(new Uri(new Uri(console).GetLeftPart(UriPartial.Authority)), thumbprint, machine);
        if (settings.Console is { } named && (named.Address != remote.Address || named.Thumbprint != thumbprint || named.Machine != machine))
        {
            // the same refusal the settings writer gives, before the token is spent
            try { HostSettingsFile.WriteConsole(path, remote); }
            catch (HostSettingsException e)
            {
                await error.WriteLineAsync(e.Message);
                return 1;
            }
        }

        string? line;
        if (token != "-")
            line = token;
        else if (input is null && !Console.IsInputRedirected)
            line = DbDataKit.Cli.HiddenInput.Read("Join token: ");
        else
            line = await (input ?? Console.In).ReadLineAsync(stop);
        if (JoinTokenText.Normalize(line) is not { } joinToken)
        {
            await error.WriteLineAsync(string.IsNullOrWhiteSpace(line)
                ? "dbdatakit: no join token came; type the token the console printed with the command, or pipe it in as the first line."
                : "dbdatakit: that is not a join token (26 letters and digits, as the console printed it); nothing was sent.");
            return 2;
        }

        ConsoleSigningKey key;
        try
        {
            var master = HostMasterKey.For(settings, path);
            master.Ensure();
            key = master.MachineKey();
        }
        catch (Exception e) when (e is HostSettingsException or DbDataKit.Secrets.Store.KeyPermissionException or DbDataKit.Secrets.Store.SecretStoreException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            await error.WriteLineAsync($"The machine's key in {settings.KeyFolder} cannot be used: {e.Message}");
            return 1;
        }
        var services = settings.Services.Select(s => new HostJoinService(s.Name, s.Group)).ToList();
        HostJoinAnswer answer;
        try
        {
            answer = await HostJoinClient.JoinAsync(remote.Address, thumbprint, joinToken, machine, key, services, stop);
        }
        catch (HostJoinException e)
        {
            await error.WriteLineAsync($"dbdatakit: this machine did not join the console. {e.Message}");
            return 1;
        }
        try
        {
            HostSettingsFile.WriteConsole(path, remote);
        }
        catch (Exception e) when (e is HostSettingsException or IOException or UnauthorizedAccessException)
        {
            await error.WriteLineAsync($"dbdatakit: the console at {remote.Address.GetLeftPart(UriPartial.Authority)} took this machine as {answer.Machine}, and the host could not write it into {path}: {e.Message} " +
                "The token is spent: forget the machine on the console, make a new command, and run it once the file can be written.");
            return 1;
        }
        await output.WriteLineAsync($"This machine joined the console {answer.ConsoleName} at {remote.Address.GetLeftPart(UriPartial.Authority)} as {answer.Machine}; it may join " +
            $"{string.Join(", ", answer.Grants.Select(g => g.Group is { } group ? $"{g.Service} (group {group})" : g.Service))}. {path} names the console now.");
        if (await RestartUnitAsync(path, output, error, stop)) return 0;
        await output.WriteLineAsync($"Start the host service (`systemctl restart {HostInstall.UnitName}`, or `dbdatakit serve`): each service joins the console at its start, and a service added to `services` later joins with no command.");
        return 0;
    }

    /// <summary>
    /// The settings file a host unit's start command names, read from <c>systemctl show --property=ExecStart --value</c>
    /// (<c>{ path=... ; argv[]=/usr/bin/dbdatakit serve --settings /etc/dbdatakit/host.yaml ; ... }</c>); the default settings file when the command
    /// names none; null when the text holds no start command.
    /// </summary>
    internal static string? UnitSettingsPath(string execStart)
    {
        var start = execStart.IndexOf("argv[]=", StringComparison.Ordinal);
        if (start < 0) return null;
        var end = execStart.IndexOf(" ;", start, StringComparison.Ordinal);
        var words = execStart[(start + "argv[]=".Length)..(end < 0 ? execStart.Length : end)].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var at = Array.IndexOf(words, "--settings");
        return at >= 0 && at + 1 < words.Length ? words[at + 1] : HostSettingsFile.DefaultPath;
    }

    private static bool SamePath(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.Ordinal);

    // this machine's full name, as the console calls it unless --machine names another
    private static string MachineName()
    {
        try
        {
            return Dns.GetHostEntry(Dns.GetHostName()).HostName;
        }
        catch (System.Net.Sockets.SocketException)
        {
            return Dns.GetHostName();
        }
    }

    // starts the host service again when systemd runs it on the settings the join changed, so the services join now; false when the unit is not
    // active. A unit that reads other settings is left running: a restart would stop the machine's services for nothing.
    private static async Task<bool> RestartUnitAsync(string path, TextWriter output, TextWriter error, CancellationToken stop)
    {
        try
        {
            // a machine without systemd answers on standard error; that only means the unit is not running here
            using var active = Process.Start(new ProcessStartInfo("systemctl", ["is-active", "--quiet", HostInstall.UnitName])
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            });
            if (active is null) return false;
            await Task.WhenAll(active.StandardOutput.ReadToEndAsync(stop), active.StandardError.ReadToEndAsync(stop), active.WaitForExitAsync(stop));
            if (active.ExitCode != 0) return false;
            using var show = Process.Start(new ProcessStartInfo("systemctl", ["show", "--property=ExecStart", "--value", HostInstall.UnitName])
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            });
            if (show is null) return false;
            var shown = show.StandardOutput.ReadToEndAsync(stop);
            await Task.WhenAll(shown, show.StandardError.ReadToEndAsync(stop), show.WaitForExitAsync(stop));
            if (UnitSettingsPath(await shown) is { } unitPath && !SamePath(unitPath, path))
            {
                await output.WriteLineAsync($"The host service ({HostInstall.UnitName}) reads {unitPath}, not {path}, so it was left running. Start a host " +
                    $"on {path} (`dbdatakit serve --settings {path}`): each service joins the console at its start.");
                return true;
            }
            using var restart = Process.Start(new ProcessStartInfo("systemctl", ["restart", HostInstall.UnitName]) { UseShellExecute = false });
            if (restart is null) return false;
            await restart.WaitForExitAsync(stop);
            if (restart.ExitCode == 0)
            {
                await output.WriteLineAsync($"The host service started again (`systemctl restart {HostInstall.UnitName}`); each service joins the console at its start.");
                return true;
            }
            await error.WriteLineAsync($"`systemctl restart {HostInstall.UnitName}` exited with {restart.ExitCode}; see `journalctl -u {HostInstall.UnitName}`.");
            return true;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // no systemctl on this machine: the host service is started by hand
            return false;
        }
    }
}
