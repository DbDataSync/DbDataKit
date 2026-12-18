using DbDataKit.Testing.State;
using DbDataKit.State.Snapshots;

namespace DbDataKit.State.Tests;

/// <summary>
/// Plan 27a AG06: the <c>agents</c> module on every state engine (SQLite always; SQL Server and PostgreSQL when <c>DBDATAKIT_TEST_SQLSERVER</c> and <c>DBDATAKIT_TEST_POSTGRES</c> name them): its conventions, layout and retention (what was said goes after
/// 30 days while the audit rows stay), every row naming the person, the agent and its version, and an approval that is answered once, by the person it is for.
/// </summary>
public sealed class AgentStoreTests : IDisposable
{
    private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-11-11T09:00:00Z");

    private readonly TestStateDatabases _engines = new();

    public void Dispose() => _engines.Dispose();

    public static TheoryData<string> Engines => [.. TestEngines.AllIds];

    private (AgentStore Store, StateDatabase Database, StateTestClock Clock) Open(string engine)
    {
        var clock = new StateTestClock(Start);
        var database = _engines.Create(engine).Open([AgentsModule.Module], StateScope.Install, time: clock);
        return (new AgentStore(database), database, clock);
    }

    private static long Count(StateDatabase database, string table)
    {
        using var connection = database.OpenConnection();
        using var count = database.Command(AgentsModule.Name, connection, $"SELECT COUNT(*) FROM {{table:{table}}};");
        return Convert.ToInt64(count.ExecuteScalar());
    }

    private static void Conversation(AgentStore store, string id = "c1") => Assert.True(store.Start(id, "build-helper", "v3", "ada", "Ada Lovelace", title: "Add a measure"));

    [Fact]
    public void The_module_follows_the_conventions()
    {
        Assert.Empty(StateConventions.Violations(AgentsModule.Module));
        Assert.Empty(StateConventions.Violations(AgentsModule.GroupModule));
    }

    [Fact]
    public void Only_what_was_said_has_a_retention_rule_and_the_audit_has_none()
    {
        var rule = Assert.Single(AgentsModule.Module.Retention);
        Assert.Equal(("turn_text", "created_at", 30d), (rule.Table, rule.TimeColumn, rule.DefaultDays));
        Assert.Equal(["approval", "audit_event", "conversation", "evaluation_case", "evaluation_minimum", "evaluation_run", "mcp_client", "mcp_client_token", "memory", "turn_record", "turn_text"], StateTableDefinitions.Read(AgentsModule.Module).Select(t => t.Name).Order());
        Assert.All(StateTableDefinitions.Read(AgentsModule.Module), t => Assert.NotEmpty(t.PrimaryKey));
        Assert.Equal(StateScopeKind.Install, AgentsModule.Module.Scope);
        Assert.Equal(StateScopeKind.Group, AgentsModule.GroupModule.Scope);
    }

    [Theory, MemberData(nameof(Engines))]
    public void The_layout_has_every_table_in_the_namespace_of_the_module(string engine)
    {
        var (_, database, _) = Open(engine);
        Assert.Equal("agents", database.Layout!.Namespace(AgentsModule.Name).Module.Name);
        Assert.Equal(7, Assert.Single(database.RegisteredModules(), m => m.Module == "agents").Version);
        foreach (var table in new[] { "conversation", "turn_text", "turn_record", "audit_event", "approval", "memory", "evaluation_run", "evaluation_case", "evaluation_minimum", "mcp_client", "mcp_client_token" }) Assert.Equal(0, Count(database, table));
    }

    [Theory, MemberData(nameof(Engines))]
    public void A_conversation_is_listed_for_its_person_and_agent_and_keeps_the_version_it_started_with(string engine)
    {
        var (store, _, clock) = Open(engine);
        Conversation(store);
        Assert.False(store.Start("c1", "other", "v9", "bob", "Bob"), "the same id twice changes nothing");
        clock.Advance(TimeSpan.FromMinutes(5));
        store.Start("c2", "build-helper", "v3", "bob", "Bob", origin: "mcp");
        store.SetStatus("c1", "limit-reached", "This conversation reached its limit of 5 tool calls.");

        var mine = Assert.Single(store.Conversations(person: "ada"));
        Assert.Equal(("build-helper", "v3", "limit-reached", "Add a measure"), (mine.Agent, mine.AgentVersion, mine.Status, mine.Title));
        Assert.Equal("This conversation reached its limit of 5 tool calls.", mine.StopReason);
        Assert.Equal(["c2", "c1"], store.Conversations(agent: "build-helper").Select(c => c.Id));
        Assert.Equal("mcp", store.Find("c2")!.Origin);
        Assert.Null(store.Find("nope"));
        Assert.Throws<ArgumentException>(() => store.SetStatus("c1", "weird"));
        Assert.Throws<ArgumentException>(() => store.Start("c3", "a", "v", "p", "P", origin: "carrier-pigeon"));
    }

