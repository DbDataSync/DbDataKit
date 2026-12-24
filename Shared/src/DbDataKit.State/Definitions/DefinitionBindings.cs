using System.Runtime.CompilerServices;

namespace DbDataKit.State;

/// <summary>Who allowed something on a binding, when, and why.</summary>
public sealed record BindingGrant(string By, DateTimeOffset At, string? Note);

/// <summary>
/// What one definition binds in one channel: each slot's connection, how many times it was changed (<see cref="Revision"/>, the token a caller passes to
/// say what it saw), and what an administrator allowed for it: a slot that uses production's connection although the channel is not production
/// (<see cref="ProductionConfirmed"/>, by slot), and the versions of a package that run outside the sandbox in this channel (<see cref="RunWithoutSandbox"/>, by version).
/// Design: docs/channel-bindings.md#the-file-bindingsyaml-of-a-servers-configuration-folder
/// </summary>
public sealed record ChannelBindings(
    string Kind,
    string Name,
    string Channel,
    IReadOnlyDictionary<string, string> Slots,
    int Revision,
    string BoundBy,
    DateTimeOffset BoundAt,
    IReadOnlyDictionary<string, BindingGrant> ProductionConfirmed,
    IReadOnlyDictionary<string, BindingGrant> RunWithoutSandbox)
{
    /// <summary>A channel with nothing bound yet.</summary>
    public static ChannelBindings Empty(string kind, string name, string channel) =>
        new(kind, name, channel, new Dictionary<string, string>(StringComparer.Ordinal), 0, "", DateTimeOffset.MinValue,
            new Dictionary<string, BindingGrant>(StringComparer.Ordinal), new Dictionary<string, BindingGrant>(StringComparer.Ordinal));

    /// <summary>True when the entry holds nothing: no slot and no grant, so the store drops it.</summary>
    public bool IsEmpty => Slots.Count == 0 && ProductionConfirmed.Count == 0 && RunWithoutSandbox.Count == 0;

    /// <summary>The bindings of the slots, one row each.</summary>
    public IEnumerable<DefinitionBinding> Rows() =>
        Slots.OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => new DefinitionBinding(Channel, Kind, Name, s.Key, s.Value, Revision, BoundBy, BoundAt));
}

/// <summary>Who changes a binding, and the words the change is recorded with (a commit message where the bindings are a file).</summary>
/// <param name="ActorId">The person's or client's id, which a binding names as <see cref="ChannelBindings.BoundBy"/>.</param>
/// <param name="Display">The name the change is recorded under; the id when null.</param>
/// <param name="Local">True for a person at the server's own command line.</param>
/// <param name="Via">The id of the server the change came through (the console), or null.</param>
public sealed record BindingChange(string ActorId, string Message, string? Display = null, bool Local = false, string? Via = null);

/// <summary>
/// Where a server keeps the bindings of its definitions: each server's file in its configuration folder in the central repository (a Runner's or a Gateway's
/// <c>bindings.yaml</c>), which the server enforces from its own copy.
/// Design: docs/channel-bindings.md#the-file-bindingsyaml-of-a-servers-configuration-folder
/// </summary>
public interface IDefinitionBindings
{
    /// <summary>Every channel's bindings of every definition. Throws <see cref="InvalidDataException"/> naming the file and line when the store does not read.</summary>
    IReadOnlyList<ChannelBindings> Read();

    /// <summary>
    /// Replaces the bindings of <paramref name="kind"/> <paramref name="name"/> in <paramref name="channel"/> with what <paramref name="change"/> returns for the current ones
    /// (an empty entry when there are none), in one step: no other change runs between the read and the write. Returning the same entry writes nothing; an entry that holds nothing
    /// removes it. The answer is the entry as stored.
    /// </summary>
    ChannelBindings Change(string kind, string name, string channel, Func<ChannelBindings, ChannelBindings> change, BindingChange why);
}

/// <summary>
/// Bindings kept in memory, for a publisher that has no configuration of its own (a test, or a command line on one store): they last as long as the process.
/// A server passes its own file (<c>DefinitionBindingsFile</c>) instead.
/// </summary>
public sealed class MemoryDefinitionBindings : IDefinitionBindings
{
    private readonly Lock _lock = new();
    private readonly Dictionary<(string Kind, string Name, string Channel), ChannelBindings> _entries = [];
    public IReadOnlyList<ChannelBindings> Read()
    {
        lock (_lock) return [.. _entries.Values.OrderBy(e => e.Kind, StringComparer.Ordinal).ThenBy(e => e.Name, StringComparer.Ordinal).ThenBy(e => e.Channel, StringComparer.Ordinal)];
    }

    public ChannelBindings Change(string kind, string name, string channel, Func<ChannelBindings, ChannelBindings> change, BindingChange why)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(why);
        lock (_lock)
        {
            var key = (kind, name, channel);
            var current = _entries.GetValueOrDefault(key) ?? ChannelBindings.Empty(kind, name, channel);
            var next = change(current);
            if (ReferenceEquals(next, current)) return current;
            if (next.IsEmpty) _entries.Remove(key);
            else _entries[key] = next;
            return next;
        }
    }
}

/// <summary>
/// The binding store of each state a process opened: what every <see cref="DefinitionPublisher"/> over that state reads and writes, so the parts of one server
/// (its API, its scheduler, its command line) see the same bindings without each being handed the store. A server names its file once at start (<see cref="Use"/>);
/// a state nobody named keeps its bindings in memory.
/// </summary>
public static class DefinitionBindingStores
{
    private static readonly ConditionalWeakTable<StateDatabase, IDefinitionBindings> Stores = [];

    /// <summary>Makes <paramref name="store"/> the bindings of every publisher over <paramref name="database"/> from now on.</summary>
    public static void Use(StateDatabase database, IDefinitionBindings store)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(store);
        Stores.AddOrUpdate(database, store);
    }

    /// <summary>The store named for <paramref name="database"/>, or one in memory made for it the first time it is asked.</summary>
    public static IDefinitionBindings Of(StateDatabase database) => Stores.GetValue(database, _ => new MemoryDefinitionBindings());
}
