namespace DbDataKit.State;

/// <summary>A change-log entry of one definition, newest first when read with <see cref="DefinitionPublisher.EventsOf"/>.</summary>
public sealed record DefinitionEventRow(long Id, string Action, string Channel, int Version, string ActorId, DateTimeOffset At, string? Note)
{
    /// <summary>The named deployment the event happened in; null for a channel's own, and for an event of no deployment (an approval, whose channel reads <c>-</c>).</summary>
    public string? Deployment { get; init; }
}

public sealed partial class DefinitionPublisher
{
    /// <summary>The names of every definition of a kind that has a version (what the publish API lists).</summary>
    public IReadOnlyList<string> Names(string kind) =>
        _database.Retry(() =>
        {
            using var connection = _database.OpenConnection();
            using var command = _database.Command(Module, connection, "SELECT DISTINCT name FROM {table:definition_version} WHERE kind = $kind ORDER BY name;");
            command.Bind(_database, "kind", kind);
            using var reader = command.ExecuteReader();
            var found = new List<string>();
            while (reader.Read()) found.Add(reader.GetString(0));
            return (IReadOnlyList<string>)found;
        });

    /// <summary>What every channel has of one definition (active, previous, staged), by channel; a named deployment's is not a channel's and is left out.</summary>
    public IReadOnlyList<DefinitionHead> HeadsOf(string kind, string name) =>
        _database.Retry(() =>
        {
            using var connection = _database.OpenConnection();
            var channelOf = ChannelLabels(_database, connection, null);
            using var command = _database.Command(Module, connection, "SELECT deployment, version, previous_version, staged_version FROM {table:deployment_serving} WHERE kind = $kind AND name = $name;");
            command.Bind(_database, "kind", kind).Bind(_database, "name", name);
            using var reader = command.ExecuteReader();
            var found = new List<DefinitionHead>();
            while (reader.Read())
                if (channelOf(reader.GetString(0)) is { } channel)
                    found.Add(ToHead(kind, name, new Place(reader.GetString(0), channel, null), new Pointer(reader.Int32(1), reader.NullableInt32(2), reader.NullableInt32(3), null, null)));
            return (IReadOnlyList<DefinitionHead>)[.. found.OrderBy(h => h.Channel, StringComparer.Ordinal)];
        });

    /// <summary>What every channel has of every definition (active, previous, staged), by kind, name and channel: what the list of what is held under each channel reads.</summary>
    public IReadOnlyList<DefinitionHead> AllHeads() =>
        _database.Retry(() =>
        {
            using var connection = _database.OpenConnection();
            var channelOf = ChannelLabels(_database, connection, null);
            using var command = _database.Command(Module, connection, "SELECT kind, name, deployment, version, previous_version, staged_version FROM {table:deployment_serving};");
            using var reader = command.ExecuteReader();
            var found = new List<DefinitionHead>();
            while (reader.Read())
                if (channelOf(reader.GetString(2)) is { } channel)
                    found.Add(ToHead(reader.GetString(0), reader.GetString(1), new Place(reader.GetString(2), channel, null), new Pointer(reader.Int32(3), reader.NullableInt32(4), reader.NullableInt32(5), null, null)));
            return (IReadOnlyList<DefinitionHead>)[.. found.OrderBy(h => h.Kind, StringComparer.Ordinal).ThenBy(h => h.Name, StringComparer.Ordinal).ThenBy(h => h.Channel, StringComparer.Ordinal)];
        });

    /// <summary>The newest events of one definition (publish, stage, activate, switch, rollback, retire, bind), newest first, at most <paramref name="limit"/>.</summary>
    public IReadOnlyList<DefinitionEventRow> EventsOf(string kind, string name, int limit = 50) =>
        _database.Retry(() =>
        {
            using var connection = _database.OpenConnection();
            var labels = Labels(_database, connection, null);
            using var command = _database.Command(Module, connection, "SELECT id, action, deployment, version, actor_id, happened_at, note FROM {table:deployment_event} WHERE kind = $kind AND name = $name ORDER BY id DESC;");
            command.Bind(_database, "kind", kind).Bind(_database, "name", name);
            using var reader = command.ExecuteReader();
            var found = new List<DefinitionEventRow>();
            while (found.Count < limit && reader.Read())
            {
                // the channel is read through its id, so an event keeps its channel across a rename
                var (channel, deployment) = labels(reader.GetString(2));
                found.Add(new DefinitionEventRow(reader.Int64(0), reader.GetString(1), channel, reader.Int32(3), reader.GetString(4), reader.Time(5), reader.IsDBNull(6) ? null : reader.GetString(6)) { Deployment = deployment });
            }
            return (IReadOnlyList<DefinitionEventRow>)found;
        });
}
