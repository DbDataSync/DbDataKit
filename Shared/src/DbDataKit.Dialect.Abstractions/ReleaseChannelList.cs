namespace DbDataKit.Dialect;

/// <summary>One channel of an install's channels list.</summary>
/// <param name="Name">The channel's name (<see cref="ReleaseChannelNames.ChannelNameRuleText"/>).</param>
/// <param name="Production">Whether the channel is production: its bindings use production's connections, and every rule that treats production
/// differently applies to it.</param>
/// <param name="ReadsFrom">For a channel that is not production, the production channel its read slots fall back to when it has no binding of its own;
/// null for a production channel.</param>
public sealed record ReleaseChannel(string Name, bool Production, string? ReadsFrom);

/// <summary>A channels list that cannot be used; the message names the channel and what to change.</summary>
public sealed class ReleaseChannelListException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The channels an install has (its <c>channels.yaml</c>, format <c>channels/1</c>): each channel's name, whether it is production, and for every other
/// channel the production channel it reads from. More than one channel may be production. This is the one place the suite decides whether a channel is
/// production and where a channel's reads come from; the screens are given the same list by the console.
/// <para>
/// The rules of a list: at least one channel is production; a production channel names no <c>reads_from</c>; a channel that is not production names
/// the production channel it reads from, and may leave it out only when the list has a single production channel, which it then reads from.
/// </para>
/// Design: docs/publishing.md#the-channels-list
/// </summary>
public sealed class ReleaseChannelList
{
    private readonly Dictionary<string, ReleaseChannel> _byName;

    private ReleaseChannelList(IReadOnlyList<ReleaseChannel> channels)
    {
        Channels = channels;
        _byName = channels.ToDictionary(c => c.Name, StringComparer.Ordinal);
    }

    /// <summary>The list of an install whose console holds no <c>channels.yaml</c>: <c>prod</c> is production, and <c>test</c> and <c>dev</c> read from it.</summary>
    public static ReleaseChannelList Default { get; } = new(
    [
        new ReleaseChannel(ReleaseChannelNames.Production, true, null),
        new ReleaseChannel(ReleaseChannelNames.Test, false, ReleaseChannelNames.Production),
        new ReleaseChannel(ReleaseChannelNames.Dev, false, ReleaseChannelNames.Production),
    ]);

    /// <summary>
    /// The list of <paramref name="channels"/> (name, production, reads_from as written, null when left out), in their order. Throws
    /// <see cref="ReleaseChannelListException"/>, naming <paramref name="source"/> and the channel, when they break a rule of the list.
    /// </summary>
    public static ReleaseChannelList Create(IEnumerable<(string Name, bool Production, string? ReadsFrom)> channels, string source = "The channels list")
    {
        ArgumentNullException.ThrowIfNull(channels);
        var written = channels.ToList();
        if (written.Count == 0) throw new ReleaseChannelListException($"{source} names no channel: it needs at least one, marked `production: true`.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, _, _) in written)
        {
            if (ReleaseChannelNames.ChannelNameProblem(name) is { } bad) throw new ReleaseChannelListException($"{source}: {bad}");
            if (!seen.Add(name)) throw new ReleaseChannelListException($"{source} names the channel '{name}' twice.");
        }
        var production = written.Where(c => c.Production).Select(c => c.Name).ToList();
        if (production.Count == 0)
            throw new ReleaseChannelListException($"{source} marks no channel as production: mark the channel that serves your users with `production: true`.");
        var list = new List<ReleaseChannel>();
        foreach (var (name, isProduction, readsFrom) in written)
        {
            if (isProduction)
            {
                if (readsFrom is not null)
                    throw new ReleaseChannelListException($"{source}: the channel '{name}' is production and names `reads_from: {readsFrom}`; a production channel reads from its own bindings, so remove `reads_from`.");
                list.Add(new ReleaseChannel(name, true, null));
                continue;
            }
            string from;
            if (readsFrom is null)
            {
                if (production.Count > 1)
                    throw new ReleaseChannelListException($"{source}: the channel '{name}' does not name the production channel it reads from, and the list has {production.Count} ({string.Join(", ", production)}). Add `reads_from:` with one of them.");
                from = production[0];
            }
            else if (!seen.Contains(readsFrom))
                throw new ReleaseChannelListException($"{source}: the channel '{name}' reads from '{readsFrom}', which is not on the list. Name one of the production channels: {string.Join(", ", production)}.");
            else if (!production.Contains(readsFrom))
                throw new ReleaseChannelListException($"{source}: the channel '{name}' reads from '{readsFrom}', which is not production. Name one of the production channels: {string.Join(", ", production)}.");
            else from = readsFrom;
            list.Add(new ReleaseChannel(name, false, from));
        }
        return new ReleaseChannelList(list);
    }

    /// <summary>Every channel of the list, in its order.</summary>
    public IReadOnlyList<ReleaseChannel> Channels { get; }

    /// <summary>The names of the channels, in the list's order.</summary>
    public IReadOnlyList<string> Names => [.. Channels.Select(c => c.Name)];

    /// <summary>The production channels, in the list's order.</summary>
    public IReadOnlyList<string> ProductionChannels => [.. Channels.Where(c => c.Production).Select(c => c.Name)];

    /// <summary>The channel of that name; null when the list has none.</summary>
    public ReleaseChannel? Find(string? name) => name is not null && _byName.TryGetValue(name, out var channel) ? channel : null;

    /// <summary>Whether the list has a channel of that name.</summary>
    public bool Contains(string? name) => Find(name) is not null;

    /// <summary>Whether <paramref name="channel"/> is one of the list's production channels; null, and a channel not on the list, are not.</summary>
    public bool IsProduction(string? channel) => Find(channel)?.Production == true;

    /// <summary>
    /// The production channel whose bindings the read slots of <paramref name="channel"/> fall back to: its <c>reads_from</c>. Null for a production
    /// channel, which reads from its own bindings only, and for a channel not on the list, which falls back to nothing.
    /// </summary>
    public string? ReadsFrom(string? channel) => Find(channel)?.ReadsFrom;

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

    /// <summary>A short line for a log: each channel, production marked, and what each other channel reads from.</summary>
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

    public override string ToString() => string.Join(", ", Channels.Select(c => c.Production ? $"{c.Name} (production)" : $"{c.Name} (reads from {c.ReadsFrom})"));
}
