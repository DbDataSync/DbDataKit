using System.Data.Common;
using DbDataKit.Cli;

namespace DbDataKit.Web.Trust;

/// <summary>How a product mounts <see cref="GroupKeyCommand"/>.</summary>
/// <param name="Program">The program's name, for the usage lines.</param>
/// <param name="Options">The options the product's verbs take (<c>repo</c>, <c>group</c>).</param>
/// <param name="Where">How those options are written in the usage.</param>
/// <param name="Open">The group's key on this instance, over the state and the instance's own store the options name.</param>
/// <param name="Discard">Removes what else the product kept encrypted with the key, in the reset's transaction; null when the <c>trust</c> module holds it all.</param>
/// <param name="Audit">Records a reset: the outcome and the words, never a key.</param>
public sealed record GroupKeyCommandOptions(
    string Program, IReadOnlyCollection<string> Options, string Where, Func<CliArgs, GroupKey> Open,
    Action<DbDataKit.State.StateDatabase, DbConnection, DbTransaction>? Discard, Action<CliArgs, string, object> Audit);

/// <summary>
/// <c>group-key show|reset</c> on an instance of a group that shares a state database. <c>show</c> says whether this instance holds the group's key and
/// whether the group has one, never the key. <c>reset --yes</c> is the way back when the key is lost on every instance and in the console: what the key
/// protected cannot be read by anyone, so the reset removes it with the group's check value (<see cref="GroupKey.Reset"/>), and the next key the group
/// is given or makes becomes its key. It is refused on an instance that holds the group's key.
/// Design: docs/configuration.md#the-group-keys
/// </summary>
public static class GroupKeyCommand
{
    public const string ResetVerb = "group.key.reset";

    public static Noun Create(GroupKeyCommandOptions o) => new("group-key", "The key the group protects what it keeps in its shared state with",
    [
        new Verb("show", "Whether this instance holds the group's key and whether the group has one; never the key", EffectClass.OfflineOnly, o.Where, (args, context) => ShowAsync(args, context, o),
            DataSchemas.Object([("secret", DataSchemas.String), ("held", DataSchemas.Boolean), ("group_has_key", DataSchemas.Boolean)], "secret", "held", "group_has_key")),
        new Verb("reset", "When the key is lost everywhere: remove what it protected and the group's check value, so the group takes a new key; needs --yes", EffectClass.TargetDataWrites,
            $"--yes {o.Where}", (args, context) => ResetAsync(args, context, o),
            DataSchemas.Object([("removed", DataSchemas.Integer)], "removed")),
    ]);

    private static async Task<int> ShowAsync(string[] args, CliContext context, GroupKeyCommandOptions o)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string>(), new HashSet<string>(o.Options));
        if (parsed.Unknown.Count > 0 || parsed.Words.Count > 0)
        {
            await context.Error.WriteLineAsync($"Usage: {o.Program} group-key show {o.Where}");
            return CliExit.Usage;
        }
        var key = o.Open(parsed);
        var held = key.Held;
        var groupHasKey = key.GroupHasKey;
        context.Data["secret"] = key.Secret;
        context.Data["held"] = held;
        context.Data["group_has_key"] = groupHasKey;
        await context.Out.WriteLineAsync(held ? $"This instance holds the group's key ({key.Secret})."
            : groupHasKey ? $"The group has a key, and this instance does not hold it ({key.Secret}): join it from the console, which hands the key over."
            : "The group has no key yet: the first one it is given or makes becomes its key.");
        return CliExit.Ok;
    }

    private static async Task<int> ResetAsync(string[] args, CliContext context, GroupKeyCommandOptions o)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string> { "yes" }, new HashSet<string>(o.Options));
        if (parsed.Unknown.Count > 0 || parsed.Words.Count > 0)
        {
            await context.Error.WriteLineAsync($"Usage: {o.Program} group-key reset --yes {o.Where}");
            return CliExit.Usage;
        }
        if (!parsed.Has("yes"))
        {
            await context.Error.WriteLineAsync("A reset removes every value the group keeps encrypted with its key, which nobody can read once the key is lost on every instance and in the console. "
                + "Look for a copy first: an instance whose `group-key show` says it holds the key, the console's backup, a backup of an instance's volume. Run it again with --yes to reset.");
            return CliExit.Usage;
        }
        try
        {
            var removed = o.Open(parsed).Reset(o.Discard);
            o.Audit(parsed, "ok", new { removed });
            context.Data["removed"] = removed;
            await context.Out.WriteLineAsync($"Removed {removed} value{(removed == 1 ? "" : "s")} the group kept under its lost key, and the group's check value. Join an instance from the console now: "
                + "the group takes the key the console hands over, or the one an instance makes, and the console keeps it. Send the logins and secrets the group held again.");
            return CliExit.Ok;
        }
        catch (InvalidOperationException ex)
        {
            o.Audit(parsed, "refused", new { reason = ex.Message });
            await context.Error.WriteLineAsync(ex.Message);
            return CliExit.Failure;
        }
    }
}
