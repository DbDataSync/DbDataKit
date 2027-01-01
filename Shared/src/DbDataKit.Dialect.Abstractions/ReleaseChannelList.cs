namespace DbDataKit.Dialect;

/// <summary>
/// The kinds of channel a lifecycle names: what sort of stage a channel is. Every rule that treats production differently asks whether a channel's kind is
/// <see cref="Production"/>, never its name; <see cref="Development"/> and <see cref="Test"/> behave alike today.
/// Design: docs/publishing.md#the-lifecycle
/// </summary>
public static class ChannelKinds
{
    /// <summary>A stage where work is built and tried.</summary>
    public const string Development = "development";

    /// <summary>A stage where a version is tested before production.</summary>
    public const string Test = "test";

    /// <summary>A stage whose channels serve the users: the preflight, the trial run, the held staging and the production warnings apply to it.</summary>
    public const string Production = "production";

    /// <summary>Every kind, in the order the screens offer them.</summary>
    public static IReadOnlyList<string> All { get; } = [Development, Test, Production];

    /// <summary>Whether <paramref name="kind"/> is one of <see cref="All"/>, compared as written.</summary>
    public static bool IsKind(string? kind) => kind is Development or Test or Production;
}

/// <summary>One channel of an install's lifecycle.</summary>
/// <param name="Name">The channel's name (<see cref="ReleaseChannelNames.ChannelNameRuleText"/>).</param>
/// <param name="Kind">What sort of stage the channel is (<see cref="ChannelKinds"/>).</param>
/// <param name="MayRead">The channels of the same lifecycle whose data a deployment in this channel may read, in the order written.</param>
public sealed record ReleaseChannel(string Name, string Kind, IReadOnlyList<string> MayRead)
{
    /// <summary>Whether the channel's kind is <see cref="ChannelKinds.Production"/>: every rule that treats production differently applies to it.</summary>
    public bool Production => Kind == ChannelKinds.Production;
}

/// <summary>A lifecycle that cannot be used; the message names the file or the list, the channel and what to change.</summary>
public sealed class ReleaseChannelListException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The channels of an install's lifecycle (its <c>lifecycles/default.yaml</c>, format <c>lifecycle/1</c>): each channel's name, its kind, and the channels
/// whose data it may read. More than one channel may be production. This is the one place the suite decides whether a channel is production; the screens
/// are given the same list by the console.
/// <para>
/// The rules of a list: at least one channel is of kind production; each kind is one of <see cref="ChannelKinds.All"/>; <c>may_read</c> names other channels
/// of the list, each once. <c>may_read</c> only allows a read; it never refuses one.
/// </para>
/// Design: docs/publishing.md#the-lifecycle
/// </summary>
public sealed class ReleaseChannelList
{
    private readonly Dictionary<string, ReleaseChannel> _byName;

    private ReleaseChannelList(string lifecycle, IReadOnlyList<ReleaseChannel> channels)
    {
        Lifecycle = lifecycle;
        Channels = channels;
        _byName = channels.ToDictionary(c => c.Name, StringComparer.Ordinal);
    }

    /// <summary>The name of the lifecycle an install starts with, and the only one it has today.</summary>
    public const string DefaultLifecycle = "default";

    /// <summary>
    /// A new install's lifecycle: <c>prod</c> of kind production, <c>test</c> of kind test and <c>dev</c> of kind development, both of which may read
    /// <c>prod</c>.
    /// </summary>
    public static ReleaseChannelList Default { get; } = new(DefaultLifecycle,
    [
        new ReleaseChannel(ReleaseChannelNames.Production, ChannelKinds.Production, []),
        new ReleaseChannel(ReleaseChannelNames.Test, ChannelKinds.Test, [ReleaseChannelNames.Production]),
        new ReleaseChannel(ReleaseChannelNames.Dev, ChannelKinds.Development, [ReleaseChannelNames.Production]),
    ]);

