namespace DbDataKit.Dialect;

/// <summary>
/// The names of the release channels the suite itself knows, production and dev, the one place they are spelt; a group may name more channels in its
/// configuration. A Runner's channels, a bindings file's release channels, the definitions a server publishes and the channel a request is served from
/// all use these names. The names live in this library, which has no dependencies, beside <see cref="EngineNames"/>, so that the state library, the
/// connections library, the serving contract and the Runner can all reach them without one of them bringing in another.
/// </summary>
public static class ReleaseChannelNames
{
    /// <summary>
    /// The release channel that is production: its bindings use production's connections, a definition published with no channel goes to it, and a
    /// read with no channel reads it. Every product that treats production differently (a warning before a read, the trial run a Runner can require
    /// before promotion, the default channel of a read) compares with this constant.
    /// </summary>
    public const string Production = "prod";

    /// <summary>
    /// The release channel for trying work before production: a Runner serves it beside <see cref="Production"/> when its group names no channels, and a
    /// package the Runner's command line installs or binds with no channel goes to it, as does a task a Workspace screen runs on a draft never deployed.
    /// </summary>
    public const string Dev = "dev";

    /// <summary>Whether a release channel is production; null is not.</summary>
    public static bool IsProduction(string? channel) => string.Equals(channel, Production, StringComparison.Ordinal);
}
