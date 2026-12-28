using System.Text.RegularExpressions;

namespace DbDataKit.Dialect;

/// <summary>
/// The names of the release channels a new install starts with, and the rule every channel's name follows. Which channels an install has, and which of
/// them are production, is its channels list (<see cref="ReleaseChannelList"/>), never a name: every rule that treats production differently asks
/// <see cref="IsProduction(ReleaseChannelList, string?)"/>. The names live in this library, which has no dependencies, beside <see cref="EngineNames"/>,
/// so that the state library, the connections library, the serving contract and the Runner can all reach them without one of them bringing in another.
/// Design: docs/publishing.md#the-channels-list
/// </summary>
public static partial class ReleaseChannelNames
{
    /// <summary>
    /// The channel a new install marks as production (<see cref="ReleaseChannelList.Default"/>), and the channel a publish or a read that names no
    /// channel goes to. An install whose list has no channel of this name refuses such a call, naming its channels
    /// (<see cref="ReleaseChannelList.ChannelWhenNoneNamed"/>).
    /// </summary>
    public const string Production = "prod";

    /// <summary>
    /// The channel for trying work before production in a new install: a Runner serves it beside <see cref="Production"/> when its group names no channels,
    /// and a package the Runner's command line installs or binds with no channel goes to it, as does a task a Workspace screen runs on a draft never deployed.
    /// </summary>
    public const string Dev = "dev";

    /// <summary>The channel for testing a version against production's data in a new install; it reads from <see cref="Production"/>.</summary>
    public const string Test = "test";

    /// <summary>The words a refusal of a channel name gives for what a channel name is.</summary>
    public const string ChannelNameRuleText = "1 to 64 lowercase letters, digits, '-' or '_', starting with a letter or digit";

    /// <summary>Whether <paramref name="channel"/> is a channel's name (<see cref="ChannelNameRuleText"/>). A name is compared as written: <c>Prod</c> is not a name.</summary>
    public static bool IsChannelName(string? channel) => channel is not null && ChannelNameRule().IsMatch(channel);

    /// <summary>The refusal of <paramref name="channel"/> as a channel's name, with the rule; null when it is one.</summary>
    public static string? ChannelNameProblem(string? channel) => IsChannelName(channel) ? null : $"'{channel}' is not a channel name: use {ChannelNameRuleText}.";

    /// <summary>Whether <paramref name="channel"/> is a production channel of the install whose list is <paramref name="channels"/>; null is not.</summary>
    public static bool IsProduction(ReleaseChannelList channels, string? channel)
    {
        ArgumentNullException.ThrowIfNull(channels);
        return channels.IsProduction(channel);
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{0,63}$")]
    private static partial Regex ChannelNameRule();
}