    /// <summary>
    /// The list of <paramref name="channels"/> (name, kind, may_read as written, null or empty when left out), in their order. Throws
    /// <see cref="ReleaseChannelListException"/>, naming <paramref name="source"/> and the channel, when they break a rule of the list.
    /// </summary>
    public static ReleaseChannelList Create(IEnumerable<(string Name, string Kind, IReadOnlyList<string>? MayRead)> channels, string source = "The channels list", string lifecycle = DefaultLifecycle)
    {
        ArgumentNullException.ThrowIfNull(channels);
        var written = channels.ToList();
        if (written.Count == 0) throw new ReleaseChannelListException($"{source} names no channel: it needs at least one, of kind `{ChannelKinds.Production}`.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, kind, _) in written)
        {
            if (ReleaseChannelNames.ChannelNameProblem(name) is { } bad) throw new ReleaseChannelListException($"{source}: {bad}");
            if (!seen.Add(name)) throw new ReleaseChannelListException($"{source} names the channel '{name}' twice.");
            if (!ChannelKinds.IsKind(kind))
                throw new ReleaseChannelListException($"{source}: the channel '{name}' has the kind '{kind}'; a channel's kind is one of {string.Join(", ", ChannelKinds.All)}.");
        }
        if (!written.Any(c => c.Kind == ChannelKinds.Production))
            throw new ReleaseChannelListException($"{source} has no channel of kind `{ChannelKinds.Production}`: give the channel that serves your users `kind: {ChannelKinds.Production}`.");
        var list = new List<ReleaseChannel>();
        foreach (var (name, kind, mayRead) in written)
        {
            var reads = new List<string>();
            foreach (var other in mayRead ?? [])
            {
                if (other == name) throw new ReleaseChannelListException($"{source}: the channel '{name}' names itself in `may_read`; a channel always reads its own data, so remove it.");
                if (!seen.Contains(other))
                    throw new ReleaseChannelListException($"{source}: the channel '{name}' may read '{other}', which is not on the list. Name channels of the list: {string.Join(", ", written.Select(c => c.Name))}.");
                if (reads.Contains(other)) throw new ReleaseChannelListException($"{source}: the channel '{name}' names '{other}' twice in `may_read`.");
                reads.Add(other);
            }
            list.Add(new ReleaseChannel(name, kind, reads));
        }
        return new ReleaseChannelList(lifecycle, list);
    }

    /// <summary>The name of the lifecycle these channels belong to (<see cref="DefaultLifecycle"/> while an install has one).</summary>
    public string Lifecycle { get; }

    /// <summary>Every channel of the list, in its order.</summary>
    public IReadOnlyList<ReleaseChannel> Channels { get; }

    /// <summary>The names of the channels, in the list's order.</summary>
    public IReadOnlyList<string> Names => [.. Channels.Select(c => c.Name)];

    /// <summary>The channels of kind production, in the list's order.</summary>
    public IReadOnlyList<string> ProductionChannels => [.. Channels.Where(c => c.Production).Select(c => c.Name)];

    /// <summary>The channel of that name; null when the list has none.</summary>
    public ReleaseChannel? Find(string? name) => name is not null && _byName.TryGetValue(name, out var channel) ? channel : null;

    /// <summary>Whether the list has a channel of that name.</summary>
    public bool Contains(string? name) => Find(name) is not null;

    /// <summary>The kind of <paramref name="channel"/>; null for null and for a channel not on the list.</summary>
    public string? KindOf(string? channel) => Find(channel)?.Kind;

    /// <summary>Whether <paramref name="channel"/> is a channel of kind production; null, and a channel not on the list, are not.</summary>
    public bool IsProduction(string? channel) => Find(channel)?.Production == true;

    /// <summary>
    /// The production channel whose bindings the read slots of <paramref name="channel"/> fall back to when the channel binds none: the first channel of
    /// kind production its <c>may_read</c> names. Null for a production channel, which reads from its own bindings only, for a channel whose
    /// <c>may_read</c> names no production channel, and for a channel not on the list. This fallback lasts until deployments fill every connection slot
    /// themselves.
    /// Design: docs/channel-bindings.md#a-read-slot-reads-production-when-its-channel-leaves-it-unbound
    /// </summary>
    public string? ReadsFrom(string? channel) =>
        Find(channel) is { Production: false } found ? found.MayRead.FirstOrDefault(IsProduction) : null;

    /// <summary>
    /// The channel a publish or a read that names no channel goes to: <see cref="ReleaseChannelNames.Production"/>. Throws
    /// <see cref="ReleaseChannelListException"/>, naming the list's channels, when the install has no channel of that name.
    /// </summary>
    public string ChannelWhenNoneNamed() =>
        Contains(ReleaseChannelNames.Production) ? ReleaseChannelNames.Production
        : throw new ReleaseChannelListException($"Name a channel: this install has no channel '{ReleaseChannelNames.Production}', which a call that names none goes to. Its channels are {string.Join(", ", Names)}.");

    /// <summary>The channel a call that names none goes to (<see cref="ChannelWhenNoneNamed"/>), or null when the install has no channel of that name.</summary>
    public string? ChannelWhenNoneNamedOrNull() => Contains(ReleaseChannelNames.Production) ? ReleaseChannelNames.Production : null;

    /// <summary>The refusal of <paramref name="channel"/> when it is not on the list, naming <paramref name="where"/> and the list's channels; null when it is on the list.</summary>
    public string? NotOnList(string channel, string where) =>
        Contains(channel) ? null : $"{where}: the channel '{channel}' is not on the install's channels list ({string.Join(", ", Names)}). Add it on the console's Channels settings, or name one of these.";

    /// <summary>
    /// Where <paramref name="channel"/> goes when the screens list channels: the production channels first, then the other channels, each in the list's order, then a channel
    /// the list does not name (compare those by name after this). The same order on every screen, so a person finds production at the top.
    /// </summary>
    public int ListOrder(string? channel) => Find(channel) is { } found
        ? (found.Production ? 0 : Channels.Count) + IndexOf(found)
        : 2 * Channels.Count;

    private int IndexOf(ReleaseChannel channel)
    {
        for (var i = 0; i < Channels.Count; i++) if (ReferenceEquals(Channels[i], channel)) return i;
        return Channels.Count;
    }

    /// <summary>A short line for a log: each channel with its kind and the channels it may read.</summary>
    public override string ToString() => string.Join(", ", Channels.Select(c => c.MayRead.Count == 0 ? $"{c.Name} ({c.Kind})" : $"{c.Name} ({c.Kind}, may read {string.Join(" ", c.MayRead)})"));
}
