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

/// <summary>A token an outside agent signs in with, as listed: never the secret. <see cref="Name"/> is its MCP client's name.</summary>
public sealed record AgentTokenRow(string Id, string Person, string Name, DateTimeOffset CreatedAt, DateTimeOffset? ExpiresAt, DateTimeOffset? RevokedAt, DateTimeOffset? LastUsedAt)
{
    /// <summary>The id of the MCP client the token was issued for; null for a token that belongs to no client.</summary>
    public string? Client { get; init; }

    public bool IsActiveAt(DateTimeOffset now) => RevokedAt is null && (ExpiresAt is null || ExpiresAt > now);
}

/// <summary>
/// An MCP client: what an outside agent connects through, registered by a person (its <see cref="Owner"/>) whose tokens sign in as that person. It is registered through an external model connection
/// (<see cref="Connection"/>, the connection's name), whose agent data rules hold for its calls; its <see cref="Name"/> is only its owner's label, unique among that person's clients.
/// </summary>
public sealed record McpClientRow(string Id, string Owner, string Name, string? Description, DateTimeOffset CreatedAt, string Connection);

/// <summary>Who a client's token signs in as: the person, the MCP client (its id, name and external model connection) and the token's id.</summary>
public sealed record McpClientSignIn(string Person, string ClientId, string ClientName, string TokenId, string Connection);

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

    /// <summary>Where a conversation came from.</summary>
    public static IReadOnlyList<string> Origins { get; } = ["console", "mcp", "serving"];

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

    // ---- MCP clients and their tokens ----

    /// <summary>The prefix of a token, so a leaked one is recognised for what it is.</summary>
    public const string TokenPrefix = "ddka_";

    /// <summary>The longest a token lasts.</summary>
    public static readonly TimeSpan TokenCeiling = TimeSpan.FromDays(365);

    /// <summary>The longest name of an MCP client (and of a token, which carries its client's name).</summary>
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
    /// Removes an MCP client and revokes every token issued for it, at once: the next call with one of its tokens is refused. <paramref name="owner"/> limits the removal to that person's client; null removes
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
            using (var revoke = database.Command(Module, connection, transaction, "UPDATE {table:agent_token} SET revoked_at = $at WHERE client = $id AND revoked_at IS NULL;"))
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

    /// <summary>
    /// Issues a token for an MCP client: it signs in as the client's owner, through that client. The secret (<c>ddka_&lt;id&gt;_&lt;secret&gt;</c>) is in the result and nowhere else, shown once; it lasts
    /// <paramref name="lifetime"/> (90 days when not given, at most <see cref="TokenCeiling"/>).
    /// </summary>
    /// <exception cref="ArgumentException">There is no such client, or the lifetime is out of range.</exception>
    public (AgentTokenRow Row, string Secret) IssueToken(string clientId, TimeSpan? lifetime = null)
    {
        var client = Client(clientId) ?? throw new ArgumentException($"There is no MCP client with the id '{clientId}'.", nameof(clientId));
        return Issue(client, lifetime);
    }

    private (AgentTokenRow Row, string Secret) Issue(McpClientRow client, TimeSpan? lifetime)
    {
        var life = Lifetime(lifetime);
        var now = database.Time.GetUtcNow();
        var id = NewId();
        var secret = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        var row = new AgentTokenRow(id, client.Owner, client.Name, now, now + life, null, null) { Client = client.Id };
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var insert = database.Command(Module, connection, "INSERT INTO {table:agent_token} (id, person, name, secret_hash, created_at, expires_at, client) VALUES ($id, $person, $name, $hash, $at, $expires, $client);");
            insert.Bind(database, "id", id).Bind(database, "person", client.Owner).Bind(database, "name", row.Name).Bind(database, "hash", HashOf(secret)).Bind(database, "at", now)
                .Bind(database, "expires", row.ExpiresAt, System.Data.DbType.DateTimeOffset).Bind(database, "client", client.Id);
            insert.ExecuteNonQuery();
        });
        return (row, $"{TokenPrefix}{id}_{secret}");
    }

    private static TimeSpan Lifetime(TimeSpan? lifetime)
    {
        var life = lifetime ?? TimeSpan.FromDays(90);
        if (life <= TimeSpan.Zero || life > TokenCeiling) throw new ArgumentException($"A token lasts 1 to {TokenCeiling.TotalDays:0} days.", nameof(lifetime));
        return life;
    }

    /// <summary>
    /// Makes a token for a person, named <paramref name="name"/>: a token of the person's MCP client of that name, which is registered first through <paramref name="connectionName"/> when the person has none.
    /// The secret is in the result and nowhere else, shown once. The Agents page's "Connect an outside agent" makes the token for <c>ui mcp --report-to</c> this way.
    /// </summary>
    /// <exception cref="ArgumentException">The name is not a client's name, the lifetime is out of range, or the person has no client of that name and no connection is given.</exception>
    public (AgentTokenRow Row, string Secret) CreateToken(string person, string name, string? connectionName, TimeSpan? lifetime = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(person);
        var clean = ClientName(name);
        var life = Lifetime(lifetime);
        var client = ClientNamed(person, clean);
        if (client is null)
        {
            if (string.IsNullOrWhiteSpace(connectionName)) throw new ArgumentException($"You have no MCP client named '{clean}': name the external model connection to register it through.", nameof(connectionName));
            client = RegisterClient(person, clean, connectionName) ?? ClientNamed(person, clean) ?? throw new InvalidOperationException($"The MCP client '{clean}' of {person} could not be registered or read.");
        }
        return Issue(client, life);
    }

    private static string ClientName(string? name)
    {
        var clean = name?.Trim() ?? "";
        if (clean.Length == 0 || clean.Length > ClientNameLength || clean.Any(char.IsControl))
            throw new ArgumentException($"A token needs a name of up to {ClientNameLength} characters, to tell it apart from the person's others; it is the name of its MCP client.", nameof(name));
        return clean;
    }

    private static string NewId() => Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();

    private static string HashOf(string secret) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(secret))).ToLowerInvariant();

    /// <summary>A person's tokens, newest first, revoked and expired ones included so they can be told apart.</summary>
    public IReadOnlyList<AgentTokenRow> Tokens(string person) =>
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var command = database.Command(Module, connection, "SELECT id, person, name, created_at, expires_at, revoked_at, last_used_at, client FROM {table:agent_token} WHERE person = $person ORDER BY created_at DESC, id;");
            command.Bind(database, "person", person);
            using var reader = command.ExecuteReader();
            var rows = new List<AgentTokenRow>();
            while (reader.Read())
                rows.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.Time(3), reader.NullableTime(4), reader.NullableTime(5), reader.NullableTime(6)) { Client = reader.IsDBNull(7) ? null : reader.GetString(7) });
            return rows;
        });

    /// <summary>Revokes one of the person's own tokens; false when they have no such token that is not already revoked.</summary>
    public bool RevokeToken(string id, string person)
    {
        var now = database.Time.GetUtcNow();
        return database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var update = database.Command(Module, connection, "UPDATE {table:agent_token} SET revoked_at = $at WHERE id = $id AND person = $person AND revoked_at IS NULL;");
            update.Bind(database, "at", now).Bind(database, "id", id).Bind(database, "person", person);
            return update.ExecuteNonQuery() == 1;
        });
    }

    /// <summary>The person a token belongs to when it is well formed, its secret is right, it is neither revoked nor expired and its client, when it has one, is still registered through an external model connection (it records when it was used); otherwise null, whatever the reason.</summary>
    public string? VerifyToken(string token) => Check(token)?.Person;

    /// <summary>
    /// Who a token signs in as and through which MCP client, when it is well formed, its secret is right, it is neither revoked nor expired and its client is still registered (it records when it was used);
    /// otherwise null, whatever the reason. A token that belongs to no client is null here.
    /// </summary>
    public McpClientSignIn? VerifyClientToken(string token) =>
        Check(token) is { ClientId: { } clientId, ClientName: { } clientName, Connection: { } connectionName } found ? new McpClientSignIn(found.Person, clientId, clientName, found.TokenId, connectionName) : null;

    private (string TokenId, string Person, string? ClientId, string? ClientName, string? Connection)? Check(string token)
    {
        if (!token.StartsWith(TokenPrefix, StringComparison.Ordinal)) return null;
        var rest = token[TokenPrefix.Length..];
        var split = rest.IndexOf('_');
        if (split <= 0 || split == rest.Length - 1) return null;
        var (id, secret) = (rest[..split], rest[(split + 1)..]);
        var now = database.Time.GetUtcNow();
        var row = database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var command = database.Command(Module, connection,
                "SELECT t.person, t.secret_hash, t.expires_at, t.revoked_at, t.client, c.name, c.connection_name FROM {table:agent_token} t LEFT JOIN {table:mcp_client} c ON c.id = t.client AND c.owner = t.person WHERE t.id = $id;");
            command.Bind(database, "id", id);
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? (reader.GetString(0), reader.GetString(1), reader.NullableTime(2), reader.NullableTime(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6))
                : ((string, string, DateTimeOffset?, DateTimeOffset?, string?, string?, string?)?)null;
        });
        if (row is not var (person, hash, expires, revoked, client, clientName, connectionName)) return null;
        if (!System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(System.Text.Encoding.ASCII.GetBytes(HashOf(secret)), System.Text.Encoding.ASCII.GetBytes(hash))) return null;
        if (revoked is not null || expires is { } at && at <= now) return null;
        // a token whose client is gone is refused even when its own row was not revoked, and so is one whose client was registered before clients had an external model connection: such a client is
        // kept as it is and its calls are answered as an unknown token's
        if (client is not null && (clientName is null || connectionName is null)) return null;
        database.Retry(() =>
        {
            using var connection = database.OpenConnection();
            using var update = database.Command(Module, connection, "UPDATE {table:agent_token} SET last_used_at = $at WHERE id = $id;");
            update.Bind(database, "at", now).Bind(database, "id", id);
            update.ExecuteNonQuery();
        });
        return (id, person, client, clientName, connectionName);
    }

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
