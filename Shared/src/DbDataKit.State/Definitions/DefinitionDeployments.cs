using System.Data.Common;
using DbDataKit.Dialect;

namespace DbDataKit.State;

/// <summary>A channel a group has held something under: its stable id, its lifecycle and its name, which is only its label.</summary>
public sealed record DefinitionChannel(string Id, string Lifecycle, string Name);

/// <summary>
/// A deployment a group serves: its name, its lifecycle and channel (by the channel's id, with the channel's name now), and whether it is the implicit deployment of
/// the channel, the one the channel's own publishes go to.
/// </summary>
public sealed record DefinitionDeployment(string Name, string Lifecycle, string ChannelId, string Channel, bool Implicit);

/// <summary>A channel cannot be renamed: the new name is held by another channel of the group, or the name is not a channel name.</summary>
public sealed class ChannelRenameRefusedException(string message) : Exception(message);

/// <summary>
/// The channels and deployments of a group on the <c>definitions</c> module. Every table of the module that says where a version is served names a deployment; a deployment names its
/// lifecycle and its channel by the channel's stable id, and the channel's name is a label of that id. Renaming a channel changes the label only, so everything served, staged,
/// held, reported and logged under it stays with it.
/// <para>
/// A publish, switch or read that names a channel (the routes of today) goes to that channel's <b>implicit deployment</b>, one per channel, made the first time something is written
/// under the channel. A named deployment is registered with <see cref="Register"/> and served through <see cref="DefinitionPublisher.Deployment"/>.
/// </para>
/// Design: docs/publishing.md#deployments-and-the-channel-id
/// </summary>
public sealed class DefinitionDeployments(StateDatabase database)
{
    private const string Module = DefinitionsModule.Name;

    /// <summary>The place of an event that belongs to no deployment (an approval of a version).</summary>
    public const string NoDeployment = "-";

    /// <summary>
    /// The first characters of an implicit deployment's key, followed by the channel's id. A named deployment and a storage key never start with them, and no deployment's key is
    /// the prefix alone, so a read that names a channel the group never held anything under can look under it and find nothing.
    /// </summary>
    public const string ImplicitPrefix = "channel:";

