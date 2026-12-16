using DbDataKit.Testing.State;
using DbDataKit.Web.Trust;
using static DbDataKit.State.Api.Tests.StateApiData;

namespace DbDataKit.State.Api.Tests;

/// <summary>The management audit every service writes to its state through <see cref="StateAuditLog"/>.</summary>
public sealed class StateAuditLogTests : IDisposable
{
    private readonly TestStateDatabases _databases = new();
    private readonly string _root = Directory.CreateTempSubdirectory("state-audit-").FullName;

    public void Dispose()
    {
        _databases.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static AuditEntry Entry(string command, string? target, string outcome = "ok", string consoleId = "console-1", string user = "ada") =>
        new(DateTimeOffset.UtcNow, consoleId, "Console", user, "Ada", true, command, target, outcome, "token-1", "project 'orders'");

    [Theory]
    [MemberData(nameof(Engines), MemberType = typeof(StateApiData))]
    public void A_management_entry_is_a_row_of_the_audit_and_reads_back_as_it_was_written(string engine)
    {
        var state = _databases.Create(engine).Open([AuditModule.Module], StateScope.Install);
        var audit = StateAuditLog.Management(state, "dbdatakit-runner");

        var written = Entry("package.publish", "sample");
        audit.Append(written);
        audit.Append(Entry("task.run", "sample", "role: 'task run' needs the role 'operator'"));

        Assert.Equal(written, audit.Read()[0]);
        Assert.Equal(["package.publish", "task.run"], audit.Read().Select(e => e.Command));
        var rows = new AuditLog(state, "dbdatakit-runner").Read(new AuditQuery(VerbPrefix: "management."));
        Assert.Equal(["management.task_run", "management.package_publish"], rows.Select(r => r.Entry.Verb));
        Assert.All(rows, r => Assert.Equal(("person", "ada", "console", "console-1", "management", "sample"), (r.Entry.ActorKind, r.Entry.ActorId, r.Entry.ViaKind, r.Entry.ViaId, r.Entry.TargetKind, r.Entry.TargetId)));
        Assert.Equal(["role_task_run_needs_the_role_operator", "ok"], rows.Select(r => r.Entry.Outcome));
    }

    [Theory]
    [MemberData(nameof(Engines), MemberType = typeof(StateApiData))]
    public void Each_kind_reads_only_its_own_and_another_service_s_entries_are_not_read(string engine)
    {
        var state = _databases.Create(engine).Open([AuditModule.Module], StateScope.Install);
        StateAuditLog.Management(state, "dbdatakit-workspace").Append(Entry("file.write", "orders"));
        StateAuditLog.Maintenance(state, "dbdatakit-workspace").Append(Entry(StateManagement.AuditCommand, "enable: moving", consoleId: "session"));
        StateAuditLog.Management(state, "dbdatakit-gateway").Append(Entry("secret.set", "x"));

        Assert.Equal(["file.write"], StateAuditLog.Management(state, "dbdatakit-workspace").Read().Select(e => e.Command));
        Assert.Equal([StateManagement.AuditCommand], StateAuditLog.Maintenance(state, "dbdatakit-workspace").Read().Select(e => e.Command));
        var maintenance = Assert.Single(new AuditLog(state, "dbdatakit-workspace").Read(new AuditQuery(Verb: StateManagement.AuditCommand)));
        Assert.Equal(("console", "state"), (maintenance.Entry.ViaKind, maintenance.Entry.TargetKind));
    }

    [Fact]
    public void A_command_on_the_machine_and_the_server_s_own_refusal_say_what_they_came_through()
    {
        var state = _databases.Create(StateEngineIds.Sqlite).Open([AuditModule.Module], StateScope.Install);
        var audit = StateAuditLog.Management(state, "dbdatakit-workspace");
        audit.Append(Entry("outbound.set", "the outbound list", consoleId: "", user: "operator"));
        audit.Append(Entry("outbound.refused", "runner.internal:7840", "refused: runner.call", consoleId: StateAuditLog.ServerItself, user: "dbdatakit-workspace"));

        var rows = new AuditLog(state, "dbdatakit-workspace").Read(new AuditQuery(VerbPrefix: "management."));
        Assert.Equal([("system", "server"), ("person", "command")], rows.Select(r => (r.Entry.ActorKind, r.Entry.ViaKind!)));
    }

    [Fact]
    public void An_entry_made_while_the_state_cannot_be_written_is_kept_and_written_first_when_it_can_be()
    {
        var db = _databases.Create(StateEngineIds.Sqlite);
        var state = db.Open([AuditModule.Module], StateScope.Install);
        var failures = new List<(string Message, Exception? Error)>();
        var audit = StateAuditLog.Management(state, "dbdatakit-runner", (message, ex) => failures.Add((message, ex)));
        var table = TableOfEntries(db);

        Rename(db, table, "entry_away");
        audit.Append(Entry("package.publish", "first"));
        Assert.Equal(1, audit.Pending);
        Assert.False(audit.Flush());
        var failure = failures[0];
        Assert.Contains("dbdatakit-runner", failure.Message, StringComparison.Ordinal);
        Assert.IsAssignableFrom<System.Data.Common.DbException>(failure.Error);

        Rename(db, "entry_away", table);
        audit.Append(Entry("package.publish", "second"));

        Assert.Equal(0, audit.Pending);
        Assert.Equal(["first", "second"], audit.Read().Select(e => e.Target));
    }

    [Theory]
    [MemberData(nameof(Engines), MemberType = typeof(StateApiData))]
    public void The_file_an_earlier_version_wrote_is_read_into_the_state_once(string engine)
    {
        var state = _databases.Create(engine).Open([AuditModule.Module], StateScope.Install);
        var file = Path.Combine(_root, StateAuditLog.LegacyFileName);
        var json = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
        // the file as earlier versions wrote it: one entry per line, the last cut short when the writer stopped
        File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(Entry("project.create", "orders"), json) + "\n" + System.Text.Json.JsonSerializer.Serialize(Entry("file.write", "orders"), json) + "\n{\"at\":\"2026-");
        var audit = StateAuditLog.Management(state, "dbdatakit-workspace");

        Assert.Equal(2, audit.ImportFile(_root));

        Assert.Equal(["project.create", "file.write"], audit.Read().Select(e => e.Command));
        Assert.False(File.Exists(file));
        Assert.True(File.Exists(file + ".imported"));
        Assert.Equal(0, audit.ImportFile(_root));
    }

    private static string TableOfEntries(TestStateDatabase db)
    {
        using var connection = db.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' AND name LIKE '%entry%' AND name LIKE '%audit%';";
        return (string)command.ExecuteScalar()!;
    }

    private static void Rename(TestStateDatabase db, string from, string to)
    {
        using var connection = db.OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = $"ALTER TABLE \"{from}\" RENAME TO \"{to}\";";
        command.ExecuteNonQuery();
    }
}
