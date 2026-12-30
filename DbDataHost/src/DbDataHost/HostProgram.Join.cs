using System.Diagnostics;
using System.Net;
using DbDataKit.Host;
using DbDataKit.Hosting.Startup;
using DbDataKit.Web.Trust;

namespace DbDataHost;

public static partial class HostProgram
{
    /// <summary>
    /// <c>join</c>: spends the machine's single-use token on the console's listener for peers at <c>--console</c>, whose certificate must chain to the
    /// suite's root <c>--suite-root</c>, for every service the settings name; keeps the host's suite certificate in its key folder and the console in
    /// the settings' <c>console:</c> section; and has the running host read its settings again. Settings as the install wrote them, on a machine whose
    /// host has started no service, get their <c>services:</c> from the services the token names
    /// (<see cref="HostSettingsFile.TakesServicesFromToken"/>). The token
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
            if (i + 1 == args.Length || args[i] is not ("--console" or "--suite-root" or "--token" or "--machine" or "--settings"))
            {
                await error.WriteLineAsync($"dbdatakit: '{args[i]}' is not an option of join. {Usage}");
                return 2;
            }
            var value = args[++i];
            switch (args[i - 1])
            {
                case "--console": console = value; break;
                case "--suite-root": thumbprintText = value; break;
                case "--token": token = value; break;
                case "--machine": machine = value; break;
                default: path = value; break;
            }
        }
        if (console is null || thumbprintText is null || token is null)
        {
            await error.WriteLineAsync($"dbdatakit: join needs --console, --token and --suite-root, as the console printed the command. {Usage}");
            return 2;
        }
        if (JoinAddresses.Problem(console) is { } wrongAddress)
        {
            await error.WriteLineAsync($"dbdatakit: --console is '{console}': {wrongAddress}.");
            return 2;
        }
        if (Thumbprints.Parse(thumbprintText) is not { } thumbprint)
        {
            await error.WriteLineAsync($"dbdatakit: --suite-root is '{thumbprintText}', which is not sha256: and 64 hex digits, as the console printed it.");
            return 2;
        }
        machine ??= HostMachine.Name();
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

        var remote = new HostConsole(new Uri(new Uri(console).GetLeftPart(UriPartial.Authority)), thumbprint, machine);
        HostSettings settings;
        bool fromToken;
        try
        {
            settings = HostSettingsFile.Load(path);
            fromToken = HostSettingsFile.TakesServicesFromToken(settings);
            if (!fromToken && settings.Services.Any(s => s.Service == SuiteServices.Console))
                throw new HostSettingsException($"{path}: `services.console` runs a console on this machine, and its services join it with no command. Remove `services.console` to join the console at {console} instead.");
            // settings the host could not read once the services are written are refused before the token is spent
            if (fromToken) HostSettingsFile.CheckJoin(path, remote);
        }
        catch (HostSettingsException e)
        {
            await error.WriteLineAsync(e.Message);
            return 1;
        }
        if (settings.Console is { } named && (named.Address != remote.Address || named.SuiteRoot != thumbprint || named.Machine != machine))
        {
            // the same refusal the settings writer gives, before the token is spent
            try { HostSettingsFile.WriteConsole(path, remote); }
            catch (HostSettingsException e)
            {
                await error.WriteLineAsync(e.Message);
                return 1;
            }
        }

        // refused before the token is spent: the host would not start with that file
        if (HostSuiteKeys.PlainKeyProblem(settings.KeyFolder) is { } plainKey)
        {
            await error.WriteLineAsync(plainKey);
            return 1;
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
        var master = HostMasterKey.For(settings, path);
        try
        {
            master.Ensure();
            key = master.MachineKey();
        }
        catch (Exception e) when (e is HostSettingsException or DbDataKit.Secrets.Store.KeyPermissionException or DbDataKit.Secrets.Store.SecretStoreException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            await error.WriteLineAsync($"The machine's key in {settings.Describe(settings.KeyFolder)} cannot be used: {e.Message}");
            return 1;
        }
        // settings that take their services from the token name none: the console's answer says which the machine may join
        var services = fromToken ? [] : settings.Services.Select(s => new HostJoinService(s.Name, s.Group)).ToList();
        HostJoinAnswer answer;
        // the key of the host's suite certificate is made here and never leaves the machine; only its request is sent
        using var suiteKey = DbDataKit.Trust.SuiteCredential.NewKey();
        try
        {
            answer = await HostJoinClient.JoinAsync(remote.Address, thumbprint, joinToken, machine, key, services, stop, certificateRequest: DbDataKit.Trust.SuiteCredential.Request(suiteKey));
        }
        catch (HostJoinException e)
        {
            await error.WriteLineAsync($"dbdatakit: this machine did not join the console. {e.Message}");
            return 1;
        }
        try
        {
            if (answer.Suite is not { } issued) throw new InvalidDataException("the console's answer holds no suite certificate for this machine");
            await settings.SuiteTrust(master).KeepIssuedAsync(suiteKey, issued, "from the console's answer to the join", remote.Address, stop);
            if (fromToken) HostSettingsFile.WriteJoin(path, remote, answer.Grants);
            else HostSettingsFile.WriteConsole(path, remote);
            HostJoinPending.Clear(settings.Folders);
        }
        catch (Exception e) when (e is HostSettingsException or IOException or UnauthorizedAccessException or InvalidDataException or DbDataKit.Trust.PublishedPolicyException)
        {
            await error.WriteLineAsync($"dbdatakit: the console at {remote.Address.GetLeftPart(UriPartial.Authority)} took this machine as {answer.Machine}, and the host could not keep it in {HostSettingsFile.Describe(path)} and {settings.Describe(settings.KeyFolder)}: {e.Message} " +
                "The token is spent: forget the machine on the console, make a new command, and run it once the file can be written.");
            return 1;
        }
        await output.WriteLineAsync($"This machine joined the console {answer.ConsoleName} at {remote.Address.GetLeftPart(UriPartial.Authority)} as {answer.Machine}; it may join " +
            $"{string.Join(", ", answer.Grants.Select(g => g.Group is { } group ? $"{g.Service} (group {group})" : g.Service))}. " +
            (fromToken ? $"{path} names the console now, and its services are those." : $"{path} names the console now."));
        // in the host's container, the running host reads the settings again and each service joins at its start; settings of another host (other
        // folders, which hold no record of this container) are left to that host's next start
        if (HostContainerSelf.Name is { } self && File.Exists(HostContainerSelf.ControlSocket) && HostContainerRecord.Read(settings.Folders)?.Name == self)
            return await AskHostAsync(new System.Text.Json.Nodes.JsonObject { ["reload"] = new System.Text.Json.Nodes.JsonObject() }, output, error, stop);
        await output.WriteLineAsync("Each service joins the console at the host's next start, and a service added to `services` later joins with no command.");
        return 0;
    }
}