    /// <summary>Every channel the group has held something under, by lifecycle and name.</summary>
    public IReadOnlyList<DefinitionChannel> Channels() =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var command = database.Command(Module, connection, "SELECT id, lifecycle, name FROM {table:definition_channel} ORDER BY lifecycle, name;");
            using var reader = command.ExecuteReader();
            var found = new List<DefinitionChannel>();
            while (reader.Read()) found.Add(new DefinitionChannel(reader.GetString(0), reader.GetString(1), reader.GetString(2)));
            return (IReadOnlyList<DefinitionChannel>)found;
        });

    /// <summary>Every deployment of the group, implicit ones included, by name.</summary>
    public IReadOnlyList<DefinitionDeployment> List() =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            return (IReadOnlyList<DefinitionDeployment>)[.. ReadAll(database, connection, null).Values.OrderBy(d => d.Name, StringComparer.Ordinal)];
        });

    /// <summary>The named deployment <paramref name="deployment"/>; null when the group has none of that name.</summary>
    public DefinitionDeployment? Find(string deployment) =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            return ReadAll(database, connection, null).TryGetValue(deployment, out var found) && !found.Implicit ? found : null;
        });

    /// <summary>
    /// Registers the named deployment <paramref name="deployment"/> in <paramref name="channel"/> of <paramref name="lifecycle"/>. Registering it again in the same channel changes
    /// nothing; registering it in another channel moves it there, with what it serves.
    /// </summary>
    public DefinitionDeployment Register(string deployment, string channel, string by, string lifecycle = ReleaseChannelList.DefaultLifecycle)
    {
        CheckName(deployment, nameof(deployment));
        if (ReleaseChannelNames.ChannelNameProblem(channel) is { } bad) throw new ArgumentException(bad, nameof(channel));
        ArgumentException.ThrowIfNullOrWhiteSpace(by);
        var now = database.Time.GetUtcNow();
        return database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var transaction = connection.BeginTransaction();
            var channelId = EnsureChannel(database, connection, transaction, lifecycle, channel, now);
            using (var upsert = database.Command(Module, connection, transaction, database.Dialect.Upsert("{table:definition_deployment}", "deployment, lifecycle, channel_id, is_implicit, created_at, created_by",
                "$deployment, $lifecycle, $channel_id, 0, $now, $by", "deployment", "lifecycle = EXCLUDED.lifecycle, channel_id = EXCLUDED.channel_id")))
            {
                upsert.Bind(database, "deployment", deployment).Bind(database, "lifecycle", lifecycle).Bind(database, "channel_id", channelId).Bind(database, "now", now).Bind(database, "by", by);
                upsert.ExecuteNonQuery();
            }
            transaction.Commit();
            return new DefinitionDeployment(deployment, lifecycle, channelId, channel, false);
        });
    }

    /// <summary>
    /// Renames the channel <paramref name="from"/> of <paramref name="lifecycle"/> to <paramref name="to"/>: the channel keeps its id, so every deployment in it, and what each serves,
    /// staged, holds, reported and logged, stays with it under the new name. False when the group holds nothing under <paramref name="from"/> (nothing to rename here). Refused when
    /// the group already holds something under <paramref name="to"/>, naming it: two channels cannot share a name.
    /// </summary>
    public bool RenameChannel(string from, string to, string by, string lifecycle = ReleaseChannelList.DefaultLifecycle)
    {
        if (ReleaseChannelNames.ChannelNameProblem(to) is { } bad) throw new ChannelRenameRefusedException(bad);
        ArgumentException.ThrowIfNullOrWhiteSpace(by);
        if (from == to) return false;
        var now = database.Time.GetUtcNow();
        return database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var transaction = connection.BeginTransaction();
            if (FindChannel(database, connection, transaction, lifecycle, from) is null) return false;
            if (FindChannel(database, connection, transaction, lifecycle, to) is not null)
                throw new ChannelRenameRefusedException($"The channel '{from}' cannot be renamed '{to}': this group already holds definitions under a channel '{to}' of the lifecycle '{lifecycle}'. Move or remove what is held under '{to}' first.");
            using var update = database.Command(Module, connection, transaction, "UPDATE {table:definition_channel} SET name = $to, renamed_at = $now, renamed_by = $by WHERE lifecycle = $lifecycle AND name = $from;");
            update.Bind(database, "to", to).Bind(database, "now", now).Bind(database, "by", by).Bind(database, "lifecycle", lifecycle).Bind(database, "from", from);
            update.ExecuteNonQuery();
            transaction.Commit();
            return true;
        });
    }

    /// <summary>
    /// The key the implicit deployment of <paramref name="channel"/> is kept under (<c>channel:&lt;channel id&gt;</c>), made with the channel's id when the group has none yet.
    /// What another module keeps by deployment (a Runner's runs, progress and triggers) uses this key, so a rename of the channel keeps it.
    /// </summary>
    public string ImplicitKeyOf(string channel, string lifecycle = ReleaseChannelList.DefaultLifecycle)
    {
        if (ReleaseChannelNames.ChannelNameProblem(channel) is { } bad) throw new ArgumentException(bad, nameof(channel));
        var now = database.Time.GetUtcNow();
        return database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var transaction = connection.BeginTransaction();
            var key = EnsureImplicit(database, connection, transaction, channel, now, lifecycle);
            transaction.Commit();
            return key;
        });
    }

    /// <summary>The key of the implicit deployment of <paramref name="channel"/>; null when the group has never held anything under the channel (nothing is made).</summary>
    public string? FindImplicitKeyOf(string channel, string lifecycle = ReleaseChannelList.DefaultLifecycle) =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            return FindImplicit(database, connection, null, channel, lifecycle);
        });

    /// <summary>The deployment <paramref name="key"/> names, implicit or named, with its channel's name now; null when the group has no deployment under that key.</summary>
    public DefinitionDeployment? OfKey(string key) =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            return ReadAll(database, connection, null).GetValueOrDefault(key);
        });

    /// <summary>Refuses a name a deployment cannot have in the store: one that is not a channel-shaped key (it would collide with a storage key or an implicit deployment).</summary>
    internal static void CheckName(string deployment, string parameter)
    {
        if (deployment == NoDeployment || !ReleaseChannelNames.IsChannelName(deployment))
            throw new ArgumentException($"'{deployment}' is not a deployment name: use {ReleaseChannelNames.ChannelNameRuleText}.", parameter);
    }

    /// <summary>The id of the channel <paramref name="name"/> of <paramref name="lifecycle"/>; null when the group has never held anything under it.</summary>
    internal static string? FindChannel(StateDatabase database, DbConnection connection, DbTransaction? transaction, string lifecycle, string name)
    {
        using var command = database.Command(Module, connection, transaction, "SELECT id FROM {table:definition_channel} WHERE lifecycle = $lifecycle AND name = $name;");
        command.Bind(database, "lifecycle", lifecycle).Bind(database, "name", name);
        return command.ExecuteScalar() is string id ? id : null;
    }

    /// <summary>The id of the channel <paramref name="name"/> of <paramref name="lifecycle"/>, given one the first time the group holds something under it.</summary>
    internal static string EnsureChannel(StateDatabase database, DbConnection connection, DbTransaction? transaction, string lifecycle, string name, DateTimeOffset now)
    {
        if (FindChannel(database, connection, transaction, lifecycle, name) is { } id) return id;
        using (var insert = database.Command(Module, connection, transaction, database.Dialect.InsertOrIgnore("{table:definition_channel}", "id, lifecycle, name, created_at", "$id, $lifecycle, $name, $now", "lifecycle, name")))
        {
            insert.Bind(database, "id", database.NewId().ToString("N")).Bind(database, "lifecycle", lifecycle).Bind(database, "name", name).Bind(database, "now", now);
            insert.ExecuteNonQuery();
        }
        // another instance may have given the channel its id between the look and the insert: its id is the one
        return FindChannel(database, connection, transaction, lifecycle, name) ?? throw new InvalidOperationException($"The channel '{name}' of the lifecycle '{lifecycle}' was not stored.");
    }

    /// <summary>The key of the implicit deployment of the channel whose id is <paramref name="channelId"/>.</summary>
    internal static string ImplicitKey(string channelId) => ImplicitPrefix + channelId;

    /// <summary>The key of the implicit deployment of <paramref name="channel"/>, made (with the channel's id) when the group has none yet.</summary>
    internal static string EnsureImplicit(StateDatabase database, DbConnection connection, DbTransaction? transaction, string channel, DateTimeOffset now, string lifecycle = ReleaseChannelList.DefaultLifecycle)
    {
        var key = ImplicitKey(EnsureChannel(database, connection, transaction, lifecycle, channel, now));
        using var insert = database.Command(Module, connection, transaction, database.Dialect.InsertOrIgnore("{table:definition_deployment}", "deployment, lifecycle, channel_id, is_implicit, created_at, created_by",
            "$deployment, $lifecycle, $channel_id, 1, $now, $by", "deployment"));
        insert.Bind(database, "deployment", key).Bind(database, "lifecycle", lifecycle).Bind(database, "channel_id", key[ImplicitPrefix.Length..]).Bind(database, "now", now).Bind(database, "by", NoDeployment);
        insert.ExecuteNonQuery();
        return key;
    }

    /// <summary>The key of the implicit deployment of <paramref name="channel"/>; null when the group has never held anything under the channel.</summary>
    internal static string? FindImplicit(StateDatabase database, DbConnection connection, DbTransaction? transaction, string channel, string lifecycle = ReleaseChannelList.DefaultLifecycle) =>
        FindChannel(database, connection, transaction, lifecycle, channel) is { } id ? ImplicitKey(id) : null;

    /// <summary>Every deployment of the group by its key (a named deployment's key is its name), with its channel's name now.</summary>
    internal static Dictionary<string, DefinitionDeployment> ReadAll(StateDatabase database, DbConnection connection, DbTransaction? transaction)
    {
        using var command = database.Command(Module, connection, transaction,
            "SELECT d.deployment, d.lifecycle, d.channel_id, c.name, d.is_implicit FROM {table:definition_deployment} d JOIN {table:definition_channel} c ON c.id = d.channel_id;");
        using var reader = command.ExecuteReader();
        var found = new Dictionary<string, DefinitionDeployment>(StringComparer.Ordinal);
        while (reader.Read())
            found[reader.GetString(0)] = new DefinitionDeployment(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.Int32(4) != 0);
        return found;
    }
}
