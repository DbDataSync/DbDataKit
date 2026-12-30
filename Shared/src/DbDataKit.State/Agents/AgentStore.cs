using System.Data.Common;
using System.Globalization;

namespace DbDataKit.State;

/// <summary>A conversation as the screens list it.</summary>
public sealed record ConversationRow(string Id, string Agent, string AgentVersion, string Person, string PersonName, string Origin, string? Channel, string? Workspace, string? Title, string Status, string? StopReason, DateTimeOffset StartedAt, DateTimeOffset UpdatedAt);

/// <summary>One thing said in a conversation; <see cref="Content"/> is what was kept (history: it is gone after the retention period, the audit rows are not).</summary>
public sealed record TurnTextRow(string ConversationId, int Seq, string Role, string Content, DateTimeOffset CreatedAt);

/// <summary>A model turn, as the audit keeps it: no text, the record of what the turn was given.</summary>
public sealed record TurnRecordRow(Guid Id, string ConversationId, int Turn, string Person, string Agent, string AgentVersion, string? Model, long InputTokens, long OutputTokens, decimal Cost, string? ContextPrint, string? ContextRecord, DateTimeOffset RecordedAt);

/// <summary>Something that happened in a run (audit).</summary>
public sealed record AgentAuditRow(Guid Id, string? ConversationId, int? Turn, string Kind, string Person, string Agent, string AgentVersion, string Origin, string? Tool, string? Arguments, string? Detail, DateTimeOffset OccurredAt);

/// <summary>A step that waits for a person, or was answered (audit).</summary>
public sealed record ApprovalRow(Guid Id, string? ConversationId, string Person, string Agent, string AgentVersion, string Origin, string Tool, string Preview, string? Arguments, string Traits, string Status,
    DateTimeOffset RequestedAt, DateTimeOffset? AnsweredAt, string? AnsweredBy, string? Note);

/// <summary>
/// A token the identity home made for an MCP client, as the console keeps it: the home's id of the token, never its secret (the home holds only a hash of it), when it was made, when it ends, when the
/// console revoked it and when it last signed in to the console. Who the token signs in as is the home's answer at each use.
/// </summary>
public sealed record McpClientTokenRow(string Id, string Client, DateTimeOffset CreatedAt, DateTimeOffset? ExpiresAt, DateTimeOffset? RevokedAt, DateTimeOffset? LastUsedAt = null)
{
    public bool IsActiveAt(DateTimeOffset now) => RevokedAt is null && (ExpiresAt is null || ExpiresAt > now);
}

/// <summary>
/// An MCP client: what an outside agent connects through, registered by a person (its <see cref="Owner"/>) whose tokens sign in as that person. It is registered through an external model connection
/// (<see cref="Connection"/>, the connection's name), whose agent data rules hold for its calls; its <see cref="Name"/> is only its owner's label, unique among that person's clients.
/// </summary>
public sealed record McpClientRow(string Id, string Owner, string Name, string? Description, DateTimeOffset CreatedAt, string Connection);