    [Theory, MemberData(nameof(Engines))]
    public void Text_is_numbered_in_order_and_a_turn_record_keeps_tokens_cost_and_what_the_turn_was_given(string engine)
    {
        var (store, _, _) = Open(engine);
        Conversation(store);
        Assert.Equal(1, store.AppendText("c1", "user", "add a revenue measure"));
        Assert.Equal(2, store.AppendText("c1", "assistant", "done"));
        store.RecordTurn("c1", 1, "ada", "build-helper", "v3", "gpt-x", 1200, 300, 0.0123m, "abcd1234", "platform/platform-rules@platform-rules/1, agent/instructions@a1");

        Assert.Equal(["user", "assistant"], store.Text("c1").Select(t => t.Role));
        var turn = Assert.Single(store.Turns("c1"));
        Assert.Equal((1200L, 300L, 0.0123m, "gpt-x"), (turn.InputTokens, turn.OutputTokens, turn.Cost, turn.Model));
        Assert.Equal("platform/platform-rules@platform-rules/1, agent/instructions@a1", turn.ContextRecord);
        Assert.Equal(("ada", "build-helper", "v3"), (turn.Person, turn.Agent, turn.AgentVersion));
    }

    [Theory, MemberData(nameof(Engines))]
    public void Usage_is_summed_per_person_agent_and_install(string engine)
    {
        var (store, _, _) = Open(engine);
        Conversation(store);
        store.RecordTurn("c1", 1, "ada", "build-helper", "v3", "m", 100, 10, 0.5m, null, null);
        store.RecordTurn("c1", 2, "ada", "build-helper", "v3", "m", 200, 20, 0.25m, null, null);
        store.RecordTurn("c9", 1, "bob", "sales-helper", "v1", "m", 50, 5, 1m, null, null);

        var byPerson = store.Usage("person").ToDictionary(u => u.Key);
        Assert.Equal((2, 300L, 30L, 0.75m), (byPerson["ada"].Turns, byPerson["ada"].InputTokens, byPerson["ada"].OutputTokens, byPerson["ada"].Cost));
        Assert.Equal(1m, byPerson["bob"].Cost);
        Assert.Equal(2, store.Usage("agent").Count);
        var install = Assert.Single(store.Usage("install"));
        Assert.Equal((3, 1.75m), (install.Turns, install.Cost));
        Assert.Throws<ArgumentException>(() => store.Usage("colour"));
    }

    [Theory, MemberData(nameof(Engines))]
    public void Audit_rows_name_the_person_the_agent_and_its_version_and_filter(string engine)
    {
        var (store, _, clock) = Open(engine);
        store.RecordAudit("c1", 1, "tool-called", "ada", "build-helper", "v3", "console", "build_project_compile", "{\"args\":[\"x\"]}", null);
        clock.Advance(TimeSpan.FromSeconds(1));
        store.RecordAudit(null, null, "approval-asked", "bob", "claude-code 2.1", "2.1", "mcp", "build_model_add", "{}", "command model add  [writes-definitions]");

        var all = store.Audit();
        Assert.Equal(["approval-asked", "tool-called"], all.Select(a => a.Kind));
        Assert.All(all, a => { Assert.NotEmpty(a.Person); Assert.NotEmpty(a.Agent); Assert.NotEmpty(a.AgentVersion); });
        Assert.Equal("bob", Assert.Single(store.Audit(origin: "mcp")).Person);
        Assert.Equal("ada", Assert.Single(store.Audit(conversationId: "c1")).Person);
        Assert.Single(store.Audit(agent: "build-helper", kind: "tool-called"));
        Assert.Empty(store.Audit(person: "nobody"));
        Assert.Equal(1, store.Audit(conversationId: "c1")[0].Turn);
        Assert.Null(store.Audit(person: "bob")[0].Turn);
    }

