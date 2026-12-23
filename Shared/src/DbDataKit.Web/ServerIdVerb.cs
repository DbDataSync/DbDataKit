using DbDataKit.Cli;
using DbDataKit.State;

namespace DbDataKit.Web.Trust;

/// <summary>
/// The <c>server id</c> verb, the same in every server: the instance id the server joins a console by, which the console lists it under and its suite
/// certificate names. It reads the id without making one, so it fails before the server's first start.
/// <code>
/// $ dbdatakit-runner server id --repo /srv/runner
/// runner-4f2a9c...
/// </code>
/// </summary>
public static class ServerIdVerb
{
    /// <summary>The verb; <paramref name="knownId"/> reads the id from the command's arguments (its <c>--repo</c>), null when there is none yet.</summary>
    public static Verb Create(Func<string[], string?> knownId) =>
        new("id", "The instance id this server joins a console by, which the console lists it under", EffectClass.OfflineOnly, "[--repo <path>]",
            (args, context) => Task.FromResult(Run(args, context, knownId)),
            DataSchemas.Object([("id", DataSchemas.String)], "id"));

    /// <summary>
    /// The id a server has made, without making one: its group's when its instances share a state database (<paramref name="group"/>), else its
    /// <c>server.yaml</c>'s; null before the server's first start.
    /// </summary>
    public static string? Known(string serverYaml, StateDatabase? group = null) =>
        (group is { } state ? new GroupSettings(state).Get(GroupIdentity.InstanceIdSetting) : null) ?? ServerIdentity.Read(serverYaml);

    private static int Run(string[] args, CliContext context, Func<string[], string?> knownId)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string>(), new HashSet<string> { "repo" });
        if (parsed.Unknown.Count != 0)
        {
            context.Error.WriteLine("Unknown or incomplete option: " + string.Join(", ", parsed.Unknown));
            return CliExit.Usage;
        }
        if (parsed.Words.Count != 0) { context.Error.WriteLine("Usage: id [--repo <path>]"); return CliExit.Usage; }
        if (knownId(args) is not { } id)
        {
            context.Error.WriteLine("This server has no instance id yet; it makes one at its first start.");
            return CliExit.Failure;
        }
        context.Out.WriteLine(id);
        context.Data["id"] = id;
        return CliExit.Ok;
    }
}