/// <summary>A memory (plan 27a AG19): <see cref="Kind"/> is <c>person</c> or <c>work</c>.</summary>
public sealed record MemoryRow(string Id, string Kind, string Person, string? WorkRef, string? Agent, string Content, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>What a person, an agent or the install used: the sum of the recorded turns.</summary>
public sealed record AgentUsageRow(string Key, int Turns, long InputTokens, long OutputTokens, decimal Cost);

/// <summary>
/// Writes and reads the <c>agents</c> module (<see cref="AgentsModule"/>). The store knows rows, not the runtime: the host maps the runtime's events onto <see cref="RecordAudit"/> and the model's usage onto <see cref="RecordTurn"/>. An approval is
/// answered by <see cref="Answer"/> only while it is pending, and only once: a second answer changes nothing and says so.
/// </summary>
public sealed class AgentStore(StateDatabase database)
{
    private const string Module = AgentsModule.Name;

    /// <summary>The origin of a conversation an agent had in a Runner task: its turns are the model calls of one model handle of a run, with no person in it.</summary>
    public const string RunnerOrigin = "runner";

    /// <summary>Where a conversation came from.</summary>
    public static IReadOnlyList<string> Origins { get; } = ["console", "mcp", "serving", RunnerOrigin];

    // ---- conversations ----

    /// <summary>Opens a conversation; false when there is one of that id (nothing changes).</summary>
    public bool Start(string id, string agent, string agentVersion, string person, string personName, string origin = "console", string? channel = null, string? workspace = null, string? title = null)
    {
        foreach (var (name, value) in new[] { ("id", id), ("agent", agent), ("agentVersion", agentVersion), ("person", person), ("personName", personName) }) ArgumentException.ThrowIfNullOrWhiteSpace(value, name);
        if (!Origins.Contains(origin)) throw new ArgumentException($"'{origin}' is not an origin of a conversation ({string.Join(", ", Origins)}).", nameof(origin));
        var now = database.Time.GetUtcNow();
        return database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var insert = database.Command(Module, connection, database.Dialect.InsertOrIgnore("{table:conversation}",
                "id, agent, agent_version, person, person_name, origin, channel, workspace, title, status, stop_reason, started_at, updated_at",
                "$id, $agent, $version, $person, $person_name, $origin, $channel, $workspace, $title, $status, NULL, $at, $at", "id"));
            insert.Bind(database, "id", id).Bind(database, "agent", agent).Bind(database, "version", agentVersion).Bind(database, "person", person).Bind(database, "person_name", personName).Bind(database, "origin", origin)
                .Bind(database, "channel", channel, System.Data.DbType.String).Bind(database, "workspace", workspace, System.Data.DbType.String).Bind(database, "title", title, System.Data.DbType.String)
                .Bind(database, "status", "open").Bind(database, "at", now);
            return insert.ExecuteNonQuery() == 1;
        });
    }

    /// <summary>Sets how a conversation stands (<c>open</c> again for the next message, or how a run ended) and why.</summary>
    public void SetStatus(string id, string status, string? stopReason = null)
    {
        if (!AgentsModule.ConversationStatuses.Contains(status)) throw new ArgumentException($"'{status}' is not a status of a conversation ({string.Join(", ", AgentsModule.ConversationStatuses)}).", nameof(status));
        var now = database.Time.GetUtcNow();
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var update = database.Command(Module, connection, "UPDATE {table:conversation} SET status = $status, stop_reason = $reason, updated_at = $at WHERE id = $id;");
            update.Bind(database, "status", status).Bind(database, "reason", stopReason, System.Data.DbType.String).Bind(database, "at", now).Bind(database, "id", id);
            update.ExecuteNonQuery();
        });
    }

    private const string ConversationColumns = "id, agent, agent_version, person, person_name, origin, channel, workspace, title, status, stop_reason, started_at, updated_at";

    private static ConversationRow ReadConversation(DbDataReader r) => new(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), Text(r, 6), Text(r, 7), Text(r, 8), r.GetString(9), Text(r, 10), r.Time(11), r.Time(12));

    private static string? Text(DbDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    public ConversationRow? Find(string id) =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var command = database.Command(Module, connection, $"SELECT {ConversationColumns} FROM {{table:conversation}} WHERE id = $id;");
            command.Bind(database, "id", id);
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadConversation(reader) : null;
        });

    /// <summary>The conversations, newest first, optionally of one person or one agent.</summary>
    public IReadOnlyList<ConversationRow> Conversations(string? person = null, string? agent = null, int limit = 100) =>
        database.Retry(() =>
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
            using var connection = database.OpenConnection();
            var where = string.Join(" AND ", new[] { person is null ? null : "person = $person", agent is null ? null : "agent = $agent" }.Where(w => w is not null));
            using var command = database.Command(Module, connection,
                $"SELECT {ConversationColumns} FROM {{table:conversation}} {(where.Length > 0 ? "WHERE " + where : "")} ORDER BY started_at DESC, id {database.Limit("limit")};");
            if (person is not null) command.Bind(database, "person", person);
            if (agent is not null) command.Bind(database, "agent", agent);
            command.Bind(database, "limit", (long)limit);
            using var reader = command.ExecuteReader();
            var rows = new List<ConversationRow>();
            while (reader.Read()) rows.Add(ReadConversation(reader));
            return rows;
        });

    // ---- what was said (history) ----

    /// <summary>Keeps one thing that was said; the sequence number is the next one of the conversation.</summary>
    public int AppendText(string conversationId, string role, string content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(conversationId);
        var now = database.Time.GetUtcNow();
        return database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var transaction = database.BeginTransaction(connection, Module);
            int seq;
            using (var next = database.Command(Module, connection, transaction, "SELECT COALESCE(MAX(seq), 0) FROM {table:turn_text} WHERE conversation_id = $id;"))
            {
                next.Bind(database, "id", conversationId);
                seq = Convert.ToInt32(next.ExecuteScalar(), CultureInfo.InvariantCulture) + 1;
            }
            using (var insert = database.Command(Module, connection, transaction, "INSERT INTO {table:turn_text} (conversation_id, seq, role, content, created_at) VALUES ($id, $seq, $role, $content, $at);"))
            {
                insert.Bind(database, "id", conversationId).Bind(database, "seq", (long)seq).Bind(database, "role", role).Bind(database, "content", content).Bind(database, "at", now);
                insert.ExecuteNonQuery();
            }
            transaction.Commit();
            return seq;
        });
    }

    /// <summary>What is still kept of what was said, in order. After the retention period this is empty while <see cref="Turns"/> and <see cref="Audit"/> are not.</summary>
    public IReadOnlyList<TurnTextRow> Text(string conversationId) =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var command = database.Command(Module, connection, "SELECT conversation_id, seq, role, content, created_at FROM {table:turn_text} WHERE conversation_id = $id ORDER BY seq;");
            command.Bind(database, "id", conversationId);
            using var reader = command.ExecuteReader();
            var rows = new List<TurnTextRow>();
            while (reader.Read()) rows.Add(new TurnTextRow(reader.GetString(0), reader.Int32(1), reader.GetString(2), reader.GetString(3), reader.Time(4)));
            return rows;
        });

    // ---- the record of a model turn ----

    public void RecordTurn(string conversationId, int turn, string person, string agent, string agentVersion, string? model, long inputTokens, long outputTokens, decimal cost, string? contextPrint, string? contextRecord)
    {
        var now = database.Time.GetUtcNow();
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var insert = database.Command(Module, connection,
                "INSERT INTO {table:turn_record} (id, conversation_id, turn, person, agent, agent_version, model, input_tokens, output_tokens, cost, context_print, context_record, recorded_at) VALUES ($id, $c, $turn, $person, $agent, $version, $model, $in, $out, $cost, $print, $record, $at);");
            insert.Bind(database, "id", database.NewId()).Bind(database, "c", conversationId).Bind(database, "turn", (long)turn).Bind(database, "person", person).Bind(database, "agent", agent).Bind(database, "version", agentVersion)
                .Bind(database, "model", model, System.Data.DbType.String).Bind(database, "in", inputTokens).Bind(database, "out", outputTokens).Bind(database, "cost", cost, System.Data.DbType.Decimal)
                .Bind(database, "print", contextPrint, System.Data.DbType.String).Bind(database, "record", contextRecord, System.Data.DbType.String).Bind(database, "at", now);
            insert.ExecuteNonQuery();
        });
    }

    public IReadOnlyList<TurnRecordRow> Turns(string conversationId) => ReadTurns("WHERE conversation_id = $x", conversationId);

    private IReadOnlyList<TurnRecordRow> ReadTurns(string where, string? value) =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var command = database.Command(Module, connection,
                $"SELECT id, conversation_id, turn, person, agent, agent_version, model, input_tokens, output_tokens, cost, context_print, context_record, recorded_at FROM {{table:turn_record}} {where} ORDER BY recorded_at, turn;");
            if (value is not null) command.Bind(database, "x", value);
            using var reader = command.ExecuteReader();
            var rows = new List<TurnRecordRow>();
            while (reader.Read())
                rows.Add(new TurnRecordRow(reader.Uuid(0), reader.GetString(1), reader.Int32(2), reader.GetString(3), reader.GetString(4), reader.GetString(5), Text(reader, 6), reader.Int64(7), reader.Int64(8), reader.Decimal(9), Text(reader, 10), Text(reader, 11), reader.Time(12)));
            return rows;
        });

    /// <summary>What was used, summed from the recorded turns and grouped by <c>person</c>, <c>agent</c> or <c>install</c> (one row).</summary>
    public IReadOnlyList<AgentUsageRow> Usage(string groupBy)
    {
        var turns = ReadTurns("", null);
        Func<TurnRecordRow, string> key = groupBy switch
        {
            "person" => t => t.Person,
            "agent" => t => t.Agent,
            "install" => _ => "install",
            _ => throw new ArgumentException($"Usage is grouped by person, agent or install, not '{groupBy}'.", nameof(groupBy)),
        };
        return [.. turns.GroupBy(key, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => new AgentUsageRow(g.Key, g.Count(), g.Sum(t => t.InputTokens), g.Sum(t => t.OutputTokens), g.Sum(t => t.Cost)))];
    }

    // ---- the audit ----

    public void RecordAudit(string? conversationId, int? turn, string kind, string person, string agent, string agentVersion, string origin, string? tool, string? arguments, string? detail, DateTimeOffset? at = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        var when = at ?? database.Time.GetUtcNow();
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var insert = database.Command(Module, connection,
                "INSERT INTO {table:audit_event} (id, conversation_id, turn, kind, person, agent, agent_version, origin, tool, arguments, detail, occurred_at) VALUES ($id, $c, $turn, $kind, $person, $agent, $version, $origin, $tool, $arguments, $detail, $at);");
            insert.Bind(database, "id", database.NewId()).Bind(database, "c", conversationId, System.Data.DbType.String).Bind(database, "turn", turn is { } t ? (long)t : null, System.Data.DbType.Int64).Bind(database, "kind", kind)
                .Bind(database, "person", person).Bind(database, "agent", agent).Bind(database, "version", agentVersion).Bind(database, "origin", origin).Bind(database, "tool", tool, System.Data.DbType.String)
                .Bind(database, "arguments", arguments, System.Data.DbType.String).Bind(database, "detail", detail, System.Data.DbType.String).Bind(database, "at", when);
            insert.ExecuteNonQuery();
        });
    }

    /// <summary>The audit rows, newest first, filtered by any of person, agent, conversation and kind.</summary>
    public IReadOnlyList<AgentAuditRow> Audit(string? person = null, string? agent = null, string? conversationId = null, string? kind = null, string? origin = null, int limit = 500) =>
        database.Retry(() =>
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
            var filters = new List<(string Sql, string Name, string Value)>();
            if (person is not null) filters.Add(("person = $person", "person", person));
            if (agent is not null) filters.Add(("agent = $agent", "agent", agent));
            if (conversationId is not null) filters.Add(("conversation_id = $conversation", "conversation", conversationId));
            if (kind is not null) filters.Add(("kind = $kind", "kind", kind));
            if (origin is not null) filters.Add(("origin = $origin", "origin", origin));
            using var connection = database.OpenConnection();
            using var command = database.Command(Module, connection,
                $"SELECT id, conversation_id, turn, kind, person, agent, agent_version, origin, tool, arguments, detail, occurred_at FROM {{table:audit_event}} {(filters.Count > 0 ? "WHERE " + string.Join(" AND ", filters.Select(f => f.Sql)) : "")} ORDER BY occurred_at DESC, id {database.Limit("limit")};");
            foreach (var f in filters) command.Bind(database, f.Name, f.Value);
            command.Bind(database, "limit", (long)limit);
            using var reader = command.ExecuteReader();
            var rows = new List<AgentAuditRow>();
            while (reader.Read())
                rows.Add(new AgentAuditRow(reader.Uuid(0), Text(reader, 1), reader.NullableInt32(2), reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetString(6), reader.GetString(7), Text(reader, 8), Text(reader, 9), Text(reader, 10), reader.Time(11)));
            return rows;
        });

    // ---- approvals ----

    /// <summary>A step that waits for a person: written as pending, and the audit says it was asked.</summary>
    public Guid RequestApproval(string? conversationId, string person, string agent, string agentVersion, string origin, string tool, string preview, string? arguments, string traits)
    {
        var id = database.NewId();
        var now = database.Time.GetUtcNow();
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var insert = database.Command(Module, connection,
                "INSERT INTO {table:approval} (id, conversation_id, person, agent, agent_version, origin, tool, preview, arguments, traits, status, requested_at) VALUES ($id, $c, $person, $agent, $version, $origin, $tool, $preview, $arguments, $traits, 'pending', $at);");
            insert.Bind(database, "id", id).Bind(database, "c", conversationId, System.Data.DbType.String).Bind(database, "person", person).Bind(database, "agent", agent).Bind(database, "version", agentVersion).Bind(database, "origin", origin)
                .Bind(database, "tool", tool).Bind(database, "preview", preview).Bind(database, "arguments", arguments, System.Data.DbType.String).Bind(database, "traits", traits).Bind(database, "at", now);
            insert.ExecuteNonQuery();
        });
        return id;
    }

    /// <summary>
    /// Answers a pending approval as <paramref name="answeredBy"/>. False when it is not pending any more (answered, expired or unknown): the first answer stands. Only the person the step is for may answer it, unless <paramref name="anyPerson"/>
    /// (an administrator's act, which the audit then shows as someone else's answer).
    /// </summary>
    public bool Answer(Guid id, bool approved, string answeredBy, string? note = null, bool anyPerson = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(answeredBy);
        var now = database.Time.GetUtcNow();
        return database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var update = database.Command(Module, connection,
                $"UPDATE {{table:approval}} SET status = $status, answered_at = $at, answered_by = $by, note = $note WHERE id = $id AND status = 'pending'{(anyPerson ? "" : " AND person = $by")};");
            update.Bind(database, "status", approved ? "approved" : "denied").Bind(database, "at", now).Bind(database, "by", answeredBy).Bind(database, "note", note, System.Data.DbType.String).Bind(database, "id", id);
            return update.ExecuteNonQuery() == 1;
        });
    }

    /// <summary>Marks one pending approval expired (nobody answered in time); false when it was not pending.</summary>
    public bool Expire(Guid id)
    {
        var now = database.Time.GetUtcNow();
        return database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var update = database.Command(Module, connection, "UPDATE {table:approval} SET status = 'expired', answered_at = $now WHERE id = $id AND status = 'pending';");
            update.Bind(database, "now", now).Bind(database, "id", id);
            return update.ExecuteNonQuery() == 1;
        });
    }

    /// <summary>Makes a pending approval older than <paramref name="olderThan"/> expired (which is a no); returns how many.</summary>
    public int ExpireApprovals(TimeSpan olderThan)
    {
        var now = database.Time.GetUtcNow();
        var cutoff = now - olderThan;
        return database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var update = database.Command(Module, connection, "UPDATE {table:approval} SET status = 'expired', answered_at = $now WHERE status = 'pending' AND requested_at < $cutoff;");
            update.Bind(database, "now", now).Bind(database, "cutoff", cutoff);
            return update.ExecuteNonQuery();
        });
    }

    private const string ApprovalColumns = "id, conversation_id, person, agent, agent_version, origin, tool, preview, arguments, traits, status, requested_at, answered_at, answered_by, note";

    private static ApprovalRow ReadApproval(DbDataReader r) =>
        new(r.Uuid(0), Text(r, 1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6), r.GetString(7), Text(r, 8), r.GetString(9), r.GetString(10), r.Time(11), r.NullableTime(12), Text(r, 13), Text(r, 14));

    public ApprovalRow? Approval(Guid id) =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var command = database.Command(Module, connection, $"SELECT {ApprovalColumns} FROM {{table:approval}} WHERE id = $id;");
            command.Bind(database, "id", id);
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadApproval(reader) : null;
        });

    /// <summary>The approvals, newest first: the ones still pending, or all; of one person, or everyone's.</summary>
    public IReadOnlyList<ApprovalRow> Approvals(bool pendingOnly, string? person = null, int limit = 200) =>
        database.Retry(() =>
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
            var where = string.Join(" AND ", new[] { pendingOnly ? "status = 'pending'" : null, person is null ? null : "person = $person" }.Where(w => w is not null));
            using var connection = database.OpenConnection();
            using var command = database.Command(Module, connection,
                $"SELECT {ApprovalColumns} FROM {{table:approval}} {(where.Length > 0 ? "WHERE " + where : "")} ORDER BY requested_at DESC, id {database.Limit("limit")};");
            if (person is not null) command.Bind(database, "person", person);
            command.Bind(database, "limit", (long)limit);
            using var reader = command.ExecuteReader();
            var rows = new List<ApprovalRow>();
            while (reader.Read()) rows.Add(ReadApproval(reader));
            return rows;
        });

    // ---- MCP clients and the tokens the identity home made for them ----

    /// <summary>The longest name of an MCP client.</summary>
    public const int ClientNameLength = 100;

    /// <summary>
    /// Registers an MCP client for its owner, the person its tokens will sign in as, through the external model connection <paramref name="connectionName"/> (the caller checks that it is one the owner may
    /// use). Null when the owner already has a client of that name (compared without regard to case); another person may have one of the same name, and the two are not related.
    /// </summary>
    /// <exception cref="ArgumentException">The name is empty, longer than <see cref="ClientNameLength"/> or holds a control character, or no connection is named.</exception>
    public McpClientRow? RegisterClient(string owner, string name, string connectionName, string? description = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionName);
        var clean = ClientName(name);
        var now = database.Time.GetUtcNow();
        var row = new McpClientRow(NewId(), owner, clean, string.IsNullOrWhiteSpace(description) ? null : description.Trim(), now, connectionName.Trim());
        var added = database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var insert = database.Command(Module, connection, database.Dialect.InsertOrIgnore("{table:mcp_client}", "id, owner, name, name_key, description, created_at, connection_name",
                "$id, $owner, $name, $key, $description, $at, $connection", "owner, name_key"));
            insert.Bind(database, "id", row.Id).Bind(database, "owner", owner).Bind(database, "name", clean).Bind(database, "key", clean.ToLowerInvariant())
                .Bind(database, "description", row.Description, System.Data.DbType.String).Bind(database, "at", now).Bind(database, "connection", row.Connection);
            return insert.ExecuteNonQuery() == 1;
        });
        return added ? row : null;
    }

    private const string ClientColumns = "id, owner, name, description, created_at, connection_name";

    /// <summary>The MCP clients of one person, or of everyone when <paramref name="owner"/> is null, by name; only those registered through <paramref name="connectionName"/> when it is given.</summary>
    public IReadOnlyList<McpClientRow> Clients(string? owner = null, string? connectionName = null) =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            var where = string.Join(" AND ", new[] { owner is null ? null : "owner = $owner", connectionName is null ? null : "connection_name = $connection" }.Where(w => w is not null));
            using var command = database.Command(Module, connection,
                $"SELECT {ClientColumns} FROM {{table:mcp_client}}{(where.Length == 0 ? "" : " WHERE " + where)} ORDER BY name_key, owner;");
            if (owner is not null) command.Bind(database, "owner", owner);
            if (connectionName is not null) command.Bind(database, "connection", connectionName);
            using var reader = command.ExecuteReader();
            var rows = new List<McpClientRow>();
            while (reader.Read()) rows.Add(ReadClient(reader));
            return rows;
        });

    /// <summary>One MCP client by its id, or null.</summary>
    public McpClientRow? Client(string id) =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var command = database.Command(Module, connection, $"SELECT {ClientColumns} FROM {{table:mcp_client}} WHERE id = $id;");
            command.Bind(database, "id", id);
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadClient(reader) : null;
        });

    /// <summary>One of the owner's MCP clients by its name (compared without regard to case), or null.</summary>
    public McpClientRow? ClientNamed(string owner, string name) =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var command = database.Command(Module, connection, $"SELECT {ClientColumns} FROM {{table:mcp_client}} WHERE owner = $owner AND name_key = $key;");
            command.Bind(database, "owner", owner).Bind(database, "key", name.Trim().ToLowerInvariant());
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadClient(reader) : null;
        });

    private static McpClientRow ReadClient(DbDataReader reader) =>
        new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3), reader.Time(4), reader.IsDBNull(5) ? "" : reader.GetString(5));

    /// <summary>
    /// Removes an MCP client and marks every token made for it revoked, at once: the next call with one of its tokens is refused here (the host revokes them at the identity home too). <paramref name="owner"/> limits the removal to that person's client; null removes
    /// any person's (an administrator). False when there is no such client.
    /// </summary>
    public bool RemoveClient(string id, string? owner)
    {
        var now = database.Time.GetUtcNow();
        return database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var transaction = database.BeginTransaction(connection, Module);
            using (var delete = database.Command(Module, connection, transaction, $"DELETE FROM {{table:mcp_client}} WHERE id = $id{(owner is null ? "" : " AND owner = $owner")};"))
            {
                delete.Bind(database, "id", id);
                if (owner is not null) delete.Bind(database, "owner", owner);
                if (delete.ExecuteNonQuery() != 1) return false;
            }
            using (var revoke = database.Command(Module, connection, transaction, "UPDATE {table:mcp_client_token} SET revoked_at = $at WHERE client = $id AND revoked_at IS NULL;"))
            {
                revoke.Bind(database, "at", now).Bind(database, "id", id);
                revoke.ExecuteNonQuery();
            }
            transaction.Commit();
            return true;
        });
    }

    /// <summary>
    /// Removes every MCP client registered through the external model connection <paramref name="connectionName"/> and revokes their tokens, as <see cref="RemoveClient"/> does for one: what removing the
    /// connection does. Returns the clients removed, so the host can record each.
    /// </summary>
    public IReadOnlyList<McpClientRow> RemoveClientsThrough(string connectionName)
    {
        var removed = new List<McpClientRow>();
        foreach (var client in Clients(connectionName: connectionName))
            if (RemoveClient(client.Id, null)) removed.Add(client);
        return removed;
    }

    /// <summary>Records a token the identity home made for <paramref name="clientId"/>: its id there and when it ends.</summary>
    public McpClientTokenRow RecordClientToken(string clientId, string tokenId, DateTimeOffset? expiresAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenId);
        var row = new McpClientTokenRow(tokenId, clientId, database.Time.GetUtcNow(), expiresAt, null);
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var insert = database.Command(Module, connection, "INSERT INTO {table:mcp_client_token} (id, client, created_at, expires_at) VALUES ($id, $client, $at, $expires);");
            insert.Bind(database, "id", row.Id).Bind(database, "client", clientId).Bind(database, "at", row.CreatedAt).Bind(database, "expires", expiresAt, System.Data.DbType.DateTimeOffset);
            insert.ExecuteNonQuery();
        });
        return row;
    }

    /// <summary>The tokens made for the clients <paramref name="clientIds"/>, newest first, revoked and expired ones included so they can be told apart.</summary>
    public IReadOnlyList<McpClientTokenRow> ClientTokens(IEnumerable<string> clientIds)
    {
        var ids = clientIds.Distinct(StringComparer.Ordinal).ToList();
        if (ids.Count == 0) return [];
        return database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            var names = ids.Select((_, i) => "$c" + i).ToList();
            using var command = database.Command(Module, connection,
                $"SELECT id, client, created_at, expires_at, revoked_at, last_used_at FROM {{table:mcp_client_token}} WHERE client IN ({string.Join(", ", names)}) ORDER BY created_at DESC, id;");
            for (var i = 0; i < ids.Count; i++) command.Bind(database, "c" + i, ids[i]);
            using var reader = command.ExecuteReader();
            var rows = new List<McpClientTokenRow>();
            while (reader.Read()) rows.Add(new(reader.GetString(0), reader.GetString(1), reader.Time(2), reader.NullableTime(3), reader.NullableTime(4), reader.NullableTime(5)));
            return (IReadOnlyList<McpClientTokenRow>)rows;
        });
    }

    /// <summary>
    /// The MCP client a token of the identity home was made for, while the client is registered through an external model connection and the console has not revoked the token; otherwise null (a token
    /// made at the home for something else, one of a client that is gone, one the console revoked).
    /// </summary>
    public McpClientRow? ClientOfToken(string tokenId) =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var command = database.Command(Module, connection,
                $"SELECT {string.Join(", ", ClientColumns.Split(", ").Select(c => "c." + c))} FROM {{table:mcp_client_token}} t JOIN {{table:mcp_client}} c ON c.id = t.client WHERE t.id = $id AND t.revoked_at IS NULL;");
            command.Bind(database, "id", tokenId);
            using var reader = command.ExecuteReader();
            return reader.Read() && ReadClient(reader) is { Connection.Length: > 0 } client ? client : null;
        });

    /// <summary>Records that a token signed in to the console now.</summary>
    public void MarkClientTokenUsed(string tokenId)
    {
        var now = database.Time.GetUtcNow();
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var update = database.Command(Module, connection, "UPDATE {table:mcp_client_token} SET last_used_at = $at WHERE id = $id;");
            update.Bind(database, "at", now).Bind(database, "id", tokenId);
            update.ExecuteNonQuery();
        });
    }

    /// <summary>Marks a token of one of <paramref name="owner"/>'s clients revoked (any person's when null); the token's row, or null when there is no such token not revoked already.</summary>
    public McpClientTokenRow? RevokeClientToken(string tokenId, string? owner)
    {
        var now = database.Time.GetUtcNow();
        return database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var update = database.Command(Module, connection,
                "UPDATE {table:mcp_client_token} SET revoked_at = $at WHERE id = $id AND revoked_at IS NULL" + (owner is null ? "" : " AND client IN (SELECT id FROM {table:mcp_client} WHERE owner = $owner)") + ";");
            update.Bind(database, "at", now).Bind(database, "id", tokenId);
            if (owner is not null) update.Bind(database, "owner", owner);
            if (update.ExecuteNonQuery() != 1) return null;
            using var read = database.Command(Module, connection, "SELECT id, client, created_at, expires_at, revoked_at, last_used_at FROM {table:mcp_client_token} WHERE id = $id;");
            read.Bind(database, "id", tokenId);
            using var reader = read.ExecuteReader();
            return reader.Read() ? new McpClientTokenRow(reader.GetString(0), reader.GetString(1), reader.Time(2), reader.NullableTime(3), reader.NullableTime(4), reader.NullableTime(5)) : null;
        });
    }

    private static string ClientName(string? name)
    {
        var clean = name?.Trim() ?? "";
        if (clean.Length == 0 || clean.Length > ClientNameLength || clean.Any(char.IsControl))
            throw new ArgumentException($"An MCP client needs a name of up to {ClientNameLength} characters, to tell it apart from the person's other clients.", nameof(name));
        return clean;
    }

    private static string NewId() => Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();

    // ---- memories (AG19) ----

    /// <summary>Memories, oldest first; filtered by the person they are about or wrote, and by the work they belong to.</summary>
    public IReadOnlyList<MemoryRow> Memories(string? person = null, string? workRef = null) =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            var where = new List<string>();
            if (person is not null) where.Add("person = $person");
            if (workRef is not null) where.Add("work_ref = $work");
            using var command = database.Command(Module, connection, "SELECT id, kind, person, work_ref, agent, content, created_at, updated_at FROM {table:memory}" + (where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "") + " ORDER BY created_at, id;");
            if (person is not null) command.Bind(database, "person", person);
            if (workRef is not null) command.Bind(database, "work", workRef);
            using var reader = command.ExecuteReader();
            var rows = new List<MemoryRow>();
            while (reader.Read()) rows.Add(ReadMemory(reader));
            return rows;
        });

    public MemoryRow? Memory(string id) =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var command = database.Command(Module, connection, "SELECT id, kind, person, work_ref, agent, content, created_at, updated_at FROM {table:memory} WHERE id = $id;");
            command.Bind(database, "id", id);
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadMemory(reader) : null;
        });

    /// <summary>Writes a memory: a new one, or the text of one that exists.</summary>
    public void SaveMemory(MemoryRow row) =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var update = database.Command(Module, connection, "UPDATE {table:memory} SET content = $content, updated_at = $updated WHERE id = $id;");
            update.Bind(database, "content", row.Content).Bind(database, "updated", row.UpdatedAt).Bind(database, "id", row.Id);
            if (update.ExecuteNonQuery() > 0) return;
            using var insert = database.Command(Module, connection, "INSERT INTO {table:memory} (id, kind, person, work_ref, agent, content, created_at, updated_at) VALUES ($id, $kind, $person, $work, $agent, $content, $created, $updated);");
            insert.Bind(database, "id", row.Id).Bind(database, "kind", row.Kind).Bind(database, "person", row.Person).Bind(database, "work", row.WorkRef, System.Data.DbType.String)
                .Bind(database, "agent", row.Agent, System.Data.DbType.String).Bind(database, "content", row.Content).Bind(database, "created", row.CreatedAt).Bind(database, "updated", row.UpdatedAt);
            insert.ExecuteNonQuery();
        });

    public bool DeleteMemory(string id) =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var delete = database.Command(Module, connection, "DELETE FROM {table:memory} WHERE id = $id;");
            delete.Bind(database, "id", id);
            return delete.ExecuteNonQuery() == 1;
        });

    private static MemoryRow ReadMemory(DbDataReader reader) =>
        new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetString(5), reader.Time(6), reader.Time(7));
}