    [Theory, MemberData(nameof(Engines))]
    public void An_approval_is_answered_once_and_only_by_the_person_it_is_for(string engine)
    {
        var (store, _, clock) = Open(engine);
        var id = store.RequestApproval("c1", "ada", "build-helper", "v3", "console", "build_model_add", "command model add orders  [writes-definitions]", "{\"args\":[\"orders\"]}", "writes-definitions");
        Assert.Equal("pending", store.Approval(id)!.Status);
        Assert.Single(store.Approvals(pendingOnly: true, person: "ada"));
        Assert.Empty(store.Approvals(pendingOnly: true, person: "bob"));

        Assert.False(store.Answer(id, true, "bob"), "someone else's step is not bob's to approve");
        clock.Advance(TimeSpan.FromSeconds(30));
        Assert.True(store.Answer(id, true, "ada", "looks right"));
        Assert.False(store.Answer(id, false, "ada"), "the first answer stands");
        var row = store.Approval(id)!;
        Assert.Equal(("approved", "ada", "looks right"), (row.Status, row.AnsweredBy, row.Note));
        Assert.Equal(Start.AddSeconds(30), row.AnsweredAt);
        Assert.Empty(store.Approvals(pendingOnly: true));
        Assert.Single(store.Approvals(pendingOnly: false));
    }

    [Theory, MemberData(nameof(Engines))]
    public void An_administrator_may_answer_for_another_person_and_the_row_shows_who_did(string engine)
    {
        var (store, _, _) = Open(engine);
        var id = store.RequestApproval(null, "ada", "claude-code", "2.1", "mcp", "t", "p", null, "writes-data");
        Assert.True(store.Answer(id, false, "root", "not now", anyPerson: true));
        var row = store.Approval(id)!;
        Assert.Equal(("denied", "root"), (row.Status, row.AnsweredBy));
        Assert.Equal("ada", row.Person);
    }

    [Theory, MemberData(nameof(Engines))]
    public void A_step_nobody_answered_expires_and_an_expired_step_cannot_be_approved_later(string engine)
    {
        var (store, _, clock) = Open(engine);
        var old = store.RequestApproval(null, "ada", "a", "v", "mcp", "t", "p", null, "writes-data");
        clock.Advance(TimeSpan.FromHours(2));
        var fresh = store.RequestApproval(null, "ada", "a", "v", "mcp", "t", "p", null, "writes-data");

        Assert.Equal(1, store.ExpireApprovals(TimeSpan.FromHours(1)));
        Assert.Equal("expired", store.Approval(old)!.Status);
        Assert.False(store.Answer(old, true, "ada"));
        Assert.Equal("pending", store.Approval(fresh)!.Status);
    }

    [Theory, MemberData(nameof(Engines))]
    public void A_text_older_than_thirty_days_goes_while_the_audit_rows_the_turn_records_and_the_conversation_stay(string engine)
    {
        var (store, database, clock) = Open(engine);
        Conversation(store);
        store.AppendText("c1", "user", "secret plans");
        store.RecordTurn("c1", 1, "ada", "build-helper", "v3", "m", 10, 1, 0.01m, "p", "agent/x@1");
        store.RecordAudit("c1", 1, "tool-called", "ada", "build-helper", "v3", "console", "build_x", "{}", null);
        var approval = store.RequestApproval("c1", "ada", "build-helper", "v3", "console", "build_x", "p", null, "writes-data");
        clock.Advance(TimeSpan.FromDays(31));

        var removed = new RetentionJob(database).Run();

        Assert.Equal(1, removed.Removed["agents.turn_text"]);
        Assert.Empty(store.Text("c1"));
        Assert.Single(store.Turns("c1"));
        Assert.Single(store.Audit(conversationId: "c1"));
        Assert.NotNull(store.Approval(approval));
        Assert.NotNull(store.Find("c1"));
        Assert.Equal(0, Count(database, "turn_text"));
    }

    [Theory, MemberData(nameof(Engines))]
    public void A_database_written_by_a_newer_agents_module_is_refused_naming_the_module_and_both_versions(string engine)
    {
        var location = _engines.Create(engine);
        var newer = new StateModule("agents", StateScopeKind.Install, [.. AgentsModule.Module.Migrations, "ALTER TABLE {table:approval} {{addcolumn}} unit {{key}} NULL;"], retention: AgentsModule.Module.Retention);
        location.Open([newer], StateScope.Install, appliedBy: "newer-agents 3.0");

        var ex = Assert.Throws<InvalidOperationException>(() => location.Open([AgentsModule.Module], StateScope.Install));

        Assert.Contains("'agents", ex.Message);
        Assert.Contains("version 8", ex.Message);
        Assert.Contains("version 7", ex.Message);
        Assert.Contains("newer-agents 3.0", ex.Message);
    }

