using DbDataKit.Host;
using DbDataKit.Trust;

namespace DbDataHost;

/// <summary>
/// <c>dbdatakit policy import &lt;file&gt;</c>: imports a group's part of the suite's policy on a machine whose peers cannot reach the console. The
/// part was written on the console's machine by <c>dbdatakit signer export-policy</c>; the host checks it against the suite's root it holds and keeps
/// it, and each service of that group on the machine takes it from the host at its next check, within ten minutes.
/// Design: docs/suite-trust.md#a-peer-that-cannot-reach-the-console
/// </summary>
public static partial class HostProgram
{
    private const string PolicyUsage = "Usage: dbdatakit policy import <file|-> [--settings <file>]   (a group's part of the policy, written by `dbdatakit signer export-policy` on the console's machine; - reads it from standard input)";

    [DbDataKit.Failures.FailureEdge("the host's policy command, before it exits")]
    private static async Task<int> PolicyAsync(string[] args, TextWriter output, TextWriter error, TextReader? input)
    {
        if (args.Length < 3 || args[1] != "import" || (args[2].StartsWith('-') && args[2] != "-"))
        {
            await error.WriteLineAsync(PolicyUsage);
            return 2;
        }
        var file = args[2];
        var path = HostSettingsFile.MachineDefaultPath;
        for (var i = 3; i < args.Length; i++)
        {
            if (args[i] != "--settings" || i + 1 == args.Length)
            {
                await error.WriteLineAsync($"dbdatakit: '{args[i]}' is not an option of policy import. {PolicyUsage}");
                return 2;
            }
            path = args[++i];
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
        PublishedPolicy imported;
        try
        {
            var text = file == "-" ? await (input ?? Console.In).ReadToEndAsync() : await File.ReadAllTextAsync(file);
            imported = new HostImportedPolicies(settings).Import(text, file == "-" ? "on standard input" : $"'{file}'", DateTimeOffset.UtcNow);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PublishedPolicyException)
        {
            await error.WriteLineAsync($"dbdatakit: the policy was not imported: {e.Message}");
            return 1;
        }
        await output.WriteLineAsync(imported.For == PolicyParts.Hosts
            ? $"This machine's host holds the hosts' part of the policy now: number {imported.Sequence}, issued {imported.Issued:u}."
            : $"The part for {imported.For} is imported: number {imported.Sequence}, issued {imported.Issued:u}. The services of {imported.For} on this machine take it at their next check, within ten minutes, unless they hold a newer one.");
        return 0;
    }
}