    [Theory, MemberData(nameof(Engines))]
    public void A_token_the_home_made_for_a_client_names_the_client_until_it_is_revoked(string engine)
    {
        var (store, _, _) = Open(engine);
        var desktop = store.RegisterClient("ada", "Claude Desktop", "outside-agents")!;

        var row = store.RecordClientToken(desktop.Id, "tok1", Start.AddDays(30));
        Assert.Equal(new McpClientTokenRow("tok1", desktop.Id, Start, Start.AddDays(30), null), row);
        Assert.Equal(desktop.Id, store.ClientOfToken("tok1")!.Id);
        Assert.Null(store.ClientOfToken("made-at-the-home-for-something-else"));
        store.MarkClientTokenUsed("tok1");
        Assert.Equal(Start, Assert.Single(store.ClientTokens([desktop.Id])).LastUsedAt);
        Assert.True(row.IsActiveAt(Start));
        Assert.False(row.IsActiveAt(Start.AddDays(31)));

        Assert.Null(store.RevokeClientToken("tok1", "grace"));                     // another person's token is not theirs to revoke
        var revoked = store.RevokeClientToken("tok1", "ada");
        Assert.NotNull(revoked?.RevokedAt);
        Assert.Null(store.RevokeClientToken("tok1", "ada"));                       // revoked already
        Assert.Null(store.ClientOfToken("tok1"));                                  // the console refuses it at once, whatever the home says

        store.RecordClientToken(desktop.Id, "tok2", null);
        Assert.NotNull(store.RevokeClientToken("tok2", null));                     // an administrator revokes any person's
        Assert.Equal(["tok1", "tok2"], store.ClientTokens([desktop.Id]).Select(t => t.Id).Order());
        Assert.Empty(store.ClientTokens([]));
        Assert.Throws<ArgumentException>(() => store.RecordClientToken(desktop.Id, " ", null));
        // only the id is kept: the token itself never reaches the console's state
        Assert.Equal(["id", "client", "created_at", "expires_at", "revoked_at", "last_used_at"], Assert.Single(StateTableDefinitions.Read(AgentsModule.Module), t => t.Name == "mcp_client_token").Columns.Select(c => c.Name));
    }

    [Theory, MemberData(nameof(Engines))]
    public void An_mcp_client_is_registered_by_its_owner_with_the_connection_it_goes_through(string engine)
    {
        var (store, _, _) = Open(engine);

        var desktop = store.RegisterClient("ada", " Claude Desktop ", "outside-agents", "on my laptop");
        Assert.NotNull(desktop);
        Assert.Equal(("ada", "Claude Desktop", "on my laptop", "outside-agents"), (desktop.Owner, desktop.Name, desktop.Description, desktop.Connection));
        Assert.Null(store.RegisterClient("ada", "claude desktop", "outside-agents-no-data"));  // one client of a name per person, whatever its case and connection
        Assert.NotNull(store.RegisterClient("grace", "Claude Desktop", "outside-agents-no-data"));  // another person's client may share the name
        Assert.Equal("outside-agents", store.Client(desktop.Id)!.Connection);
        Assert.Equal(["grace"], store.Clients(connectionName: "outside-agents-no-data").Select(c => c.Owner));
        Assert.Equal(["Claude Desktop"], store.Clients("ada").Select(c => c.Name));
        Assert.Equal(2, store.Clients().Count);
        Assert.Equal(desktop.Id, store.ClientNamed("ada", "CLAUDE DESKTOP")!.Id);
        Assert.Throws<ArgumentException>(() => store.RegisterClient("ada", " ", "outside-agents"));
        Assert.Throws<ArgumentException>(() => store.RegisterClient("ada", new string('x', 101), "outside-agents"));
        Assert.Throws<ArgumentException>(() => store.RegisterClient("ada", "tab\there", "outside-agents"));
        Assert.Throws<ArgumentException>(() => store.RegisterClient("ada", "no connection", " "));
    }

    [Theory, MemberData(nameof(Engines))]
    public void Removing_an_mcp_client_revokes_its_tokens_and_only_its_owner_or_an_administrator_removes_it(string engine)
    {
        var (store, _, _) = Open(engine);
        var client = store.RegisterClient("ada", "cursor", "outside-agents")!;
        store.RecordClientToken(client.Id, "first", null);
        store.RecordClientToken(client.Id, "second", null);
        var other = store.RegisterClient("ada", "claude-code", "outside-agents")!;
        store.RecordClientToken(other.Id, "other", null);

        Assert.False(store.RemoveClient(client.Id, "grace"));                     // not grace's
        Assert.NotNull(store.ClientOfToken("first"));
        Assert.True(store.RemoveClient(client.Id, "ada"));
        Assert.Null(store.ClientOfToken("first"));
        Assert.Null(store.ClientOfToken("second"));
        Assert.All(store.ClientTokens([client.Id]), t => Assert.NotNull(t.RevokedAt));
        Assert.Null(store.Client(client.Id));
        Assert.False(store.RemoveClient(client.Id, null));
        Assert.NotNull(store.ClientOfToken("other"));                              // the person's other client is untouched
        Assert.True(store.RemoveClient(other.Id, null));                           // an administrator removes any person's
        Assert.Null(store.ClientOfToken("other"));
        Assert.NotNull(store.RegisterClient("ada", "cursor", "outside-agents"));    // the name is free again
    }

    [Theory, MemberData(nameof(Engines))]
    public void Removing_the_clients_of_an_external_connection_revokes_their_tokens_and_leaves_the_others(string engine)
    {
        var (store, _, _) = Open(engine);
        var tess = store.RegisterClient("tess", "claude-desktop", "outside-agents")!;
        var ada = store.RegisterClient("ada", "cursor", "outside-agents")!;
        var kept = store.RegisterClient("ada", "claude-code", "outside-agents-no-data")!;
        store.RecordClientToken(tess.Id, "tess", null);
        store.RecordClientToken(kept.Id, "kept", null);

        var removed = store.RemoveClientsThrough("outside-agents");

        Assert.Equal(new[] { ada.Id, tess.Id }.Order(StringComparer.Ordinal), removed.Select(c => c.Id).Order(StringComparer.Ordinal));
        Assert.Null(store.ClientOfToken("tess"));
        Assert.NotNull(store.ClientOfToken("kept"));
        Assert.Equal(["claude-code"], store.Clients().Select(c => c.Name));
        Assert.Empty(store.RemoveClientsThrough("outside-agents"));
    }

    [Theory, MemberData(nameof(Engines))]
    public void The_upgrade_drops_the_tokens_the_console_made_itself_and_keeps_the_clients(string engine)
    {
        var location = _engines.Create(engine);
        var before = new StateModule("agents", StateScopeKind.Install, [.. AgentsModule.Module.Migrations.Take(AgentsModule.Module.Migrations.Count - 1)], retention: AgentsModule.Module.Retention);
        var older = location.Open([before], StateScope.Install, appliedBy: "older-agents");
        foreach (var sql in new[]
        {
            "INSERT INTO {table:mcp_client} (id, owner, name, name_key, description, created_at, connection_name) VALUES ('c1', 'ada', 'cursor', 'cursor', NULL, $at, 'outside-agents');",
            "INSERT INTO {table:agent_token} (id, person, name, secret_hash, created_at, expires_at, client) VALUES ('t1', 'ada', 'cursor', 'h', $at, NULL, 'c1');",
        })
        {
            using var connection = older.OpenConnection();
            using var insert = older.Command(AgentsModule.Name, connection, sql);
            insert.Bind(older, "at", Start);
            insert.ExecuteNonQuery();
        }

        var upgraded = new AgentStore(location.Open([AgentsModule.Module], StateScope.Install));

        var kept = Assert.Single(upgraded.Clients("ada"));
        Assert.Equal(("c1", "cursor", "outside-agents"), (kept.Id, kept.Name, kept.Connection));
        Assert.Empty(upgraded.ClientTokens(["c1"]));                               // its old token is gone: the client is issued a token of the home
        Assert.Null(upgraded.ClientOfToken("t1"));
    }

    [Theory, MemberData(nameof(Engines))]
    public void A_memory_is_written_changed_listed_by_person_and_work_and_deleted(string engine)
    {
        var (store, _, clock) = Open(engine);
        var made = clock.GetUtcNow();
        store.SaveMemory(new MemoryRow("m1", "person", "ada", null, "build-helper", "Prefers tables.", made, made));
        store.SaveMemory(new MemoryRow("m2", "work", "ada", "build/sales/ws1", "build-helper", "Uses the retail model.", made, made));
        store.SaveMemory(new MemoryRow("m3", "person", "bob", null, null, "Speaks German.", made, made));

        Assert.Equal(["m1", "m2"], store.Memories("ada").Select(m => m.Id));
        Assert.Equal(["m2"], store.Memories(workRef: "build/sales/ws1").Select(m => m.Id));
        store.SaveMemory(new MemoryRow("m1", "person", "ada", null, "build-helper", "Prefers matrices.", made, made.AddMinutes(1)));
        Assert.Equal("Prefers matrices.", store.Memory("m1")!.Content);
        Assert.Equal(3, store.Memories().Count);
        Assert.True(store.DeleteMemory("m1"));
        Assert.False(store.DeleteMemory("m1"));
        Assert.Null(store.Memory("m1"));
        Assert.Equal(["m3"], store.Memories("bob").Select(m => m.Id));
    }
}
